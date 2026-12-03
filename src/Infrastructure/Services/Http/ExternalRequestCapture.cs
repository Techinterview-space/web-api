using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Infrastructure.Services.Http;

public static partial class ExternalRequestCapture
{
    private const string Redacted = "[redacted]";

    private static readonly HashSet<string> NumericQueryFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "limit", "offset", "page", "per_page", "timeout",
    };

    public static string SanitizeUrl(Uri url)
    {
        if (url == null || !url.IsAbsoluteUri)
        {
            return "[unavailable URL]";
        }

        var path = url.GetLeftPart(UriPartial.Authority);
        if (url.UserInfo.Length > 0)
        {
            path = url.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
        }

        path = SanitizeString(path + url.AbsolutePath, Array.Empty<string>());
        if (url.Query.Length <= 1)
        {
            return path;
        }

        var query = url.Query[1..].Split('&', StringSplitOptions.RemoveEmptyEntries).Select(pair =>
        {
            var parts = pair.Split('=', 2);
            var key = QueryKey().IsMatch(parts[0]) ? parts[0] : Redacted;
            var value = parts.Length == 2 && NumericQueryFields.Contains(key) &&
                long.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out _) ? parts[1] : Redacted;
            return $"{key}={value}";
        });

        return $"{path}?{string.Join("&", query)}";
    }

    public static string SanitizeText(string text, string mediaType, string service, IReadOnlyCollection<string> secrets)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        if (mediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true ||
            text.AsSpan().TrimStart().StartsWith("{") || text.AsSpan().TrimStart().StartsWith("["))
        {
            try
            {
                return RedactJson(JsonNode.Parse(text), service, secrets)?.ToJsonString() ?? "null";
            }
            catch (JsonException)
            {
                return "[invalid JSON omitted]";
            }
        }

        if (string.Equals(mediaType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            return string.Join("&", text.Split('&').Select(pair =>
            {
                var key = pair.Split('=', 2)[0];
                return IsSensitive(Uri.UnescapeDataString(key.Replace('+', ' ')), service)
                    ? $"{key}={Redacted}"
                    : SanitizeString(pair, secrets);
            }));
        }

        if (mediaType?.Contains("xml", StringComparison.OrdinalIgnoreCase) == true || text.AsSpan().TrimStart().StartsWith("<"))
        {
            return SanitizeXml(text, service, secrets);
        }

        return SanitizeString(text, secrets);
    }

    public static string SanitizeString(string value, IReadOnlyCollection<string> secrets)
    {
        foreach (var secret in secrets)
        {
            if (string.IsNullOrEmpty(secret))
            {
                continue;
            }

            value = value.Replace(secret, Redacted, StringComparison.Ordinal);
            var escaped = Uri.EscapeDataString(secret);
            if (!string.Equals(escaped, secret, StringComparison.Ordinal))
            {
                value = value.Replace(escaped, Redacted, StringComparison.OrdinalIgnoreCase);
            }
        }

        value = TelegramToken().Replace(value, "$1" + Redacted);
        value = KnownToken().Replace(value, Redacted);
        value = InlineCredential().Replace(value, "$1" + Redacted);
        return SensitiveQuery().Replace(value, "$1" + Redacted);
    }

    private static string SanitizeXml(string text, string service, IReadOnlyCollection<string> secrets)
    {
        try
        {
            using var input = new StringReader(text);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { IgnoreComments = true, IgnoreProcessingInstructions = true });
            var xml = XDocument.Load(reader);
            foreach (var element in xml.Descendants().ToArray())
            {
                foreach (var attribute in element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration))
                {
                    attribute.Value = IsSensitive(attribute.Name.LocalName, service)
                        ? Redacted
                        : SanitizeString(attribute.Value, secrets);
                }

                if (IsSensitive(element.Name.LocalName, service))
                {
                    element.Value = Redacted;
                }
            }

            foreach (var node in xml.DescendantNodes().OfType<XText>())
            {
                node.Value = SanitizeString(node.Value, secrets);
            }

            return xml.ToString(SaveOptions.DisableFormatting);
        }
        catch (XmlException)
        {
            return "[invalid XML omitted]";
        }
    }

    private static JsonNode RedactJson(JsonNode node, string service, IReadOnlyCollection<string> secrets)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj.ToArray())
                {
                    var redacted = IsSensitive(key, service) ? JsonValue.Create(Redacted) : RedactJson(value, service, secrets);
                    if (!ReferenceEquals(redacted, value))
                    {
                        obj[key] = redacted;
                    }
                }

                return obj;
            case JsonArray array:
                for (var index = 0; index < array.Count; index++)
                {
                    var item = array[index];
                    var redacted = RedactJson(item, service, secrets);
                    if (!ReferenceEquals(redacted, item))
                    {
                        array[index] = redacted;
                    }
                }

                return array;
            case JsonValue literal when literal.TryGetValue<string>(out var text):
                return JsonValue.Create(SanitizeString(text, secrets));
            default:
                return node;
        }
    }

    private static bool IsSensitive(string key, string service)
    {
        var normalized = string.Concat(key.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        return normalized.EndsWith("token", StringComparison.Ordinal) ||
            normalized.EndsWith("secret", StringComparison.Ordinal) ||
            normalized.EndsWith("key", StringComparison.Ordinal) ||
            normalized.EndsWith("password", StringComparison.Ordinal) ||
            normalized.EndsWith("signature", StringComparison.Ordinal) ||
            normalized.EndsWith("credential", StringComparison.Ordinal) ||
            normalized is "authorization" or "cookie" or "setcookie" or "codeverifier" or
                "verificationcode" or "resetcode" or "clientassertion" ||
            (normalized == "code" && service.EndsWith(" OAuth", StringComparison.OrdinalIgnoreCase)) ||
            (service == "Resend" && normalized is "html" or "text" or "attachments");
    }

    [GeneratedRegex(@"^[-a-zA-Z0-9_.]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex QueryKey();

    [GeneratedRegex(@"(?i)(/bot)\d+(?::|%3A)[-a-z0-9_]+", RegexOptions.CultureInvariant)]
    private static partial Regex TelegramToken();

    [GeneratedRegex(@"(?:sk-(?:proj-|ant-)?[-a-zA-Z0-9_]{12,}|gh[pousr]_[a-zA-Z0-9_]{12,}|github_pat_[a-zA-Z0-9_]{12,}|re_[a-zA-Z0-9_]{12,}|ya29\.[-a-zA-Z0-9_]{12,}|eyJ[a-zA-Z0-9_-]+\.[a-zA-Z0-9_-]+\.[a-zA-Z0-9_-]+)", RegexOptions.CultureInvariant)]
    private static partial Regex KnownToken();

    [GeneratedRegex(@"(?i)(\b(?:Bearer|Basic)\s+)[a-z0-9_.~+/=-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex InlineCredential();

    [GeneratedRegex(@"(?i)([?&](?:access[_-]?token|refresh[_-]?token|id[_-]?token|token|code|api[_-]?key|client[_-]?secret|x-amz-signature|x-amz-credential|x-amz-security-token|signature)=)[^&#\s""\x27<>]+", RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveQuery();
}
