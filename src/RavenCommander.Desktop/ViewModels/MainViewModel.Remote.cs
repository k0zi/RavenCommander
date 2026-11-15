using RavenCommander.Core.Localization;
using System.Globalization;
using System.IO.Compression;
using RavenCommander.Archives;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Sync;
using RavenCommander.Desktop.Services;
using RavenCommander.Linux.Platform;
using RavenCommander.Network;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>M3: archives (A01–A03), connections (N01–N03) and directory synchronisation (S06).</summary>
public sealed partial class MainViewModel
{
    public ArchiveProvider Archives { get; private set; } = null!;
    /// <summary>Plugins (out-of-process): archive, file system, content and viewer roles.</summary>
    public Plugins.PluginManager PluginManager { get; private set; } = null!;
    public Plugins.PluginArchiveProvider PluginArchives { get; private set; } = null!;
    private readonly List<Plugins.PluginFileSystemProvider> _pluginFileSystems = [];

    /// <summary>Starts the plugins of ~/.config/RavenCommander/plugins in the background.</summary>
    private void RegisterPlugins()
    {
        PluginManager = new Plugins.PluginManager(Path.Combine(AppContext.BaseDirectory, "RavenCommander.PluginHost"));
        foreach (var plugin in Plugins.PluginManager.Discover(Path.Combine(Settings.Directory, "plugins")))
            PluginManager.Add(plugin.Assembly);
        PluginArchives = new Plugins.PluginArchiveProvider(PluginManager.Plugins);
        Providers.Register(PluginArchives);
        if (PluginManager.Plugins.Count == 0)
            return;
        _ = Task.Run(async () =>
        {
            var problems = await PluginManager.InitializeAsync();
            _post(() =>
            {
                foreach (var p in PluginManager.Plugins.Where(p => p.Info?.Has("filesystem") == true))
                {
                    var fs = new Plugins.PluginFileSystemProvider(p);
                    Providers.Register(fs);
                    _pluginFileSystems.Add(fs);
                }
                foreach (var plugin in PluginManager.Plugins)
                    plugin.Crashed += message => _post(() => RaiseNotice(message));
                if (problems.Count > 0)
                    RaiseNotice(Loc.T("Cannot load plugin:\n") + string.Join('\n', problems));
            });
        });
    }

    /// <summary>A04: MC extfs scripts for formats the archive provider does not read.</summary>
    public ExtfsProvider Extfs { get; private set; } = null!;
    public SftpProvider Sftp { get; private set; } = null!;
    public FtpProvider Ftp { get; private set; } = null!;
    /// <summary>Where passwords are remembered (the desktop keyring when there is one).</summary>
    public ISecretStore Secrets { get; set; } = new MemorySecretStore();

    private void RegisterM3Providers()
    {
        Archives = new ArchiveProvider(Providers) { PasswordRequest = AskArchivePasswordAsync };
        Providers.Register(Archives);
        Extfs = new ExtfsProvider(Providers, ExtfsProvider.Discover());
        Providers.Register(Extfs);
        RegisterPlugins();
        var prompt = new DialogConnectionPrompt(this);
        Sftp = new SftpProvider(new KnownHosts(KnownHosts.DefaultPath()), prompt);
        Providers.Register(Sftp);
        Ftp = new FtpProvider(prompt, Path.Combine(Settings.Directory, "ftps-certificates.txt"));
        Providers.Register(Ftp);
    }

    private async Task<string?> AskArchivePasswordAsync(FileRef archive)
    {
        var tcs = new TaskCompletionSource<string?>();
        _post(async () =>
        {
            var answer = await RequireDialogs().PasswordAsync(Loc.T("Password"), Loc.F("Password for “{0}”:", archive.Name.Display));
            tcs.TrySetResult(answer?.Text);
        });
        return await tcs.Task;
    }

    // ---- archives (A01–A03) ----

    /// <summary>Enter (or Ctrl+PageDown) on an archive: its contents as a directory.</summary>
    internal async Task<bool> TryOpenArchiveAsync(PanelViewModel panel, FileRef file)
    {
        if (!ArchiveProvider.IsArchive(file.Name))
        {
            if (PluginArchives.PluginFor(file.Name) != null)
            {
                await panel.NavigateAsync(await PluginArchives.MountAsync(file, CancellationToken.None));
                return true;
            }
            if (Extfs.HandlerFor(file.Name) is null)
                return false;
            await panel.NavigateAsync(await Extfs.MountAsync(file, CancellationToken.None));
            return true;
        }
        var root = await Archives.MountAsync(file, CancellationToken.None);
        await panel.NavigateAsync(root);
        var warnings = Archives.Warnings(root);
        if (warnings.Count > 0)
            RaiseNotice(string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} entries skipped for security reasons:\n"), warnings.Count) + string.Join('\n', warnings.Take(5)));
        return true;
    }

