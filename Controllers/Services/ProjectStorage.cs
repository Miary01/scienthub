using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using SMBLibrary;
using SMBLibrary.Client;

namespace scienthub.Services;

/// <summary>One entry of a folder listing: just the name, no path. Folders have Size 0.</summary>
public sealed record StoredFile(string Name, long Size, DateTime LastWriteUtc, bool IsDirectory = false);

/// <summary>A file somewhere below the project folder, with its path relative to it ("figures/plot.png").</summary>
public sealed record StoredPath(string Path, long Size, DateTime LastWriteUtc);

/// <summary>Anything that went wrong talking to the file server. The message is safe to show to the user.</summary>
public sealed class StorageException : Exception
{
    public StorageException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Layout on the file server:  \\host\share\{username}\{project folder}\main.tex, main.pdf, cover.png, figures\plot.png, ...
/// Wherever a "path" or "name" is a file inside the project folder it is relative to it, with '/' as separator
/// ("figures/plot.png"), and must pass <see cref="SmbPaths.TryParseFile"/> / <see cref="SmbPaths.ParseDirectory"/>.
/// </summary>
public interface IProjectStorage
{
    bool IsConfigured { get; }

    /// <summary>Creates {username}\ if it does not exist yet. Safe to call again.</summary>
    Task EnsureUserFolderAsync(string username, CancellationToken cancellationToken = default);

    /// <summary>Creates {username}\{folder}\ (and the user folder) if missing.</summary>
    Task EnsureProjectFolderAsync(string username, string folder, CancellationToken cancellationToken = default);

    /// <summary>The files directly in the project folder (no sub-folders).</summary>
    Task<IReadOnlyList<StoredFile>> ListAsync(string username, string folder, CancellationToken cancellationToken = default);

    /// <summary>
    /// The sub-folders and files directly inside <paramref name="directory"/> ("" = the project folder,
    /// "figures/plots" = a sub-folder). A folder that does not exist is simply empty.
    /// </summary>
    Task<IReadOnlyList<StoredFile>> ListDirectoryAsync(string username, string folder, string directory, CancellationToken cancellationToken = default);

    /// <summary>Every file below the project folder, at any depth. Entries with names that are not safe are left out.</summary>
    Task<IReadOnlyList<StoredPath>> ListTreeAsync(string username, string folder, CancellationToken cancellationToken = default);

    /// <summary>The file's bytes, or null when it does not exist.</summary>
    Task<byte[]?> ReadAsync(string username, string folder, string name, CancellationToken cancellationToken = default);

    /// <summary>Reads several files over one connection. Files that do not exist are left out of the result.</summary>
    Task<IReadOnlyDictionary<string, byte[]>> ReadManyAsync(string username, string folder, IReadOnlyCollection<string> paths, CancellationToken cancellationToken = default);

    /// <summary>Writes the file, creating the sub-folders in its path when needed.</summary>
    Task WriteAsync(string username, string folder, string name, byte[] data, CancellationToken cancellationToken = default);

    /// <summary>Creates a sub-folder (and the ones above it) if missing. Safe to call again.</summary>
    Task EnsureDirectoryAsync(string username, string folder, string directory, CancellationToken cancellationToken = default);

    /// <summary>True when a file was deleted, false when there was none.</summary>
    Task<bool> DeleteAsync(string username, string folder, string name, CancellationToken cancellationToken = default);

    /// <summary>True when an empty sub-folder was deleted, false when there was none. A folder with files in it is refused.</summary>
    Task<bool> DeleteDirectoryAsync(string username, string folder, string directory, CancellationToken cancellationToken = default);
}

/// <summary>Rules for names that end up in a path on the Windows server.</summary>
public static class SmbPaths
{
    private static readonly Regex FolderName = new(@"^[A-Za-z0-9._-]{1,100}$", RegexOptions.Compiled);
    private static readonly Regex FileName = new(@"^[A-Za-z0-9][A-Za-z0-9._ -]{0,99}$", RegexOptions.Compiled);

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Extensions people may upload into a project folder. Everything else is refused.</summary>
    public static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tex", ".bib", ".sty", ".cls", ".bst", ".txt", ".md", ".csv", ".dat",
        ".pdf", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".eps"
    };

