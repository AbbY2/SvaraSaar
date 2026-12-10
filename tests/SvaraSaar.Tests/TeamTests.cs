using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;
using SvaraSaar.Integrations;

namespace SvaraSaar.Tests;

/// <summary>Team workspace (v2): two PCs sharing one folder, end-to-end encrypted, with signed admin rules.</summary>
public sealed class TeamTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _shared;
    private readonly Pc _admin;
    private readonly Pc _member;

    private sealed class Pc : IDisposable
    {
        public Pc(string dir, string name)
        {
            Directory.CreateDirectory(dir);
            Db = SvaraSaarDatabase.Open(Path.Combine(dir, name + ".db"), "k");
            Team = new TeamStore(Db);
            Notes = new NotesStore(Db);
            Secrets = new SecretStore(Path.Combine(dir, name + ".secrets"));
            Workspace = new TeamWorkspace(Team, Notes, Secrets);
        }

        public SqliteConnection Db { get; }

        public TeamStore Team { get; }

        public NotesStore Notes { get; }

        public SecretStore Secrets { get; }

        public TeamWorkspace Workspace { get; }

        public void Dispose() => Db.Dispose();
    }

    public TeamTests()
    {
        _shared = Path.Combine(_dir, "OneDrive - Acme", "Team");
        Directory.CreateDirectory(_shared);
        _admin = new Pc(Path.Combine(_dir, "admin"), "admin");
        _member = new Pc(Path.Combine(_dir, "member"), "member");
    }

    public void Dispose()
    {
        _admin.Dispose();
        _member.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static long Topic(Pc pc)
    {
        var day = new DateOnly(2026, 11, 9);
        var id = pc.Notes.CreateTopic("Invoice API timeout", "CRM", day);
        pc.Notes.AddTopicUpdate(id, day, null, "Gateway timeout raised to 60 s.", ["Ravi: prod pe timeout ho raha hai", "Decided: 60 s"], ["Ravi", "Abby"]);
        pc.Notes.AddTodo(new Todo(0, day, "Deploy the timeout fix", "", TodoKind.BugFix, "P0-1", "me", new DateOnly(2026, 11, 12), "CRM", TodoStatus.Open,
            Evidence: "kal tak deploy kar dunga, secret quote", TopicId: id));
        return id;
    }

    private string TeamRoot() => Directory.GetDirectories(_shared, "SvaraSaar-team-*").Single();

    [Fact]
    public void Invites_round_trip_and_bad_ones_are_rejected()
    {
        var invite = new TeamInvite("abc123", "CRM squad", Convert.ToBase64String(new byte[32]), "pub");
        Assert.Equal(invite, TeamInvite.Decode(invite.Encode()));
        Assert.StartsWith("svarasaar-team:", invite.Encode(), StringComparison.Ordinal);
        Assert.Throws<FormatException>(() => TeamInvite.Decode("hello"));
        Assert.Throws<FormatException>(() => TeamInvite.Decode("svarasaar-team:!!!"));
    }

    [Fact]
    public void Files_only_open_with_the_key_and_at_their_own_path()
    {
        var key = TeamCrypto.NewKey();
        var sealedBytes = TeamCrypto.Seal(key, "t1", "items/a/x.svt", "secret plan"u8.ToArray());

        Assert.Equal("secret plan", Encoding.UTF8.GetString(TeamCrypto.Open(key, "t1", "items/a/x.svt", sealedBytes)));
        Assert.DoesNotContain("secret", Encoding.UTF8.GetString(sealedBytes), StringComparison.Ordinal);
        Assert.ThrowsAny<CryptographicException>(() => TeamCrypto.Open(TeamCrypto.NewKey(), "t1", "items/a/x.svt", sealedBytes));   // wrong key
        Assert.ThrowsAny<CryptographicException>(() => TeamCrypto.Open(key, "t1", "items/b/x.svt", sealedBytes));               // moved to another member
        Assert.ThrowsAny<CryptographicException>(() => TeamCrypto.Open(key, "t2", "items/a/x.svt", sealedBytes));               // another team
    }

    [Fact]
    public void A_shared_topic_reaches_the_teammate_without_transcript_or_quotes()
    {
        var invite = _admin.Workspace.Create("CRM squad", _shared, "Abby").Encode();
        _member.Workspace.Join(invite, _shared, "Meera");
        var topic = Topic(_admin);
        _admin.Team.Share(topic);

        var published = _admin.Workspace.Sync();
        var read = _member.Workspace.Sync();

        Assert.Equal(1, published.Published);
        Assert.Equal(1, read.Received);
        Assert.Equal(2, read.Members);
        var item = Assert.Single(_member.Team.Items());
        Assert.Equal("Invoice API timeout", item.Title);
        Assert.Equal("Abby", item.AuthorName);
        Assert.Contains("Decided: 60 s", item.ContentJson, StringComparison.Ordinal);
        Assert.Contains("Deploy the timeout fix", item.ContentJson, StringComparison.Ordinal);
        Assert.DoesNotContain("secret quote", item.ContentJson, StringComparison.Ordinal);       // quotes never leave the PC

        // What the cloud sees: no readable title anywhere in the folder.
        foreach (var file in Directory.EnumerateFiles(TeamRoot(), "*.svt", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("Invoice", Encoding.UTF8.GetString(File.ReadAllBytes(file)), StringComparison.Ordinal);
        }

        Assert.Equal(0, _admin.Workspace.Sync().Published);                                     // unchanged: not rewritten
    }

    [Fact]
    public void Unsharing_removes_it_for_teammates()
    {
        _member.Workspace.Join(_admin.Workspace.Create("CRM squad", _shared, "Abby").Encode(), _shared, "Meera");
        var topic = Topic(_admin);
        _admin.Team.Share(topic);
        _admin.Workspace.Sync();
        _member.Workspace.Sync();

        _admin.Team.Unshare(topic);
        Assert.Equal(1, _admin.Workspace.Sync().Removed);
        _member.Workspace.Sync();

        Assert.Empty(_member.Team.Items());
    }

    [Fact]
    public void Admin_rules_are_signed_and_applied_strictly()
    {
        _member.Workspace.Join(_admin.Workspace.Create("CRM squad", _shared, "Abby").Encode(), _shared, "Meera");
        _admin.Workspace.SetPolicy(new TeamPolicy { MaxTranscriptDays = 30, RequireRedaction = true, RequireConsentPrompt = true });
        _member.Workspace.Sync();

        var policy = _member.Workspace.Policy()!;
        Assert.Equal(30, policy.MaxTranscriptDays);
        var mine = policy.Apply(new PrivacySettings { RedactTranscripts = false, KeepTranscriptDays = 90, KeepNotesDays = 0 });
        Assert.True(mine.RedactTranscripts);
        Assert.Equal(30, mine.KeepTranscriptDays);
        Assert.Equal(0, mine.KeepNotesDays);
        Assert.Equal(10, policy.Apply(new PrivacySettings { KeepTranscriptDays = 10 }).KeepTranscriptDays);   // own stricter rule stays
        Assert.True(policy.Apply(new ConsentSettings { AskEachMeeting = false }).AskEachMeeting);
        Assert.Throws<UnauthorizedAccessException>(() => _member.Workspace.SetPolicy(new TeamPolicy()));
    }

    [Fact]
    public void A_rules_file_not_signed_by_the_admin_is_ignored()
    {
        var invite = _admin.Workspace.Create("CRM squad", _shared, "Abby");
        _member.Workspace.Join(invite.Encode(), _shared, "Meera");
        _admin.Workspace.SetPolicy(new TeamPolicy { MaxTranscriptDays = 30 });
        _member.Workspace.Sync();

        // A member with the team key (but not the admin's) writes looser rules.
        using var forger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var body = JsonSerializer.Serialize(new TeamPolicy { MaxTranscriptDays = 0, RequireConsentPrompt = false });
        var envelope = JsonSerializer.SerializeToUtf8Bytes(new { Body = body, Signature = Convert.ToBase64String(forger.SignData(Encoding.UTF8.GetBytes(body), HashAlgorithmName.SHA256)) });
        File.WriteAllBytes(Path.Combine(TeamRoot(), "policy.svt"), TeamCrypto.Seal(Convert.FromBase64String(invite.Key), invite.TeamId, "policy.svt", envelope));

        var result = _member.Workspace.Sync();
        Assert.Contains(result.Problems, p => p.Contains("not signed by the admin", StringComparison.Ordinal));
        Assert.Equal(30, _member.Workspace.Policy()!.MaxTranscriptDays);                         // the signed rules stay
    }

    [Fact]
    public void Joining_needs_the_teams_folder_and_one_team_per_pc()
    {
        var invite = _admin.Workspace.Create("CRM squad", _shared, "Abby").Encode();
        var elsewhere = Path.Combine(_dir, "wrong");
        Directory.CreateDirectory(elsewhere);
        Assert.Throws<DirectoryNotFoundException>(() => _member.Workspace.Join(invite, elsewhere, "Meera"));
        Assert.Throws<InvalidOperationException>(() => _admin.Workspace.Create("Another", _shared, "Abby"));
    }

    [Fact]
    public void Leaving_removes_your_files_and_the_key()
    {
        _member.Workspace.Join(_admin.Workspace.Create("CRM squad", _shared, "Abby").Encode(), _shared, "Meera");
        var memberId = _member.Team.State()!.MemberId;
        _member.Workspace.Leave();

        Assert.Null(_member.Team.State());
        Assert.Null(_member.Secrets.Get(TeamWorkspace.KeySecret));
        Assert.False(File.Exists(Path.Combine(TeamRoot(), "members", memberId + ".svt")));
        _admin.Workspace.Sync();
        Assert.DoesNotContain(_admin.Team.Members(), m => m.MemberId == memberId);   // teammates no longer list them
        Assert.Single(_admin.Team.Members());
    }
}
