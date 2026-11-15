using System.Text;

namespace RavenCommander.Core.Text;

public enum LineEnding
{
    Lf,
    CrLf,
    Cr,
}

/// <summary>How a text file is stored: encoding, byte order mark and line ending; kept when it is saved again.</summary>
public sealed record TextFormat(Encoding Encoding, bool Bom, LineEnding LineEnding)
{
    public string NewLine => LineEnding switch
    {
        LineEnding.CrLf => "\r\n",
        LineEnding.Cr => "\r",
        _ => "\n",
    };

    public string Describe() => $"{Encoding.WebName}{(Bom ? " + BOM" : string.Empty)}, {LineEnding switch { LineEnding.CrLf => "CRLF", LineEnding.Cr => "CR", _ => "LF" }}";
}

/// <summary>
/// V04: loading and saving text with its format preserved. Text in memory always uses "\n"; the original
/// line ending (the most frequent one) is restored on save.
/// </summary>
[Requirement("V04")]
public static class TextDocument
{
    public static (string Text, TextFormat Format) Decode(ReadOnlySpan<byte> data, string? encodingName = null)
    {
        Encoding encoding;
        var bom = 0;
        if (encodingName is null)
            (encoding, bom) = TextEncodings.Detect(data);
        else
        {
            encoding = TextEncodings.Get(encodingName);
            var preamble = encoding.GetPreamble();
            if (preamble.Length > 0 && data.StartsWith(preamble))
                bom = preamble.Length;
        }
        var raw = encoding.GetString(data[bom..]);
        var ending = DetectLineEnding(raw);
        var text = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (ending == LineEnding.Cr)
            text = text.Replace('\r', '\n');
        return (text, new TextFormat(encoding, bom > 0, ending));
    }

    public static byte[] Encode(string text, TextFormat format)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (format.LineEnding != LineEnding.Lf)
            normalized = normalized.Replace("\n", format.NewLine, StringComparison.Ordinal);
        var body = format.Encoding.GetBytes(normalized);
        if (!format.Bom)
            return body;
        var preamble = format.Encoding.GetPreamble();
        if (preamble.Length == 0)
            preamble = format.Encoding is UTF8Encoding ? [0xEF, 0xBB, 0xBF] : [];
        return [.. preamble, .. body];
    }

    /// <summary>The most frequent line ending; LF for text without line breaks.</summary>
    public static LineEnding DetectLineEnding(string text)
    {
        int crlf = 0, lf = 0, cr = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    crlf++;
                    i++;
                }
                else
                    cr++;
            }
            else if (text[i] == '\n')
                lf++;
        }
        return crlf > lf && crlf >= cr ? LineEnding.CrLf : cr > lf && cr > crlf ? LineEnding.Cr : LineEnding.Lf;
    }

    /// <summary>Characters of the text that the encoding cannot store (saving would lose them).</summary>
    public static bool CanEncode(string text, Encoding encoding)
    {
        var strict = Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        try
        {
            strict.GetByteCount(text);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }
}
