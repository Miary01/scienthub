namespace scienthub.Services;

/// <summary>
/// Neo4j connection settings, bound from the "Neo4j" configuration section.
/// Uri/Username/Database live in appsettings.json; the password belongs in user secrets
/// or an environment variable (Neo4j__Password), never in source control.
/// </summary>
public class Neo4jOptions
{
    public string Uri { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public string Database { get; set; } = "neo4j";
}