    /// <summary>
    /// A name safe to use as a folder (usernames, project folders). Windows silently drops trailing dots,
    /// so "bob." and "bob" would share one folder; names made only of dots and device names (CON, NUL...) are out too.
    /// </summary>
    public static bool IsSafeFolderName(string? name)
    {
        if (string.IsNullOrEmpty(name) || !FolderName.IsMatch(name)) return false;
        if (name.EndsWith('.')) return false;
        if (name.All(c => c == '.')) return false;
        return !Reserved.Contains(name.Split('.')[0]);
    }

    /// <summary>A name safe to use as a file inside a project folder.</summary>
    public static bool IsSafeFileName(string? name)
    {
        if (string.IsNullOrEmpty(name) || !FileName.IsMatch(name)) return false;
        if (name.EndsWith('.') || name.EndsWith(' ')) return false;
        return !Reserved.Contains(name.Split('.')[0].Trim());
    }

    /// <summary>How many folders deep a project may go ("a/b/c/d").</summary>
    public const int MaxDepth = 4;

    /// <summary>
    /// "figures/plots" -> ["figures", "plots"]; null or "" -> [] (the project folder itself).
    /// Returns null when a part is not a safe folder name, when there is an empty part ("a//b", "/a", "a/")
    /// or when the path is deeper than <see cref="MaxDepth"/>. Only '/' separates parts, so "..", "C:" and "a\b" all fail.
    /// </summary>
    public static string[]? ParseDirectory(string? path)
    {
        if (string.IsNullOrEmpty(path)) return Array.Empty<string>();

        var parts = path.Split('/');
        return parts.Length <= MaxDepth && parts.All(IsSafeFolderName) ? parts : null;
    }

    /// <summary>"figures/a.png" -> directories ["figures"], name "a.png". False when any part is not safe.</summary>
    public static bool TryParseFile(string? path, out string[] directories, out string name)
    {
        directories = Array.Empty<string>();
        name = string.Empty;
        if (string.IsNullOrEmpty(path)) return false;

        var cut = path.LastIndexOf('/');
        if (cut == 0) return false; // "/a.png"

        var dirs = ParseDirectory(cut < 0 ? null : path[..cut]);
        var file = cut < 0 ? path : path[(cut + 1)..];
        if (dirs is null || !IsSafeFileName(file)) return false;

        directories = dirs;
        name = file;
        return true;
    }

    /// <summary>Turns a browser file name ("my figure (1).png") into one that passes <see cref="IsSafeFileName"/>, or null.</summary>
    public static string? Sanitize(string? original)
    {
        var name = Path.GetFileName(original ?? string.Empty).Trim();
        name = Regex.Replace(name, @"[^A-Za-z0-9._ -]", "_");
        name = name.TrimStart('.', '_', '-', ' ');
        if (name.Length > 100)
        {
            var ext = Path.GetExtension(name);
            name = name[..(100 - ext.Length)] + ext;
        }
        return IsSafeFileName(name) ? name : null;
    }
}

