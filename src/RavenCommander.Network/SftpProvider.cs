using RavenCommander.Core.Localization;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace RavenCommander.Network;

/// <summary>
/// N02: SFTP over SSH.NET. Host keys are checked against known_hosts (unknown: asked; changed: refused).
/// Authentication tries the ssh-agent's keys and the key files, then a password / keyboard-interactive answer that is kept in
/// memory for reconnecting. Uploads go to a temporary name and are renamed over the target, so an
/// interrupted transfer leaves an identifiable ".…rc-….tmp" file, never a half-written target.
/// </summary>
[Requirement("N02")]
public sealed class SftpProvider(KnownHosts knownHosts, IConnectionPrompt prompt) : IFileSystemProvider, IDisposable, IAppendProvider, ICachingProvider
{
    public static readonly ProviderId ProviderKey = new("sftp");
    private readonly ConcurrentDictionary<string, Session> _sessions = new();

    public ProviderId Id => ProviderKey;
    public ConnectionLog Log { get; } = new();
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

    private sealed class Session
    {
        public required RemoteProfile Profile { get; init; }
        public required SftpClient Client { get; set; }
        public string? Password { get; set; }
        public string? Passphrase { get; set; }
        public string ServerVersion => Client.ConnectionInfo.ServerVersion ?? string.Empty;
        public readonly SemaphoreSlim Gate = new(1, 1);
    }

    /// <summary>The open connections (N03 list of active connections).</summary>
    public IReadOnlyList<RemoteProfile> Connections => [.. _sessions.Values.Select(s => s.Profile)];

    // ---- connecting ----

    /// <summary>Connects (asking for what is needed) and returns the start location.</summary>
    public async Task<Location> ConnectAsync(RemoteProfile profile, CancellationToken cancellationToken)
    {
        if (_sessions.TryGetValue(profile.Root, out var existing) && existing.Client.IsConnected)
            return await StartLocationAsync(existing, profile).ConfigureAwait(false);
        var session = new Session { Profile = profile, Client = null! };
        session.Client = await OpenAsync(session, cancellationToken).ConfigureAwait(false);
        _sessions[profile.Root] = session;
        return await StartLocationAsync(session, profile).ConfigureAwait(false);
    }

    private Task<Location> StartLocationAsync(Session session, RemoteProfile profile)
    {
        var path = profile.InitialPath.Length > 0 ? profile.InitialPath : session.Client.WorkingDirectory;
        return Task.FromResult(ToLocation(profile.Root, path));
    }

    public static Location ToLocation(string root, string path) =>
        new(ProviderKey, root, [.. path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(FileName.FromString)]);

