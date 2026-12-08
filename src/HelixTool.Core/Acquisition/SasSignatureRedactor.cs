using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;

namespace HelixTool.Core.Acquisition;

/// <summary>
/// Targeted redaction of Azure SAS <c>sig</c> values in free-form log and issue text returned to
/// callers. Only the signature value is replaced with <see cref="Marker"/>; the rest of the URL and
/// every other query parameter stay intact, so non-secret links (for example AzDO
/// <c>_build/results?buildId=...</c>) remain useful. Structured URL fields use
/// <see cref="AcquisitionRedaction.RedactUrlWithQueryMarker"/> instead.
/// </summary>
/// <remarks>
/// Recognized separators (case-insensitive): <c>?sig=</c>, <c>&amp;sig=</c>, <c>&amp;amp;sig=</c>,
/// numeric HTML entities, JSON-escaped <c>\u0026sig=</c>, and percent-encoded forms such as
/// <c>%26sig%3D</c> / <c>%3Fsig%3D</c> (up to three levels of <c>%25</c> nesting). The value ends
/// at whitespace, <c>&amp;</c>, a quote, <c>&lt;</c>, <c>&gt;</c>, <c>\</c>, a closing bracket,
/// <c>|</c>, <c>,</c>, <c>;</c>, a backtick, <c>#</c>, or an encoded <c>%26</c>, so it never
/// consumes following text or a line break. Line structure is therefore always preserved.
/// </remarks>
public static partial class SasSignatureRedactor
{
    /// <summary>Replacement written in place of a signature value.</summary>
    public const string Marker = "REDACTED";

    /// <summary>
    /// Bytes of preceding content that <see cref="RedactChunk"/> callers should supply as leading
    /// context so a chunk that starts inside a signature (or splits its key) is still redacted.
    /// </summary>
    public const int ChunkContextBytes = 2048;

    // Each value character is matched by exactly one alternative and nothing follows the value
    // loop, so matching is linear in the input length (no catastrophic backtracking).
    [GeneratedRegex(
        """(?<prefix>(?:[?&]|&amp;|&\#0*38;|&\#x0*26;|\\u0026|\\u003f|%(?:25){0,3}(?:26|3f))sig(?:=|%(?:25){0,3}3d|\\u003d))(?<value>(?:[^\s&"'<>\\)\]}|,;`\#%]|%(?!(?:25){0,3}26))+)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SignatureRegex();

    /// <summary>
    /// Returns <paramref name="text"/> with every SAS <c>sig</c> value replaced by
    /// <see cref="Marker"/>. Returns the original instance when no signature token is present.
    /// </summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Redact(string? text)
    {
        if (string.IsNullOrEmpty(text) || !MayContainSignature(text))
            return text;

        return SignatureRegex().Replace(text, "${prefix}" + Marker);
    }

    /// <summary>
    /// Redacts one chunk of a larger text read in pieces. <paramref name="leadingContext"/> is the
    /// text immediately preceding <paramref name="chunk"/> (ideally at least
    /// <see cref="ChunkContextBytes"/> worth); it is used only for detection and is not returned.
    /// A signature value that starts inside the chunk is replaced by <see cref="Marker"/>; the part
    /// of a value that began before the chunk is removed, so consecutive redacted chunks
    /// concatenate to a single <c>sig=REDACTED</c>.
    /// </summary>
    public static string RedactChunk(string? leadingContext, string chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        if (string.IsNullOrEmpty(leadingContext))
            return Redact(chunk);
        if (chunk.Length == 0)
            return chunk;

        var combined = string.Concat(leadingContext, chunk);
        if (!MayContainSignature(combined))
            return chunk;

        var chunkStart = leadingContext.Length;
        StringBuilder? builder = null;
        var copied = chunkStart;
        for (var match = SignatureRegex().Match(combined); match.Success; match = match.NextMatch())
        {
            var value = match.Groups["value"];
            var valueEnd = value.Index + value.Length;
            if (valueEnd <= chunkStart)
                continue;

            builder ??= new StringBuilder(chunk.Length);
            var keepUntil = Math.Max(value.Index, chunkStart);
            builder.Append(combined, copied, keepUntil - copied);
            if (value.Index >= chunkStart)
                builder.Append(Marker);
            copied = valueEnd;
        }

        if (builder is null)
            return chunk;

        builder.Append(combined, copied, combined.Length - copied);
        return builder.ToString();
    }

    /// <summary>Cheap pre-check: false when the text cannot contain a recognizable signature key.</summary>
    internal static bool MayContainSignature(ReadOnlySpan<char> text)
        => text.Contains("sig", StringComparison.OrdinalIgnoreCase);
}
