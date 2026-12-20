namespace scienthub.Services;

/// <summary>
/// The Windows (SMB) file server that holds every user's folder.
/// ShareName / Domain live in appsettings.json; Host, Username and Password come from user secrets
/// (dotnet user-secrets set "Smb:Host" ...) or from the Smb__Host, Smb__Username, Smb__Password
/// environment variables in production.
/// </summary>
public sealed class SmbOptions
{
    public string Host { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;

    /// <summary>The share name (what Windows calls the share, not the disk path: C:\server is shared as "server").</summary>
    public string ShareName { get; set; } = "server";

    /// <summary>Empty for a local account on the server; the domain name for a domain account.</summary>
    public string Domain { get; set; } = string.Empty;
}

/// <summary>How the app calls LaTeX. The compiler must be installed on the machine that runs scienthub.</summary>
public sealed class LatexOptions
{
    public string Command { get; set; } = "pdflatex";
    public int TimeoutSeconds { get; set; } = 45;

    /// <summary>Runs of the compiler per click. Two are needed for references and the table of contents.</summary>
    public int Passes { get; set; } = 2;

    /// <summary>Run between the first and second pass when main.tex uses \bibliography{...}.</summary>
    public string BibtexCommand { get; set; } = "bibtex";

    /// <summary>
    /// Extra command-line arguments for every pdflatex run. MiKTeX note: with "--disable-installer" it never stops
    /// to download missing packages (which can outlast TimeoutSeconds on the first compile); without it the first
    /// compile may be slow while MiKTeX installs what the document needs.
    /// </summary>
    public string[] ExtraArguments { get; set; } = Array.Empty<string>();
}
