using RavenCommander.Core.Localization;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentFTP;
using FluentFTP.Exceptions;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Network;

/// <summary>
/// N01: FTP and FTPS (explicit or implicit TLS) over FluentFTP. One control connection per profile: requests
/// wait for each other (a transfer holds the connection until its stream is closed). An untrusted server
/// certificate is asked about once and its fingerprint remembered. The log masks the password.
/// Uploads go to a temporary name first, then are renamed over the target.
/// </summary>
[Requirement("N01")]
public sealed class FtpProvider(IConnectionPrompt prompt, string trustedCertificatesFile) : IFileSystemProvider, IDisposable, IServerCopyProvider, ICachingProvider
{
    public static readonly ProviderId ProviderKey = new("ftp");
    private readonly ConcurrentDictionary<string, Session> _sessions = new();

    public ProviderId Id => ProviderKey;
    public ConnectionLog Log { get; } = new();

    private sealed class Session
    {
        public required RemoteProfile Profile { get; init; }
        public required AsyncFtpClient Client { get; set; }
        public required string Password { get; set; }
        public readonly SemaphoreSlim Gate = new(1, 1);
        public string? AcceptedCertificate { get; set; }
    }

    public IReadOnlyList<RemoteProfile> Connections => [.. _sessions.Values.Select(s => s.Profile)];

    // ---- connecting ----

