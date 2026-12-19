using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using SMBLibrary;
using SMBLibrary.Client;

namespace scienthub.Services;

public sealed record StoredFile(string Name, long Size, DateTime LastWriteUtc);

/// <summary>Anything that went wrong talking to the file server. The message is safe to show to the user.</summary>
public sealed class StorageException : Exception
{
    public StorageException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Layout on the file server:  \\host\share\{username}\{project folder}\main.tex, main.pdf, cover.png, ...
/// </summary>
public interface IProjectStorage
{
    bool IsConfigured { get; }

    /// <summary>Creates {username}\ if it does not exist yet. Safe to call again.</summary>
    Task EnsureUserFolderAsync(string username, CancellationToken cancellationToken = default);

    /// <summary>Creates {username}\{folder}\ (and the user folder) if missing.</summary>
    Task EnsureProjectFolderAsync(string username, string folder, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StoredFile>> ListAsync(string username, string folder, CancellationToken cancellationToken = default);

    /// <summary>The file's bytes, or null when it does not exist.</summary>
    Task<byte[]?> ReadAsync(string username, string folder, string name, CancellationToken cancellationToken = default);

    Task WriteAsync(string username, string folder, string name, byte[] data, CancellationToken cancellationToken = default);

    /// <summary>True when a file was deleted, false when there was none.</summary>
    Task<bool> DeleteAsync(string username, string folder, string name, CancellationToken cancellationToken = default);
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

    public Task<byte[]?> ReadAsync(string username, string folder, string name, CancellationToken cancellationToken = default)
    {
        RequireFolder(username);
        RequireFolder(folder);
        RequireFile(name);
        return Run(s => s.Read(Join(username, folder, name)), cancellationToken);
    }

    public Task WriteAsync(string username, string folder, string name, byte[] data, CancellationToken cancellationToken = default)
    {
        RequireFolder(username);
        RequireFolder(folder);
        RequireFile(name);
        if (data.LongLength > MaxFileBytes) throw new StorageException("That file is too large.");
        return Run(s =>
        {
            s.Write(Join(username, folder, name), data);
            return true;
        }, cancellationToken);
    }

    public Task<bool> DeleteAsync(string username, string folder, string name, CancellationToken cancellationToken = default)
    {
        RequireFolder(username);
        RequireFolder(folder);
        RequireFile(name);
        return Run(s => s.Delete(Join(username, folder, name)), cancellationToken);
    }

    // ---------- plumbing ----------

    private static string Join(params string[] parts) => string.Join('\\', parts);

    private static void RequireFolder(string name)
    {
        if (!SmbPaths.IsSafeFolderName(name)) throw new ArgumentException("Unsafe folder name.", nameof(name));
    }

    private static void RequireFile(string name)
    {
        if (!SmbPaths.IsSafeFileName(name)) throw new ArgumentException("Unsafe file name.", nameof(name));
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

        public IReadOnlyList<StoredFile> List(string path)
        {
            var status = _store.CreateFile(out var handle, out _, path,
                AccessMask.GENERIC_READ, SMBLibrary.FileAttributes.Directory,
                ShareAccess.Read | ShareAccess.Write, CreateDisposition.FILE_OPEN,
                CreateOptions.FILE_DIRECTORY_FILE, null);
            if (IsNotFound(status)) return Array.Empty<StoredFile>();
            Expect(status, "open the folder");

            try
            {
                status = _store.QueryDirectory(out List<QueryDirectoryFileInformation> entries, handle, "*",
                    FileInformationClass.FileDirectoryInformation);
                if (status == NTStatus.STATUS_NO_MORE_FILES) return Array.Empty<StoredFile>();
                Expect(status, "list the folder");

                return entries
                    .OfType<FileDirectoryInformation>()
                    .Where(e => (e.FileAttributes & SMBLibrary.FileAttributes.Directory) == 0)
                    .Select(e => new StoredFile(e.FileName, e.EndOfFile, e.LastWriteTime.ToUniversalTime()))
                    .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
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
