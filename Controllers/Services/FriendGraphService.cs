using Neo4j.Driver;

namespace scienthub.Services;

/// <summary>How the signed-in user stands with one other account.</summary>
public enum FriendRelation
{
    /// <summary>No link at all.</summary>
    None,

    /// <summary>Friends: there is a FRIEND_WITH edge between the two accounts.</summary>
    Friends,

    /// <summary>I asked them to be friends; waiting for their answer.</summary>
    RequestSent,

    /// <summary>They asked me to be friends; waiting for my answer (a notification for me).</summary>
    RequestReceived,

    /// <summary>We are friends and I asked to end it; waiting for their confirmation.</summary>
    RemovalSent,

    /// <summary>We are friends and they asked to end it; waiting for my confirmation (a notification for me).</summary>
    RemovalReceived
}

/// <summary>Another account and how the signed-in user stands with it.</summary>
public sealed record PersonRelation(int Id, string Username, FriendRelation Relation);

public static class FriendRelationExtensions
{
    /// <summary>The name the browser script uses for a relation.</summary>
    public static string ToWire(this FriendRelation relation) => relation switch
    {
        FriendRelation.Friends => "friends",
        FriendRelation.RequestSent => "request-sent",
        FriendRelation.RequestReceived => "request-received",
        FriendRelation.RemovalSent => "removal-sent",
        FriendRelation.RemovalReceived => "removal-received",
        _ => "none"
    };
}

/// <summary>
/// Friendships live in Neo4j:
///   (a:User)-[:FRIEND_WITH]-(b:User)       the friendship itself (one edge, read without a direction)
///   (a:User)-[:FRIEND_REQUEST]->(b:User)   a pending "let's be friends" from a to b
///   (a:User)-[:UNFRIEND_REQUEST]->(b:User) a pending "let's stop being friends" from a to b
/// A pending request is what shows up as a notification for its receiver. Nothing changes the
/// friendship until the receiver confirms, and every method returns false when there was nothing
/// to do (for example the request had already been withdrawn).
/// The (:User) nodes must already exist (see <see cref="IUserGraphService.CreateUserNodeAsync"/>).
/// </summary>
public interface IFriendGraphService
{
    /// <summary>Every account the user is linked to in any way, newest request first.</summary>
    Task<IReadOnlyList<PersonRelation>> GetRelationsAsync(int me, CancellationToken cancellationToken = default);

    /// <summary>Asks <paramref name="other"/> to be friends. If they had already asked me, we simply become friends.</summary>
    Task<bool> SendRequestAsync(int me, int other, CancellationToken cancellationToken = default);

    /// <summary>I accept the request that <paramref name="requester"/> sent me: the FRIEND_WITH edge is created.</summary>
    Task<bool> AcceptRequestAsync(int me, int requester, CancellationToken cancellationToken = default);

    /// <summary>I decline the request that <paramref name="requester"/> sent me.</summary>
    Task<bool> DeclineRequestAsync(int me, int requester, CancellationToken cancellationToken = default);

    /// <summary>I withdraw the request I sent to <paramref name="other"/>.</summary>
    Task<bool> CancelRequestAsync(int me, int other, CancellationToken cancellationToken = default);

    /// <summary>
    /// I ask <paramref name="other"/> to end our friendship. The edge stays until they confirm.
    /// If they had already asked me the same, the friendship simply ends.
    /// </summary>
    Task<bool> RequestRemovalAsync(int me, int other, CancellationToken cancellationToken = default);

    /// <summary>I confirm the removal that <paramref name="requester"/> asked for: the FRIEND_WITH edge is deleted.</summary>
    Task<bool> ConfirmRemovalAsync(int me, int requester, CancellationToken cancellationToken = default);

    /// <summary>I refuse the removal that <paramref name="requester"/> asked for: we stay friends.</summary>
    Task<bool> RefuseRemovalAsync(int me, int requester, CancellationToken cancellationToken = default);

    /// <summary>I withdraw the removal I asked <paramref name="other"/> for: we stay friends.</summary>
    Task<bool> CancelRemovalAsync(int me, int other, CancellationToken cancellationToken = default);
}

public sealed class FriendGraphService : IFriendGraphService
{
    // Accept: consume the request (and a crossed one in the other direction, if any), then create the edge.
    private const string AcceptCypher = @"
        MATCH (a:User {id: $src})-[req:FRIEND_REQUEST]->(b:User {id: $dst})
        OPTIONAL MATCH (b)-[crossed:FRIEND_REQUEST]->(a)
        DELETE req, crossed
        WITH DISTINCT a, b
        MERGE (a)-[f:FRIEND_WITH]-(b)
            ON CREATE SET f.createdAt = datetime()
        RETURN 1 AS done";

