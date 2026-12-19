namespace scienthub.Models;

/// <summary>What the editor page starts with. Id is null for a project that has not been saved yet.</summary>
public sealed class EditorViewModel
{
    public int? Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Topic { get; init; } = string.Empty;
    public string? Picture { get; init; }

    /// <summary>Folder name inside the user's directory on the file server.</summary>
    public string? Folder { get; init; }
    public bool Published { get; init; }
}
