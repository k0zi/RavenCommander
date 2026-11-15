using RavenCommander.Core;
using RavenCommander.Core.Locations;

namespace RavenCommander.Core.Tests;

public class LocationTests
{
    [Fact, Requirement("M0")]
    public void InvalidUtf8_name_keeps_raw_bytes_and_displays_replacement()
    {
        byte[] raw = [(byte)'a', 0xFF, (byte)'b'];
        var name = FileName.FromBytes(raw);
        Assert.False(name.IsValidUtf8);
        Assert.Equal("a�b", name.Display);
        Assert.Equal(raw, name.Bytes.ToArray());
        // two different invalid names that display the same are still different identities
        var other = FileName.FromBytes([(byte)'a', 0xFE, (byte)'b']);
        Assert.Equal(name.Display, other.Display);
        Assert.NotEqual(name, other);
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a\0b")]
    [InlineData("")]
    public void Name_rejects_separator_nul_and_empty(string text) =>
        Assert.Throws<ArgumentException>(() => FileName.FromString(text));

    [Theory]
    [InlineData("archive.tar.gz", "gz")]
    [InlineData(".bashrc", "")]
    [InlineData("noext", "")]
    [InlineData("trailing.", "")]
    public void Extension(string name, string ext) => Assert.Equal(ext, FileName.FromString(name).Extension);

    [Fact]
    public void Local_path_is_normalized()
    {
        var l = Location.LocalFromPath("/home//user/./docs/../music/");
        Assert.Equal("/home/user/music", l.DisplayPath);
        Assert.Equal(3, l.Segments.Length);
        Assert.Equal("/home/user/music"u8.ToArray(), l.ToPathBytes());
    }

    [Fact]
    public void Root_has_no_parent()
    {
        var root = Location.LocalFromPath("/");
        Assert.True(root.IsRoot);
        Assert.Null(root.Parent);
        Assert.Equal("/", root.DisplayPath);
        Assert.Equal("/"u8.ToArray(), root.ToPathBytes());
    }

    [Fact]
    public void Parent_child_and_equality()
    {
        var l = Location.LocalFromPath("/a/b");
        var child = l.Child(FileName.FromString("c"));
        Assert.Equal(Location.LocalFromPath("/a/b/c"), child);
        Assert.Equal(l, child.Parent);
        Assert.Equal(l.GetHashCode(), Location.LocalFromPath("/a/b").GetHashCode());
    }

    [Fact, Requirement("F01")]
    public void Descendant_check_detects_copy_into_itself()
    {
        var src = Location.LocalFromPath("/a/b");
        Assert.True(Location.LocalFromPath("/a/b/c/d").IsSameOrDescendantOf(src));
        Assert.True(src.IsSameOrDescendantOf(src));
        Assert.False(Location.LocalFromPath("/a/bc").IsSameOrDescendantOf(src));
        Assert.False(Location.LocalFromPath("/a").IsSameOrDescendantOf(src));
    }

    [Fact]
    public void Path_bytes_preserve_invalid_names()
    {
        var bad = FileName.FromBytes([0xC3, 0x28]);
        var l = Location.LocalFromPath("/tmp").Child(bad);
        Assert.Equal(new byte[] { (byte)'/', (byte)'t', (byte)'m', (byte)'p', (byte)'/', 0xC3, 0x28 }, l.ToPathBytes());
        Assert.Equal(l, Location.LocalFromPathBytes(l.ToPathBytes()));
    }
}
