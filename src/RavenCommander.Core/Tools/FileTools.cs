using RavenCommander.Core.Localization;
using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Tools;

/// <summary>CRC-32 (IEEE 802.3, the one of ZIP and TC's .crc files).</summary>
public sealed class Crc32
{
    private static readonly uint[] Table = BuildTable();
    private uint _crc = 0xFFFFFFFF;

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    public void Append(ReadOnlySpan<byte> data)
    {
        var crc = _crc;
        foreach (var b in data)
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        _crc = crc;
    }

    public uint Value => _crc ^ 0xFFFFFFFF;
}

public enum ChecksumAlgorithm
{
    Md5,
    Sha1,
    Sha256,
    Sha512,
}

public enum ChecksumStatus
{
    Ok,
    Mismatch,
    Missing,
}

public sealed record ChecksumResult(string Name, ChecksumStatus Status, string? Expected, string? Actual);

/// <summary>
/// F08: splitting and joining files (TC compatible: name.001, name.002… plus name.crc with the size and
/// CRC-32), checksum manifests in the sha256sum format, and UUE/XXE/Base64 (MIME) encoding.
/// </summary>
[Requirement("F08")]
public sealed class FileTools(ProviderRegistry providers)
{
    private const int Buffer = 1 << 20;

    // ---- split / merge ----

