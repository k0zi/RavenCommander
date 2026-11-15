using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using RavenCommander.Core;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Linux.FileSystem;
using RavenCommander.Network;

namespace RavenCommander.Linux.Tests;

/// <summary>Scripted answers for passwords and host keys; records what was asked.</summary>
internal sealed class ScriptedPrompt : IConnectionPrompt
{
    public Queue<string?> Secrets { get; } = new();
    public Queue<HostKeyDecision> HostDecisions { get; } = new();
    public List<string> Asked { get; } = [];

    public Task<string?> SecretAsync(RemoteProfile profile, string prompt)
    {
        Asked.Add("secret:" + prompt);
        return Task.FromResult(Secrets.Count > 0 ? Secrets.Dequeue() : null);
    }

    public Task<HostKeyDecision> UnknownHostAsync(RemoteProfile profile, string keyType, string fingerprint)
    {
        Asked.Add($"host:{keyType}:{fingerprint}");
        return Task.FromResult(HostDecisions.Count > 0 ? HostDecisions.Dequeue() : HostKeyDecision.Reject);
    }
}

/// <summary>A user-mode sshd on a free port (no root needed); null when sshd is not installed.</summary>
internal sealed class TestSshd : IDisposable
{
    private readonly Process _process;

    private TestSshd(string dir, int port, Process process)
    {
        Directory = dir;
        Port = port;
        _process = process;
    }

    public string Directory { get; }
    public int Port { get; }
    public string ClientKey => Path.Combine(Directory, "client_key");
    public string HostPublicKey => File.ReadAllText(Path.Combine(Directory, "host_key.pub"));

    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static void Run(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit();
    }

    public static TestSshd? Start(string dir)
    {
        if (!File.Exists("/usr/sbin/sshd") || !File.Exists("/usr/bin/ssh-keygen"))
            return null;
        System.IO.Directory.CreateDirectory(dir);
        Run("ssh-keygen", "-q", "-t", "ed25519", "-N", "", "-f", Path.Combine(dir, "host_key"));
        Run("ssh-keygen", "-q", "-t", "ed25519", "-N", "", "-f", Path.Combine(dir, "client_key"));
        File.Copy(Path.Combine(dir, "client_key.pub"), Path.Combine(dir, "authorized_keys"));
        File.SetUnixFileMode(Path.Combine(dir, "authorized_keys"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var port = FreePort();
        File.WriteAllText(Path.Combine(dir, "sshd_config"), $"""
            Port {port}
            ListenAddress 127.0.0.1
            HostKey {dir}/host_key
            PidFile {dir}/sshd.pid
            AuthorizedKeysFile {dir}/authorized_keys
            PasswordAuthentication no
            KbdInteractiveAuthentication no
            UsePAM no
            StrictModes no
            Subsystem sftp internal-sftp
            LogLevel ERROR
            """);
        var psi = new ProcessStartInfo("/usr/sbin/sshd") { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "-D", "-e", "-f", Path.Combine(dir, "sshd_config") })
            psi.ArgumentList.Add(a);
        var process = Process.Start(psi)!;
        for (var i = 0; i < 100; i++)
        {
            try
            {
                using var c = new TcpClient("127.0.0.1", port);
                return new TestSshd(dir, port, process);
            }
            catch (SocketException)
            {
                Thread.Sleep(50);
            }
        }
        process.Kill();
        return null;
    }

    public void Kill()
    {
        if (!_process.HasExited)
            _process.Kill(entireProcessTree: true);
        _process.WaitForExit();
    }

    public void Dispose()
    {
        Kill();
        _process.Dispose();
    }
}

public sealed class NetworkTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-net-").FullName;
    private readonly ProviderRegistry _providers = new();

    public NetworkTests() => _providers.Register(new LocalFileSystemProvider());

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string P(params string[] parts) => Path.Combine([_root, .. parts]);
    private static Location L(string path) => Location.LocalFromPath(path);
    private static FileName N(string name) => FileName.FromString(name);

    private async Task<OperationReport> Run(OperationPlan plan)
    {
        var (job, report) = new FileOperations(_providers).Enqueue(new JobEngine(), "t", plan);
        var r = await report.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        await job.Completion;
        return r;
    }