    internal async Task EnterArchiveAsync()
    {
        if (CursorRef(Active) is { } file && !Active.Model.CurrentItem!.IsDirectoryLike && !await TryOpenArchiveAsync(Active, file))
            RaiseNotice(Loc.T("Not a known archive format."));
    }

    private static readonly ArchiveFormat[] PackFormats = [ArchiveFormat.Zip, ArchiveFormat.TarGz, ArchiveFormat.TarZst, ArchiveFormat.TarBz2, ArchiveFormat.Tar];

    /// <summary>Alt+F5: packs the marked items into a new archive in the other panel.</summary>
    internal async Task PackAsync()
    {
        var sources = Active.Model.GetOperationSources();
        if (sources.Count == 0)
            return;
        var formats = PackFormats.Select(f => ArchiveFormats.Info(f)).ToList();
        var names = formats.Select(f => f.Name).ToList();
        if (SevenZipTool.IsAvailable)
            names.AddRange(["7z (7-Zip)", Loc.T("ZIP with password / split into volumes (7-Zip)")]);
        if (await RequireDialogs().ChooseAsync(Loc.T("Pack"), Loc.T("Format:"), names) is not { } fi)
            return;
        if (fi >= formats.Count)
        {
            await PackWithSevenZipAsync(sources, fi == formats.Count ? "7z" : "zip");
            return;
        }
        var format = PackFormats[fi];
        CompressionLevel level = CompressionLevel.Optimal;
        if (format != ArchiveFormat.Tar)
        {
            if (await RequireDialogs().ChooseAsync(Loc.T("Pack"), Loc.T("Compression:"), [Loc.T("Normal"), Loc.T("Fastest"), Loc.T("Smallest size"), Loc.T("Store (no compression)")]) is not { } li)
                return;
            level = li switch { 1 => CompressionLevel.Fastest, 2 => CompressionLevel.SmallestSize, 3 => CompressionLevel.NoCompression, _ => CompressionLevel.Optimal };
        }
        var baseName = sources.Count == 1 ? Path.GetFileNameWithoutExtension(sources[0].Name.Display) : Active.Location.Name?.Display ?? Loc.T("archive");
        var target = Passive.Location;
        var name = await RequireDialogs().PromptAsync(Loc.T("Pack"), Loc.F("Archive name ({0}):", target.DisplayPath), baseName + formats[fi].Extensions[0]);
        if (string.IsNullOrWhiteSpace(name))
            return;
        await RunToolAsync(Loc.T("Pack: ") + name, async ctx =>
        {
            await new ArchiveWriter(Providers).CreateAsync(sources, target, FileName.FromString(name.Trim()), format, level, null, ctx.CancellationToken);
            return string.Format(CultureInfo.CurrentCulture, Loc.T("Done: {0} ({1:N0} items)"), name.Trim(), sources.Count);
        });
    }

