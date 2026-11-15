using System.Collections.Immutable;
using System.Text;

namespace RavenCommander.Core.Locations;

/// <summary>
/// A directory location: provider, provider-specific root (e.g. "/" or "sftp://host:22")
/// and the path below it as raw name segments. Equality is by provider, root and segment bytes.
/// </summary>
public sealed class Location : IEquatable<Location>
{
    public Location(ProviderId provider, string root, ImmutableArray<FileName> segments)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        Provider = provider;
        Root = root;
        Segments = segments.IsDefault ? [] : segments;
    }

    public ProviderId Provider { get; }
    public string Root { get; }
    public ImmutableArray<FileName> Segments { get; }

    public bool IsRoot => Segments.Length == 0;
    public FileName? Name => IsRoot ? null : Segments[^1];

    public Location? Parent => IsRoot ? null : new Location(Provider, Root, Segments.RemoveAt(Segments.Length - 1));
    public Location Child(FileName name) => new(Provider, Root, Segments.Add(name));

    /// <summary>True when this location is <paramref name="other"/> or lies below it.</summary>
    public bool IsSameOrDescendantOf(Location other)
    {
        if (Provider != other.Provider || Root != other.Root || Segments.Length < other.Segments.Length)
            return false;
        for (var i = 0; i < other.Segments.Length; i++)
            if (Segments[i] != other.Segments[i])
                return false;
        return true;
    }

    /// <summary>Display-only path text; never parse it back into an identity.</summary>
    public string DisplayPath
    {
        get
        {
            var sb = new StringBuilder(Root);
            for (var i = 0; i < Segments.Length; i++)
            {
                if (sb.Length > 0 && sb[^1] != '/')
                    sb.Append('/');
                sb.Append(Segments[i].Display);
            }
            return sb.ToString();
        }
    }

    /// <summary>Raw path bytes (root + segments joined by '/'), for byte-oriented backends.</summary>
    public byte[] ToPathBytes()
    {
        var root = Encoding.UTF8.GetBytes(Root);
        var len = root.Length;
        foreach (var s in Segments)
            len += s.Length + 1;
        var buffer = new byte[len];
        root.CopyTo(buffer, 0);
        var pos = root.Length;
        foreach (var s in Segments)
        {
            if (pos > 0 && buffer[pos - 1] != (byte)'/')
                buffer[pos++] = (byte)'/';
            s.Bytes.CopyTo(buffer.AsSpan(pos));
            pos += s.Length;
        }
        return buffer[..pos];
    }

    /// <summary>Creates a local location from an absolute path string (e.g. a command-line argument).</summary>
    public static Location LocalFromPath(string absolutePath)
    {
        if (!Path.IsPathRooted(absolutePath))
            throw new ArgumentException("The path must be absolute.", nameof(absolutePath));
        return LocalFromPathBytes(Encoding.UTF8.GetBytes(absolutePath));
    }

    public static Location LocalFromPathBytes(ReadOnlySpan<byte> path)
    {
        if (path.IsEmpty || path[0] != (byte)'/')
            throw new ArgumentException("The path must be absolute.", nameof(path));
        var segments = ImmutableArray.CreateBuilder<FileName>();
        foreach (var range in path.Split((byte)'/'))
        {
            var part = path[range];
            if (part.IsEmpty || part.SequenceEqual("."u8))
                continue;
            if (part.SequenceEqual(".."u8))
            {
                if (segments.Count > 0)
                    segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(FileName.FromBytes(part));
        }
        return new Location(ProviderId.Local, "/", segments.ToImmutable());
    }

    public bool Equals(Location? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return Provider == other.Provider && Root == other.Root && Segments.AsSpan().SequenceEqual(other.Segments.AsSpan());
    }

    public override bool Equals(object? obj) => Equals(obj as Location);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Provider);
        hash.Add(Root);
        foreach (var s in Segments)
            hash.Add(s);
        return hash.ToHashCode();
    }

    public static bool operator ==(Location? left, Location? right) => Equals(left, right);
    public static bool operator !=(Location? left, Location? right) => !Equals(left, right);
    public override string ToString() => $"{Provider}:{DisplayPath}";
}