    private async Task<List<FileEntry>> List(IFileSystemProvider p, Location dir)
    {
        var all = new List<FileEntry>();
        await foreach (var b in p.ListAsync(dir, Ct))
            all.AddRange(b);
        return all;
    }

    [Fact, Requirement("N02")]
    public async Task Sftp_authenticates_with_ed25519_and_rsa_keys_of_the_ssh_agent()
    {
        using var sshd = TestSshd.Start(P("sshd"));
        if (sshd is null || !File.Exists("/usr/bin/ssh-agent") || !File.Exists("/usr/bin/ssh-add"))
        {
            Assert.Skip("sshd or ssh-agent is not available.");
            return;
        }
        var socket = P("agent.sock");
        using var agentProcess = Process.Start(new ProcessStartInfo("/usr/bin/ssh-agent", ["-D", "-a", socket]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        try
        {
            for (var i = 0; i < 100 && !File.Exists(socket); i++)
                await Task.Delay(50, Ct);
            foreach (var (type, file) in new[] { ("ed25519", "agent_ed"), ("rsa", "agent_rsa") })
            {
                using var keygen = Process.Start("/usr/bin/ssh-keygen", ["-q", "-t", type, "-N", "", "-C", file, "-f", P(file)])!;
                await keygen.WaitForExitAsync(Ct);
                var add = new ProcessStartInfo("/usr/bin/ssh-add", ["-q", P(file)]) { RedirectStandardError = true };
                add.Environment["SSH_AUTH_SOCK"] = socket;
                using var adder = Process.Start(add)!;
                await adder.WaitForExitAsync(Ct);
            }
            var agent = new SshAgent(socket);
            var identities = agent.ListIdentities();
            Assert.Equal(["agent_ed", "agent_rsa"], identities.Select(i => i.Comment).Order());
            Assert.Contains(identities, i => i.KeyType == "ssh-rsa");

            File.WriteAllText(P("known_hosts"), $"[127.0.0.1]:{sshd.Port} {sshd.HostPublicKey}");
            var profile = new RemoteProfile { Name = "agent", Host = "127.0.0.1", Port = sshd.Port, KeyFiles = [P("no-such-key")], InitialPath = _root };
            foreach (var file in new[] { "agent_rsa", "agent_ed" })
            {
                // only this key of the agent is authorized now
                File.Copy(P(file + ".pub"), Path.Combine(sshd.Directory, "authorized_keys"), overwrite: true);
                using var sftp = new SftpProvider(new KnownHosts(P("known_hosts")), new ScriptedPrompt()) { Agent = agent };
                var remote = await sftp.ConnectAsync(profile, Ct);
                Assert.Equal(_root, SftpProvider.PathOf(remote));
            }
            // without the agent there is nothing to log in with
            using (var noAgent = new SftpProvider(new KnownHosts(P("known_hosts")), new ScriptedPrompt()) { Agent = agent })
                await Assert.ThrowsAsync<FileSystemException>(() => noAgent.ConnectAsync(profile with { UseAgent = false }, Ct));
        }
        finally
        {
            agentProcess.Kill();
        }
    }

    [Fact, Requirement("N02")]
    public async Task Sftp_checks_host_keys_and_copies_both_ways()
    {
        using var sshd = TestSshd.Start(P("sshd"));
        if (sshd is null)
        {
            Assert.Skip("sshd is not available.");
            return;
        }
        var known = new KnownHosts(P("known_hosts"));
        var prompt = new ScriptedPrompt();
        using var sftp = new SftpProvider(known, prompt) { Agent = null }; // the developer's own agent stays out
        _providers.Register(sftp);
        var profile = new RemoteProfile { Name = "teszt", Host = "127.0.0.1", Port = sshd.Port, KeyFiles = [sshd.ClientKey], InitialPath = _root };

        // unknown key: rejected → no connection; then accepted and saved
        prompt.HostDecisions.Enqueue(HostKeyDecision.Reject);
        await Assert.ThrowsAsync<FileSystemException>(() => sftp.ConnectAsync(profile, Ct));
        prompt.HostDecisions.Enqueue(HostKeyDecision.AcceptAndSave);
        var remote = await sftp.ConnectAsync(profile, Ct);
        Assert.Contains($"[127.0.0.1]:{sshd.Port} ssh-ed25519", File.ReadAllText(P("known_hosts")), StringComparison.Ordinal);
        Assert.Equal(_root, SftpProvider.PathOf(remote));

        // P08: the listing is remembered; a change outside RavenCommander shows after Ctrl+R (Invalidate),
        // a change made through it at once
        Directory.CreateDirectory(P("cache"));
        var cacheDir = remote.Child(N("cache"));
        Assert.Empty(await List(sftp, cacheDir));
        File.WriteAllText(P("cache", "outside.txt"), "x");
        Assert.Empty(await List(sftp, cacheDir));
        sftp.Invalidate(cacheDir);
        Assert.Equal(["outside.txt"], (await List(sftp, cacheDir)).Select(e => e.Name.Display));
        await sftp.MkdirAsync(cacheDir, N("inside"), Ct);
        Assert.Equal(["inside", "outside.txt"], (await List(sftp, cacheDir)).Select(e => e.Name.Display).Order());

        // local → SFTP → local, with a directory tree and a link
        Directory.CreateDirectory(P("up", "sub"));
        File.WriteAllText(P("up", "a.txt"), "alpha");
        File.WriteAllBytes(P("up", "sub", "big.bin"), new byte[300_000]);
        File.CreateSymbolicLink(P("up", "lnk"), "a.txt");
        var remoteDir = remote.Child(N("remote"));
        await sftp.MkdirAsync(remote, N("remote"), Ct);
        Assert.Empty((await Run(OperationPlan.Copy([new FileRef(L(_root), N("up"))], remoteDir))).Failures);
        var listed = (await List(sftp, remoteDir.Child(N("up")))).ToDictionary(e => e.Name.Display);
        Assert.Equal(FileKind.SymbolicLink, listed["lnk"].Kind);
        Assert.Equal(FileKind.File, listed["lnk"].LinkTargetKind);
        Assert.Equal(5, listed["a.txt"].Size);
        Directory.CreateDirectory(P("down"));
        Assert.Empty((await Run(OperationPlan.Copy([new FileRef(remoteDir, N("up"))], L(P("down"))))).Failures);
        Assert.Equal("alpha", File.ReadAllText(P("down", "up", "a.txt")));
        Assert.Equal(300_000, new FileInfo(P("down", "up", "sub", "big.bin")).Length);

        // the second connection trusts the saved key without asking
        sftp.Disconnect(profile.Root);
        var asked = prompt.Asked.Count;
        await sftp.ConnectAsync(profile, Ct);
        Assert.Equal(asked, prompt.Asked.Count);

        // a changed host key is refused without asking
        File.WriteAllText(P("known_hosts"), $"[127.0.0.1]:{sshd.Port} ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOnI1zKTQzQyz8EfKzFw0b9FX1Y6xXl8zLyYbqo2yU5j\n");
        sftp.Disconnect(profile.Root);
        var refused = await Assert.ThrowsAsync<FileSystemException>(() => sftp.ConnectAsync(profile, Ct));
        Assert.Contains("does not match", refused.Message, StringComparison.Ordinal);
        Assert.Equal(asked, prompt.Asked.Count);
    }

    [Fact, Requirement("N02")]
    public async Task Interrupted_sftp_upload_leaves_only_an_identifiable_partial_file()
    {
        using var sshd = TestSshd.Start(P("sshd"));
        if (sshd is null)
        {
            Assert.Skip("sshd is not available.");
            return;
        }
        File.AppendAllText(P("known_hosts2"), $"[127.0.0.1]:{sshd.Port} {string.Join(' ', sshd.HostPublicKey.Split(' ').Take(2))}\n");
        using var sftp = new SftpProvider(new KnownHosts(P("known_hosts2")), new ScriptedPrompt()) { Agent = null };
        _providers.Register(sftp);
        var remote = await sftp.ConnectAsync(new RemoteProfile { Name = "t", Host = "127.0.0.1", Port = sshd.Port, KeyFiles = [sshd.ClientKey], InitialPath = _root }, Ct);
        Directory.CreateDirectory(P("target"));
        var session = await sftp.BeginWriteAsync(remote.Child(N("target")), N("file.bin"), WriteOptions.Default, Ct);
        await session.Stream.WriteAsync(new byte[100_000], Ct);
        await session.Stream.FlushAsync(Ct);
        sshd.Kill(); // the server dies in the middle of the transfer
        await Assert.ThrowsAnyAsync<Exception>(() => session.CommitAsync(Ct));
        await session.DisposeAsync();
        var left = Directory.GetFiles(P("target")).Select(Path.GetFileName).ToList();
        Assert.DoesNotContain("file.bin", left);
        Assert.All(left, f => Assert.Matches(@"^\.file\.bin\.rc-[0-9a-f]+\.tmp$", f!));
    }

    private static string? FtpPython()
    {
        foreach (var python in new[] { Environment.GetEnvironmentVariable("RC_FTP_PYTHON"), "python3" })
        {
            if (string.IsNullOrEmpty(python))
                continue;
            try
            {
                var psi = new ProcessStartInfo(python) { RedirectStandardError = true, RedirectStandardOutput = true };
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("import pyftpdlib");
                using var p = Process.Start(psi)!;
                p.WaitForExit();
                if (p.ExitCode == 0)
                    return python;
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }
        return null;
    }

    private static Process StartFtp(string python, string root, int port, string? cert)
    {
        var script = Path.Combine(AppContext.BaseDirectory, "fixtures", "ftp_server.py");
        var psi = new ProcessStartInfo(python) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { script, root, port.ToString(System.Globalization.CultureInfo.InvariantCulture), "tester", "s3cret!" })
            psi.ArgumentList.Add(a);
        if (cert != null)
            psi.ArgumentList.Add(cert);
        var p = Process.Start(psi)!;
        Assert.Equal("ready", p.StandardOutput.ReadLine());
        return p;
    }

    [Theory, Requirement("N01")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Ftp_and_ftps_copy_with_masked_log(bool tls, bool active = false)
    {
        var python = FtpPython();
        if (python is null)
        {
            Assert.Skip("pyftpdlib is not available (set RC_FTP_PYTHON to a Python with pyftpdlib).");
            return;
        }
        string? cert = null;
        if (tls)
        {
            cert = P("cert.pem");
            var psi = new ProcessStartInfo("openssl") { RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in new[] { "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", cert, "-out", cert, "-days", "1", "-subj", "/CN=127.0.0.1" })
                psi.ArgumentList.Add(a);
            using var openssl = Process.Start(psi)!;
            await openssl.WaitForExitAsync(Ct);
        }
        Directory.CreateDirectory(P("ftproot"));
        var port = TestSshd.FreePort();
        using var server = StartFtp(python, P("ftproot"), port, cert);
        try
        {
            var prompt = new ScriptedPrompt();
            prompt.Secrets.Enqueue("s3cret!");
            if (tls)
                prompt.HostDecisions.Enqueue(HostKeyDecision.AcceptAndSave);
            using var ftp = new FtpProvider(prompt, P("trusted-certs"));
            _providers.Register(ftp);
            var profile = new RemoteProfile
            {
                Name = "ftp",
                Protocol = tls ? RemoteProtocol.FtpsExplicit : RemoteProtocol.Ftp,
                Host = "127.0.0.1",
                Port = port,
                User = "tester",
                Passive = !active,
            };
            var remote = await ftp.ConnectAsync(profile, Ct);
            Directory.CreateDirectory(P("up", "dir"));
            File.WriteAllText(P("up", "dir", "x.txt"), "xyz");
            File.WriteAllText(P("up", "y.txt"), "yy");
            Assert.Empty((await Run(OperationPlan.Copy([new FileRef(L(_root), N("up"))], remote))).Failures);
            Assert.True(File.Exists(P("ftproot", "up", "dir", "x.txt")), string.Join("\n", Directory.GetFileSystemEntries(P("ftproot"), "*", SearchOption.AllDirectories)) + "\n" + string.Join("\n", ftp.Log.Lines.TakeLast(25)));
            Assert.Equal("xyz", File.ReadAllText(P("ftproot", "up", "dir", "x.txt")));
            Assert.Equal(["dir", "y.txt"], (await List(ftp, remote.Child(N("up")))).Select(e => e.Name.Display).Order());

            Directory.CreateDirectory(P("down"));
            Assert.Empty((await Run(OperationPlan.Copy([new FileRef(remote, N("up"))], L(P("down"))))).Failures);
            Assert.Equal("yy", File.ReadAllText(P("down", "up", "y.txt")));
            Assert.Empty((await Run(OperationPlan.Delete([new FileRef(remote, N("up"))], useTrash: false))).Failures);
            Assert.Empty(Directory.GetFileSystemEntries(P("ftproot")));

            Assert.DoesNotContain(ftp.Log.Lines, l => l.Contains("s3cret!", StringComparison.Ordinal));
            Assert.NotEmpty(ftp.Log.Lines);
            if (active) // the data connections were opened by the server towards us
                Assert.Contains(ftp.Log.Lines, l => l.Contains("EPRT", StringComparison.Ordinal) || l.Contains("PORT ", StringComparison.Ordinal));
            if (tls)
                Assert.Contains(prompt.Asked, a => a.StartsWith("host:TLS", StringComparison.Ordinal));
        }
        finally
        {
            server.Kill();
        }
    }

    [Fact, Requirement("N01")]
    public async Task Ftp_to_ftp_copy_goes_server_to_server()
    {
        var python = FtpPython();
        if (python is null)
        {
            Assert.Skip("pyftpdlib is not available (set RC_FTP_PYTHON to a Python with pyftpdlib).");
            return;
        }
        Directory.CreateDirectory(P("ftp1"));
        Directory.CreateDirectory(P("ftp2"));
        var data = new byte[200_000];
        new Random(3).NextBytes(data);
        File.WriteAllBytes(P("ftp1", "big.bin"), data);
        Directory.CreateDirectory(P("ftp1", "dir"));
        File.WriteAllText(P("ftp1", "dir", "a.txt"), "a");
        var port1 = TestSshd.FreePort();
        using var server1 = StartFtp(python, P("ftp1"), port1, null);
        var port2 = port1 + 50;
        using var server2 = StartFtp(python, P("ftp2"), port2, null);
        try
        {
            var prompt = new ScriptedPrompt();
            prompt.Secrets.Enqueue("s3cret!");
            prompt.Secrets.Enqueue("s3cret!");
            using var ftp = new FtpProvider(prompt, P("trusted-certs"));
            _providers.Register(ftp);
            RemoteProfile Profile(int port) => new() { Name = "f" + port, Protocol = RemoteProtocol.Ftp, Host = "127.0.0.1", Port = port, User = "tester" };
            var one = await ftp.ConnectAsync(Profile(port1), Ct);
            var two = await ftp.ConnectAsync(Profile(port2), Ct);
            Assert.True(ftp.CanCopyDirect(one, two));
            var report = await Run(OperationPlan.Copy([new FileRef(one, N("big.bin")), new FileRef(one, N("dir"))], two));
            Assert.Empty(report.Failures);
            Assert.Equal(data, File.ReadAllBytes(P("ftp2", "big.bin")));
            Assert.Equal("a", File.ReadAllText(P("ftp2", "dir", "a.txt")));
            Assert.Contains(ftp.Log.Lines, l => l.Contains("FXP: ", StringComparison.Ordinal) && l.Contains("big.bin", StringComparison.Ordinal));
            Assert.DoesNotContain(Directory.GetFiles(P("ftp2")), f => f.EndsWith(".tmp", StringComparison.Ordinal));

            // within one connection there is no second server: copied the ordinary way
            Assert.False(ftp.CanCopyDirect(one, one));
        }
        finally
        {
            server1.Kill();
            server2.Kill();
        }
    }

    [Fact, Requirement("P08")]
    public void Listing_cache_expires_skips_stale_reads_and_drops_subtrees()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var cache = new ListingCache { Now = () => now };
        var root = new Location(new ProviderId("ftp"), "ftp://u@h:21", [N("a")]);
        var sub = root.Child(N("b"));
        FileEntry[] one = [new FileEntry { Name = N("x"), Kind = FileKind.File }];
        cache.Put(root, cache.Version(root), one);
        cache.Put(sub, cache.Version(sub), one);
        Assert.True(cache.TryGet(root, out var got));
        Assert.Same(one, got);

        // a change during the listing: the result is not stored
        var version = cache.Version(sub);
        cache.Invalidate(root); // also drops the subtree
        Assert.False(cache.TryGet(sub, out _));
        cache.Put(sub, version, one);
        Assert.False(cache.TryGet(sub, out _));
        cache.Put(sub, cache.Version(sub), one);
        Assert.True(cache.TryGet(sub, out _));

        now = now.AddMinutes(3); // expired
        Assert.False(cache.TryGet(sub, out _));
        cache.Put(root, cache.Version(root), one);
        cache.Clear("ftp://u@h:21");
        Assert.False(cache.TryGet(root, out _));
    }

    [Fact, Requirement("N02")]
    public void Known_hosts_reads_hashed_entries()
    {
        var key = new byte[] { 1, 2, 3, 4 };
        var salt = new byte[20];
        var hash = System.Security.Cryptography.HMACSHA1.HashData(salt, System.Text.Encoding.UTF8.GetBytes("[example.org]:2222"));
        File.WriteAllText(P("kh"), $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)} ssh-ed25519 {Convert.ToBase64String(key)}\nplain.org ssh-rsa {Convert.ToBase64String(key)}\n");
        var known = new KnownHosts(P("kh"));
        Assert.Equal(KnownHosts.Result.Match, known.Check("example.org", 2222, "ssh-ed25519", key));
        Assert.Equal(KnownHosts.Result.Mismatch, known.Check("example.org", 2222, "ssh-ed25519", [9]));
        Assert.Equal(KnownHosts.Result.Unknown, known.Check("example.org", 22, "ssh-ed25519", key));
        Assert.Equal(KnownHosts.Result.Match, known.Check("plain.org", 22, "ssh-rsa", key));
        var log = new ConnectionLog();
        log.AddSecret("hunter22");
        log.Write("> PASS hunter22");
        log.Write("user typed hunter22 somewhere");
        Assert.All(log.Lines, l => Assert.DoesNotContain("hunter22", l, StringComparison.Ordinal));
        Assert.Contains("PASS ***", log.Lines[0], StringComparison.Ordinal);
    }
}

public sealed class SecretStoreTests
{
    /// <summary>Writes to the desktop keyring (and removes the item again): opt-in with RC_TEST_KEYRING=1.</summary>
    [Fact, Requirement("N03")]
    public async Task Keyring_stores_finds_and_clears_a_password()
    {
        if (Environment.GetEnvironmentVariable("RC_TEST_KEYRING") != "1")
        {
            Assert.Skip("Writes to the desktop keyring: set RC_TEST_KEYRING=1 to run.");
            return;
        }
        using var store = new SecretServiceStore("ravencommander-test");
        var profile = new RemoteProfile { Name = "t", Host = $"test-{Guid.NewGuid():N}.invalid", User = "tester" };
        Assert.Null(await store.LookupAsync(profile));
        await store.StoreAsync(profile, "jelszó-123");
        Assert.Equal("jelszó-123", await store.LookupAsync(profile));
        await store.StoreAsync(profile, "új"); // replaces
        Assert.Equal("új", await store.LookupAsync(profile));
        await store.ClearAsync(profile);
        Assert.Null(await store.LookupAsync(profile));
    }

    [Fact, Requirement("N03")]
    public async Task Memory_store_keeps_passwords_for_the_run()
    {
        var store = new MemorySecretStore();
        var profile = new RemoteProfile { Name = "m", Host = "h" };
        await store.StoreAsync(profile, "x");
        Assert.Equal("x", await store.LookupAsync(profile));
        await store.ClearAsync(profile);
        Assert.Null(await store.LookupAsync(profile));
    }
}
