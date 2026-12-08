using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace HelixTool.Core.Acquisition;

/// <summary>Stable classification for provider evidence-acquisition failures.</summary>
[JsonConverter(typeof(AcquisitionErrorKindJsonConverter))]
public enum AcquisitionErrorKind
{
    NotFound,
    AccessDenied,
    RateLimited,
    Timeout,
    TransportError,
    InvalidResponse,
    NotInSnapshot,
}

/// <summary>Machine-readable acquisition failure details shared by CLI and MCP surfaces.</summary>
public sealed record AcquisitionError
{
    [JsonPropertyName("kind")]
    public required AcquisitionErrorKind Kind { get; init; }

    [JsonPropertyName("provider")]
    public required string Provider { get; init; }

    [JsonPropertyName("operation")]
    public required string Operation { get; init; }

    [JsonPropertyName("resource")]
    public IReadOnlyDictionary<string, object?> Resource { get; init; } =
        new Dictionary<string, object?>();

    [JsonPropertyName("httpStatus")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? HttpStatus { get; init; }

    [JsonPropertyName("retryAfterSeconds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RetryAfterSeconds { get; init; }

    [JsonPropertyName("source")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Source { get; init; }

    [JsonPropertyName("replayed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Replayed { get; init; }

    [JsonPropertyName("recordedAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? RecordedAt { get; init; }

    [JsonPropertyName("message")]
    public required string Message { get; init; }
}

/// <summary>Exception carrying a structured acquisition error.</summary>
public sealed class HlxAcquisitionException : Exception
{
    public HlxAcquisitionException(AcquisitionError error, Exception? inner = null)
        : base(AcquisitionRedaction.RedactSensitiveUrls(error.Message), inner)
    {
        Error = Sanitize(error);
    }

    public AcquisitionError Error { get; }

    private static AcquisitionError Sanitize(AcquisitionError error)
        => error with
        {
            Resource = AcquisitionRedaction.RedactResource(error.Resource),
            Message = AcquisitionRedaction.RedactSensitiveUrls(error.Message)
        };
}

/// <summary>Stable JSON envelope for CLI and MCP structured acquisition failures.</summary>
public sealed record AcquisitionErrorEnvelope(
    [property: JsonPropertyName("error")] AcquisitionError Error);

/// <summary>Stable JSON envelope for CLI hard failures.</summary>
public sealed record AcquisitionErrorCliEnvelope(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("error")] AcquisitionError Error);

public static class AcquisitionJsonOptions
{
    public static readonly JsonSerializerOptions Default = new()
    {
        Converters = { new AcquisitionErrorKindJsonConverter() }
    };
}

public sealed class AcquisitionErrorKindJsonConverter : JsonConverter<AcquisitionErrorKind>
{
    public override AcquisitionErrorKind Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        var value = reader.GetString();
        return value switch
        {
            "not_found" => AcquisitionErrorKind.NotFound,
            "access_denied" => AcquisitionErrorKind.AccessDenied,
            "rate_limited" => AcquisitionErrorKind.RateLimited,
            "timeout" => AcquisitionErrorKind.Timeout,
            "transport_error" => AcquisitionErrorKind.TransportError,
            "invalid_response" => AcquisitionErrorKind.InvalidResponse,
            "not_in_snapshot" => AcquisitionErrorKind.NotInSnapshot,
            _ => throw new JsonException($"Unknown acquisition error kind '{value}'.")
        };
    }

    public override void Write(
        Utf8JsonWriter writer,
        AcquisitionErrorKind value,
        JsonSerializerOptions options)
    {
        writer.WriteStringValue(value switch
        {
            AcquisitionErrorKind.NotFound => "not_found",
            AcquisitionErrorKind.AccessDenied => "access_denied",
            AcquisitionErrorKind.RateLimited => "rate_limited",
            AcquisitionErrorKind.Timeout => "timeout",
            AcquisitionErrorKind.TransportError => "transport_error",
            AcquisitionErrorKind.InvalidResponse => "invalid_response",
            AcquisitionErrorKind.NotInSnapshot => "not_in_snapshot",
            _ => throw new JsonException($"Unknown acquisition error kind '{value}'.")
        });
    }
}

internal static class AcquisitionErrorFactory
{
    public static AcquisitionError Create(
        AcquisitionErrorKind kind,
        string provider,
        string operation,
        IReadOnlyDictionary<string, object?> resource,
        string message,
        HttpStatusCode? httpStatus = null,
        int? retryAfterSeconds = null)
        => new()
        {
            Kind = kind,
            Provider = provider,
            Operation = operation,
            Resource = AcquisitionRedaction.RedactResource(resource),
            HttpStatus = httpStatus.HasValue ? (int)httpStatus.Value : null,
            RetryAfterSeconds = retryAfterSeconds,
            Message = AcquisitionRedaction.RedactSensitiveUrls(message),
        };

    public static AcquisitionErrorKind KindFromStatus(HttpStatusCode statusCode)
        => statusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AcquisitionErrorKind.AccessDenied,
            HttpStatusCode.NotFound or HttpStatusCode.NoContent => AcquisitionErrorKind.NotFound,
            HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => AcquisitionErrorKind.Timeout,
            (HttpStatusCode)429 => AcquisitionErrorKind.RateLimited,
            _ => AcquisitionErrorKind.TransportError,
        };

    public static string KindLabel(AcquisitionErrorKind kind)
        => kind switch
        {
            AcquisitionErrorKind.NotFound => "not found",
            AcquisitionErrorKind.AccessDenied => "access denied",
            AcquisitionErrorKind.RateLimited => "rate limited",
            AcquisitionErrorKind.Timeout => "timed out",
            AcquisitionErrorKind.TransportError => "transport error",
            AcquisitionErrorKind.InvalidResponse => "invalid response",
            AcquisitionErrorKind.NotInSnapshot => "not in snapshot",
            _ => kind.ToString()
        };
}

internal static class AcquisitionRedaction
{
    private static readonly Regex s_urlRegex = new(
        "https?://[^\\s\"]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static IReadOnlyDictionary<string, object?> RedactResource(IReadOnlyDictionary<string, object?> resource)
    {
        var redacted = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in resource)
            redacted[key] = RedactResourceValue(value);
        return redacted;
    }

    public static object? RedactResourceValue(object? value)
        => value is string text ? RedactSensitiveUrls(text) : value;

    public static string RedactSensitiveUrls(string value)
        => s_urlRegex.Replace(value, static match =>
        {
            var text = match.Value;
            var suffixStart = text.Length;
            while (suffixStart > 0 && IsTrailingPunctuation(text[suffixStart - 1]))
                suffixStart--;

            var candidate = text[..suffixStart];
            var suffix = text[suffixStart..];
            return TryRedactUrl(candidate, out var redacted)
                ? string.Concat(redacted, suffix)
                : string.Concat(RedactedMarker, suffix);
        });

    /// <summary>
    /// Strips userinfo and fragment and reduces the query to validated, non-secret SAS parameters
    /// (see <see cref="SanitizeSasQuery"/>), so the URL stays recognisable but unusable.
    /// </summary>
    public static string RedactUrlWithQueryMarker(string value)
    {
        if (TryRedactUrl(value, out var redacted, includeQueryMarker: true))
            return redacted;
        if (value.Contains("://", StringComparison.Ordinal)
            || value.StartsWith("http:", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
            return "REDACTED";

        var queryStart = value.IndexOf('?');
        var fragmentStart = value.IndexOf('#');
        if (fragmentStart >= 0 && (queryStart < 0 || fragmentStart < queryStart))
            return value[..fragmentStart];
        if (queryStart < 0)
            return value;
        var queryEnd = fragmentStart >= 0 ? fragmentStart : value.Length;
        return string.Concat(value[..queryStart], SanitizeSasQuery(value[(queryStart + 1)..queryEnd]));
    }

    private const string RedactedMarker = "REDACTED";

    // Azure SAS parameters that carry no secret and have a fixed, validated format: service version,
    // start/expiry times, resource type, permissions, allowed protocols, and account-SAS service /
    // resource-type flags. Everything else is dropped, including identity-bearing or free-form fields
    // (sip, si, skoid/sktid/skt/ske/sks/skv, saoid/suoid/scid, rsc*, ses, sdd) and any non-SAS parameter.
    private static readonly Dictionary<string, Regex> s_safeSasParameters = new(StringComparer.Ordinal)
    {
        ["sv"] = new(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.CultureInvariant),
        ["st"] = new(@"^\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?Z)?$", RegexOptions.CultureInvariant),
        ["se"] = new(@"^\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?Z)?$", RegexOptions.CultureInvariant),
        ["sr"] = new(@"^(b|bs|bv|c|d|f|s)$", RegexOptions.CultureInvariant),
        ["spr"] = new(@"^(https|https,http)$", RegexOptions.CultureInvariant),
        ["ss"] = new(@"^[bfqt]{1,4}$", RegexOptions.CultureInvariant),
        ["srt"] = new(@"^[sco]{1,3}$", RegexOptions.CultureInvariant),
    };

    /// <summary>
    /// Rebuilds a query string (without the leading '?') keeping only allowlisted, format-validated SAS
    /// parameters. <c>sig</c> becomes <c>sig=REDACTED</c>; if anything else was removed a trailing
    /// <c>REDACTED</c> segment is appended. Returns the new query including '?'.
    /// </summary>
    private static string SanitizeSasQuery(string rawQuery)
    {
        var kept = new List<string>();
        var dropped = false;
        foreach (var part in rawQuery.Split('&'))
        {
            if (part.Length == 0)
                continue;
            var eq = part.IndexOf('=');
            var key = SafeUnescape(eq >= 0 ? part[..eq] : part);
            var value = eq >= 0 ? SafeUnescape(part[(eq + 1)..]) : null;

            if (key == "sig")
                kept.Add("sig=" + RedactedMarker);
            else if (key is not null && value is not null
                && key == "sp" && IsValidSasPermissions(value))
                kept.Add(key + "=" + Uri.EscapeDataString(value));
            else if (key is not null && value is not null
                && s_safeSasParameters.TryGetValue(key, out var format) && format.IsMatch(value))
                kept.Add(key + "=" + Uri.EscapeDataString(value));
            else
                dropped = true;
        }

        if (dropped || kept.Count == 0)
            kept.Add(RedactedMarker);
        return "?" + string.Join('&', kept);
    }

    private static string? SafeUnescape(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    private static bool IsValidSasPermissions(string value)
        => value.Length is > 0 and <= 16
            && value.All(static c => "racwdxytmeopilu".IndexOf(c) >= 0)
            && value.Distinct().Count() == value.Length
            && s_sasPermissionOrders.Any(order => IsSubsequence(value, order));

    private static readonly string[] s_sasPermissionOrders =
    [
        "racwdxytmeopi", // Blob and Data Lake service SAS
        "rcwdla",        // File service SAS
        "raup",          // Queue service SAS
        "raud",          // Table service SAS
        "rwdlacup",      // Account SAS
    ];

    private static bool IsSubsequence(string value, string order)
    {
        var position = 0;
        foreach (var permission in value)
        {
            position = order.IndexOf(permission, position);
            if (position < 0)
                return false;
            position++;
        }

        return true;
    }

    private static bool TryRedactUrl(string value, out string redacted, bool includeQueryMarker = false)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            var queryStart = value.IndexOf('?');
            var fragmentStart = value.IndexOf('#');
            var hasQuery = queryStart >= 0 && (fragmentStart < 0 || queryStart < fragmentStart);
            if (!hasQuery && fragmentStart < 0 && string.IsNullOrEmpty(uri.UserInfo))
            {
                redacted = value;
                return true;
            }

            var builder = new UriBuilder(uri.Scheme, uri.Host, uri.IsDefaultPort ? -1 : uri.Port, uri.AbsolutePath)
            {
                UserName = string.Empty,
                Password = string.Empty,
                Query = string.Empty,
                Fragment = string.Empty
            };
            redacted = builder.Uri.GetLeftPart(UriPartial.Path);
            if (includeQueryMarker && hasQuery)
            {
                var queryEnd = fragmentStart > queryStart ? fragmentStart : value.Length;
                redacted = string.Concat(redacted, SanitizeSasQuery(value[(queryStart + 1)..queryEnd]));
            }
            return true;
        }

        redacted = value;
        return false;
    }

    private static bool IsTrailingPunctuation(char value)
        => value is '.' or ',' or ';' or ':' or ')' or ']' or '}' or '\'' or '<' or '>';
}
