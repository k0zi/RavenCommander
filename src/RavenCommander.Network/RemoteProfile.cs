using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RavenCommander.Core;

namespace RavenCommander.Network;

public enum RemoteProtocol
{
    Sftp,
    Ftp,
    /// <summary>FTP with explicit TLS (AUTH TLS).</summary>
    FtpsExplicit,
    /// <summary>FTP over TLS from the start (port 990).</summary>
    FtpsImplicit,
}

public enum ProxyKind
{
    None,
    Http,
    Socks5,
}

/// <summary>N01/N02: a saved connection. Passwords are never part of it (they live in the secret store or memory).</summary>
public sealed record RemoteProfile
{
    public required string Name { get; init; }
    public RemoteProtocol Protocol { get; init; } = RemoteProtocol.Sftp;
    public required string Host { get; init; }
    public int Port { get; init; }
    public string User { get; init; } = Environment.UserName;
    /// <summary>SFTP: private key files to try (empty: the usual ~/.ssh/id_* files).</summary>
    public List<string> KeyFiles { get; init; } = [];
    /// <summary>FTP: copies between two FTP servers go server to server (FXP) when both allow it.</summary>
    public bool AllowFxp { get; init; } = true;
    /// <summary>SFTP: try the keys of the running ssh-agent first ($SSH_AUTH_SOCK).</summary>
    public bool UseAgent { get; init; } = true;
    /// <summary>FTP: passive data connections (active when false).</summary>
    public bool Passive { get; init; } = true;
    /// <summary>Encoding of remote names ("utf-8", "iso-8859-2", …).</summary>
    public string Encoding { get; init; } = "utf-8";
    public ProxyKind Proxy { get; init; }
    public string? ProxyHost { get; init; }
    public int ProxyPort { get; init; }
    /// <summary>Remote directory to open (empty: the login directory).</summary>
    public string InitialPath { get; init; } = string.Empty;

    public int EffectivePort => Port > 0 ? Port : Protocol switch
    {
        RemoteProtocol.Sftp => 22,
        RemoteProtocol.FtpsImplicit => 990,
        _ => 21,
    };

    public string Scheme => Protocol == RemoteProtocol.Sftp ? "sftp" : Protocol == RemoteProtocol.Ftp ? "ftp" : "ftps";

    /// <summary>The root of the profile's locations, e.g. "sftp://me@host:22".</summary>
    public string Root => string.Create(CultureInfo.InvariantCulture, $"{Scheme}://{User}@{Host}:{EffectivePort}");

    public override string ToString() => $"{Name} ({Root})";
}

public enum HostKeyDecision
{
    Reject,
    AcceptOnce,
    AcceptAndSave,
}

/// <summary>What a connection asks the user: passwords, passphrases and unknown host keys or certificates.</summary>
public interface IConnectionPrompt
{
    /// <summary>A password (or key passphrase, or keyboard-interactive answer); null cancels the connection.</summary>
    Task<string?> SecretAsync(RemoteProfile profile, string prompt);

    /// <summary>An unknown host key (SSH) or untrusted certificate (FTPS): its fingerprint.</summary>
    Task<HostKeyDecision> UnknownHostAsync(RemoteProfile profile, string keyType, string fingerprint);
}

/// <summary>
/// N01: the connection log. Secrets never reach it: password-like protocol lines are masked
/// ("PASS ***"), and messages pass through <see cref="Mask"/>.
/// </summary>
[Requirement("N01")]
public sealed class ConnectionLog
{
    private readonly List<string> _lines = [];
    private readonly HashSet<string> _secrets = [];

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
                return [.. _lines];
        }
    }

    public event Action<string>? LineAdded;

    /// <summary>A value that must never appear in the log (e.g. the password just used).</summary>
    public void AddSecret(string secret)
    {
        if (secret.Length >= 3)
            lock (_lines)
                _secrets.Add(secret);
    }

    public string Mask(string message)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(message, @"(?im)^(\s*>?\s*(PASS|ACCT)\s+).*$", "$1***");
        lock (_lines)
            foreach (var s in _secrets)
                text = text.Replace(s, "***", StringComparison.Ordinal);
        return text;
    }

    public void Write(string message)
    {
        var line = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:HH:mm:ss} {Mask(message.TrimEnd())}");
        lock (_lines)
        {
            _lines.Add(line);
            if (_lines.Count > 2000)
                _lines.RemoveRange(0, 500);
        }
        LineAdded?.Invoke(line);
    }
}

/// <summary>
/// N02: OpenSSH known_hosts: plain and hashed ("|1|salt|hash") host names, "[host]:port" for other ports.
/// An unknown host is asked about; a changed key is refused (possible man-in-the-middle).
/// </summary>
[Requirement("N02")]
public sealed class KnownHosts(string path)
{
    public string Path { get; } = path;

    public static string DefaultPath() =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "known_hosts");

    public static string HostPattern(string host, int port) => port == 22 ? host : $"[{host}]:{port}";

    public enum Result
    {
        Unknown,
        Match,
        Mismatch,
    }

    /// <summary>Compares a host's key (type like "ssh-ed25519", raw key blob) with the file.</summary>
    public Result Check(string host, int port, string keyType, byte[] key)
    {
        if (!File.Exists(Path))
            return Result.Unknown;
        var pattern = HostPattern(host, port);
        var found = false;
        foreach (var raw in File.ReadLines(Path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('@'))
                continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || !HostsMatch(parts[0], pattern))
                continue;
            if (parts[1] != keyType)
            {
                found = true;
                continue;
            }
            byte[] stored;
            try
            {
                stored = Convert.FromBase64String(parts[2]);
            }
            catch (FormatException)
            {
                continue;
            }
            if (stored.AsSpan().SequenceEqual(key))
                return Result.Match;
            return Result.Mismatch;
        }
        // another key type is known for the host: not a mismatch of this one, but not trusted either
        return found ? Result.Unknown : Result.Unknown;
    }

    private static bool HostsMatch(string field, string pattern)
    {
        foreach (var entry in field.Split(','))
        {
            if (entry.StartsWith("|1|", StringComparison.Ordinal))
            {
                var bits = entry.Split('|');
                if (bits.Length < 4)
                    continue;
                try
                {
                    var salt = Convert.FromBase64String(bits[2]);
                    var hash = HMACSHA1.HashData(salt, Encoding.UTF8.GetBytes(pattern));
                    if (Convert.ToBase64String(hash) == bits[3])
                        return true;
                }
                catch (FormatException)
                {
                }
            }
            else if (entry == pattern)
            {
                return true;
            }
        }
        return false;
    }

    public void Add(string host, int port, string keyType, byte[] key)
    {
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.AppendAllText(Path, $"{HostPattern(host, port)} {keyType} {Convert.ToBase64String(key)}\n");
    }

    /// <summary>"SHA256:…" like ssh-keygen -l prints it.</summary>
    public static string Fingerprint(byte[] key) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(key)).TrimEnd('=');
}
