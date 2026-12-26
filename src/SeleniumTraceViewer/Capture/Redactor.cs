using OpenQA.Selenium;
using SeleniumTraceViewer.Model;
using System.Text;
using System.Text.Json;

namespace SeleniumTraceViewer.Capture;

/// <summary>
/// Keeps secrets out of a trace (see <see cref="TraceOptions.RedactSecrets"/>):
/// <list type="bullet">
/// <item>values of sensitive elements in DOM snapshots (masked in the page script),</item>
/// <item>text typed into sensitive elements, in actions and the WebDriver log,</item>
/// <item>sensitive request and response headers, and cookie values,</item>
/// <item>every occurrence of a known secret: text typed into a sensitive element, and values
/// passed to <see cref="TraceOptions.Redact"/>. These are replaced in the final trace JSON,
/// so request bodies, console messages, page text and assertion messages are covered too.</item>
/// </list>
/// </summary>
internal sealed class Redactor
{
    public const string Mask = "[redacted]";

    /// <summary>
    /// Typed secrets shorter than this are masked where they were typed, but not replaced
    /// everywhere else: replacing "ab" in a whole trace would mangle it.
    /// </summary>
    public const int MinTypedSecretLength = 4;

    public static readonly Redactor None = new(enabled: false, [], [], []);

    private readonly HashSet<string> _headers;
    private readonly HashSet<string> _secrets = new(StringComparer.Ordinal);
    private string[]? _replacements; // cached, longest first

    public bool Enabled { get; }
    public bool HasSecrets { get { lock (_secrets) return _secrets.Count > 0; } }

    /// <summary>The CSS selector list for sensitive elements, or null when nothing is sensitive.</summary>
    public string? SensitiveSelector { get; }

    private Redactor(bool enabled, IEnumerable<string> selectors, IEnumerable<string> headers, IEnumerable<string> values)
    {
        Enabled = enabled;
        var list = selectors.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        SensitiveSelector = enabled && list.Count > 0 ? string.Join(", ", list) : null;
        _headers = new HashSet<string>(enabled ? headers : [], StringComparer.OrdinalIgnoreCase);
        foreach (var v in values)
            if (!string.IsNullOrEmpty(v)) _secrets.Add(v);
    }

    public Redactor(TraceOptions options)
        : this(options.RedactSecrets, options.SensitiveElements, options.SensitiveHeaders, options.RedactedValues) { }

    /// <summary>Whether the element matches <see cref="SensitiveSelector"/>. Costs one script call.</summary>
    public bool IsSensitive(IWebDriver driver, IWebElement element)
    {
        if (SensitiveSelector == null) return false;
        if (driver is not IJavaScriptExecutor js) return true;
        try
        {
            return js.ExecuteScript("/*trace:redact*/try { return arguments[0].matches(arguments[1]); } catch (e) { return true; }",
                element, SensitiveSelector) is not false;
        }
        catch { return true; }
    }

    /// <summary>Remembers text typed into a sensitive element, so it's removed everywhere.</summary>
    public void AddTypedSecret(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        // WebDriver key codes (Keys.Tab, Keys.Enter, ...) sit in the private use area: split on them.
        foreach (var part in text!.Split(KeyCodes, StringSplitOptions.RemoveEmptyEntries))
            if (part.Length >= MinTypedSecretLength) AddSecret(part);
    }

    private void AddSecret(string value)
    {
        lock (_secrets)
            if (_secrets.Add(value)) _replacements = null;
    }

    public bool IsSensitiveHeader(string name) => _headers.Contains(name);

    public void MaskHeaders(TraceNetworkEntry entry)
    {
        if (_headers.Count == 0) return;
        MaskAll(entry.RequestHeaders);
        MaskAll(entry.ResponseHeaders);

        void MaskAll(Dictionary<string, string> headers)
        {
            foreach (var name in headers.Keys.ToList())
                if (_headers.Contains(name)) headers[name] = Mask;
        }
    }

    /// <summary>Mask a single text value, including URL and embedded JSON representations.</summary>
    public string Scrub(string text)
    {
        string[] replacements;
        lock (_secrets)
        {
            if (_secrets.Count == 0) return text;
            replacements = _replacements ??= _secrets
                .SelectMany(UrlForms)
                .SelectMany(JsonForms)
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(s => s.Length)
                .ToArray();
        }
        foreach (var r in replacements)
            text = text.Replace(r, Mask);
        return text;
    }

