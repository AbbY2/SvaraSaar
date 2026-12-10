using Microsoft.Data.Sqlite;

namespace SvaraSaar.Data;

/// <summary>This PC's team membership. The team key and the admin's signing key are not here (secret store).</summary>
public sealed record TeamState(
    string TeamId,
    string Name,
    string Folder,
    string MemberId,
    string MemberName,
    string Role,
    string AdminPublicKey,
    string? PolicyJson,
    DateTimeOffset JoinedAt,
    DateTimeOffset? LastSync,
    string? LastError)
{
    public bool IsAdmin => Role == "admin";
}

public sealed record SharedTopic(long TopicId, string ItemId, DateTimeOffset SharedAt, string? PublishedHash, bool Unshared);

/// <summary>A topic a teammate shared (decrypted, read-only).</summary>
public sealed record TeamItem(string ItemId, string AuthorId, string AuthorName, string Title, string Project, string Summary, string ContentJson, DateTimeOffset UpdatedAt, bool Deleted);

public sealed record TeamMember(string MemberId, string Name, string Role, DateTimeOffset JoinedAt);

/// <summary>The team workspace tables: membership, topics this PC shares, and what teammates shared.</summary>
public sealed class TeamStore(SqliteConnection db)
{
    public TeamState? State()
    {
        using var cmd = Db.Command(db, "SELECT team_id, name, folder, member_id, member_name, role, admin_public_key, policy_json, joined_at, last_sync, last_error FROM team_state WHERE id = 1", null);
        using var r = cmd.ExecuteReader();
        return r.Read()
            ? new TeamState(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
                r.IsDBNull(7) ? null : r.GetString(7), Db.ReadTime(r.GetString(8)), r.IsDBNull(9) ? null : Db.ReadTime(r.GetString(9)), r.IsDBNull(10) ? null : r.GetString(10))
            : null;
    }

