using RavenCommander.Core.Localization;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using RavenCommander.Core;

namespace RavenCommander.Archives;

/// <summary>Settings of an archive made with the 7-Zip program.</summary>
public sealed record SevenZipOptions
{
    /// <summary>"7z" or "zip".</summary>
    public string Type { get; init; } = "7z";
    /// <summary>0 (store) … 9 (ultra).</summary>
    public int Level { get; init; } = 5;
    /// <summary>AES-256 encryption with this password (handed to 7z on its standard input, never on the command line).</summary>
    public string? Password { get; init; }
    /// <summary>7z only: the file names are encrypted too.</summary>
    public bool EncryptNames { get; init; } = true;
    /// <summary>Volume size in bytes (name.7z.001, .002 …); 0: one file.</summary>
    public long VolumeSize { get; init; }
}

/// <summary>
/// A02: archives the built-in writers cannot make – 7z, password-protected and multi-volume archives –
/// through the installed 7-Zip program (7z / 7zz / 7za). Only local files can be packed. The archive is
/// made in a temporary directory next to the target and moved in place at the end, so a failed or cancelled
/// run leaves nothing half-written; existing files are never replaced.
/// </summary>
[Requirement("A02")]
public static class SevenZipTool
{
    /// <summary>The 7-Zip program, or null when none is installed.</summary>
    public static string? Executable { get; set; } = Find();

    public static bool IsAvailable => Executable != null;

    private static string? Find() =>
        new[] { "7zz", "7z", "7za" }
            .SelectMany(n => (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':').Select(d => Path.Combine(d, n)))
            .FirstOrDefault(File.Exists);

    /// <summary>"700M", "100k", "4.7G", "123456" → bytes; null when invalid.</summary>
    public static long? ParseSize(string text)
    {
        text = text.Trim().Replace(',', '.');
        if (text.Length == 0)
            return null;
        var multiplier = char.ToUpperInvariant(text[^1]) switch { 'K' => 1L << 10, 'M' => 1L << 20, 'G' => 1L << 30, _ => 1L };
        if (multiplier != 1)
            text = text[..^1];
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 ? (long)(v * multiplier) : null;
    }

    /// <summary>
    /// Packs <paramref name="sources"/> (absolute local paths in one directory) into <paramref name="targetDirectory"/>/<paramref name="name"/>;
    /// returns the file names created (one, or the volumes).
    /// </summary>
    public static async Task<IReadOnlyList<string>> CreateAsync(IReadOnlyList<string> sources, string targetDirectory, string name, SevenZipOptions options,
        CancellationToken cancellationToken)
    {
        var exe = Executable ?? throw new NotSupportedException(Loc.T("The 7-Zip program (7z) is not installed."));
        if (sources.Count == 0)
            throw new ArgumentException(Loc.T("Nothing to pack."));
        var baseDir = Path.GetDirectoryName(sources[0])!;
        if (sources.Any(s => Path.GetDirectoryName(s) != baseDir))
            throw new ArgumentException(Loc.T("The items to pack must be in one directory."));
        if (name.Contains('/', StringComparison.Ordinal) || name is "." or "..")
            throw new ArgumentException(Loc.T("Invalid archive name."));
        if (File.Exists(Path.Combine(targetDirectory, name)) || File.Exists(Path.Combine(targetDirectory, name + ".001")))
            throw new IOException(Loc.F("Already exists: {0}", name));

        var temp = Path.Combine(targetDirectory, $".rc-7z-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}");
        Directory.CreateDirectory(temp);
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                WorkingDirectory = baseDir,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in new[] { "a", "-t" + options.Type, "-mx=" + Math.Clamp(options.Level, 0, 9).ToString(CultureInfo.InvariantCulture), "-snl", "-y", "-bso0", "-bsp0" })
                psi.ArgumentList.Add(a);
            if (options.Password is { Length: > 0 })
            {
                psi.ArgumentList.Add("-p"); // read from standard input
                if (options.Type == "7z" && options.EncryptNames)
                    psi.ArgumentList.Add("-mhe=on");
                if (options.Type == "zip")
                    psi.ArgumentList.Add("-mem=AES256");
            }
            if (options.VolumeSize > 0)
                psi.ArgumentList.Add("-v" + options.VolumeSize.ToString(CultureInfo.InvariantCulture) + "b");
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(Path.Combine(temp, name));
            foreach (var s in sources)
                psi.ArgumentList.Add(Path.GetFileName(s));

            using var process = Process.Start(psi) ?? throw new IOException(Loc.T("Cannot start 7z."));
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            if (options.Password is { Length: > 0 } password)
                await process.StandardInput.WriteLineAsync(password.AsMemory(), cancellationToken).ConfigureAwait(false);
            process.StandardInput.Close();
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }
            var error = (await stderr.ConfigureAwait(false)).Trim();
            await stdout.ConfigureAwait(false);
            if (process.ExitCode >= 2)
                throw new IOException(Loc.F("7z error ({0}): {1}", process.ExitCode, (error.Length > 0 ? error : Loc.T("unknown"))));

            var made = Directory.GetFiles(temp).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
            foreach (var file in made)
                if (File.Exists(Path.Combine(targetDirectory, file!)))
                    throw new IOException(Loc.F("Created in the meantime: {0}", file));
            foreach (var file in made)
                File.Move(Path.Combine(temp, file!), Path.Combine(targetDirectory, file!));
            return made!;
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