    /// <summary>
    /// A02: 7z, password-protected and multi-volume archives through the 7-Zip program (local files only).
    /// The password goes to 7z on its standard input.
    /// </summary>
    internal async Task PackWithSevenZipAsync(IReadOnlyList<FileRef> sources, string type)
    {
        var target = Passive.Location;
        if (Active.Location.Provider != ProviderId.Local || target.Provider != ProviderId.Local)
        {
            RaiseNotice(Loc.T("7-Zip packs only local files into a local directory."));
            return;
        }
        var dialogs = RequireDialogs();
        if (await dialogs.ChooseAsync(Loc.T("Pack"), Loc.T("Compression:"), [Loc.T("Normal"), Loc.T("Fastest"), Loc.T("Smallest size"), Loc.T("Store (no compression)")]) is not { } li)
            return;
        var level = li switch { 1 => 1, 2 => 9, 3 => 0, _ => 5 };
        var secret = await dialogs.PasswordAsync(Loc.T("Pack"), Loc.T("Password (empty: no encryption):"), type == "7z" ? Loc.T("Encrypt file names too") : null);
        if (secret is null)
            return;
        var sizeText = await dialogs.PromptAsync(Loc.T("Pack"), Loc.T("Volume size (e.g. 700M, 100k; 0: single file):"), "0");
        if (sizeText is null)
            return;
        if (SevenZipTool.ParseSize(sizeText) is not { } volume)
        {
            RaiseNotice(Loc.T("Invalid volume size."));
            return;
        }
        var baseName = sources.Count == 1 ? Path.GetFileNameWithoutExtension(sources[0].Name.Display) : Active.Location.Name?.Display ?? Loc.T("archive");
        var name = await dialogs.PromptAsync(Loc.T("Pack"), Loc.F("Archive name ({0}):", target.DisplayPath), baseName + "." + type);
        if (string.IsNullOrWhiteSpace(name))
            return;
        var options = new SevenZipOptions
        {
            Type = type,
            Level = level,
            Password = secret.Value.Text.Length > 0 ? secret.Value.Text : null,
            EncryptNames = secret.Value.Option,
            VolumeSize = volume,
        };
        var paths = sources.Select(s => s.DisplayPath).ToList();
        await RunToolAsync(Loc.T("Pack (7-Zip): ") + name, async ctx =>
        {
            var made = await SevenZipTool.CreateAsync(paths, target.DisplayPath, name.Trim(), options, ctx.CancellationToken);
            return made.Count == 1 ? Loc.F("Done: {0}", made[0]) : Loc.P("Done: {0} volume ({1} …)|Done: {0} volumes ({1} …)", made.Count, made.Count, made[0]);
        });
    }

    /// <summary>Alt+F9: unpacks the marked archives (or the cursor archive) into the other panel, each into its own directory when asked.</summary>
    internal async Task UnpackAsync()
    {
        var archives = Active.Model.GetOperationSources().Where(s => ArchiveProvider.IsArchive(s.Name)).ToList();
        if (archives.Count == 0)
        {
            RaiseNotice(Loc.T("Select an archive (zip, tar.gz, 7z, rar…)."));
            return;
        }
        var answer = await RequireDialogs().PromptWithOptionAsync(Loc.T("Unpack"), Loc.T("Unpack to:"), Passive.Location.DisplayPath,
            Loc.T("Each archive into its own directory"), archives.Count > 1);
        if (answer is not { } a || string.IsNullOrWhiteSpace(a.Text))
            return;
        var target = Location.LocalFromPath(ExpandPath(a.Text));
        foreach (var archive in archives)
        {
            var root = await Archives.MountAsync(archive, CancellationToken.None);
            var children = new List<FileRef>();
            await foreach (var batch in Archives.ListAsync(root, CancellationToken.None))
                children.AddRange(batch.Select(e => new FileRef(root, e.Name)));
            var into = target;
            if (a.Option)
            {
                var dirName = archive.Name.Display;
                if (ArchiveFormats.Detect(archive.Name) is { } f)
                    dirName = dirName[..^ArchiveFormats.Info(f).Extensions.First(e => dirName.EndsWith(e, StringComparison.OrdinalIgnoreCase)).Length];
                into = target.Child(await Operations.CreateDirectoriesAsync(target, dirName, CancellationToken.None));
            }
            if (children.Count > 0)
                Start(OperationPlan.Copy(children, into), Loc.F("Unpack: {0} → {1}", archive.Name.Display, into.DisplayPath), Active);
        }
    }

    /// <summary>Alt+Shift+F9: integrity test of the cursor archive.</summary>
    internal async Task TestArchiveAsync()
    {
        if (CursorRef(Active) is not { } file || !ArchiveProvider.IsArchive(file.Name))
            return;
        IReadOnlyList<string> problems = [];
        await RunToolAsync(Loc.T("Test: ") + file.Name.Display, async ctx =>
        {
            var root = await Archives.MountAsync(file, ctx.CancellationToken);
            problems = await Archives.TestAsync(root, null, ctx.CancellationToken);
            return null;
        });
        if (problems.Count == 0)
            RaiseInfo(Loc.F("“{0}” is OK: all entries are intact.", file.Name.Display));
        else
            await RequireDialogs().ChooseAsync(Loc.T("Archive test"), string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} bad entries:"), problems.Count), problems);
    }

    // ---- connections (N01–N03) ----

