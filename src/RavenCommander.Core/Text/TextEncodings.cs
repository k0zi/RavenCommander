using System.Text;

namespace RavenCommander.Core.Text;

/// <summary>Text encodings by name, including the legacy code pages (ISO-8859-2, Windows-1250, CP852, ...).</summary>
public static class TextEncodings
{
    static TextEncodings() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>The encodings offered in viewers, editors and searches.</summary>
    public static IReadOnlyList<string> Common { get; } =
        ["utf-8", "utf-16", "utf-16BE", "iso-8859-1", "iso-8859-2", "windows-1250", "windows-1252", "ibm852", "koi8-r", "us-ascii"];

    /// <summary>Throws <see cref="ArgumentException"/> for an unknown name.</summary>
    public static Encoding Get(string name) =>
        name.Equals("utf-8", StringComparison.OrdinalIgnoreCase) ? new UTF8Encoding(false) : Encoding.GetEncoding(name);

    /// <summary>
    /// Guesses the encoding of the first bytes of a file: a byte order mark, otherwise UTF-8 when the
    /// bytes are valid UTF-8, otherwise <paramref name="fallback"/> (a single-byte code page).
    /// </summary>
    public static (Encoding Encoding, int BomLength) Detect(ReadOnlySpan<byte> head, string fallback = "windows-1250")
    {
        if (head.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            return (new UTF8Encoding(true), 3);
        if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
            return (new UnicodeEncoding(false, true), 2);
        if (head.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
            return (new UnicodeEncoding(true, true), 2);
        return (IsUtf8(head) ? new UTF8Encoding(false) : Get(fallback), 0);
    }

    /// <summary>Valid UTF-8, allowing a sequence cut off at the end of the sample.</summary>
    public static bool IsUtf8(ReadOnlySpan<byte> data)
    {
        var i = 0;
        while (i < data.Length)
        {
            var b = data[i];
            int extra = b < 0x80 ? 0 : (b & 0xE0) == 0xC0 ? 1 : (b & 0xF0) == 0xE0 ? 2 : (b & 0xF8) == 0xF0 ? 3 : -1;
            if (extra < 0 || (extra == 1 && b < 0xC2))
                return false;
            for (var k = 1; k <= extra; k++)
            {
                if (i + k >= data.Length)
                    return true; // cut off by the sample size
                if ((data[i + k] & 0xC0) != 0x80)
                    return false;
            }
            i += extra + 1;
        }
        return true;
    }
}