    public async Task<Location> ConnectAsync(RemoteProfile profile, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(profile.Root, out var session))
        {
            var password = profile.User is "anonymous" or "ftp"
                ? "ravencommander@"
                : await prompt.SecretAsync(profile, Loc.F("Password for {0}@{1}:", profile.User, profile.Host)).ConfigureAwait(false)
                  ?? throw new FileSystemException(FileSystemError.AccessDenied, Loc.T("Connection cancelled."));
            Log.AddSecret(password);
            session = new Session { Profile = profile, Client = null!, Password = password };
            session.Client = await OpenAsync(session, cancellationToken).ConfigureAwait(false);
            _sessions[profile.Root] = session;
        }
        var path = profile.InitialPath.Length > 0 ? profile.InitialPath : await session.Client.GetWorkingDirectory(cancellationToken).ConfigureAwait(false);
        return new Location(ProviderKey, profile.Root, [.. path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(FileName.FromString)]);
    }

    private async Task<AsyncFtpClient> OpenAsync(Session session, CancellationToken ct)
    {
        var profile = session.Profile;
        while (true)
        {
            string? untrusted = null;
            var client = new AsyncFtpClient(profile.Host, new NetworkCredential(profile.User, session.Password), profile.EffectivePort);
            client.Encoding = Encoding.GetEncoding(profile.Encoding);
            client.Config.EncryptionMode = profile.Protocol switch
            {
                RemoteProtocol.FtpsExplicit => FtpEncryptionMode.Explicit,
                RemoteProtocol.FtpsImplicit => FtpEncryptionMode.Implicit,
                _ => FtpEncryptionMode.None,
            };
            client.Config.DataConnectionType = profile.Passive ? FtpDataConnectionType.AutoPassive : FtpDataConnectionType.AutoActive;
            client.Config.LogPassword = false;
            client.Config.ConnectTimeout = 15000;
            client.Config.RetryAttempts = 1;
            client.LegacyLogger = (_, message) => Log.Write(message);
            client.ValidateCertificate += (_, e) =>
            {
                var fingerprint = "SHA256:" + Convert.ToHexString(SHA256.HashData(e.Certificate.GetRawCertData()));
                e.Accept = e.PolicyErrors == System.Net.Security.SslPolicyErrors.None
                    || fingerprint == session.AcceptedCertificate
                    || IsTrusted(profile, fingerprint);
                if (!e.Accept)
                    untrusted = fingerprint;
            };
            try
            {
                await client.Connect(ct).ConfigureAwait(false);
                return client;
            }
            catch (Exception ex) when (untrusted != null && ex is FtpException or IOException or System.Security.Authentication.AuthenticationException)
            {
                await client.DisposeAsync().ConfigureAwait(false);
                var decision = await prompt.UnknownHostAsync(profile, Loc.T("TLS certificate"), untrusted).ConfigureAwait(false);
                if (decision == HostKeyDecision.Reject)
                    throw new FileSystemException(FileSystemError.AccessDenied, Loc.F("Server certificate rejected: {0}", profile.Host));
                if (decision == HostKeyDecision.AcceptAndSave)
                    Trust(profile, untrusted);
                session.AcceptedCertificate = untrusted;
            }
            catch (FtpAuthenticationException ex)
            {
                await client.DisposeAsync().ConfigureAwait(false);
                Log.Write(Loc.F("Authentication failed: {0}", ex.Message));
                session.Password = await prompt.SecretAsync(profile, Loc.F("Wrong password. Password for {0}@{1}:", profile.User, profile.Host)).ConfigureAwait(false)
                    ?? throw new FileSystemException(FileSystemError.AccessDenied, Loc.T("Connection cancelled."));
                Log.AddSecret(session.Password);
            }
            catch (Exception ex) when (ex is FtpException or IOException or System.Net.Sockets.SocketException or TimeoutException)
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw new FileSystemException(FileSystemError.Io, Loc.F("Could not connect: {0}:{1} ({2})", profile.Host, profile.EffectivePort, ex.Message), 0, ex);
            }
        }
    }

    private bool IsTrusted(RemoteProfile p, string fingerprint) =>
        File.Exists(trustedCertificatesFile) && File.ReadLines(trustedCertificatesFile).Contains($"{p.Host}:{p.EffectivePort} {fingerprint}");

    private void Trust(RemoteProfile p, string fingerprint)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(trustedCertificatesFile)!);
        File.AppendAllText(trustedCertificatesFile, $"{p.Host}:{p.EffectivePort} {fingerprint}\n");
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

    /// <summary>Exclusive use of the control connection; reconnects once when it was lost.</summary>
    private async Task<T> UseAsync<T>(Location location, Func<AsyncFtpClient, Task<T>> action, CancellationToken ct, bool keepGate = false)
    {
        if (!_sessions.TryGetValue(location.Root, out var session))
            throw new FileSystemException(FileSystemError.NotFound, Loc.F("Not connected: {0}", location.Root));
        await session.Gate.WaitAsync(ct).ConfigureAwait(false);
        var release = true;
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (!session.Client.IsConnected)
                    {
                        Log.Write(Loc.T("Connection lost, reconnecting…"));
                        await session.Client.DisposeAsync().ConfigureAwait(false);
                        session.Client = await OpenAsync(session, ct).ConfigureAwait(false);
                    }
                    var result = await action(session.Client).ConfigureAwait(false);
                    release = !keepGate;
                    return result;
                }
                catch (FileSystemException)
                {
                    throw; // already a file system answer (e.g. "not found")
                }
                catch (Exception ex) when (attempt == 0 && ex is IOException or System.Net.Sockets.SocketException or TimeoutException && !session.Client.IsConnected)
                {
                }
                catch (FtpCommandException ex)
                {
                    throw new FileSystemException(ex.CompletionCode is "550" ? FileSystemError.NotFound
                        : ex.CompletionCode is "553" or "530" or "532" ? FileSystemError.AccessDenied
                        : ex.CompletionCode is "552" or "452" ? FileSystemError.NoSpace : FileSystemError.Io,
                        $"{location.DisplayPath}: {ex.Message}", 0, ex);
                }
                catch (Exception ex) when (ex is FtpException or IOException or System.Net.Sockets.SocketException or TimeoutException)
                {
                    throw new FileSystemException(FileSystemError.Io, Loc.F("FTP error: {0}", ex.Message), 0, ex);
                }
            }
        }
        finally
        {
            if (release)
                session.Gate.Release();
        }
    }

    private Task UseAsync(Location location, Func<AsyncFtpClient, Task> action, CancellationToken ct) =>
        UseAsync<bool>(location, async c =>
        {
            await action(c).ConfigureAwait(false);
            return true;
        }, ct);

    // ---- FXP (N01) ----

    /// <summary>Server-to-server copy is tried between two plain FTP connections (FXP over TLS needs CPSV/SSCN).</summary>
    public bool CanCopyDirect(Location sourceParent, Location targetParent) =>
        sourceParent.Root != targetParent.Root
        && _sessions.TryGetValue(sourceParent.Root, out var a) && _sessions.TryGetValue(targetParent.Root, out var b)
        && a.Profile.Protocol == RemoteProtocol.Ftp && b.Profile.Protocol == RemoteProtocol.Ftp
        && a.Profile.AllowFxp && b.Profile.AllowFxp;

    /// <summary>
    /// FXP: the source server sends straight to the target server (PASV on one, PORT on the other), to a
    /// temporary name that replaces the target at the end. A refusal is reported as NotSupported.
    /// </summary>
    public async Task CopyDirectAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(sourceParent.Root, out var source) || !_sessions.TryGetValue(targetParent.Root, out var target))
            throw new FileSystemException(FileSystemError.NotSupported, Loc.T("No connection for FXP."));
        await Changing(targetParent, targetName, () => CopyDirectCoreAsync(source, target, sourceParent, sourceName, targetParent, targetName, overwrite, cancellationToken)).ConfigureAwait(false);
    }

    private async Task CopyDirectCoreAsync(Session source, Session target, Location sourceParent, FileName sourceName, Location targetParent, FileName targetName,
        bool overwrite, CancellationToken cancellationToken)
    {
        // both connections are held for the transfer, always in the same order (no deadlock with another FXP)
        var (first, second) = string.CompareOrdinal(sourceParent.Root, targetParent.Root) < 0 ? (source, target) : (target, source);
        await first.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await second.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!source.Client.IsConnected || !target.Client.IsConnected)
                    throw new FileSystemException(FileSystemError.NotSupported, Loc.T("Connection lost: the copy continues locally."));
                var temp = PathOf(targetParent, FileName.FromString($".{targetName.Display}.rc-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}.tmp"));
                var path = PathOf(targetParent, targetName);
                try
                {
                    await FxpAsync(source.Client, PathOf(sourceParent, sourceName), target.Client, temp, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is FtpException or IOException or System.Net.Sockets.SocketException or TimeoutException or InvalidDataException)
                {
                    Log.Write(Loc.F("FXP failed ({0}), falling back to local transfer.", ex.Message));
                    // the control connections may be in the middle of a reply: start both afresh
                    await source.Client.Disconnect(CancellationToken.None).ConfigureAwait(false);
                    await target.Client.Disconnect(CancellationToken.None).ConfigureAwait(false);
                    throw new FileSystemException(FileSystemError.NotSupported, $"FXP: {ex.Message}", 0, ex);
                }
                if (!overwrite && await target.Client.FileExists(path, cancellationToken).ConfigureAwait(false))
                {
                    await target.Client.DeleteFile(temp, cancellationToken).ConfigureAwait(false);
                    throw new FileSystemException(FileSystemError.AlreadyExists, Loc.F("Already exists: {0}", path));
                }
                if (!await target.Client.MoveFile(temp, path, overwrite ? FtpRemoteExists.Overwrite : FtpRemoteExists.Skip, cancellationToken).ConfigureAwait(false))
                    throw new FileSystemException(FileSystemError.Io, Loc.F("Rename failed: {0} → {1}", temp, path));
                Log.Write($"FXP: {sourceParent.Root}{PathOf(sourceParent, sourceName)} → {targetParent.Root}{path}");
            }
            finally
            {
                second.Gate.Release();
            }
        }
        finally
        {
            first.Gate.Release();
        }
    }

    /// <summary>
    /// The FXP exchange in the order every server understands: PASV on the target, PORT on the source, STOR on
    /// the target before RETR on the source (a server that connects at PORT time would otherwise lose the data).
    /// </summary>
    private static async Task FxpAsync(AsyncFtpClient source, string sourcePath, AsyncFtpClient target, string targetPath, CancellationToken ct)
    {
        static FtpReply Expect(FtpReply reply, string command, params string[] codes) =>
            codes.Contains(reply.Code) ? reply : throw new InvalidDataException($"{command}: {reply.Code} {reply.Message}");
        Expect(await source.Execute("TYPE I", ct).ConfigureAwait(false), "TYPE I", "200");
        Expect(await target.Execute("TYPE I", ct).ConfigureAwait(false), "TYPE I", "200");
        var pasv = Expect(await target.Execute("PASV", ct).ConfigureAwait(false), "PASV", "227");
        var address = System.Text.RegularExpressions.Regex.Match(pasv.Message, @"(\d+,\d+,\d+,\d+,\d+,\d+)");
        if (!address.Success)
            throw new InvalidDataException($"PASV: {pasv.Message}");
        Expect(await source.Execute("PORT " + address.Groups[1].Value, ct).ConfigureAwait(false), "PORT", "200");
        Expect(await target.Execute("STOR " + targetPath, ct).ConfigureAwait(false), "STOR", "125", "150");
        Expect(await source.Execute("RETR " + sourcePath, ct).ConfigureAwait(false), "RETR", "125", "150");
        Expect(await source.GetReply(ct).ConfigureAwait(false), "RETR", "226", "250");
        Expect(await target.GetReply(ct).ConfigureAwait(false), "STOR", "226", "250");
    }

    private void Release(Location location)
    {
        if (_sessions.TryGetValue(location.Root, out var s))
            s.Gate.Release();
    }

    private static string PathOf(Location l) => "/" + string.Join('/', l.Segments.Select(s => s.Display));
    private static string PathOf(Location parent, FileName name) => PathOf(parent.Child(name));

    // ---- operations ----

    public ProviderCapabilities GetCapabilities(Location location) => ProviderCapabilities.PosixMetadata | ProviderCapabilities.Cancellable;

    private static FileEntry ToEntry(FtpListItem i) => new()
    {
        Name = FileName.FromString(i.Name),
        Kind = i.Type switch
        {
            FtpObjectType.Directory => FileKind.Directory,
            FtpObjectType.Link => FileKind.SymbolicLink,
            _ => FileKind.File,
        },
        Size = Math.Max(0, i.Size),
        Modified = i.Modified == DateTime.MinValue ? DateTimeOffset.UnixEpoch : new DateTimeOffset(DateTime.SpecifyKind(i.Modified, DateTimeKind.Utc)),
        Accessed = i.Modified == DateTime.MinValue ? DateTimeOffset.UnixEpoch : new DateTimeOffset(DateTime.SpecifyKind(i.Modified, DateTimeKind.Utc)),
        Mode = ModeOf(i),
        LinkCount = (ulong)Math.Max(1, i.LinkCount),
        LinkTarget = i.LinkTarget is { Length: > 0 } t ? Encoding.UTF8.GetBytes(t) : null,
        LinkTargetKind = i.Type == FtpObjectType.Link ? i.LinkObject?.Type switch
        {
            FtpObjectType.Directory => FileKind.Directory,
            FtpObjectType.File => FileKind.File,
            _ => null,
        } : null,
    };

    /// <summary>Permission bits from the listing; unknown permissions (Windows servers) become rw-r--r-- / rwxr-xr-x.</summary>
    private static uint ModeOf(FtpListItem i)
    {
        var mode = ((uint)i.OwnerPermissions << 6) | ((uint)i.GroupPermissions << 3) | (uint)i.OthersPermissions;
        if (mode == 0)
            return i.Type == FtpObjectType.Directory ? 0x1EDu : 0x1A4u;
        if (i.SpecialPermissions.HasFlag(FtpSpecialPermissions.SetUserID))
            mode |= 0x800;
        if (i.SpecialPermissions.HasFlag(FtpSpecialPermissions.SetGroupID))
            mode |= 0x400;
        if (i.SpecialPermissions.HasFlag(FtpSpecialPermissions.Sticky))
            mode |= 0x200;
        return mode;
    }

    private async IAsyncEnumerable<IReadOnlyList<FileEntry>> ListCoreAsync(Location directory,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var items = await UseAsync(directory, async c => await c.GetListing(PathOf(directory), FtpListOption.AllFiles, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        yield return [.. items.Where(i => i.Name is not ("." or "..")).Select(ToEntry)];
    }

    public Task<FileEntry> StatAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        UseAsync(parent, async c =>
        {
            var info = await c.GetObjectInfo(PathOf(parent, name), true, cancellationToken).ConfigureAwait(false);
            if (info is null)
            {
                // servers without MLST: look the name up in the parent listing
                var listing = await c.GetListing(PathOf(parent), FtpListOption.AllFiles, cancellationToken).ConfigureAwait(false);
                info = listing.FirstOrDefault(i => i.Name == name.Display)
                    ?? throw new FileSystemException(FileSystemError.NotFound, Loc.F("Not found: {0}", PathOf(parent, name)));
            }
            return ToEntry(info) with { Name = name };
        }, cancellationToken);

    public async Task<Stream> OpenReadAsync(Location parent, FileName name, CancellationToken cancellationToken)
    {
        // the stream holds the connection until it is closed
        var stream = await UseAsync(parent, async c => await c.OpenRead(PathOf(parent, name), FtpDataType.Binary, 0, true, cancellationToken).ConfigureAwait(false),
            cancellationToken, keepGate: true).ConfigureAwait(false);
        return new ReleasingStream(stream, () => Release(parent));
    }

    private async Task<IWriteSession> BeginWriteCoreAsync(Location parent, FileName name, WriteOptions options, CancellationToken cancellationToken)
    {
        var temp = PathOf(parent, FileName.FromString($".{name.Display}.rc-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}.tmp"));
        var stream = await UseAsync(parent, async c => await c.OpenWrite(temp, FtpDataType.Binary, false, cancellationToken).ConfigureAwait(false),
            cancellationToken, keepGate: true).ConfigureAwait(false);
        return new WriteSession(this, parent, name, temp, options, new ReleasingStream(stream, () => Release(parent)));
    }

    private sealed class WriteSession(FtpProvider owner, Location parent, FileName name, string temp, WriteOptions options, Stream stream) : IWriteSession
    {
        private bool _committed;
        public Stream Stream => stream;

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            await stream.DisposeAsync().ConfigureAwait(false); // ends the upload, frees the connection
            var target = PathOf(parent, name);
            await owner.UseAsync(parent, async c =>
            {
                if (!options.Overwrite && await c.FileExists(target, cancellationToken).ConfigureAwait(false))
                    throw new FileSystemException(FileSystemError.AlreadyExists, Loc.F("Already exists: {0}", target));
                if (!await c.MoveFile(temp, target, options.Overwrite ? FtpRemoteExists.Overwrite : FtpRemoteExists.Skip, cancellationToken).ConfigureAwait(false))
                    throw new FileSystemException(FileSystemError.Io, Loc.F("Rename failed: {0} → {1}", temp, target));
                if (options.Mode is { } mode)
                {
                    try
                    {
                        await c.Chmod(target, Convert.ToInt32(Convert.ToString(mode & 0x1FF, 8), 10), cancellationToken).ConfigureAwait(false);
                    }
                    catch (FtpCommandException)
                    {
                        // SITE CHMOD is optional
                    }
                }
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
                    await owner.UseAsync(parent, c => c.DeleteFile(temp, CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
                }
                catch (FileSystemException)
                {
                    // the server went away: the partial file keeps its temporary name
                }
            }
        }
    }

    private Task MkdirCoreAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        UseAsync(parent, async c =>
        {
            var path = PathOf(parent, name);
            if (await c.DirectoryExists(path, cancellationToken).ConfigureAwait(false) || await c.FileExists(path, cancellationToken).ConfigureAwait(false))
                throw new FileSystemException(FileSystemError.AlreadyExists, Loc.F("Already exists: {0}", path));
            await c.CreateDirectory(path, false, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private Task RenameCoreAsync(Location sourceParent, FileName sourceName, Location targetParent, FileName targetName, bool overwrite, CancellationToken cancellationToken)
    {
        if (sourceParent.Root != targetParent.Root || targetParent.Provider != ProviderKey)
            throw new FileSystemException(FileSystemError.CrossDevice, Loc.T("To another connection: copy and delete."));
        return UseAsync(sourceParent, async c =>
        {
            var target = PathOf(targetParent, targetName);
            if (!overwrite && (await c.FileExists(target, cancellationToken).ConfigureAwait(false) || await c.DirectoryExists(target, cancellationToken).ConfigureAwait(false)))
                throw new FileSystemException(FileSystemError.AlreadyExists, Loc.F("Already exists: {0}", target));
            await c.Rename(PathOf(sourceParent, sourceName), target, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    private Task DeleteCoreAsync(Location parent, FileName name, CancellationToken cancellationToken) =>
        UseAsync(parent, async c =>
        {
            var path = PathOf(parent, name);
            if (await c.DirectoryExists(path, cancellationToken).ConfigureAwait(false))
            {
                var reply = await c.Execute("RMD " + path, cancellationToken).ConfigureAwait(false); // only an empty directory
                if (!reply.Success)
                    throw new FileSystemException(FileSystemError.DirectoryNotEmpty, $"{path}: {reply.Message}");
            }
            else
            {
                await c.DeleteFile(path, cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken);

    private Task MakeLinkCoreAsync(Location parent, FileName name, LinkKind kind, ReadOnlyMemory<byte> target, CancellationToken cancellationToken) =>
        throw new FileSystemException(FileSystemError.NotSupported, Loc.T("Links cannot be created over FTP."));

    private Task SetMetadataCoreAsync(Location parent, FileName name, MetadataChange change, CancellationToken cancellationToken) =>
        UseAsync(parent, async c =>
        {
            var path = PathOf(parent, name);
            if (change.Uid != null || change.Gid != null || (change.InodeFlagsSet | change.InodeFlagsClear) != 0)
                throw new FileSystemException(FileSystemError.NotSupported, Loc.T("Owner and attributes cannot be set over FTP."));
            if (change.Mode is { } mode)
                await c.Chmod(path, Convert.ToInt32(Convert.ToString(mode & 0xFFF, 8), 10), cancellationToken).ConfigureAwait(false);
            if (change.Modified is { } m)
                await c.SetModifiedTime(path, m.UtcDateTime, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task<SpaceInfo?> GetSpaceAsync(Location location, CancellationToken cancellationToken) => Task.FromResult<SpaceInfo?>(null);
    public IDirectoryWatch? Watch(Location directory) => null;

    public void Dispose()
    {
        foreach (var root in _sessions.Keys.ToList())
            Disconnect(root);
    }
}

/// <summary>Runs an action once when the stream is closed (frees the FTP connection).</summary>
internal sealed class ReleasingStream(Stream inner, Action release) : Stream
{
    private int _released;
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => inner.WriteAsync(buffer, cancellationToken);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
            if (Interlocked.Exchange(ref _released, 1) == 0)
                release();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync().ConfigureAwait(false);
        if (Interlocked.Exchange(ref _released, 1) == 0)
            release();
        GC.SuppressFinalize(this);
    }
}