    private async Task<SftpClient> OpenAsync(Session session, CancellationToken ct)
    {
        var profile = session.Profile;
        Log.Write(Loc.F("Connecting: {0}", profile.Root));
        byte[]? acceptedKey = null;
        while (true)
        {
            string? unknownType = null;
            byte[]? unknownKey = null;
            var client = new SftpClient(Connection(session));
            client.OperationTimeout = Timeout;
            client.HostKeyReceived += (_, e) =>
            {
                var result = knownHosts.Check(profile.Host, profile.EffectivePort, e.HostKeyName, e.HostKey);
                e.CanTrust = result == KnownHosts.Result.Match || acceptedKey != null && acceptedKey.AsSpan().SequenceEqual(e.HostKey);
                if (result == KnownHosts.Result.Mismatch)
                {
                    Log.Write(Loc.F("WARNING: the host key of {0} has changed ({1} {2}); connection aborted.", profile.Host, e.HostKeyName, KnownHosts.Fingerprint(e.HostKey)));
                    unknownType = "!" + e.HostKeyName;
                    unknownKey = e.HostKey;
                }
                else if (!e.CanTrust)
                {
                    unknownType = e.HostKeyName;
                    unknownKey = e.HostKey;
                }
            };
            try
            {
                await client.ConnectAsync(ct).ConfigureAwait(false);
                Log.Write(Loc.F("Connected: {0} (SFTP v{1})", profile.Root, client.ProtocolVersion));
                return client;
            }
            catch (SshConnectionException) when (unknownType is { } type && unknownKey is { } key)
            {
                client.Dispose();
                if (type.StartsWith('!'))
                    throw new FileSystemException(FileSystemError.AccessDenied,
                        Loc.F("The host key of {0} does not match the one stored in known_hosts ({1}). Someone may be intercepting the connection; connection aborted.", profile.Host, KnownHosts.Fingerprint(key)));
                var decision = await prompt.UnknownHostAsync(profile, type, KnownHosts.Fingerprint(key)).ConfigureAwait(false);
                if (decision == HostKeyDecision.Reject)
                    throw new FileSystemException(FileSystemError.AccessDenied, Loc.F("Host key rejected: {0}", profile.Host));
                if (decision == HostKeyDecision.AcceptAndSave)
                    knownHosts.Add(profile.Host, profile.EffectivePort, type, key);
                acceptedKey = key;
            }
            catch (SshAuthenticationException ex)
            {
                client.Dispose();
                Log.Write(Loc.F("Authentication failed: {0}", ex.Message));
                if (session.Password != null && session.Password.Length > 0)
                    session.Password = null; // a wrong remembered password is asked again
                var password = await prompt.SecretAsync(profile, Loc.F("Password for {0}@{1}:", profile.User, profile.Host)).ConfigureAwait(false)
                    ?? throw new FileSystemException(FileSystemError.AccessDenied, Loc.T("Connection cancelled."));
                session.Password = password;
                Log.AddSecret(password);
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or SshOperationTimeoutException or SshConnectionException)
            {
                client.Dispose();
                throw new FileSystemException(FileSystemError.Io, Loc.F("Could not connect: {0}:{1} ({2})", profile.Host, profile.EffectivePort, ex.Message), 0, ex);
            }
        }
    }

    /// <summary>The ssh-agent whose keys are tried first (default: $SSH_AUTH_SOCK); null: none.</summary>
    public SshAgent? Agent { get; set; } = SshAgent.FromEnvironment();

    private ConnectionInfo Connection(Session session)
    {
        var profile = session.Profile;
        var methods = new List<AuthenticationMethod>();
        var keys = new List<IPrivateKeySource>();
        foreach (var file in KeyFiles(profile))
        {
            try
            {
                keys.Add(session.Passphrase is { } p ? new PrivateKeyFile(file, p) : new PrivateKeyFile(file));
            }
            catch (Exception ex) when (ex is SshPassPhraseNullOrEmptyException or InvalidOperationException or SshException or IOException or CryptographicException)
            {
                // encrypted key without (or with a wrong) passphrase: password authentication still possible
            }
        }
        if (profile.UseAgent && Agent is { } agent)
        {
            try
            {
                keys.InsertRange(0, agent.KeySources());
            }
            catch (Exception ex) when (ex is SocketException or IOException or InvalidDataException)
            {
                Log.Write(Loc.F("ssh-agent not available: {0}", ex.Message));
            }
        }
        if (keys.Count > 0)
            methods.Add(new PrivateKeyAuthenticationMethod(profile.User, [.. keys]));
        if (session.Password is { } password)
        {
            methods.Add(new PasswordAuthenticationMethod(profile.User, password));
            var interactive = new KeyboardInteractiveAuthenticationMethod(profile.User);
            interactive.AuthenticationPrompt += (_, e) =>
            {
                foreach (var p in e.Prompts)
                    p.Response = password;
            };
            methods.Add(interactive);
        }
        if (methods.Count == 0)
            methods.Add(new NoneAuthenticationMethod(profile.User));
        var info = new ConnectionInfo(profile.Host, profile.EffectivePort, profile.User, ProxyType(profile), profile.ProxyHost ?? string.Empty,
            profile.ProxyPort, string.Empty, string.Empty, [.. methods])
        {
            Timeout = Timeout,
            Encoding = Encoding.GetEncoding(profile.Encoding),
        };
        return info;
    }

    private static Renci.SshNet.ProxyTypes ProxyType(RemoteProfile p) => p.Proxy switch
    {
        ProxyKind.Http => Renci.SshNet.ProxyTypes.Http,
        ProxyKind.Socks5 => Renci.SshNet.ProxyTypes.Socks5,
        _ => Renci.SshNet.ProxyTypes.None,
    };