    /// <summary>Ctrl+F: saved connections, a new one from a URL, GVfs mounts, active connections and the log.</summary>
    internal async Task ShowConnectionsAsync()
    {
        var profiles = Settings.LoadProfiles();
        var items = profiles.Select(p => p.ToString()).ToList();
        var pluginFileSystems = _pluginFileSystems.ToList();
        items.AddRange(pluginFileSystems.Select(f => Loc.T("Plugin: ") + f.Root.Root));
        items.Add(Loc.T("+ New connection (sftp://, ftp://, ftps:// address)…"));
        items.Add(Loc.T("+ GVfs mount (smb://, dav://, mtp://…)…"));
        items.Add(Loc.T("Active connections and mounts…"));
        items.Add(Loc.T("Connection log"));
        var choice = await RequireDialogs().ChooseAsync(Loc.T("Connections"), Loc.T("Connection:"), items);
        if (choice is not { } c)
            return;
        if (c < profiles.Count)
        {
            await ConnectAsync(profiles[c]);
            return;
        }
        if (c < profiles.Count + pluginFileSystems.Count)
        {
            await Active.NavigateAsync(pluginFileSystems[c - profiles.Count].Root);
            return;
        }
        switch (c - profiles.Count - pluginFileSystems.Count)
        {
            case 0:
                var url = await RequireDialogs().PromptAsync(Loc.T("New connection"), Loc.T("Address, e.g. sftp://user@host:22/path or ftps://host/"), "sftp://");
                if (string.IsNullOrWhiteSpace(url))
                    return;
                var profile = ParseProfile(url.Trim()) ?? throw new ArgumentException(Loc.F("Invalid address: {0}", url));
                await ConnectAsync(profile);
                if (!profiles.Any(p => p.Root == profile.Root))
                    Settings.SaveProfiles([.. profiles, profile]);
                break;
            case 1:
                await MountGvfsAsync();
                break;
            case 2:
                await ShowActiveConnectionsAsync();
                break;
            case 3:
                var log = Sftp.Log.Lines.Concat(Ftp.Log.Lines).Order(StringComparer.Ordinal).TakeLast(300).ToList();
                await RequireDialogs().ChooseAsync(Loc.T("Connection log"), log.Count == 0 ? Loc.T("No entries yet.") : Loc.T("Passwords are not written to the log."), log);
                break;
        }
    }

    /// <summary>"sftp://user@host:port/path", "ftp://host", "ftps://…" (explicit TLS), "ftpes://", "ftps-implicit://".</summary>
    public static RemoteProfile? ParseProfile(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
            return null;
        RemoteProtocol? protocol = uri.Scheme switch
        {
            "sftp" or "ssh" or "scp" => RemoteProtocol.Sftp,
            "ftp" => RemoteProtocol.Ftp,
            "ftps" or "ftpes" => RemoteProtocol.FtpsExplicit,
            "ftps-implicit" => RemoteProtocol.FtpsImplicit,
            _ => null,
        };
        if (protocol is not { } p)
            return null;
        var user = uri.UserInfo.Length > 0 ? Uri.UnescapeDataString(uri.UserInfo.Split(':')[0]) : p == RemoteProtocol.Sftp ? Environment.UserName : "anonymous";
        return new RemoteProfile
        {
            Name = uri.Host,
            Protocol = p,
            Host = uri.Host,
            Port = uri.IsDefaultPort ? 0 : uri.Port,
            User = user,
            InitialPath = Uri.UnescapeDataString(uri.AbsolutePath) is { Length: > 1 } path ? path : string.Empty,
        };
    }

    public async Task ConnectAsync(RemoteProfile profile)
    {
        Location start = profile.Protocol == RemoteProtocol.Sftp
            ? await Sftp.ConnectAsync(profile, CancellationToken.None)
            : await Ftp.ConnectAsync(profile, CancellationToken.None);
        await Active.NavigateAsync(start);
    }

    private async Task MountGvfsAsync()
    {
        var uri = await RequireDialogs().PromptAsync(Loc.T("GVfs mount"), Loc.T("Address (smb://host/share, davs://host/path, mtp://…):"), "smb://");
        if (string.IsNullOrWhiteSpace(uri))
            return;
        var (ok, message) = await Gvfs.MountAsync(uri.Trim(), async question =>
            question.Contains("assword", StringComparison.OrdinalIgnoreCase) || question.Contains("jelsz", StringComparison.OrdinalIgnoreCase)
                ? (await RequireDialogs().PasswordAsync("GVfs", question))?.Text
                : await RequireDialogs().PromptAsync("GVfs", question, string.Empty), CancellationToken.None);
        if (!ok)
        {
            RaiseNotice(message.Length > 0 ? message : Loc.T("Mount failed."));
            return;
        }
        var mounts = Gvfs.List();
        var mount = mounts.FirstOrDefault(m => uri.Trim().StartsWith(m.Uri, StringComparison.OrdinalIgnoreCase)) ?? mounts.LastOrDefault();
        if (mount != null)
            await Active.NavigateAsync(Location.LocalFromPath(mount.Path));
    }

