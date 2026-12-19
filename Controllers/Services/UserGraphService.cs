using Neo4j.Driver;

namespace scienthub.Services;

/// <summary>
/// Keeps the Neo4j graph in step with the MySQL user table.
/// MySQL stays the source of truth; Neo4j only holds a (:User) node per account.
/// </summary>
public interface IUserGraphService
{
    /// <summary>
    /// Creates the (:User) node for a MySQL user. Safe to call more than once for the same id.
    /// </summary>
    Task CreateUserNodeAsync(int id, string username, CancellationToken cancellationToken = default);
}

public sealed class UserGraphService : IUserGraphService
{
    private readonly IDriver _driver;
    private readonly QueryConfig _queryConfig;
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private volatile bool _schemaReady;

    public UserGraphService(IDriver driver, Neo4jOptions options)
    {
        _driver = driver;
        _queryConfig = new QueryConfig(database: options.Database);
    }

    public async Task CreateUserNodeAsync(int id, string username, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);

        // MERGE on the MySQL id makes this idempotent: re-running it never creates a duplicate node.
        // Values go through parameters (never string concatenation).
        await _driver
            .ExecutableQuery(@"
                MERGE (u:User {id: $id})
                ON CREATE SET u.username = $username, u.createdAt = datetime()
                ON MATCH SET u.username = $username")
            .WithConfig(_queryConfig)
            .WithParameters(new { id, username })
            .ExecuteAsync(cancellationToken);
    }

    // Creates the unique constraint (which also gives us an index on User.id) once per app run.
    // Done lazily rather than at startup so the site still boots when Neo4j is down;
    // if it fails, _schemaReady stays false and the next call retries.
    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady)
        {
            return;
        }

        await _schemaLock.WaitAsync(cancellationToken);
        try
        {
            if (_schemaReady)
            {
                return;
            }

            await _driver
                .ExecutableQuery("CREATE CONSTRAINT user_id_unique IF NOT EXISTS FOR (u:User) REQUIRE u.id IS UNIQUE")
                .WithConfig(_queryConfig)
                .ExecuteAsync(cancellationToken);

            _schemaReady = true;
        }
        finally
        {
            _schemaLock.Release();
        }
    }
}
