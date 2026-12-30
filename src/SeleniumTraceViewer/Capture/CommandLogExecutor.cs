using OpenQA.Selenium;
using SeleniumTraceViewer.Model;
using System.Collections;
using System.Reflection;
using System.Text.Json;

namespace SeleniumTraceViewer.Capture;

/// <summary>
/// Wraps the driver's <see cref="ICommandExecutor"/> so every WebDriver command — including
/// ones the trace wrappers don't model as actions (Text, GetDomProperty, Title, ...) — lands
/// in <see cref="TraceContext.Commands"/>.
/// </summary>
internal sealed class CommandLogExecutor : ICommandExecutor
{
    private const string ElementKey = "element-6066-11e4-a52e-4f735466cecf";
    private const int MaxPreview = 300;

    private static readonly FieldInfo? ExecutorField = typeof(WebDriver)
        .GetField("<CommandExecutor>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

    private readonly ICommandExecutor _inner;
    private readonly Dictionary<string, string> _elementLocators = new();

    public TraceContext Context { get; set; }

    private CommandLogExecutor(ICommandExecutor inner, TraceContext ctx)
    {
        _inner = inner;
        Context = ctx;
    }

    /// <summary>
    /// Installs the logger on a Selenium 4 <see cref="WebDriver"/>. Returns false when the
    /// driver type or Selenium version doesn't allow it; tracing still works without the log.
    /// </summary>
    public static bool TryAttach(IWebDriver driver, TraceContext ctx)
    {
        if (driver is not WebDriver webDriver || ExecutorField == null) return false;
        try
        {
            switch (ExecutorField.GetValue(webDriver))
            {
                case CommandLogExecutor existing:
                    existing.Context = ctx;
                    return true;
                case ICommandExecutor inner:
                    ExecutorField.SetValue(webDriver, new CommandLogExecutor(inner, ctx));
                    return true;
                default:
                    return false;
            }
        }
        catch { return false; }
    }

    /// <summary>Restores the driver's original executor, so later commands aren't recorded.</summary>
    public static void TryDetach(IWebDriver driver)
    {
        if (driver is not WebDriver webDriver || ExecutorField == null) return;
        try
        {
            if (ExecutorField.GetValue(webDriver) is CommandLogExecutor logger)
                ExecutorField.SetValue(webDriver, logger._inner);
        }
        catch { }
    }

    public bool TryAddCommand(string commandName, CommandInfo? info) => _inner.TryAddCommand(commandName, info);

    public Response Execute(Command commandToExecute)
    {
        var record = Begin(commandToExecute);
        try { return Complete(record, commandToExecute, _inner.Execute(commandToExecute)); }
        catch (Exception ex) { Fail(record, ex); throw; }
    }

    public async Task<Response> ExecuteAsync(Command commandToExecute)
    {
        var record = Begin(commandToExecute);
        try { return Complete(record, commandToExecute, await _inner.ExecuteAsync(commandToExecute).ConfigureAwait(false)); }
        catch (Exception ex) { Fail(record, ex); throw; }
    }

    private TraceCommand Begin(Command cmd)
    {
        if (TypesText(cmd) && Context.MaskTypedText == null && Context.Redactor.Enabled)
            Context.Redactor.AddTypedSecret(cmd.Parameters?.GetValueOrDefault("text") as string);
        return new TraceCommand
        {
            CommandId = Context.Ids.NextCommandId(),
            Name = cmd.Name,
            Title = Describe(cmd),
            Step = Context.IsInternal || Context.CurrentActionId != null ? null : Context.CurrentStep,
            Params = TracerScript(cmd.Parameters?.GetValueOrDefault("script") as string ?? "") != null ? null
                : MasksTypedText(cmd) ? Redactor.Mask
                : IsCookieCommand(cmd) && Context.Redactor.Enabled ? CookieNames(cmd.Parameters?.GetValueOrDefault("cookie"))
                // The wire representation contains a second, character-by-character copy.
                : cmd.Name == DriverCommand.SendKeysToElement ? Preview(cmd.Parameters?.GetValueOrDefault("text"))
                : Preview(cmd.Parameters),
            StartTime = Clock.MonotonicMs(),
            ActionId = Context.CurrentActionId,
            IsInternal = Context.IsInternal,
        };
    }

    private static bool TypesText(Command cmd)
        => cmd.Name == DriverCommand.SendKeysToElement || cmd.Name == DriverCommand.SetAlertValue;

    private bool MasksTypedText(Command cmd) =>
        (TypesText(cmd) && (Context.MaskTypedText ?? Context.Redactor.Enabled))
        || (cmd.Name == DriverCommand.Actions && (Context.Redactor.Enabled || Context.Redactor.HasSecrets));

    private static bool IsCookieCommand(Command cmd)
        => cmd.Name == DriverCommand.GetAllCookies || cmd.Name == DriverCommand.GetCookie || cmd.Name == DriverCommand.AddCookie;

    /// <summary>"cookies: session, theme (values redacted)" for a cookie or a list of cookies.</summary>
    private static string? CookieNames(object? value)
    {
        IEnumerable<object?> items = value is IEnumerable list and not IDictionary<string, object> and not string
            ? list.Cast<object?>()
            : new[] { value };
        var names = items.Select(c => c switch
        {
            IDictionary<string, object> d => d.TryGetValue("name", out var n) ? n?.ToString() : null,
            Cookie cookie => cookie.Name,
            _ => null,
        }).Where(n => n != null).ToList();
        return names.Count == 0 ? null : $"cookies: {string.Join(", ", names)} (values {Redactor.Mask})";
    }

    private Response Complete(TraceCommand record, Command cmd, Response response)
    {
        record.EndTime = Clock.MonotonicMs();
        if (response.Status == WebDriverResult.Success)
        {
            record.Status = TraceStatus.Passed;
            record.Result = IsCookieCommand(cmd) && Context.Redactor.Enabled
                ? CookieNames(response.Value)
                : DescribeResult(cmd, response.Value);
            RememberElements(cmd, response.Value);
            if (cmd.Name == DriverCommand.SwitchToWindow)
                Context.CurrentWindow = cmd.Parameters?.GetValueOrDefault("handle") as string;
        }
        else if (record.IsInternal && cmd.Name == DriverCommand.GetAlertText)
        {
            // The tracer looked for a dialog before a capture, and there was none.
            record.Status = TraceStatus.Passed;
            record.Result = "no dialog open";
        }
        else
        {
            record.Status = TraceStatus.Failed;
            record.Error = response.Value is IDictionary<string, object> err && err.TryGetValue("message", out var m)
                ? Truncate(m?.ToString() ?? "", MaxPreview)
                : response.Status.ToString();
        }
        Context.AddCommand(record);
        return response;
    }

    private void Fail(TraceCommand record, Exception ex)
    {
        record.EndTime = Clock.MonotonicMs();
        record.Status = TraceStatus.Failed;
        record.Error = Truncate(ex.Message, MaxPreview);
        Context.AddCommand(record);
    }

    public void Dispose() => _inner.Dispose();

    // ── Descriptions ─────────────────────────────────────────────────────────

    private string Describe(Command cmd)
    {
        if (MasksTypedText(cmd))
        {
            var target = cmd.Parameters?.GetValueOrDefault("id") is string tid ? ElementLabel(tid) : "";
            return $"{cmd.Name} {target} {Redactor.Mask}";
        }
        var p = cmd.Parameters ?? new Dictionary<string, object?>();
        string P(string key) => p.TryGetValue(key, out var v) ? v?.ToString() ?? "" : "";
        var element = p.TryGetValue("id", out var id) && id is string elementId ? ElementLabel(elementId) : null;

        var detail = cmd.Name switch
        {
            "get" => P("url"),
            "findElement" or "findElements" => $"{P("using")}={P("value")}",
            "findChildElement" or "findChildElements" => $"{P("using")}={P("value")} in {element}",
            "sendKeysToElement" => $"{element} \"{Truncate(P("text"), 40)}\"",
            "getElementAttribute" or "getElementProperty" or "getElementDomAttribute" or "getElementValueOfCssProperty"
                => $"{element} [{P("name")}{P("propertyName")}]",
            "executeScript" or "executeAsyncScript" => TracerScript(P("script")) is { } tag ? $"[{tag}]" : Truncate(OneLine(P("script")), 60),
            "getLog" => P("type"),
            "executeCdpCommand" => P("cmd"),
            "switchToFrame" or "switchToWindow" => P("handle") + P("name"),
            _ => element ?? "",
        };
        return string.IsNullOrEmpty(detail) ? cmd.Name : $"{cmd.Name} {detail}";
    }

    private string ElementLabel(string elementId)
    {
        lock (_elementLocators)
            return _elementLocators.TryGetValue(elementId, out var loc) ? loc : $"element {elementId[..Math.Min(8, elementId.Length)]}";
    }

    private void RememberElements(Command cmd, object? value)
    {
        if (!cmd.Name.StartsWith("find")) return;
        var p = cmd.Parameters;
        var locator = $"{p.GetValueOrDefault("using")}={p.GetValueOrDefault("value")}";
        IEnumerable<object?> refs = value is IEnumerable list and not IDictionary<string, object> and not string
            ? list.Cast<object?>()
            : new[] { value };
        lock (_elementLocators)
            foreach (var r in refs)
                if (r is IDictionary<string, object> d && d.TryGetValue(ElementKey, out var elId) && elId is string s)
                    _elementLocators[s] = locator;
    }

    // Tracer scripts start with /*trace:<purpose>*/ so the log can name them instead of dumping JS.
    private static string? TracerScript(string script)
    {
        if (!script.StartsWith("/*trace:")) return null;
        var end = script.IndexOf("*/", StringComparison.Ordinal);
        return end > 8 ? script[8..end] : null;
    }

    private string? DescribeResult(Command cmd, object? value)
    {
        if (value == null) return null;
        if (cmd.Name is "executeScript" && TracerScript(cmd.Parameters?.GetValueOrDefault("script") as string ?? "") != null)
            return value is string s ? $"<{s.Length / 1024.0:F1} KB>" : null;
        if (cmd.Name == "executeCdpCommand" && cmd.Parameters?.GetValueOrDefault("cmd") as string == "Page.captureScreenshot")
            return value is IDictionary<string, object> shot && shot.TryGetValue("data", out var shotData) && shotData is string jpeg ? $"<image {jpeg.Length * 3 / 4 / 1024} KB>" : null;
        if (cmd.Name is "screenshot" or "elementScreenshot")
            return value is string b64 ? $"<image {b64.Length * 3 / 4 / 1024} KB>" : null;
        if (cmd.Name == "getLog")
            return value is ICollection c ? $"{c.Count} entries" : null;
        if (value is IDictionary<string, object> d && d.ContainsKey(ElementKey))
            return "element";
        if (value is ICollection items and not IDictionary)
            return $"{items.Count} items";
        return Preview(value);
    }

    private string? Preview(object? value)
    {
        if (value == null) return null;
        if (value is IDictionary<string, object> { Count: 0 }) return null;
        try
        {
            var text = value as string ?? JsonSerializer.Serialize(value);
            return Truncate(text, MaxPreview);
        }
        catch { return Truncate(value.ToString() ?? "", MaxPreview); }
    }

    private static string OneLine(string s) => string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private string Truncate(string s, int max)
    {
        var safe = Context.Redactor.Scrub(s);
        return safe.Length <= max ? safe : safe[..max] + "…";
    }
}