    private static IEnumerable<string> KeyFiles(RemoteProfile profile)
    {
        if (profile.KeyFiles.Count > 0)
            return profile.KeyFiles.Where(File.Exists);
        var ssh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        return new[] { "id_ed25519", "id_ecdsa", "id_rsa" }.Select(n => Path.Combine(ssh, n)).Where(File.Exists);
    }

    /// <summary>ISftpSession.RequestSymLink(linkpath, targetpath) when this SSH.NET version has it.</summary>
    private static Action<string, string>? RawSymLink(SftpClient client)
    {
        var session = typeof(SftpClient).GetField("_sftpSession", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(client);
        var method = session?.GetType().GetMethod("RequestSymLink", [typeof(string), typeof(string)]);
        return method is null ? null : (a, b) =>
        {
            try
            {
                method.Invoke(session, [a, b]);
            }
            catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is { } inner)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(inner);
            }
        };
    }


    // ---- listing cache (P08): reads come from it, every change drops the affected listings ----

    public ListingCache Cache { get; } = new();

    public void Invalidate(Location directory) => Cache.Invalidate(directory);

    public async IAsyncEnumerable<IReadOnlyList<FileEntry>> ListAsync(Location directory,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (Cache.TryGet(directory, out var cached))
        {
            yield return cached;
            yield break;
        }
        var version = Cache.Version(directory);
        var all = new List<FileEntry>();
        await foreach (var batch in ListCoreAsync(directory, cancellationToken).ConfigureAwait(false))
        {
            all.AddRange(batch);
            yield return batch;
        }
        Cache.Put(directory, version, all);
    }

    private async Task Changing(Location parent, FileName name, Func<Task> action)
    {
        Cache.Changed(parent, name);
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            Cache.Changed(parent, name);
        }
    }

    public Task MkdirAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        Changing(parent, name, () => MkdirCoreAsync(parent, name, cancellationToken));

    public Task RenameAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken) =>
        Changing(sourceParent, sourceName, () => Changing(targetParent, targetName, () => RenameCoreAsync(sourceParent, sourceName, targetParent, targetName, overwrite, cancellationToken)));

    public Task DeleteAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        Changing(parent, name, () => DeleteCoreAsync(parent, name, cancellationToken));

    public Task MakeLinkAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken cancellationToken) =>
        Changing(parent, name, () => MakeLinkCoreAsync(parent, name, kind, target, cancellationToken));

    public Task SetMetadataAsync(Location parent, FileName name, MetadataChange change, CancellationToken cancellationToken) =>
        Changing(parent, name, () => SetMetadataCoreAsync(parent, name, change, cancellationToken));

    public async Task<IWriteSession> BeginWriteAsync(Location parent, FileName name, WriteOptions options, CancellationToken cancellationToken)
    {
        Cache.Changed(parent, name); // the temporary file appears in the directory
        return new CachedWriteSession(await BeginWriteCoreAsync(parent, name, options, cancellationToken).ConfigureAwait(false), () => Cache.Changed(parent, name));
    }

    private sealed class CachedWriteSession(IWriteSession inner, Action changed) : IWriteSession
    {
        public Stream Stream => inner.Stream;

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            try
            {
                await inner.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                changed();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            changed();
        }
    }

    public void Disconnect(string root)
    {
        Cache.Clear(root);
        if (_sessions.TryRemove(root, out var s))
        {
            s.Client.Dispose();
            Log.Write(Loc.F("Disconnected: {0}", root));
        }
    }

    /// <summary>Runs an operation with a connected client; a dropped connection is reopened once.</summary>
    private async Task<T> UseAsync<T>(Location location, Func<SftpClient, Task<T>> action, CancellationToken ct)
    {
        if (!_sessions.TryGetValue(location.Root, out var session))
            throw new FileSystemException(FileSystemError.NotFound, Loc.F("Not connected: {0}", location.Root));
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!session.Client.IsConnected)
                {
                    await session.Gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        if (!session.Client.IsConnected)
                        {
                            Log.Write(Loc.T("Connection lost, reconnecting…"));
                            session.Client.Dispose();
                            session.Client = await OpenAsync(session, ct).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        session.Gate.Release();
                    }
                }
                return await action(session.Client).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt == 0 && ex is SshConnectionException or ObjectDisposedException)
            {
                session.Client.Disconnect();
            }
            catch (Exception ex) when (Map(ex, location) is { } mapped)
            {
                throw mapped;
            }
        }
    }

    private Task UseAsync(Location location, Func<SftpClient, Task> action, CancellationToken ct) =>
        UseAsync<bool>(location, async c =>
        {
            await action(c).ConfigureAwait(false);
            return true;
        }, ct);

    private static FileSystemException? Map(Exception ex, Location where) => ex switch
    {
        FileSystemException => null,
        SftpPathNotFoundException => new FileSystemException(FileSystemError.NotFound, Loc.F("Not found: {0}", where.DisplayPath), 0, ex),
        SftpPermissionDeniedException => new FileSystemException(FileSystemError.AccessDenied, Loc.F("Access denied: {0}", where.DisplayPath), 0, ex),
        SshConnectionException or SshOperationTimeoutException or System.Net.Sockets.SocketException or ObjectDisposedException
            => new FileSystemException(FileSystemError.Io, Loc.F("Connection lost: {0}", ex.Message), 0, ex),
        SshException => new FileSystemException(FileSystemError.Io, ex.Message, 0, ex),
        _ => null,
    };

    internal static string PathOf(Location location) => "/" + string.Join('/', location.Segments.Select(s => s.Display));

    private static string PathOf(Location parent, FileName name) => PathOf(parent.Child(name));

    // ---- operations ----

    public ProviderCapabilities GetCapabilities(Location location) =>
        ProviderCapabilities.AtomicRename | ProviderCapabilities.Seekable | ProviderCapabilities.SymbolicLinks | ProviderCapabilities.PosixMetadata
        | ProviderCapabilities.Cancellable | ProviderCapabilities.FreeSpace;

    private static FileEntry ToEntry(ISftpFile f, FileKind? linkTargetKind = null) => new()
    {
        Name = FileName.FromString(f.Name),
        Kind = f.IsDirectory ? FileKind.Directory : f.IsSymbolicLink ? FileKind.SymbolicLink : f.IsRegularFile ? FileKind.File
            : f.IsNamedPipe ? FileKind.Fifo : f.IsSocket ? FileKind.Socket : f.IsBlockDevice ? FileKind.BlockDevice : f.IsCharacterDevice ? FileKind.CharacterDevice : FileKind.Unknown,
        Size = f.Length,
        Modified = new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero),
        Accessed = new DateTimeOffset(f.LastAccessTimeUtc, TimeSpan.Zero),
        Changed = new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero),
        Mode = Mode(f.Attributes),
        Uid = (uint)f.UserId,
        Gid = (uint)f.GroupId,
        LinkCount = 1,
        LinkTargetKind = linkTargetKind,
    };

    private static uint Mode(SftpFileAttributes a)
    {
        uint m = 0;
        void Bit(bool on, uint bit)
        {
            if (on)
                m |= bit;
        }
        Bit(a.OwnerCanRead, 0x100); Bit(a.OwnerCanWrite, 0x80); Bit(a.OwnerCanExecute, 0x40);
        Bit(a.GroupCanRead, 0x20); Bit(a.GroupCanWrite, 0x10); Bit(a.GroupCanExecute, 0x8);
        Bit(a.OthersCanRead, 0x4); Bit(a.OthersCanWrite, 0x2); Bit(a.OthersCanExecute, 0x1);
        Bit(a.IsUIDBitSet, 0x800); Bit(a.IsGroupIDBitSet, 0x400); Bit(a.IsStickyBitSet, 0x200);
        return m;
    }

    private async IAsyncEnumerable<IReadOnlyList<FileEntry>> ListCoreAsync(Location directory,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var entries = await UseAsync(directory, async c =>
        {
            var list = new List<FileEntry>();
            await foreach (var f in c.ListDirectoryAsync(PathOf(directory), cancellationToken).ConfigureAwait(false))
            {
                if (f.Name is "." or "..")
                    continue;
                FileKind? target = null;
                byte[]? linkTarget = null;
                if (f.IsSymbolicLink)
                {
                    // SFTP has no readlink here: the server resolves the link (realpath); a broken link fails
                    try
                    {
                        var t = await c.GetAsync(f.FullName, cancellationToken).ConfigureAwait(false);
                        target = t.IsDirectory ? FileKind.Directory : t.IsRegularFile ? FileKind.File : FileKind.Unknown;
                        linkTarget = Core.Operations.LinkPaths.Target(directory, ToLocation(directory.Root, t.FullName), relative: true);
                    }
                    catch (SshException)
                    {
                    }
                }
                list.Add(ToEntry(f, target) with { LinkTarget = linkTarget });
            }
            return list;
        }, cancellationToken).ConfigureAwait(false);
        yield return entries;
    }

    public Task<FileEntry> StatAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        UseAsync(parent.Child(name), async c =>
        {
            var path = PathOf(parent, name);
            var attrs = await c.GetAttributesAsync(path, cancellationToken).ConfigureAwait(false);
            var f = await c.GetAsync(path, cancellationToken).ConfigureAwait(false);
            return ToEntry(f) with { Kind = attrs.IsSymbolicLink ? FileKind.SymbolicLink : ToEntry(f).Kind };
        }, cancellationToken);

    public Task<Stream> OpenReadAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        UseAsync<Stream>(parent.Child(name), async c => await c.OpenAsync(PathOf(parent, name), FileMode.Open, FileAccess.Read, cancellationToken).ConfigureAwait(false), cancellationToken);

    public Task<Stream> OpenAppendAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        Cache.Changed(parent, name); // the size changes (the operation sets the metadata afterwards, which drops it again)
        return AppendCoreAsync(parent, name, cancellationToken);
    }

    private Task<Stream> AppendCoreAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        UseAsync<Stream>(parent, async c => await c.OpenAsync(PathOf(parent, name), FileMode.Append, FileAccess.Write, cancellationToken).ConfigureAwait(false), cancellationToken);

    private async Task<IWriteSession> BeginWriteCoreAsync(Location parent, FileName name, WriteOptions options, CancellationToken cancellationToken)
    {
        var temp = $".{name.Display}.rc-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}.tmp";
        var tempPath = PathOf(parent, FileName.FromString(temp));
        var stream = await UseAsync<Stream>(parent, async c => await c.OpenAsync(tempPath, FileMode.CreateNew, FileAccess.Write, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        return new WriteSession(this, parent, name, tempPath, options, stream);
    }

    private sealed class WriteSession(SftpProvider owner, Location parent, FileName name, string tempPath, WriteOptions options, Stream stream) : IWriteSession
    {
        private bool _committed;
        public Stream Stream => stream;

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            await stream.DisposeAsync().ConfigureAwait(false);
            var target = PathOf(parent, name);
            await owner.UseAsync(parent, async c =>
            {
                if (!options.Overwrite && await c.ExistsAsync(target, cancellationToken).ConfigureAwait(false))
                    throw new FileSystemException(FileSystemError.AlreadyExists, Loc.F("Already exists: {0}", target));
                if (options.Mode is { } mode)
                    c.ChangePermissions(tempPath, (short)Convert.ToInt16(Convert.ToString(mode & 0xFFF, 8), 10));
                c.RenameFile(tempPath, target, isPosix: true); // posix-rename@openssh.com replaces the target atomically
            }, cancellationToken).ConfigureAwait(false);
            _committed = true;
        }

        public async ValueTask DisposeAsync()
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            if (!_committed)
            {
                try
                {
                    await owner.UseAsync(parent, c => c.DeleteFileAsync(tempPath, CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
                }
                catch (FileSystemException)
                {
                    // the connection is gone: the temporary file stays (identifiable by its name)
                }
            }
        }
    }

    private Task MkdirCoreAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        UseAsync(parent, async c =>
        {
            var path = PathOf(parent, name);
            if (await c.ExistsAsync(path, cancellationToken).ConfigureAwait(false))
                throw new FileSystemException(FileSystemError.AlreadyExists, Loc.F("Already exists: {0}", path));
            await c.CreateDirectoryAsync(path, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private Task RenameCoreAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken)
    {
        if (sourceParent.Root != targetParent.Root || targetParent.Provider != ProviderKey)
            throw new FileSystemException(FileSystemError.CrossDevice, Loc.T("To another connection: copy and delete."));
        return UseAsync(sourceParent, async c =>
        {
            var target = PathOf(targetParent, targetName);
            if (!overwrite && await c.ExistsAsync(target, cancellationToken).ConfigureAwait(false))
                throw new FileSystemException(FileSystemError.AlreadyExists, Loc.F("Already exists: {0}", target));
            c.RenameFile(PathOf(sourceParent, sourceName), target, isPosix: true);
        }, cancellationToken);
    }

    private Task DeleteCoreAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        UseAsync(parent, async c =>
        {
            var path = PathOf(parent, name);
            var attrs = await c.GetAttributesAsync(path, cancellationToken).ConfigureAwait(false);
            if (attrs.IsDirectory && !attrs.IsSymbolicLink)
                await c.DeleteDirectoryAsync(path, cancellationToken).ConfigureAwait(false);
            else
                await c.DeleteFileAsync(path, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private Task MakeLinkCoreAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken cancellationToken)
    {
        if (kind == LinkKind.Hard)
            throw new FileSystemException(FileSystemError.NotSupported, Loc.T("Hard links cannot be created over SFTP."));
        var text = Encoding.UTF8.GetString(target.Span);
        var openSsh = _sessions.TryGetValue(parent.Root, out var session) && session.ServerVersion.Contains("OpenSSH", StringComparison.OrdinalIgnoreCase);
        return UseAsync(parent, c =>
        {
            // SftpClient.SymbolicLink makes the target absolute; the raw request keeps "../x" relative.
            // OpenSSH's sftp-server reads the two paths in the opposite order of the specification.
            var link = PathOf(parent, name);
            if (RawSymLink(c) is { } raw)
                raw(openSsh ? text : link, openSsh ? link : text);
            else
                c.SymbolicLink(text, link);
            return Task.CompletedTask;
        }, cancellationToken);
    }

    private Task SetMetadataCoreAsync(Location parent, FileName name, MetadataChange change, CancellationToken cancellationToken) =>
        UseAsync(parent, async c =>
        {
            var path = PathOf(parent, name);
            if ((change.InodeFlagsSet | change.InodeFlagsClear) != 0)
                throw new FileSystemException(FileSystemError.NotSupported, Loc.T("SFTP has no attribute flags."));
            var attrs = await c.GetAttributesAsync(path, cancellationToken).ConfigureAwait(false);
            if (change.Mode is { } mode)
                attrs.SetPermissions(Convert.ToInt16(Convert.ToString(mode & 0xFFF, 8), 10));
            if (change.Modified is { } m)
                attrs.LastWriteTimeUtc = m.UtcDateTime;
            if (change.Accessed is { } a)
                attrs.LastAccessTimeUtc = a.UtcDateTime;
            if (change.Uid is { } uid)
                attrs.UserId = (int)uid;
            if (change.Gid is { } gid)
                attrs.GroupId = (int)gid;
            c.SetAttributes(path, attrs);
        }, cancellationToken);

    public Task<SpaceInfo?> GetSpaceAsync(Location location, CancellationToken cancellationToken) =>
        UseAsync<SpaceInfo?>(location, async c =>
        {
            try
            {
                var s = await c.GetStatusAsync(PathOf(location), cancellationToken).ConfigureAwait(false);
                return new SpaceInfo((long)(s.TotalBlocks * s.BlockSize), (long)(s.FreeBlocks * s.BlockSize), (long)(s.AvailableBlocks * s.BlockSize));
            }
            catch (SshException)
            {
                return null; // the server has no statvfs extension
            }
        }, cancellationToken);

    public IDirectoryWatch? Watch(Location directory) => null;

    public void Dispose()
    {
        foreach (var root in _sessions.Keys.ToList())
            Disconnect(root);
    }
}
