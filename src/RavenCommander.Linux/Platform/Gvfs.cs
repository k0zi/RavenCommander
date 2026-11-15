using RavenCommander.Core.Localization;
using System.Diagnostics;
using System.Text;
using RavenCommander.Core;

namespace RavenCommander.Linux.Platform;

/// <summary>A GVfs location mounted through FUSE (a local directory under $XDG_RUNTIME_DIR/gvfs).</summary>
public sealed record GvfsMount(string Name, string Path, string Uri);

/// <summary>
/// N03: SMB, WebDAV, MTP, Google Drive… through GVfs: "gio mount" mounts a URI (its questions are answered
/// through a callback), the FUSE directory makes it an ordinary local path, "gio mount -u" unmounts.
/// </summary>
[Requirement("N03")]
public static class Gvfs
{
    public static string DefaultDirectory()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        return System.IO.Path.Combine(string.IsNullOrEmpty(runtime) ? $"/run/user/{Environment.GetEnvironmentVariable("UID") ?? "1000"}" : runtime, "gvfs");
    }

    public static IReadOnlyList<GvfsMount> List(string? directory = null)
    {
        var dir = directory ?? DefaultDirectory();
        if (!Directory.Exists(dir))
            return [];
        try
        {
            return [.. Directory.GetDirectories(dir).Select(p => new GvfsMount(System.IO.Path.GetFileName(p), p, ToUri(System.IO.Path.GetFileName(p))))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return []; // the FUSE daemon is not running
        }
    }

    /// <summary>"smb-share:server=nas,share=media,user=me" → "smb://me@nas/media"; "sftp:host=h,port=2222,user=u" → "sftp://u@h:2222".</summary>
    public static string ToUri(string name)
    {
        var colon = name.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
            return name;
        var kind = name[..colon];
        var fields = name[(colon + 1)..].Split(',').Select(f => f.Split('=', 2)).Where(f => f.Length == 2)
            .ToDictionary(f => f[0], f => Uri.UnescapeDataString(f[1]));
        string F(string key) => fields.GetValueOrDefault(key) ?? string.Empty;
        var user = F("user").Length > 0 ? F("user") + "@" : string.Empty;
        var host = F("host").Length > 0 ? F("host") : F("server");
        var port = F("port").Length > 0 ? ":" + F("port") : string.Empty;
        return kind switch
        {
            "smb-share" => $"smb://{user}{host}/{F("share")}",
            "dav" or "davs" => $"{kind}://{user}{host}{port}{F("prefix")}",
            "mtp" => $"mtp://{F("host")}",
            _ => $"{kind}://{user}{host}{port}",
        };
    }

    /// <summary>
    /// Mounts a URI. gio asks for user, domain and password on its terminal: each question goes to
    /// <paramref name="answer"/> (null cancels). Returns false with gio's message on failure.
    /// </summary>
    public static async Task<(bool Ok, string Message)> MountAsync(string uri, Func<string, Task<string?>> answer, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo("gio")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("mount");
        psi.ArgumentList.Add(uri);
        using var process = Process.Start(psi) ?? throw new IOException(Loc.T("Cannot start gio."));
        var output = new StringBuilder();
        var pending = new StringBuilder();
        var buffer = new char[256];
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        int n;
        while ((n = await process.StandardOutput.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            pending.Append(buffer, 0, n);
            output.Append(buffer, 0, n);
            var text = pending.ToString();
            // a question ends with ": " and no line break follows it
            if (text.TrimEnd(' ').EndsWith(':') && !text.EndsWith('\n'))
            {
                var question = text[(text.LastIndexOf('\n') + 1)..].Trim();
                pending.Clear();
                var reply = await answer(question).ConfigureAwait(false);
                if (reply is null)
                {
                    process.Kill();
                    return (false, Loc.T("Cancelled."));
                }
                await process.StandardInput.WriteLineAsync(reply).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var message = (await errors.ConfigureAwait(false)).Trim();
        return (process.ExitCode == 0, message.Length > 0 ? message : output.ToString().Trim());
    }

    public static async Task<(bool Ok, string Message)> UnmountAsync(string uriOrPath, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo("gio") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add("mount");
        psi.ArgumentList.Add("-u");
        psi.ArgumentList.Add(uriOrPath);
        using var process = Process.Start(psi) ?? throw new IOException(Loc.T("Cannot start gio."));
        var errors = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return (process.ExitCode == 0, errors.Trim());
    }
}
