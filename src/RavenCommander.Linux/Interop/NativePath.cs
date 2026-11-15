using RavenCommander.Core.Locations;

namespace RavenCommander.Linux.Interop;

/// <summary>NUL-terminated raw path bytes for libc calls.</summary>
internal static class NativePath
{
    public static byte[] Of(Location location) => Terminate(location.ToPathBytes());

    public static byte[] Of(Location parent, FileName name)
    {
        var dir = parent.ToPathBytes();
        var needsSlash = dir.Length > 0 && dir[^1] != (byte)'/';
        var buffer = new byte[dir.Length + (needsSlash ? 1 : 0) + name.Length + 1];
        dir.CopyTo(buffer, 0);
        var pos = dir.Length;
        if (needsSlash)
            buffer[pos++] = (byte)'/';
        name.Bytes.CopyTo(buffer.AsSpan(pos));
        return buffer;
    }

    public static byte[] Terminate(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IndexOf((byte)0) >= 0)
            throw new ArgumentException("A path cannot contain NUL.");
        var buffer = new byte[bytes.Length + 1];
        bytes.CopyTo(buffer);
        return buffer;
    }

    public static string Display(Location parent, FileName name) => parent.Child(name).DisplayPath;
}