    public void Save(TeamState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        using var cmd = Db.Command(db,
            "INSERT OR REPLACE INTO team_state(id, team_id, name, folder, member_id, member_name, role, admin_public_key, policy_json, joined_at, last_sync, last_error) " +
            "VALUES (1, $t, $n, $f, $m, $mn, $r, $a, $p, $j, $s, $e)", null,
            ("$t", s.TeamId), ("$n", s.Name), ("$f", s.Folder), ("$m", s.MemberId), ("$mn", s.MemberName), ("$r", s.Role), ("$a", s.AdminPublicKey),
            ("$p", s.PolicyJson), ("$j", Db.Time(s.JoinedAt)), ("$s", s.LastSync is { } l ? Db.Time(l) : null), ("$e", s.LastError));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Leave the team on this PC: membership, shared marks and teammates' copies are removed.</summary>
    public void Clear()
    {
        foreach (var table in new[] { "team_state", "shared_topics", "team_items", "team_members" })
        {
            using var cmd = Db.Command(db, $"DELETE FROM {table}", null);
            cmd.ExecuteNonQuery();
        }
    }

    // ------------------------------------------------------------------ topics this PC shares

    public IReadOnlyList<SharedTopic> SharedTopics()
    {
        using var cmd = Db.Command(db, "SELECT topic_id, item_id, shared_at, published_hash, unshared FROM shared_topics ORDER BY shared_at", null);
        using var r = cmd.ExecuteReader();
        var list = new List<SharedTopic>();
        while (r.Read())
        {
            list.Add(new SharedTopic(r.GetInt64(0), r.GetString(1), Db.ReadTime(r.GetString(2)), r.IsDBNull(3) ? null : r.GetString(3), r.GetInt64(4) == 1));
        }

        return list;
    }

    public bool IsShared(long topicId) => SharedTopics().Any(s => s.TopicId == topicId && !s.Unshared);

    public void Share(long topicId)
    {
        using var cmd = Db.Command(db,
            "INSERT INTO shared_topics(topic_id, item_id, shared_at) VALUES ($t, $i, $s) ON CONFLICT(topic_id) DO UPDATE SET unshared = 0, published_hash = NULL", null,
            ("$t", topicId), ("$i", Guid.NewGuid().ToString("N")), ("$s", Db.Time(DateTimeOffset.UtcNow)));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Stop sharing: the next sync publishes a tombstone so teammates' copies disappear.</summary>
    public void Unshare(long topicId)
    {
        using var cmd = Db.Command(db, "UPDATE shared_topics SET unshared = 1, published_hash = NULL WHERE topic_id = $t", null, ("$t", topicId));
        cmd.ExecuteNonQuery();
    }

    public void MarkPublished(long topicId, string hash)
    {
        using var cmd = Db.Command(db, "UPDATE shared_topics SET published_hash = $h WHERE topic_id = $t", null, ("$h", hash), ("$t", topicId));
        cmd.ExecuteNonQuery();
    }

    public void Forget(long topicId)
    {
        using var cmd = Db.Command(db, "DELETE FROM shared_topics WHERE topic_id = $t", null, ("$t", topicId));
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ what teammates shared

    public void Upsert(TeamItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        using var cmd = Db.Command(db,
            "INSERT INTO team_items(item_id, author_id, author_name, title, project, summary, content_json, updated_at, deleted) VALUES ($i, $a, $an, $t, $p, $s, $c, $u, $d) " +
            "ON CONFLICT(item_id) DO UPDATE SET author_name = $an, title = $t, project = $p, summary = $s, content_json = $c, updated_at = $u, deleted = $d " +
            "WHERE excluded.updated_at >= team_items.updated_at AND excluded.author_id = team_items.author_id", null,
            ("$i", item.ItemId), ("$a", item.AuthorId), ("$an", item.AuthorName), ("$t", item.Title), ("$p", item.Project), ("$s", item.Summary),
            ("$c", item.ContentJson), ("$u", Db.Time(item.UpdatedAt)), ("$d", item.Deleted ? 1 : 0));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<TeamItem> Items(bool includeDeleted = false)
    {
        using var cmd = Db.Command(db,
            "SELECT item_id, author_id, author_name, title, project, summary, content_json, updated_at, deleted FROM team_items " +
            "WHERE $all = 1 OR deleted = 0 ORDER BY updated_at DESC", null, ("$all", includeDeleted ? 1 : 0));
        using var r = cmd.ExecuteReader();
        var list = new List<TeamItem>();
        while (r.Read())
        {
            list.Add(new TeamItem(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
                Db.ReadTime(r.GetString(7)), r.GetInt64(8) == 1));
        }

        return list;
    }

    public void UpsertMember(TeamMember m)
    {
        ArgumentNullException.ThrowIfNull(m);
        using var cmd = Db.Command(db, "INSERT OR REPLACE INTO team_members(member_id, name, role, joined_at) VALUES ($i, $n, $r, $j)", null,
            ("$i", m.MemberId), ("$n", m.Name), ("$r", m.Role), ("$j", Db.Time(m.JoinedAt)));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Forget members whose file is gone from the team folder (they left).</summary>
    public void KeepOnlyMembers(IReadOnlyCollection<string> memberIds)
    {
        ArgumentNullException.ThrowIfNull(memberIds);
        foreach (var gone in Members().Where(m => !memberIds.Contains(m.MemberId)).Select(m => m.MemberId).ToList())
        {
            using var cmd = Db.Command(db, "DELETE FROM team_members WHERE member_id = $m", null, ("$m", gone));
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<TeamMember> Members()
    {
        using var cmd = Db.Command(db, "SELECT member_id, name, role, joined_at FROM team_members ORDER BY role, name", null);
        using var r = cmd.ExecuteReader();
        var list = new List<TeamMember>();
        while (r.Read())
        {
            list.Add(new TeamMember(r.GetString(0), r.GetString(1), r.GetString(2), Db.ReadTime(r.GetString(3))));
        }

        return list;
    }
}