    private const string DeleteFriendRequestCypher = @"
        MATCH (:User {id: $src})-[r:FRIEND_REQUEST]->(:User {id: $dst})
        DELETE r";

    private const string DeleteRemovalRequestCypher = @"
        MATCH (:User {id: $src})-[r:UNFRIEND_REQUEST]->(:User {id: $dst})
        DELETE r";

    // Confirm removal: the friendship and every pending removal between the two accounts go away.
    private const string ConfirmRemovalCypher = @"
        MATCH (a:User {id: $src})-[req:UNFRIEND_REQUEST]->(b:User {id: $dst})
        OPTIONAL MATCH (a)-[f:FRIEND_WITH]-(b)
        OPTIONAL MATCH (b)-[crossed:UNFRIEND_REQUEST]->(a)
        DELETE req, f, crossed";

    private const string SendCheckCypher = @"
        MATCH (a:User {id: $me}), (b:User {id: $other})
        OPTIONAL MATCH (a)-[f:FRIEND_WITH]-(b)
        OPTIONAL MATCH (b)-[crossed:FRIEND_REQUEST]->(a)
        RETURN count(a) > 0 AS found, count(f) > 0 AS friends, count(crossed) > 0 AS crossed";

    private const string SendCypher = @"
        MATCH (a:User {id: $me}), (b:User {id: $other})
        MERGE (a)-[r:FRIEND_REQUEST]->(b)
            ON CREATE SET r.createdAt = datetime()";

    private const string RemovalCheckCypher = @"
        MATCH (a:User {id: $me}), (b:User {id: $other})
        OPTIONAL MATCH (a)-[f:FRIEND_WITH]-(b)
        OPTIONAL MATCH (b)-[crossed:UNFRIEND_REQUEST]->(a)
        RETURN count(f) > 0 AS friends, count(crossed) > 0 AS crossed";

    // Only possible between friends.
    private const string RemovalCypher = @"
        MATCH (a:User {id: $me})-[:FRIEND_WITH]-(b:User {id: $other})
        MERGE (a)-[r:UNFRIEND_REQUEST]->(b)
            ON CREATE SET r.createdAt = datetime()";

    private readonly IDriver _driver;
    private readonly QueryConfig _queryConfig;
    private readonly string _database;

    public FriendGraphService(IDriver driver, Neo4jOptions options)
    {
        _driver = driver;
        _database = options.Database;
        _queryConfig = new QueryConfig(database: options.Database);
    }