/// <summary>
/// Talks to the Windows share with SMBLibrary (pure C#). SMBLibrary is synchronous and its client is not
/// thread-safe, so every call opens its own connection on a worker thread and closes it afterwards.
/// </summary>
public sealed class SmbProjectStorage : IProjectStorage
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private const long MaxFileBytes = 40L * 1024 * 1024;

    private readonly SmbOptions _options;

    public SmbProjectStorage(SmbOptions options)
    {
        _options = options;
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_options.Host) &&
        !string.IsNullOrWhiteSpace(_options.Username) &&
        !string.IsNullOrWhiteSpace(_options.Password) &&
        !string.IsNullOrWhiteSpace(_options.ShareName);

    public Task EnsureUserFolderAsync(string username, CancellationToken cancellationToken = default)
    {
        RequireFolder(username);
        return Run(s =>
        {
            s.EnsureDirectory(username);
            return true;
        }, cancellationToken);
    }

    public Task EnsureProjectFolderAsync(string username, string folder, CancellationToken cancellationToken = default)
    {
        RequireFolder(username);
        RequireFolder(folder);
        return Run(s =>
        {
            s.EnsureDirectory(username);
            s.EnsureDirectory(Join(username, folder));
            return true;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<StoredFile>> ListAsync(string username, string folder, CancellationToken cancellationToken = default)
    {
        RequireFolder(username);
        RequireFolder(folder);
        return Run(s => s.List(Join(username, folder)), cancellationToken);
    }

    public Task<IReadOnlyList<StoredFile>> ListDirectoryAsync(string username, string folder, string directory, CancellationToken cancellationToken = default)
    {
        var path = DirectoryPath(username, folder, directory);
        return Run(s => s.ListEntries(path), cancellationToken);
    }

    public Task<IReadOnlyList<StoredPath>> ListTreeAsync(string username, string folder, CancellationToken cancellationToken = default)
    {
        var path = DirectoryPath(username, folder, string.Empty);
        return Run(s => s.ListTree(path), cancellationToken);
    }

    public Task<byte[]?> ReadAsync(string username, string folder, string name, CancellationToken cancellationToken = default)
    {
        var (path, _) = FilePath(username, folder, name);
        return Run(s => s.Read(path), cancellationToken);
    }

    public Task<IReadOnlyDictionary<string, byte[]>> ReadManyAsync(string username, string folder, IReadOnlyCollection<string> paths, CancellationToken cancellationToken = default)
    {
        var wanted = paths.Select(p => (Name: p, Path: FilePath(username, folder, p).Path)).ToList();
        return Run<IReadOnlyDictionary<string, byte[]>>(s =>
        {
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var (name, path) in wanted)
            {
                var data = s.Read(path);
                if (data is null) continue;

                total += data.LongLength;
                if (total > MaxReadManyBytes) throw new StorageException("The project is too big to read at once.");
                result[name] = data;
            }
            return result;
        }, cancellationToken);
    }

    public Task WriteAsync(string username, string folder, string name, byte[] data, CancellationToken cancellationToken = default)
    {
        var (path, directories) = FilePath(username, folder, name);
        if (data.LongLength > MaxFileBytes) throw new StorageException("That file is too large.");
        return Run(s =>
        {
            if (directories.Length > 0) s.EnsureDirectories(new[] { username, folder }.Concat(directories));
            s.Write(path, data);
            return true;
        }, cancellationToken);
    }

    public Task EnsureDirectoryAsync(string username, string folder, string directory, CancellationToken cancellationToken = default)
    {
        RequireFolder(username);
        RequireFolder(folder);
        var directories = RequireDirectory(directory);
        return Run(s =>
        {
            s.EnsureDirectories(new[] { username, folder }.Concat(directories));
            return true;
        }, cancellationToken);
    }

    public Task<bool> DeleteAsync(string username, string folder, string name, CancellationToken cancellationToken = default)
    {
        var (path, _) = FilePath(username, folder, name);
        return Run(s => s.Delete(path), cancellationToken);
    }

    public Task<bool> DeleteDirectoryAsync(string username, string folder, string directory, CancellationToken cancellationToken = default)
    {
        if (RequireDirectory(directory).Length == 0)
        {
            throw new ArgumentException("The project folder itself cannot be deleted here.", nameof(directory));
        }

        var path = DirectoryPath(username, folder, directory);
        return Run(s => s.DeleteDirectory(path), cancellationToken);
    }

    // ---------- plumbing ----------

    private const long MaxReadManyBytes = 64L * 1024 * 1024;

    private static string Join(params string[] parts) => string.Join('\\', parts);

    private static void RequireFolder(string name)
    {
        if (!SmbPaths.IsSafeFolderName(name)) throw new ArgumentException("Unsafe folder name.", nameof(name));
    }

    private static string[] RequireDirectory(string directory) =>
        SmbPaths.ParseDirectory(directory) ?? throw new ArgumentException("Unsafe folder name.", nameof(directory));

    /// <summary>{username}\{folder}\{directory...} for a "figures/plots" style directory ("" = the project folder).</summary>
    private static string DirectoryPath(string username, string folder, string directory)
    {
        RequireFolder(username);
        RequireFolder(folder);
        return string.Join('\\', new[] { username, folder }.Concat(RequireDirectory(directory)));
    }

    /// <summary>{username}\{folder}\{directories...}\{file} for a "figures/a.png" style path, plus its directory parts.</summary>
    private static (string Path, string[] Directories) FilePath(string username, string folder, string name)
    {
        RequireFolder(username);
        RequireFolder(folder);
        if (!SmbPaths.TryParseFile(name, out var directories, out var file))
        {
            throw new ArgumentException("Unsafe file name.", nameof(name));
        }

        return (string.Join('\\', new[] { username, folder }.Concat(directories).Append(file)), directories);
    }

    private async Task<T> Run<T>(Func<SmbSession, T> work, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            throw new StorageException("The file server is not configured (Smb:Host, Smb:Username, Smb:Password).");
        }

        try
        {
            return await Task.Run(() =>
            {
                using var session = SmbSession.Open(_options);
                return work(session);
            }).WaitAsync(Timeout, cancellationToken);
        }
        catch (TimeoutException ex)
        {
            throw new StorageException("The file server did not answer in time.", ex);
        }
        catch (StorageException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new StorageException("The file server reported an error.", ex);
        }
    }

    /// <summary>One connection to the share. Not thread-safe: used by one worker thread, then disposed.</summary>
    private sealed class SmbSession : IDisposable
    {
        private readonly SMB2Client _client = new();
        private ISMBFileStore _store = null!;

        public static SmbSession Open(SmbOptions options)
        {
            var session = new SmbSession();
            try
            {
                session.Connect(options);
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        private void Connect(SmbOptions options)
        {
            var address = Resolve(options.Host);

            if (!_client.Connect(address, SMBTransportType.DirectTCPTransport))
            {
                throw new StorageException("Could not connect to the file server (is TCP port 445 open?).");
            }

            var status = _client.Login(options.Domain ?? string.Empty, options.Username, options.Password);
            if (status != NTStatus.STATUS_SUCCESS)
            {
                throw new StorageException("The file server refused the login (" + status + ").");
            }

            _store = _client.TreeConnect(options.ShareName, out status);
            if (status != NTStatus.STATUS_SUCCESS)
            {
                throw new StorageException("Could not open the share '" + options.ShareName + "' (" + status + ").");
            }
        }

        private static IPAddress Resolve(string host)
        {
            if (IPAddress.TryParse(host, out var ip)) return ip;

            var v4 = Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            return v4 ?? throw new StorageException("Could not resolve the file server's address.");
        }

        public void Dispose()
        {
            try { _store?.Disconnect(); } catch { /* closing a dead connection */ }
            try { _client.Logoff(); } catch { }
            try { _client.Disconnect(); } catch { }
        }

        private static bool IsNotFound(NTStatus status) =>
            status == NTStatus.STATUS_OBJECT_NAME_NOT_FOUND ||
            status == NTStatus.STATUS_OBJECT_PATH_NOT_FOUND ||
            status == NTStatus.STATUS_NO_SUCH_FILE;

        private static void Expect(NTStatus status, string what)
        {
            if (status != NTStatus.STATUS_SUCCESS)
            {
                throw new StorageException("The file server could not " + what + " (" + status + ").");
            }
        }

        public void EnsureDirectory(string path)
        {
            var status = _store.CreateFile(out var handle, out _, path,
                AccessMask.GENERIC_READ, SMBLibrary.FileAttributes.Directory,
                ShareAccess.Read | ShareAccess.Write, CreateDisposition.FILE_OPEN_IF,
                CreateOptions.FILE_DIRECTORY_FILE, null);
            Expect(status, "create the folder");
            _store.CloseFile(handle);
        }

        /// <summary>Everything in a folder except "." and "..". A folder that does not exist is empty.</summary>
        private List<FileDirectoryInformation> Query(string path)
        {
            var status = _store.CreateFile(out var handle, out _, path,
                AccessMask.GENERIC_READ, SMBLibrary.FileAttributes.Directory,
                ShareAccess.Read | ShareAccess.Write, CreateDisposition.FILE_OPEN,
                CreateOptions.FILE_DIRECTORY_FILE, null);
            if (IsNotFound(status)) return new List<FileDirectoryInformation>();
            Expect(status, "open the folder");

            try
            {
                status = _store.QueryDirectory(out List<QueryDirectoryFileInformation> entries, handle, "*",
                    FileInformationClass.FileDirectoryInformation);

                // SMBLibrary asks for pages until the server says there are no more, then returns the status of that
                // last request. So STATUS_NO_MORE_FILES is the normal end of every listing, and `entries` already holds
                // everything (an empty folder just gives an empty list). Treating it as "nothing here" made every
                // folder look empty, which is why Compile never found main.tex.
                if (status != NTStatus.STATUS_SUCCESS && status != NTStatus.STATUS_NO_MORE_FILES)
                {
                    Expect(status, "list the folder");
                }

                return (entries ?? new List<QueryDirectoryFileInformation>())
                    .OfType<FileDirectoryInformation>()
                    .Where(e => e.FileName != "." && e.FileName != "..")
                    .ToList();
            }
            finally
            {
                _store.CloseFile(handle);
            }
        }

        private static bool IsDirectory(FileDirectoryInformation e) =>
            (e.FileAttributes & SMBLibrary.FileAttributes.Directory) != 0;

        /// <summary>The files directly in a folder.</summary>
        public IReadOnlyList<StoredFile> List(string path) =>
            Query(path)
                .Where(e => !IsDirectory(e))
                .Select(e => new StoredFile(e.FileName, e.EndOfFile, e.LastWriteTime.ToUniversalTime()))
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

        /// <summary>Sub-folders first, then files, each sorted by name. Names the app could not open again are left out.</summary>
        public IReadOnlyList<StoredFile> ListEntries(string path) =>
            Query(path)
                .Where(e => IsDirectory(e) ? SmbPaths.IsSafeFolderName(e.FileName) : SmbPaths.IsSafeFileName(e.FileName))
                .Select(e => IsDirectory(e)
                    ? new StoredFile(e.FileName, 0, e.LastWriteTime.ToUniversalTime(), true)
                    : new StoredFile(e.FileName, e.EndOfFile, e.LastWriteTime.ToUniversalTime()))
                .OrderByDescending(f => f.IsDirectory)
                .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

        private const int MaxTreeEntries = 2000;

        /// <summary>Every file below a folder (at most <see cref="SmbPaths.MaxDepth"/> levels down), as "a/b/file.ext" paths.</summary>
        public IReadOnlyList<StoredPath> ListTree(string root)
        {
            var result = new List<StoredPath>();
            var seen = 0;

            void Walk(string path, string prefix, int depth)
            {
                foreach (var e in Query(path))
                {
                    if (++seen > MaxTreeEntries) throw new StorageException("This project has too many files and folders.");

                    if (IsDirectory(e))
                    {
                        if (depth < SmbPaths.MaxDepth && SmbPaths.IsSafeFolderName(e.FileName))
                        {
                            Walk(path + "\\" + e.FileName, prefix + e.FileName + "/", depth + 1);
                        }
                    }
                    else if (SmbPaths.IsSafeFileName(e.FileName))
                    {
                        result.Add(new StoredPath(prefix + e.FileName, e.EndOfFile, e.LastWriteTime.ToUniversalTime()));
                    }
                }
            }

            Walk(root, string.Empty, 0);
            return result.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Creates every level of a path such as { "bob", "paper-1a2b3c", "figures", "plots" }.</summary>
        public void EnsureDirectories(IEnumerable<string> segments)
        {
            var path = string.Empty;
            foreach (var segment in segments)
            {
                path = path.Length == 0 ? segment : path + "\\" + segment;
                EnsureDirectory(path);
            }
        }

        /// <summary>Deletes an empty folder. A folder with anything in it is refused, never emptied.</summary>
        public bool DeleteDirectory(string path)
        {
            // Look first, before the delete handle exists: an open handle with DELETE access would make the
            // listing's own open fail with a sharing violation.
            if (Query(path).Count > 0)
            {
                throw new StorageException("The folder is not empty. Delete the files inside it first.");
            }

            var status = _store.CreateFile(out var handle, out _, path,
                AccessMask.DELETE, SMBLibrary.FileAttributes.Directory,
                ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, CreateDisposition.FILE_OPEN,
                CreateOptions.FILE_DIRECTORY_FILE, null);
            if (IsNotFound(status)) return false;
            Expect(status, "open the folder for deletion");

            try
            {
                status = _store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true });
                if (status == NTStatus.STATUS_DIRECTORY_NOT_EMPTY)
                {
                    throw new StorageException("The folder is not empty. Delete the files inside it first.");
                }
                Expect(status, "delete the folder");
                return true;
            }
            finally
            {
                _store.CloseFile(handle);
            }
        }

        public byte[]? Read(string path)
        {
            var status = _store.CreateFile(out var handle, out _, path,
                AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE, SMBLibrary.FileAttributes.Normal,
                ShareAccess.Read, CreateDisposition.FILE_OPEN,
                CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);
            if (IsNotFound(status)) return null;
            Expect(status, "open the file");

            try
            {
                using var buffer = new MemoryStream();
                long offset = 0;
                while (true)
                {
                    status = _store.ReadFile(out byte[] data, handle, offset, (int)_client.MaxReadSize);
                    if (status == NTStatus.STATUS_END_OF_FILE) break;
                    Expect(status, "read the file");
                    if (data.Length == 0) break;

                    buffer.Write(data, 0, data.Length);
                    offset += data.Length;
                    if (offset > MaxFileBytes) throw new StorageException("That file is too large.");
                }
                return buffer.ToArray();
            }
            finally
            {
                _store.CloseFile(handle);
            }
        }

        public void Write(string path, byte[] data)
        {
            var status = _store.CreateFile(out var handle, out _, path,
                AccessMask.GENERIC_WRITE | AccessMask.SYNCHRONIZE, SMBLibrary.FileAttributes.Normal,
                ShareAccess.None, CreateDisposition.FILE_OVERWRITE_IF,
                CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);
            Expect(status, "create the file");

            try
            {
                var chunk = (int)_client.MaxWriteSize;
                var offset = 0;
                while (offset < data.Length)
                {
                    var count = Math.Min(chunk, data.Length - offset);
                    var part = new byte[count];
                    Buffer.BlockCopy(data, offset, part, 0, count);

                    Expect(_store.WriteFile(out int written, handle, offset, part), "write the file");
                    if (written <= 0) throw new StorageException("The file server stopped accepting data.");
                    offset += written;
                }
            }
            finally
            {
                _store.CloseFile(handle);
            }
        }

        public bool Delete(string path)
        {
            var status = _store.CreateFile(out var handle, out _, path,
                AccessMask.DELETE, SMBLibrary.FileAttributes.Normal,
                ShareAccess.None, CreateDisposition.FILE_OPEN,
                CreateOptions.FILE_NON_DIRECTORY_FILE, null);
            if (IsNotFound(status)) return false;
            Expect(status, "open the file for deletion");

            try
            {
                Expect(_store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true }),
                    "delete the file");
                return true;
            }
            finally
            {
                _store.CloseFile(handle);
            }
        }
    }
}
