using System.Text;

namespace RavenCommander.Core.Locations;

/// <summary>
/// A file name as the backend stores it. On Linux a valid name can be any byte sequence
/// without '/' and NUL, which is not necessarily valid UTF-8, so the identity of the name
/// is its raw bytes; <see cref="Display"/> is a lossy, display-only decoding.
/// </summary>
public readonly struct FileName : IEquatable<FileName>, IComparable<FileName>
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly byte[]? _bytes;

    private FileName(byte[] bytes, string display, bool isValidUtf8)
    {
        _bytes = bytes;
        Display = display;
        IsValidUtf8 = isValidUtf8;
    }

    public ReadOnlySpan<byte> Bytes => _bytes;
    public ReadOnlyMemory<byte> Memory => _bytes;
    public int Length => _bytes?.Length ?? 0;
    public bool IsEmpty => Length == 0;

    /// <summary>Text to show to the user; invalid UTF-8 bytes become U+FFFD.</summary>
    public string Display { get; }

    /// <summary>True when <see cref="Display"/> round-trips to the same bytes.</summary>
    public bool IsValidUtf8 { get; }

    public bool IsHiddenDotFile => Length > 0 && _bytes![0] == (byte)'.';

    public static FileName FromBytes(ReadOnlySpan<byte> bytes)
    {
        Validate(bytes);
        var copy = bytes.ToArray();
        return Create(copy);
    }

    public static FileName FromString(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var bytes = Encoding.UTF8.GetBytes(name);
        Validate(bytes);
        return new FileName(bytes, name, true);
    }

    private static FileName Create(byte[] bytes)
    {
        try
        {
            return new FileName(bytes, StrictUtf8.GetString(bytes), true);
        }
        catch (DecoderFallbackException)
        {
            return new FileName(bytes, Encoding.UTF8.GetString(bytes), false);
        }
    }

    private static void Validate(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            throw new ArgumentException("A file name cannot be empty.", nameof(bytes));
        if (bytes.IndexOfAny((byte)'/', (byte)0) >= 0)
            throw new ArgumentException("A file name cannot contain '/' or NUL.", nameof(bytes));
    }

    /// <summary>Extension (without the dot) in display form; empty for none or dot files like ".bashrc".</summary>
    public string Extension
    {
        get
        {
            var d = Display;
            var i = d.LastIndexOf('.');
            return i <= 0 || i == d.Length - 1 ? string.Empty : d[(i + 1)..];
        }
    }

    public bool Equals(FileName other) => Bytes.SequenceEqual(other.Bytes);
    public override bool Equals(object? obj) => obj is FileName other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(Bytes);
        return hash.ToHashCode();
    }

    public int CompareTo(FileName other) => Bytes.SequenceCompareTo(other.Bytes);
    public static bool operator ==(FileName left, FileName right) => left.Equals(right);
    public static bool operator !=(FileName left, FileName right) => !left.Equals(right);
    public override string ToString() => Display;
}