    // Only rewrite string values. A password such as "true", "test" or "1234" must
    // never alter JSON syntax, property names, numeric values or trace references.
    public string ScrubJson(string json, bool dom = false)
    {
        if (!HasSecrets) return json;

        var bytes = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = 256 });
        using var output = new MemoryStream();
        int copied = 0;
        var skipValue = false;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                // The envelope, metadata and array items own these identifiers.
                // A deeper dictionary (e.g. request headers) can use any of the same keys.
                skipValue = !dom && reader.CurrentDepth <= 3 && reader.GetString() is
                    "schemaVersion" or "traceSchemaVersion" or "runId" or "traceId" or "pageId" or "frameId"
                    or "actionId" or "parentActionId" or "snapshotId" or "screenshotId"
                    or "beforeSnapshotId" or "inputSnapshotId" or "afterSnapshotId"
                    or "beforeScreenshotId" or "inputScreenshotId" or "afterScreenshotId"
                    or "requestId" or "messageId" or "commandId" or "attachmentId"
                    or "resourcePath" or "bodyPath" or "sha1" or "phase" or "status"
                    or "testOutcome" or "traceDetail" or "compactDomTree";
                continue;
            }

            if (!skipValue && reader.TokenType == JsonTokenType.String)
            {
                var value = reader.GetString()!;
                var safe = Scrub(value);
                if (safe != value)
                {
                    output.Write(bytes, copied, (int)reader.TokenStartIndex - copied);
                    var replacement = JsonSerializer.SerializeToUtf8Bytes(safe);
                    output.Write(replacement, 0, replacement.Length);
                    copied = (int)reader.BytesConsumed;
                }
            }
            // In a compact DOM array the first entry is the element name.
            skipValue = dom && reader.TokenType == JsonTokenType.StartArray;
        }
        if (copied == 0) return json;
        output.Write(bytes, copied, bytes.Length - copied);
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    // Apply the final secret set to response bodies too. The same files are used by
    // the archive writer and the HTML exporter. Never transcode opaque binary assets.
    public void ScrubResources(string directory)
    {
        if (!HasSecrets) return;
        foreach (var path in Directory.EnumerateFiles(directory, "body-*"))
        {
            if (Path.GetExtension(path) is not (".css" or ".svg")) continue;
            var text = File.ReadAllText(path);
            var safe = Scrub(text);
            if (safe != text) File.WriteAllText(path, safe, new UTF8Encoding(false));
        }
    }

    /// <summary>
    /// The value as written, and URL-encoded the ways it reaches a request: a form post
    /// ("pass word!" as "pass+word%21"), a query string or a path ("pass%20word%21").
    /// </summary>
    private static IEnumerable<string> UrlForms(string value)
    {
        yield return value;
        var form = FormEncode(value);
        yield return form;
        yield return LowerHex(form);
        // .NET Framework rejects strings longer than 32766 characters.
        if (value.Length > 32766) yield break;
        string data;
        try { data = Uri.EscapeDataString(value); }
        catch (UriFormatException) { yield break; }
        yield return data;
        yield return LowerHex(data);
    }

    /// <summary>application/x-www-form-urlencoded as browsers write it (WHATWG URL standard).</summary>
    private static string FormEncode(string value)
    {
        var sb = new System.Text.StringBuilder(value.Length * 2);
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '*' or '-' or '.' or '_') sb.Append(c);
            else if (c == ' ') sb.Append('+');
            else sb.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    private static string LowerHex(string encoded) =>
        System.Text.RegularExpressions.Regex.Replace(encoded, "%[0-9A-F]{2}", m => m.Value.ToLowerInvariant());

    /// <summary>How a value can appear inside a JSON string: as written by System.Text.Json or by the page's JSON.stringify.</summary>
    private static IEnumerable<string> JsonForms(string value)
    {
        yield return value;
        var escaped = JsonSerializer.Serialize(value);
        yield return escaped[1..^1];
        yield return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    private static readonly char[] KeyCodes = Enumerable.Range(0xE000, 0x100).Select(c => (char)c).ToArray();
}