    /// <summary>N03: the open connections and GVfs mounts; choosing one disconnects or unmounts it.</summary>
    private async Task ShowActiveConnectionsAsync()
    {
        var entries = new List<(string Text, Func<Task> Close)>();
        foreach (var p in Sftp.Connections)
            entries.Add(($"SFTP  {p.Root}", () => { Sftp.Disconnect(p.Root); return Task.CompletedTask; }));
        foreach (var p in Ftp.Connections)
            entries.Add(($"FTP   {p.Root}", () => { Ftp.Disconnect(p.Root); return Task.CompletedTask; }));
        foreach (var m in Gvfs.List())
            entries.Add(($"GVfs  {m.Uri}", async () =>
            {
                var (ok, message) = await Gvfs.UnmountAsync(m.Path, CancellationToken.None);
                if (!ok)
                    RaiseNotice(message);
            }));
        if (entries.Count == 0)
        {
            RaiseInfo(Loc.T("No open connections or mounts."));
            return;
        }
        if (await RequireDialogs().ChooseAsync(Loc.T("Active connections"), Loc.T("Disconnect / unmount:"), [.. entries.Select(e => e.Text)]) is not { } c)
            return;
        // panels inside it go home first, so nothing points at a closed connection
        foreach (var panel in new[] { Left, Right })
            if (panel.Location.Provider != ProviderId.Local && entries[c].Text.Contains(panel.Location.Root, StringComparison.Ordinal))
                await panel.NavigateAsync(Location.LocalFromPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        await entries[c].Close();
    }

    /// <summary>Asks for passwords and host keys through the dialogs; remembered passwords come from the secret store.</summary>
    private sealed class DialogConnectionPrompt(MainViewModel owner) : IConnectionPrompt
    {
        private readonly HashSet<string> _triedStore = [];

        public async Task<string?> SecretAsync(RemoteProfile profile, string prompt)
        {
            if (_triedStore.Add(profile.Root))
            {
                try
                {
                    if (await owner.Secrets.LookupAsync(profile) is { } stored)
                        return stored;
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or Tmds.DBus.Protocol.DBusExceptionBase)
                {
                    // no keyring: ask
                }
            }
            var tcs = new TaskCompletionSource<(string Text, bool Option)?>();
            owner._post(async () => tcs.TrySetResult(await owner.RequireDialogs().PasswordAsync(Loc.T("Password"), prompt, Loc.T("Save password to the keyring"))));
            var answer = await tcs.Task;
            if (answer is { Option: true } a)
            {
                try
                {
                    await owner.Secrets.StoreAsync(profile, a.Text);
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or Tmds.DBus.Protocol.DBusExceptionBase)
                {
                    owner._post(() => owner.RaiseNotice(Loc.T("Could not save the password to the keyring: ") + ex.Message));
                }
            }
            return answer?.Text;
        }

        public async Task<HostKeyDecision> UnknownHostAsync(RemoteProfile profile, string keyType, string fingerprint)
        {
            var tcs = new TaskCompletionSource<int?>();
            owner._post(async () => tcs.TrySetResult(await owner.RequireDialogs().ChooseAsync(Loc.T("Unknown host"),
                Loc.F("{0}:{1} is not known yet.\n{2}\n{3}\n\nVerify the fingerprint with the server’s administrator!", profile.Host, profile.EffectivePort, keyType, fingerprint),
                [Loc.T("Accept and remember"), Loc.T("Accept this time only"), Loc.T("Reject")], 2)));
            return await tcs.Task switch
            {
                0 => HostKeyDecision.AcceptAndSave,
                1 => HostKeyDecision.AcceptOnce,
                _ => HostKeyDecision.Reject,
            };
        }
    }

    // ---- synchronisation (S06) ----

    /// <summary>Ctrl+Shift+Y: the synchronisation window for the two panels.</summary>
    internal void ShowSync(string? profile = null)
    {
        var sync = new SyncViewModel(Providers, Operations, JobEngine, Jobs, Settings, _post, Left.Location, Right.Location);
        sync.Finished += () =>
        {
            _ = Left.Model.ReloadAsync();
            _ = Right.Model.ReloadAsync();
        };
        if (profile != null)
            sync.LoadProfile(profile);
        RequireWindows().ShowSync(sync);
    }
}