    public async Task<IReadOnlyList<PersonRelation>> GetRelationsAsync(int me, CancellationToken cancellationToken = default)
    {
        var result = await _driver
            .ExecutableQuery(@"
                MATCH (me:User {id: $me})-[r:FRIEND_WITH|FRIEND_REQUEST|UNFRIEND_REQUEST]-(o:User)
                RETURN o.id AS id, o.username AS username, type(r) AS type,
                       startNode(r).id = $me AS outgoing, toString(r.createdAt) AS at")
            .WithConfig(_queryConfig)
            .WithParameters(new { me })
            .ExecuteAsync(cancellationToken);

        var people = new Dictionary<int, Entry>();
        foreach (var record in result.Result)
        {
            var id = (int)record["id"].As<long>();
            if (!people.TryGetValue(id, out var entry))
            {
                entry = new Entry { Username = record["username"].As<string?>() ?? string.Empty };
                people[id] = entry;
            }

            var outgoing = record["outgoing"].As<bool>();
            var at = record["at"].As<string?>() ?? string.Empty;

            switch (record["type"].As<string>())
            {
                case "FRIEND_WITH":
                    entry.Friends = true;
                    break;
                case "FRIEND_REQUEST":
                    if (outgoing) entry.RequestOut = true; else entry.RequestIn = true;
                    entry.At = Latest(entry.At, at);
                    break;
                case "UNFRIEND_REQUEST":
                    if (outgoing) entry.RemovalOut = true; else entry.RemovalIn = true;
                    entry.At = Latest(entry.At, at);
                    break;
            }
        }

        return people
            .Select(p => new { p.Key, p.Value, Relation = p.Value.ToRelation() })
            .Where(p => p.Relation != FriendRelation.None)
            .OrderByDescending(p => p.Value.At, StringComparer.Ordinal)   // ISO timestamps sort as text
            .ThenBy(p => p.Value.Username, StringComparer.OrdinalIgnoreCase)
            .Select(p => new PersonRelation(p.Key, p.Value.Username, p.Relation))
            .ToList();
    }

    public async Task<bool> SendRequestAsync(int me, int other, CancellationToken cancellationToken = default)
    {
        await using var session = _driver.AsyncSession(o => o.WithDatabase(_database));

        return await session.ExecuteWriteAsync(async tx =>
        {
            var check = await (await tx.RunAsync(SendCheckCypher, new { me, other })).ToListAsync(cancellationToken);
            if (check.Count == 0 || !check[0]["found"].As<bool>())
            {
                return false; // one of the two nodes is missing
            }

            if (check[0]["friends"].As<bool>())
            {
                return false; // already friends
            }

            if (check[0]["crossed"].As<bool>())
            {
                // They had already asked me: asking back means yes.
                var accepted = await (await tx.RunAsync(AcceptCypher, new { src = other, dst = me })).ToListAsync(cancellationToken);
                return accepted.Count > 0;
            }

            await (await tx.RunAsync(SendCypher, new { me, other })).ConsumeAsync();
            return true;
        }).WaitAsync(cancellationToken); // the driver's transaction function takes no token; this still enforces the caller's timeout
    }

    public async Task<bool> AcceptRequestAsync(int me, int requester, CancellationToken cancellationToken = default)
    {
        var result = await _driver
            .ExecutableQuery(AcceptCypher)
            .WithConfig(_queryConfig)
            .WithParameters(new { src = requester, dst = me })
            .ExecuteAsync(cancellationToken);

        return result.Result.Count > 0;
    }

    public Task<bool> DeclineRequestAsync(int me, int requester, CancellationToken cancellationToken = default) =>
        DeleteRelationshipAsync(DeleteFriendRequestCypher, requester, me, cancellationToken);

    public Task<bool> CancelRequestAsync(int me, int other, CancellationToken cancellationToken = default) =>
        DeleteRelationshipAsync(DeleteFriendRequestCypher, me, other, cancellationToken);

    public async Task<bool> RequestRemovalAsync(int me, int other, CancellationToken cancellationToken = default)
    {
        await using var session = _driver.AsyncSession(o => o.WithDatabase(_database));

        return await session.ExecuteWriteAsync(async tx =>
        {
            var check = await (await tx.RunAsync(RemovalCheckCypher, new { me, other })).ToListAsync(cancellationToken);
            if (check.Count == 0 || !check[0]["friends"].As<bool>())
            {
                return false; // not friends, so nothing to remove
            }

            if (check[0]["crossed"].As<bool>())
            {
                // They had already asked to end it: both sides agree.
                var summary = await (await tx.RunAsync(ConfirmRemovalCypher, new { src = other, dst = me })).ConsumeAsync();
                return summary.Counters.RelationshipsDeleted > 0;
            }

            await (await tx.RunAsync(RemovalCypher, new { me, other })).ConsumeAsync();
            return true;
        }).WaitAsync(cancellationToken); // the driver's transaction function takes no token; this still enforces the caller's timeout
    }

    public Task<bool> ConfirmRemovalAsync(int me, int requester, CancellationToken cancellationToken = default) =>
        DeleteRelationshipAsync(ConfirmRemovalCypher, requester, me, cancellationToken);

    public Task<bool> RefuseRemovalAsync(int me, int requester, CancellationToken cancellationToken = default) =>
        DeleteRelationshipAsync(DeleteRemovalRequestCypher, requester, me, cancellationToken);

    public Task<bool> CancelRemovalAsync(int me, int other, CancellationToken cancellationToken = default) =>
        DeleteRelationshipAsync(DeleteRemovalRequestCypher, me, other, cancellationToken);

    // Runs a statement that deletes relationships; true when at least one was deleted.
    private async Task<bool> DeleteRelationshipAsync(string cypher, int src, int dst, CancellationToken cancellationToken)
    {
        var result = await _driver
            .ExecutableQuery(cypher)
            .WithConfig(_queryConfig)
            .WithParameters(new { src, dst })
            .ExecuteAsync(cancellationToken);

        return result.Summary.Counters.RelationshipsDeleted > 0;
    }

    private static string Latest(string a, string b) =>
        string.CompareOrdinal(a, b) >= 0 ? a : b;

    private sealed class Entry
    {
        public string Username = string.Empty;
        public string At = string.Empty;
        public bool Friends;
        public bool RequestOut;
        public bool RequestIn;
        public bool RemovalOut;
        public bool RemovalIn;

        public FriendRelation ToRelation()
        {
            if (Friends)
            {
                // Friends, possibly with a pending removal (a removal without a friendship is stale and ignored).
                if (RemovalIn) return FriendRelation.RemovalReceived;
                if (RemovalOut) return FriendRelation.RemovalSent;
                return FriendRelation.Friends;
            }

            // If both sides asked, show it as received so the user can accept.
            if (RequestIn) return FriendRelation.RequestReceived;
            if (RequestOut) return FriendRelation.RequestSent;
            return FriendRelation.None;
        }
    }
}
