using RavenCommander.Core.Localization;
using System.IO.Compression;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Xz;
using ZstdCompress = SharpCompress.Compressors.ZStandard.CompressionStream;
using ZstdDecompress = SharpCompress.Compressors.ZStandard.DecompressionStream;

namespace RavenCommander.Archives;

public enum ArchiveFormat
{
    Zip,
    Tar,
    TarGz,
    TarBz2,
    TarXz,
    TarZst,
    SevenZip,
    Rar,
    /// <summary>A single compressed file (name.gz, .bz2, .xz, .zst): one entry.</summary>
    Gz,
    Bz2,
    Xz,
    Zst,
}

/// <summary>A04/A01: what can be done with a format (the capability matrix).</summary>
public sealed record ArchiveFormatInfo(ArchiveFormat Format, string Name, IReadOnlyList<string> Extensions, bool CanWrite, bool CanModify, bool Password);

/// <summary>Archive formats by name, and the stream (de)compressors of the tar family.</summary>
[Requirement("A01")]
public static class ArchiveFormats
{
    public static IReadOnlyList<ArchiveFormatInfo> All { get; } =
    [
        new(ArchiveFormat.Zip, "ZIP", [".zip", ".jar", ".war", ".apk", ".epub", ".odt", ".docx", ".xlsx", ".cbz"], CanWrite: true, CanModify: true, Password: true),
        new(ArchiveFormat.TarGz, "tar.gz", [".tar.gz", ".tgz"], true, true, false),
        new(ArchiveFormat.TarBz2, "tar.bz2", [".tar.bz2", ".tbz2", ".tbz"], true, true, false),
        new(ArchiveFormat.TarXz, "tar.xz", [".tar.xz", ".txz"], false, false, false),
        new(ArchiveFormat.TarZst, "tar.zst", [".tar.zst", ".tzst"], true, true, false),
        new(ArchiveFormat.Tar, "tar", [".tar"], true, true, false),
        new(ArchiveFormat.SevenZip, "7z", [".7z"], false, false, true),
        new(ArchiveFormat.Rar, "RAR", [".rar", ".cbr"], false, false, true),
        new(ArchiveFormat.Gz, "gzip", [".gz"], false, false, false),
        new(ArchiveFormat.Bz2, "bzip2", [".bz2"], false, false, false),
        new(ArchiveFormat.Xz, "xz", [".xz"], false, false, false),
        new(ArchiveFormat.Zst, "zstd", [".zst"], false, false, false),
    ];

    public static ArchiveFormatInfo Info(ArchiveFormat format) => All.First(f => f.Format == format);

    /// <summary>The format of a file name (the longest matching extension wins: .tar.gz before .gz), or null.</summary>
    public static ArchiveFormat? Detect(FileName name) => Detect(name.Display);

    /// <summary>The first volume of a split archive ("a.7z.001", "a.zip.001"): the name without ".001", else null.</summary>
    public static string? FirstVolumeBase(string name) =>
        name.EndsWith(".001", StringComparison.Ordinal) && name.Length > 4 ? name[..^4] : null;

    public static ArchiveFormat? Detect(string name)
    {
        // split archives open from their first volume; the later ones (.002 …) are not archives by themselves
        if (FirstVolumeBase(name) is { } first)
            return Detect(first) is ArchiveFormat.SevenZip or ArchiveFormat.Zip or ArchiveFormat.Rar ? Detect(first) : null;
        var best = All.SelectMany(f => f.Extensions.Select(e => (f.Format, Extension: e)))
            .Where(x => name.EndsWith(x.Extension, StringComparison.OrdinalIgnoreCase) && name.Length > x.Extension.Length)
            .OrderByDescending(x => x.Extension.Length).FirstOrDefault();
        return best.Extension is null ? null : best.Format;
    }

    public static bool IsTarFamily(ArchiveFormat f) => f is ArchiveFormat.Tar or ArchiveFormat.TarGz or ArchiveFormat.TarBz2 or ArchiveFormat.TarXz or ArchiveFormat.TarZst;

    public static bool IsSingleFile(ArchiveFormat f) => f is ArchiveFormat.Gz or ArchiveFormat.Bz2 or ArchiveFormat.Xz or ArchiveFormat.Zst;

    /// <summary>A reading stream of the uncompressed data for compressed tars and single files (the input is not closed).</summary>
    public static Stream Decompress(Stream input, ArchiveFormat format) => format switch
    {
        ArchiveFormat.TarGz or ArchiveFormat.Gz => new GZipStream(input, CompressionMode.Decompress, leaveOpen: true),
        ArchiveFormat.TarBz2 or ArchiveFormat.Bz2 => BZip2Stream.Create(input, SharpCompress.Compressors.CompressionMode.Decompress, decompressConcatenated: true, leaveOpen: true, tolerateTruncatedStream: false),
        ArchiveFormat.TarXz or ArchiveFormat.Xz => new XZStream(input),
        ArchiveFormat.TarZst or ArchiveFormat.Zst => new ZstdDecompress(input, 1 << 16, checkEndOfStream: true, leaveOpen: true),
        _ => input,
    };

    /// <summary>A writing stream that compresses into <paramref name="output"/> for the tar family (disposing it finishes the data).</summary>
    public static Stream Compress(Stream output, ArchiveFormat format, CompressionLevel level) => format switch
    {
        ArchiveFormat.TarGz => new GZipStream(output, level, leaveOpen: true),
        ArchiveFormat.TarBz2 => BZip2Stream.Create(output, SharpCompress.Compressors.CompressionMode.Compress, decompressConcatenated: false, leaveOpen: true, tolerateTruncatedStream: false),
        ArchiveFormat.TarZst => new ZstdCompress(output, level switch { CompressionLevel.Fastest => 1, CompressionLevel.SmallestSize => 19, CompressionLevel.NoCompression => 1, _ => 3 }, 1 << 16, leaveOpen: true),
        ArchiveFormat.Tar => new NonClosingStream(output),
        _ => throw new NotSupportedException(Loc.F("This format is not writable: {0}", format)),
    };
}

/// <summary>Passes writes through and leaves the inner stream open on dispose.</summary>
internal sealed class NonClosingStream(Stream inner) : Stream
{
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
}
