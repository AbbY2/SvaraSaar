using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Integrations;

/// <summary>
/// The team's rules, set and signed by the admin. Members apply whichever is stricter, their own setting or this.
/// 0 days = no limit from the team.
/// </summary>
public sealed record TeamPolicy
{
    public int MaxTranscriptDays { get; init; }

    public int MaxNotesDays { get; init; }

    public bool RequireRedaction { get; init; }

    public bool RequireConsentPrompt { get; init; } = true;

    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Own privacy settings, made at least as strict as the team's.</summary>
    public PrivacySettings Apply(PrivacySettings own)
    {
        ArgumentNullException.ThrowIfNull(own);
        return own with
        {
            RedactTranscripts = own.RedactTranscripts || RequireRedaction,
            KeepTranscriptDays = Stricter(own.KeepTranscriptDays, MaxTranscriptDays),
            KeepNotesDays = Stricter(own.KeepNotesDays, MaxNotesDays),
        };
    }

    public ConsentSettings Apply(ConsentSettings own)
    {
        ArgumentNullException.ThrowIfNull(own);
        return own with { AskEachMeeting = own.AskEachMeeting || RequireConsentPrompt };
    }

    /// <summary>The shorter of two keep-for limits, where 0 means "keep".</summary>
    public static int Stricter(int own, int team) => (own, team) switch
    {
        (0, _) => team,
        (_, 0) => own,
        _ => Math.Min(own, team),
    };

    public string Describe()
    {
        var parts = new List<string>();
        if (MaxTranscriptDays > 0)
        {
            parts.Add($"transcripts kept at most {MaxTranscriptDays} days");
        }

        if (MaxNotesDays > 0)
        {
            parts.Add($"notes kept at most {MaxNotesDays} days");
        }

        if (RequireRedaction)
        {
            parts.Add("personal details masked");
        }

        if (RequireConsentPrompt)
        {
            parts.Add("consent asked in every meeting");
        }

        return parts.Count == 0 ? "No team rules." : char.ToUpperInvariant(parts[0][0]) + string.Join(", ", parts)[1..] + ".";
    }
}

/// <summary>What a teammate needs to join: the team, its key and the admin's public key. Pass it on privately.</summary>
public sealed record TeamInvite(string TeamId, string Name, string Key, string AdminPublicKey)
{
    private const string Prefix = "svarasaar-team:";

    public string Encode() =>
        Prefix + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(this)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static TeamInvite Decode(string code)
    {
        var text = (code ?? "").Trim();
        if (!text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new FormatException("This is not a SvaraSaar team invite (it should start with \"svarasaar-team:\").");
        }

        var b64 = text[Prefix.Length..].Replace('-', '+').Replace('_', '/');
        b64 = b64.PadRight(b64.Length + ((4 - (b64.Length % 4)) % 4), '=');
        try
        {
            var invite = JsonSerializer.Deserialize<TeamInvite>(Convert.FromBase64String(b64))
                         ?? throw new FormatException("The invite is empty.");
            if (Convert.FromBase64String(invite.Key).Length != 32 || invite.TeamId.Length == 0)
            {
                throw new FormatException("The invite is damaged.");
            }

            return invite;
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            throw new FormatException("The invite is damaged or incomplete. Copy it again from the admin.", e);
        }
    }
}

/// <summary>
/// AES-256-GCM for every file in the shared folder. The file's path inside the team folder is authenticated too,
/// so a file cannot be swapped for another member's. Without the team key the folder holds only noise.
/// </summary>
public static class TeamCrypto
{
    private static readonly byte[] Magic = "SVT1"u8.ToArray();

    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(32);

    public static byte[] Seal(byte[] key, string teamId, string path, byte[] plain)
    {
        ArgumentNullException.ThrowIfNull(plain);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plain, cipher, tag, Aad(teamId, path));
        }

        return [.. Magic, .. nonce, .. tag, .. cipher];
    }

    public static byte[] Open(byte[] key, string teamId, string path, byte[] sealedBytes)
    {
        ArgumentNullException.ThrowIfNull(sealedBytes);
        if (sealedBytes.Length < 32 || !sealedBytes.AsSpan(0, 4).SequenceEqual(Magic))
        {
            throw new CryptographicException("Not a SvaraSaar team file.");
        }

        var plain = new byte[sealedBytes.Length - 32];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(sealedBytes.AsSpan(4, 12), sealedBytes.AsSpan(32), sealedBytes.AsSpan(16, 16), plain, Aad(teamId, path));
        return plain;
    }

    private static byte[] Aad(string teamId, string path) => Encoding.UTF8.GetBytes($"svarasaar-team|{teamId}|{path.Replace('\\', '/')}");
}

