using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HelixTool.Core.Acquisition;

namespace HelixTool.Core.Cache;

/// <summary>
/// Scrubs URL queries in persisted cache metadata (used when exporting snapshots, so cache entries
/// written before Helix link redaction never leave the machine with SAS tokens). Every query-bearing
/// URL is reduced to the validated SAS allowlist of <see cref="AcquisitionRedaction.RedactUrlWithQueryMarker"/>.
/// </summary>
internal static partial class CacheMetadataRedaction
{
    private static readonly string[] HelixUrlProperties = ["Link", "ConsoleOutputUri"];

    [GeneratedRegex(@"https?://[^\s""]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AbsoluteUrl();

    public static string Scrub(string cacheKey, string value)
    {
        var result = IsHelixListingKey(cacheKey) ? RedactHelixListing(value) : value;
        // Every query-bearing URL goes through the SAS allowlist sanitizer (not just ones with a literal
        // "sig="), so unknown or encoded token parameters never survive export.
        return AbsoluteUrl().Replace(result, m =>
        {
            var (url, rawLength) = DecodeJsonUrl(m.Value);
            var suffix = m.Value[rawLength..];
            if (url.IndexOfAny(['?', '#']) < 0)
            {
                if (suffix.Length == 0)
                    return m.Value;

                var decodedSuffix = DecodeJsonText(suffix);
                decodedSuffix = RedactQueryTail(decodedSuffix, out var ambiguousQuery);
                if (ambiguousQuery)
                    return string.Concat("REDACTED", JsonEncodedText.Encode(decodedSuffix).ToString());
                return string.Concat(JsonEncodedText.Encode(url).ToString(), JsonEncodedText.Encode(decodedSuffix).ToString());
            }
            var redacted = AcquisitionRedaction.RedactUrlWithQueryMarker(url);
            if (suffix.Length > 0)
            {
                var decodedSuffix = DecodeJsonText(suffix);
                decodedSuffix = RedactQueryTail(decodedSuffix, out var ambiguousQuery);
                if (ambiguousQuery)
                    return string.Concat("REDACTED", JsonEncodedText.Encode(decodedSuffix).ToString());
                return string.Concat(
                    JsonEncodedText.Encode(redacted).ToString(),
                    JsonEncodedText.Encode(decodedSuffix).ToString());
            }

            return string.Equals(redacted, url, StringComparison.Ordinal)
                ? m.Value
                : JsonEncodedText.Encode(redacted).ToString();
        });
    }

    /// <summary>
    /// Decodes JSON string escapes (System.Text.Json writes '&amp;' as \u0026, '"' as \u0022, etc.) in a URL
    /// matched from raw JSON text, stopping only at whitespace/control boundaries. Apostrophes and
    /// angle brackets are valid URL characters and must not truncate the secret-bearing query.
    /// </summary>
    private static (string Url, int RawLength) DecodeJsonUrl(string raw)
    {
        var decoded = new System.Text.StringBuilder(raw.Length);
        var i = 0;
        while (i < raw.Length)
        {
            char c;
            var width = 1;
            if (raw[i] == '\\')
            {
                if (i + 5 < raw.Length && raw[i + 1] == 'u'
                    && int.TryParse(raw.AsSpan(i + 2, 4), System.Globalization.NumberStyles.HexNumber, null, out var code))
                {
                    c = (char)code;
                    width = 6;
                }
                else if (i + 1 < raw.Length)
                {
                    // \/ and \\ stay inside the URL; \" \n \t etc. decode to terminators below.
                    c = raw[i + 1] switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        'b' => '\b',
                        'f' => '\f',
                        var other => other,
                    };
                    width = 2;
                }
                else
                {
                    // Lone trailing backslash: it escapes the '"' that ended the regex match.
                    break;
                }
            }
            else
            {
                c = raw[i];
            }

            if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '"')
                break;
            decoded.Append(c);
            i += width;
        }

        return (decoded.ToString(), i);
    }

    private static string DecodeJsonText(string raw)
    {
        var decoded = new System.Text.StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 5 < raw.Length && raw[i + 1] == 'u'
                && int.TryParse(raw.AsSpan(i + 2, 4), System.Globalization.NumberStyles.HexNumber, null, out var code))
            {
                decoded.Append((char)code);
                i += 5;
            }
            else if (raw[i] == '\\' && i + 1 < raw.Length)
            {
                decoded.Append(raw[++i] switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    'b' => '\b',
                    'f' => '\f',
                    var other => other,
                });
            }
            else
            {
                decoded.Append(raw[i]);
            }
        }

        return decoded.ToString();
    }

    private static string RedactQueryTail(string text, out bool foundQueryOrFragment)
    {
        var query = text.IndexOfAny(['?', '#']);
        if (query < 0)
        {
            foundQueryOrFragment = false;
            return text;
        }

        var boundary = text.IndexOfAny([' ', '\t', '\r', '\n'], query);
        foundQueryOrFragment = true;
        return boundary < 0 ? string.Empty : text[boundary..];
    }

    private static bool IsHelixListingKey(string cacheKey)
        => cacheKey.StartsWith("job:", StringComparison.Ordinal)
            && (cacheKey.EndsWith(":files", StringComparison.Ordinal)
                || cacheKey.EndsWith(":workitems", StringComparison.Ordinal));

    private static string RedactHelixListing(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return json;
        }

        if (root is not JsonArray items)
            return json;

        var changed = false;
        foreach (var item in items.OfType<JsonObject>())
        {
            foreach (var property in HelixUrlProperties)
            {
                if (item[property] is JsonValue node && node.TryGetValue<string>(out var url))
                {
                    var redacted = AcquisitionRedaction.RedactUrlWithQueryMarker(url);
                    if (!string.Equals(redacted, url, StringComparison.Ordinal))
                    {
                        item[property] = redacted;
                        changed = true;
                    }
                }
            }
        }

        return changed ? root.ToJsonString() : json;
    }
}