    /// <summary>Splits into parts of <paramref name="partSize"/> bytes in <paramref name="targetDirectory"/>; returns the part names.</summary>
    public async Task<IReadOnlyList<FileName>> SplitAsync(FileRef source, Location targetDirectory, long partSize,
        IProgress<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(partSize, 1);
        var dst = providers.Get(targetDirectory);
        var crc = new Crc32();
        var parts = new List<FileName>();
        long total = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(Buffer);
        try
        {
            var input = await providers.Get(source.Parent).OpenReadAsync(source.Parent, source.Name, cancellationToken).ConfigureAwait(false);
            await using (input.ConfigureAwait(false))
            {
                var eof = false;
                while (!eof)
                {
                    var name = FileName.FromString($"{source.Name.Display}.{parts.Count + 1:D3}");
                    long written = 0;
                    var session = await dst.BeginWriteAsync(targetDirectory, name, WriteOptions.Default, cancellationToken).ConfigureAwait(false);
                    await using (session.ConfigureAwait(false))
                    {
                        while (written < partSize)
                        {
                            var want = (int)Math.Min(Buffer, partSize - written);
                            var n = await input.ReadAsync(buffer.AsMemory(0, want), cancellationToken).ConfigureAwait(false);
                            if (n == 0)
                            {
                                eof = true;
                                break;
                            }
                            crc.Append(buffer.AsSpan(0, n));
                            await session.Stream.WriteAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                            written += n;
                            total += n;
                            progress?.Report(total);
                        }
                        if (written == 0 && parts.Count > 0)
                            break; // the size was an exact multiple: no empty last part
                        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
                    }
                    parts.Add(name);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        var info = string.Create(CultureInfo.InvariantCulture, $"filename={source.Name.Display}\r\nsize={total}\r\ncrc32={crc.Value:X8}\r\n");
        await WriteTextAsync(targetDirectory, FileName.FromString(source.Name.Display + ".crc"), info, cancellationToken).ConfigureAwait(false);
        return parts;
    }

    /// <summary>
    /// Joins name.001, name.002… (from the first part) into <paramref name="targetName"/> in
    /// <paramref name="targetDirectory"/>; checks size and CRC against name.crc when it exists.
    /// </summary>
    public async Task<(long Size, bool? CrcOk)> MergeAsync(FileRef firstPart, Location targetDirectory, FileName? targetName,
        IProgress<long>? progress, CancellationToken cancellationToken)
    {
        var display = firstPart.Name.Display;
        if (!display.EndsWith(".001", StringComparison.Ordinal))
            throw new ArgumentException(Loc.T("The first part’s name must end in .001."));
        var baseName = display[..^4];
        var src = providers.Get(firstPart.Parent);
        (string Name, long Size, uint Crc)? info = null;
        try
        {
            info = ParseCrcFile(await ReadTextAsync(firstPart.Parent, FileName.FromString(baseName + ".crc"), cancellationToken).ConfigureAwait(false));
        }
        catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound)
        {
        }
        var name = targetName ?? FileName.FromString(info?.Name ?? baseName);
        var crc = new Crc32();
        long total = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(Buffer);
        try
        {
            var session = await providers.Get(targetDirectory).BeginWriteAsync(targetDirectory, name, WriteOptions.Default, cancellationToken).ConfigureAwait(false);
            await using (session.ConfigureAwait(false))
            {
                for (var i = 1; ; i++)
                {
                    var part = FileName.FromString($"{baseName}.{i:D3}");
                    Stream input;
                    try
                    {
                        input = await src.OpenReadAsync(firstPart.Parent, part, cancellationToken).ConfigureAwait(false);
                    }
                    catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound && i > 1)
                    {
                        break;
                    }
                    await using (input.ConfigureAwait(false))
                    {
                        int n;
                        while ((n = await input.ReadAsync(buffer.AsMemory(0, Buffer), cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            crc.Append(buffer.AsSpan(0, n));
                            await session.Stream.WriteAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                            total += n;
                            progress?.Report(total);
                        }
                    }
                }
                if (info is { } expected && (expected.Size != total || expected.Crc != crc.Value))
                    throw new FileSystemException(FileSystemError.Io,
                        Loc.F("The combined file does not match the .crc data (size {0} / {1}, CRC {2:X8} / {3:X8}); missing or corrupt part?", total, expected.Size, crc.Value, expected.Crc));
                await session.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return (total, info is null ? null : true);
    }

    internal static (string Name, long Size, uint Crc)? ParseCrcFile(string text)
    {
        string? name = null;
        long? size = null;
        uint? crc = null;
        foreach (var line in text.Split('\n'))
        {
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq < 0)
                continue;
            var key = line[..eq].Trim().ToLowerInvariant();
            var value = line[(eq + 1)..].Trim();
            switch (key)
            {
                case "filename":
                    name = value;
                    break;
                case "size" when long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var s):
                    size = s;
                    break;
                case "crc32" when uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var c):
                    crc = c;
                    break;
            }
        }
        return name != null && size != null && crc != null ? (name, size.Value, crc.Value) : null;
    }

    // ---- checksums ----

    public static string Extension(ChecksumAlgorithm algorithm) => algorithm switch
    {
        ChecksumAlgorithm.Md5 => ".md5",
        ChecksumAlgorithm.Sha1 => ".sha1",
        ChecksumAlgorithm.Sha512 => ".sha512",
        _ => ".sha256",
    };

    public static ChecksumAlgorithm? AlgorithmOf(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".md5" => ChecksumAlgorithm.Md5,
        ".sha1" => ChecksumAlgorithm.Sha1,
        ".sha256" => ChecksumAlgorithm.Sha256,
        ".sha512" => ChecksumAlgorithm.Sha512,
        _ => null,
    };

    /// <summary>Guesses the algorithm of a manifest line by its hash length.</summary>
    private static ChecksumAlgorithm? AlgorithmOfLength(int hexLength) => hexLength switch
    {
        32 => ChecksumAlgorithm.Md5,
        40 => ChecksumAlgorithm.Sha1,
        64 => ChecksumAlgorithm.Sha256,
        128 => ChecksumAlgorithm.Sha512,
        _ => null,
    };

    public async Task<string> HashAsync(FileRef file, ChecksumAlgorithm algorithm, CancellationToken cancellationToken)
    {
        var stream = await providers.Get(file.Parent).OpenReadAsync(file.Parent, file.Name, cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var hash = algorithm switch
            {
                ChecksumAlgorithm.Md5 => await MD5.HashDataAsync(stream, cancellationToken).ConfigureAwait(false),
                ChecksumAlgorithm.Sha1 => await SHA1.HashDataAsync(stream, cancellationToken).ConfigureAwait(false),
                ChecksumAlgorithm.Sha512 => await SHA512.HashDataAsync(stream, cancellationToken).ConfigureAwait(false),
                _ => await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false),
            };
            return Convert.ToHexStringLower(hash);
        }
    }

    /// <summary>Writes a "hash  name" manifest (sha256sum format) of the files, named relative to the manifest's directory.</summary>
    public async Task CreateManifestAsync(IReadOnlyList<FileRef> files, ChecksumAlgorithm algorithm, Location directory, FileName manifest,
        IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        foreach (var f in files)
        {
            progress?.Report(f.DisplayPath);
            var hash = await HashAsync(f, algorithm, cancellationToken).ConfigureAwait(false);
            var path = f.AsLocation();
            var name = path.IsSameOrDescendantOf(directory)
                ? string.Join('/', path.Segments.Skip(directory.Segments.Length).Select(s => s.Display))
                : path.DisplayPath;
            sb.Append(hash).Append("  ").Append(name).Append('\n');
        }
        await WriteTextAsync(directory, manifest, sb.ToString(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks a manifest ("hash  name" or "hash *name"; BSD "SHA256 (name) = hash" too).</summary>
    public async Task<IReadOnlyList<ChecksumResult>> VerifyManifestAsync(FileRef manifest, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var text = await ReadTextAsync(manifest.Parent, manifest.Name, cancellationToken).ConfigureAwait(false);
        var byExtension = AlgorithmOf(manifest.Name.Display);
        var results = new List<ChecksumResult>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            string expected, name;
            ChecksumAlgorithm? algorithm;
            var bsd = System.Text.RegularExpressions.Regex.Match(line, @"^(MD5|SHA1|SHA256|SHA512) \((.+)\) = ([0-9a-fA-F]+)$");
            if (bsd.Success)
            {
                name = bsd.Groups[2].Value;
                expected = bsd.Groups[3].Value.ToLowerInvariant();
                algorithm = Enum.Parse<ChecksumAlgorithm>(bsd.Groups[1].Value, ignoreCase: true);
            }
            else
            {
                var space = line.IndexOf(' ', StringComparison.Ordinal);
                if (space <= 0)
                    continue;
                expected = line[..space].ToLowerInvariant();
                name = line[(space + 1)..].TrimStart(' ', '*');
                algorithm = byExtension ?? AlgorithmOfLength(expected.Length);
            }
            if (algorithm is null)
                continue;
            var target = name.StartsWith('/') ? Location.LocalFromPath(name) : Location.LocalFromPath(manifest.Parent.DisplayPath.TrimEnd('/') + "/" + name);
            progress?.Report(name);
            try
            {
                var actual = await HashAsync(new FileRef(target.Parent!, target.Name!.Value), algorithm.Value, cancellationToken).ConfigureAwait(false);
                results.Add(new ChecksumResult(name, actual == expected ? ChecksumStatus.Ok : ChecksumStatus.Mismatch, expected, actual));
            }
            catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound)
            {
                results.Add(new ChecksumResult(name, ChecksumStatus.Missing, expected, null));
            }
        }
        return results;
    }

    // ---- encodings ----

    private const string UuAlphabet = "`!\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_";
    private const string XxAlphabet = "+-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    /// <summary>UUE (or XXE with <paramref name="xx"/>) text of the data: "begin 644 name" … "end".</summary>
    public static string UuEncode(ReadOnlySpan<byte> data, string name, bool xx = false)
    {
        var alphabet = xx ? XxAlphabet : UuAlphabet;
        var sb = new StringBuilder();
        sb.Append("begin 644 ").Append(name).Append('\n');
        for (var i = 0; i < data.Length; i += 45)
        {
            var line = data.Slice(i, Math.Min(45, data.Length - i));
            sb.Append(alphabet[line.Length]);
            for (var k = 0; k < line.Length; k += 3)
            {
                int b0 = line[k], b1 = k + 1 < line.Length ? line[k + 1] : 0, b2 = k + 2 < line.Length ? line[k + 2] : 0;
                sb.Append(alphabet[b0 >> 2]).Append(alphabet[((b0 & 3) << 4) | (b1 >> 4)])
                  .Append(alphabet[((b1 & 15) << 2) | (b2 >> 6)]).Append(alphabet[b2 & 63]);
            }
            sb.Append('\n');
        }
        sb.Append(alphabet[0]).Append("\nend\n");
        return sb.ToString();
    }

    /// <summary>Decodes UUE or XXE text (the alphabet is recognised); returns the stored name and data.</summary>
    public static (string Name, byte[] Data) UuDecode(string text)
    {
        var lines = text.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
        var begin = Array.FindIndex(lines, l => l.StartsWith("begin ", StringComparison.Ordinal));
        if (begin < 0)
            throw new FormatException(Loc.T("No “begin” line: not UUE/XXE data."));
        var header = lines[begin].Split(' ', 3);
        var name = header.Length == 3 ? header[2] : "decoded";
        var body = lines.Skip(begin + 1).TakeWhile(l => l != "end").Where(l => l.Length > 0).ToList();
        // decided on the first data line: text between parts ("section 2/3") must not switch the alphabet
        var xx = body.Count > 0 && (body[0][0] == 'h' || body[0].Any(char.IsLower));
        var alphabet = xx ? XxAlphabet : UuAlphabet;
        int Value(char c) => xx ? alphabet.IndexOf(c, StringComparison.Ordinal) : c == '`' ? 0 : (c - ' ') & 63;
        var output = new List<byte>();
        foreach (var line in body)
        {
            var count = Value(line[0]);
            if (count <= 0)
                break;
            // text between the parts of a multi-part message ("section 2/3", headers) is not data
            if (count > 45 || line.Length < 1 + (count + 2) / 3 * 4 || line.Any(c => alphabet.IndexOf(c, StringComparison.Ordinal) < 0 && !(c is ' ' && !xx)))
                continue;
            var bytes = new List<byte>();
            for (var k = 1; k + 3 < line.Length + 1 && bytes.Count < count; k += 4)
            {
                int c0 = Value(line[k]), c1 = k + 1 < line.Length ? Value(line[k + 1]) : 0,
                    c2 = k + 2 < line.Length ? Value(line[k + 2]) : 0, c3 = k + 3 < line.Length ? Value(line[k + 3]) : 0;
                bytes.Add((byte)((c0 << 2) | (c1 >> 4)));
                bytes.Add((byte)(((c1 & 15) << 4) | (c2 >> 2)));
                bytes.Add((byte)(((c2 & 3) << 6) | c3));
            }
            output.AddRange(bytes.Take(count));
        }
        return (name, [.. output]);
    }

    /// <summary>
    /// F08: encoded text cut into parts of at most <paramref name="linesPerPart"/> lines (0: one part).
    /// The parts only make sense together; <see cref="PartNames"/> names them, decoding joins them again.
    /// </summary>
    public static IReadOnlyList<string> SplitEncoded(string text, int linesPerPart)
    {
        var lines = text.Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0)
            lines = lines[..^1];
        if (linesPerPart <= 0 || lines.Length <= linesPerPart)
            return [text];
        return [.. lines.Chunk(linesPerPart).Select(c => string.Join('\n', c) + "\n")];
    }

    /// <summary>
    /// File names of the parts: the first keeps the extension (name.uue), the rest change its tail to the
    /// part number (name.u02, name.u03 …, up to 999).
    /// </summary>
    public static string PartName(string fileName, string extension, int part) =>
        part <= 1 ? fileName + extension : fileName + extension[..2] + part.ToString(part < 100 ? "D2" : "D3", CultureInfo.InvariantCulture);

    /// <summary>The follow-up parts of an encoded first part (name.uue → name.u02, name.u03 … while they exist).</summary>
    public static IEnumerable<string> FollowUpParts(string firstPartName, Func<string, bool> exists)
    {
        var ext = Path.GetExtension(firstPartName);
        if (ext.Length != 4)
            yield break;
        var stem = firstPartName[..^ext.Length];
        for (var part = 2; part <= 999; part++)
        {
            var name = PartName(stem, ext, part);
            if (!exists(name))
                yield break;
            yield return name;
        }
    }

    /// <summary>MIME Base64 with 76-character lines.</summary>
    public static string Base64Encode(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data, Base64FormattingOptions.InsertLineBreaks).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";

    public static byte[] Base64Decode(string text) =>
        Convert.FromBase64String(new string([.. text.Where(c => !char.IsWhiteSpace(c))]));

    // ---- helpers ----

    private async Task<string> ReadTextAsync(Location dir, FileName name, CancellationToken ct)
    {
        var stream = await providers.Get(dir).OpenReadAsync(dir, name, ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task WriteBytesAsync(Location dir, FileName name, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var session = await providers.Get(dir).BeginWriteAsync(dir, name, WriteOptions.Default, ct).ConfigureAwait(false);
        await using (session.ConfigureAwait(false))
        {
            await session.Stream.WriteAsync(data, ct).ConfigureAwait(false);
            await session.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    private Task WriteTextAsync(Location dir, FileName name, string text, CancellationToken ct) =>
        WriteBytesAsync(dir, name, Encoding.UTF8.GetBytes(text), ct);

    public async Task<byte[]> ReadAllAsync(FileRef file, CancellationToken ct)
    {
        var stream = await providers.Get(file.Parent).OpenReadAsync(file.Parent, file.Name, ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, ct).ConfigureAwait(false);
            return memory.ToArray();
        }
    }
}