public sealed record TeamSyncResult(int Published, int Removed, int Received, int Members, TeamPolicy? Policy, IReadOnlyList<string> Problems);

/// <summary>
/// Team workspace through a folder the team already shares (OneDrive, SharePoint, Google Drive, a network share):
/// no SvaraSaar server, no account. Layout inside the folder:
/// <code>
///   SvaraSaar-team-&lt;id&gt;/team.json          plain: format and team id only
///   SvaraSaar-team-&lt;id&gt;/policy.svt         the admin's rules, signed with the admin's key, encrypted
///   SvaraSaar-team-&lt;id&gt;/members/&lt;m&gt;.svt    who is in the team, encrypted
///   SvaraSaar-team-&lt;id&gt;/items/&lt;m&gt;/&lt;i&gt;.svt  shared topics, one file each, written only by their author
/// </code>
/// Shared: a topic's title, summary, dated points and people, its notes and to-dos. Never: transcripts or quotes.
/// </summary>
public sealed class TeamWorkspace(TeamStore team, NotesStore notes, SecretStore secrets)
{
    public const string KeySecret = "team-key";
    public const string AdminKeySecret = "team-admin-key";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static string TeamFolder(string folder, string teamId) => Path.Combine(folder, $"SvaraSaar-team-{teamId}");

    /// <summary>Start a team as its admin. Returns the invite for teammates.</summary>
    public TeamInvite Create(string name, string folder, string memberName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        RequireFolder(folder);
        if (team.State() is not null)
        {
            throw new InvalidOperationException("This PC is already in a team. Leave it first.");
        }

        var teamId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var key = TeamCrypto.NewKey();
        using var admin = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = Convert.ToBase64String(admin.ExportSubjectPublicKeyInfo());
        secrets.Set(KeySecret, Convert.ToBase64String(key));
        secrets.Set(AdminKeySecret, Convert.ToBase64String(admin.ExportPkcs8PrivateKey()));
        var root = TeamFolder(folder, teamId);
        Directory.CreateDirectory(Path.Combine(root, "members"));
        Directory.CreateDirectory(Path.Combine(root, "items"));
        File.WriteAllText(Path.Combine(root, "team.json"), JsonSerializer.Serialize(new { format = "svarasaar-team-1", team_id = teamId }));
        var state = new TeamState(teamId, name.Trim(), folder, NewId(), memberName.Trim(), "admin", publicKey, null, DateTimeOffset.UtcNow, null, null);
        team.Save(state);
        WriteMember(state, key);
        SetPolicy(new TeamPolicy { UpdatedAt = DateTimeOffset.UtcNow });
        Sync();                                       // lists you as the first member straight away
        return new TeamInvite(teamId, state.Name, Convert.ToBase64String(key), publicKey);
    }

    /// <summary>Join with an invite; <paramref name="folder"/> is this PC's copy of the shared folder.</summary>
    public TeamState Join(string inviteCode, string folder, string memberName)
    {
        var invite = TeamInvite.Decode(inviteCode);
        RequireFolder(folder);
        if (team.State() is not null)
        {
            throw new InvalidOperationException("This PC is already in a team. Leave it first.");
        }

        var root = TeamFolder(folder, invite.TeamId);
        if (!File.Exists(Path.Combine(root, "team.json")))
        {
            throw new DirectoryNotFoundException($"The team's folder (SvaraSaar-team-{invite.TeamId}) is not inside {folder}. Pick the folder the admin shared, and wait for it to finish syncing.");
        }

        var key = Convert.FromBase64String(invite.Key);
        secrets.Set(KeySecret, invite.Key);
        var state = new TeamState(invite.TeamId, invite.Name, folder, NewId(), memberName.Trim(), "member", invite.AdminPublicKey, null, DateTimeOffset.UtcNow, null, null);
        team.Save(state);
        WriteMember(state, key);
        Sync();
        return team.State()!;
    }

    /// <summary>The admin's invite again (admins only).</summary>
    public TeamInvite Invite()
    {
        var s = team.State() ?? throw new InvalidOperationException("Not in a team.");
        return new TeamInvite(s.TeamId, s.Name, secrets.Get(KeySecret) ?? throw new InvalidOperationException("The team key is missing."), s.AdminPublicKey);
    }

    /// <summary>Leave on this PC: your files in the shared folder are removed, so teammates stop seeing your topics.</summary>
    public void Leave()
    {
        if (team.State() is { } s)
        {
            var root = TeamFolder(s.Folder, s.TeamId);
            TryDelete(Path.Combine(root, "members", s.MemberId + ".svt"));
            var mine = Path.Combine(root, "items", s.MemberId);
            if (Directory.Exists(mine))
            {
                Directory.Delete(mine, recursive: true);
            }
        }

        team.Clear();
        secrets.Set(KeySecret, null);
        secrets.Set(AdminKeySecret, null);
    }

    /// <summary>The admin changes the rules: signed with the admin's key, so members can trust them.</summary>
    public void SetPolicy(TeamPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var s = team.State() ?? throw new InvalidOperationException("Not in a team.");
        if (!s.IsAdmin || secrets.Get(AdminKeySecret) is not { } adminKey)
        {
            throw new UnauthorizedAccessException("Only the team admin can change the team rules.");
        }

        var stamped = policy with { UpdatedAt = DateTimeOffset.UtcNow };
        var body = JsonSerializer.Serialize(stamped, Json);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(adminKey), out _);
        var signature = Convert.ToBase64String(ecdsa.SignData(Encoding.UTF8.GetBytes(body), HashAlgorithmName.SHA256));
        var envelope = JsonSerializer.SerializeToUtf8Bytes(new PolicyEnvelope(body, signature));
        WriteSealed(s, Key(), "policy.svt", envelope);
        team.Save(s with { PolicyJson = body });
    }

    /// <summary>The team's rules in force on this PC (only ones whose admin signature checked out).</summary>
    public TeamPolicy? Policy() => team.State()?.PolicyJson is { } json ? JsonSerializer.Deserialize<TeamPolicy>(json) : null;

    /// <summary>Publish this PC's shared topics and read the team's. Safe to run any time.</summary>
    public TeamSyncResult Sync()
    {
        var s = team.State() ?? throw new InvalidOperationException("Not in a team.");
        var key = Key();
        var root = TeamFolder(s.Folder, s.TeamId);
        var problems = new List<string>();
        if (!Directory.Exists(root))
        {
            team.Save(s with { LastError = $"The team folder is not reachable: {root}" });
            throw new DirectoryNotFoundException($"The team folder is not reachable: {root}. Is the shared folder still synced to this PC?");
        }

        // 1. Publish: one file per shared topic, rewritten only when it changed; a tombstone when unshared or gone.
        int published = 0, removed = 0;
        WriteMember(s, key);
        foreach (var shared in team.SharedTopics())
        {
            var detail = shared.Unshared ? null : notes.GetTopicDetail(shared.TopicId);
            var path = $"items/{s.MemberId}/{shared.ItemId}.svt";
            if (detail is null)
            {
                WriteSealed(s, key, path, JsonSerializer.SerializeToUtf8Bytes(new { item_id = shared.ItemId, author_id = s.MemberId, author_name = s.MemberName, deleted = true, updated_at = DateTimeOffset.UtcNow }));
                team.Forget(shared.TopicId);
                removed++;
                continue;
            }

            var content = Snapshot(detail);
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content.ToJsonString())));
            if (hash == shared.PublishedHash)
            {
                continue;
            }

            var item = new JsonObject
            {
                ["item_id"] = shared.ItemId, ["author_id"] = s.MemberId, ["author_name"] = s.MemberName, ["deleted"] = false,
                ["updated_at"] = DateTimeOffset.UtcNow, ["title"] = detail.Topic.Title, ["project"] = detail.Topic.Project,
                ["summary"] = detail.Topic.Summary, ["content"] = content,
            };
            WriteSealed(s, key, path, Encoding.UTF8.GetBytes(item.ToJsonString()));
            team.MarkPublished(shared.TopicId, hash);
            published++;
        }

        // 2. Read: members, the signed policy, and every other member's items.
        var present = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "members"), "*.svt"))
        {
            if (TryRead(s, key, $"members/{Path.GetFileName(file)}", problems) is { } m && m["member_id"]?.GetValue<string>() is { } id &&
                id == Path.GetFileNameWithoutExtension(file))
            {
                team.UpsertMember(new TeamMember(id, m["name"]?.GetValue<string>() ?? "?", m["role"]?.GetValue<string>() ?? "member",
                    m["joined_at"]?.GetValue<DateTimeOffset>() ?? DateTimeOffset.UtcNow));
                present.Add(id);
            }
        }

        team.KeepOnlyMembers(present);                // whoever left is no longer listed
        var members = present.Count;

        var policy = ReadPolicy(s, key, problems);
        if (policy is not null)
        {
            s = s with { PolicyJson = JsonSerializer.Serialize(policy, Json) };
        }

        var received = 0;
        var itemsRoot = Path.Combine(root, "items");
        foreach (var authorDir in Directory.Exists(itemsRoot) ? Directory.EnumerateDirectories(itemsRoot) : [])
        {
            var authorId = Path.GetFileName(authorDir);
            if (authorId == s.MemberId)
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(authorDir, "*.svt"))
            {
                var rel = $"items/{authorId}/{Path.GetFileName(file)}";
                if (TryRead(s, key, rel, problems) is not { } item || item["author_id"]?.GetValue<string>() != authorId)
                {
                    continue;   // a file in someone else's folder that claims another author is ignored
                }

                team.Upsert(new TeamItem(item["item_id"]!.GetValue<string>(), authorId, item["author_name"]?.GetValue<string>() ?? "?",
                    item["title"]?.GetValue<string>() ?? "", item["project"]?.GetValue<string>() ?? "", item["summary"]?.GetValue<string>() ?? "",
                    item["content"]?.ToJsonString() ?? "{}", item["updated_at"]!.GetValue<DateTimeOffset>(), item["deleted"]?.GetValue<bool>() == true));
                received++;
            }
        }

        team.Save(s with { LastSync = DateTimeOffset.UtcNow, LastError = problems.Count == 0 ? null : string.Join(" ", problems.Take(3)) });
        return new TeamSyncResult(published, removed, received, members, policy, problems);
    }

    /// <summary>What a teammate sees of a topic: no transcript lines, no quotes.</summary>
    public static JsonObject Snapshot(TopicDetail d)
    {
        ArgumentNullException.ThrowIfNull(d);
        return new JsonObject
        {
            ["first_day"] = d.Topic.FirstDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["last_day"] = d.Topic.LastDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["sections"] = new JsonArray([.. d.Updates.Select(u => (JsonNode)new JsonObject
            {
                ["day"] = u.LocalDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["summary"] = u.Summary,
                ["points"] = new JsonArray([.. u.Points.Select(p => (JsonNode)JsonValue.Create(p)!)]),
                ["people"] = new JsonArray([.. u.People.Select(p => (JsonNode)JsonValue.Create(p)!)]),
            })]),
            ["notes"] = new JsonArray([.. d.Notes.Select(n => (JsonNode)new JsonObject
            {
                ["type"] = n.Type.ToString(), ["title"] = n.Title, ["body"] = JsonNode.Parse(n.BodyJson) is JsonObject b ? Without(b, "merged_from") : new JsonObject(),
            })]),
            ["todos"] = new JsonArray([.. d.Todos.Select(t => (JsonNode)new JsonObject
            {
                ["title"] = t.Title, ["owner"] = t.Owner, ["status"] = t.Status.ToString(), ["priority"] = t.Priority,
                ["due"] = t.Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            })]),
        };
    }

    private static JsonObject Without(JsonObject o, string key)
    {
        o.Remove(key);
        return o;
    }

    private static TeamPolicy? ReadPolicy(TeamState s, byte[] key, List<string> problems)
    {
        if (TryRead(s, key, "policy.svt", problems) is not { } envelope)
        {
            return null;
        }

        var body = envelope["Body"]?.GetValue<string>() ?? "";
        var signature = envelope["Signature"]?.GetValue<string>() ?? "";
        using var admin = ECDsa.Create();
        admin.ImportSubjectPublicKeyInfo(Convert.FromBase64String(s.AdminPublicKey), out _);
        if (!admin.VerifyData(Encoding.UTF8.GetBytes(body), Convert.FromBase64String(signature), HashAlgorithmName.SHA256))
        {
            problems.Add("The team rules file is not signed by the admin and was ignored.");
            return null;
        }

        return JsonSerializer.Deserialize<TeamPolicy>(body);
    }

    private static void WriteMember(TeamState s, byte[] key) =>
        WriteSealed(s, key, $"members/{s.MemberId}.svt", JsonSerializer.SerializeToUtf8Bytes(new { member_id = s.MemberId, name = s.MemberName, role = s.Role, joined_at = s.JoinedAt }));

    private static void WriteSealed(TeamState s, byte[] key, string relative, byte[] plain)
    {
        var full = Path.Combine(TeamFolder(s.Folder, s.TeamId), relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp";
        File.WriteAllBytes(temp, TeamCrypto.Seal(key, s.TeamId, relative, plain));
        File.Move(temp, full, overwrite: true);     // readers never see half a file
    }

    private static JsonNode? TryRead(TeamState s, byte[] key, string relative, List<string> problems)
    {
        var full = Path.Combine(TeamFolder(s.Folder, s.TeamId), relative.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(TeamCrypto.Open(key, s.TeamId, relative, File.ReadAllBytes(full)));
        }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException)
        {
            problems.Add($"{relative} could not be read ({e.GetType().Name}); it may still be syncing or was not written by a team member.");
            return null;
        }
    }

    private byte[] Key() =>
        Convert.FromBase64String(secrets.Get(KeySecret) ?? throw new InvalidOperationException("The team key is missing on this PC. Join the team again."));

    private static void RequireFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException("Pick a folder that exists and that your team shares (OneDrive, SharePoint, Google Drive or a network share).");
        }
    }

    private static void TryDelete(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    private sealed record PolicyEnvelope(string Body, string Signature);
}
