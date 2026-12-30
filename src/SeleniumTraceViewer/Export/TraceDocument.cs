using SeleniumTraceViewer.Capture;
using SeleniumTraceViewer.Model;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SeleniumTraceViewer.Export;

/// <summary>Builds trace.json / metadata.json from a recorded <see cref="TraceContext"/>.</summary>
internal static class TraceDocument
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static readonly JsonSerializerOptions OneLine = new(Json) { WriteIndented = false };

    // Snapshots whose DOM is in a file are serialized as this placeholder, then spliced in.
    private const string DomPlaceholder = "__st_dom_file__:";
    private static readonly System.Text.RegularExpressions.Regex DomPlaceholderPattern =
        new("\"compactDomTree\": \"" + DomPlaceholder + "([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The whole trace.json as a string. For tests and small traces; recording uses <see cref="WriteTraceJson"/>.</summary>
    public static string BuildTraceJson(TraceContext ctx)
    {
        using var writer = new StringWriter();
        WriteTraceJson(ctx, writer);
        return writer.ToString();
    }

    /// <summary>
    /// Writes trace.json, copying each DOM snapshot from its file one at a time, so memory use
    /// doesn't grow with the number of snapshots. Each JSON document is redacted independently.
    /// </summary>
    public static void WriteTraceJson(TraceContext ctx, TextWriter output)
    {
        var json = ctx.Redactor.ScrubJson(JsonSerializer.Serialize(BuildTraceDocument(ctx), Json));
        var files = ctx.Snapshots.Where(s => s.DomFile != null).ToDictionary(s => s.SnapshotId, s => s.DomFile!);
        var last = 0;
        foreach (System.Text.RegularExpressions.Match m in DomPlaceholderPattern.Matches(json))
        {
            output.Write(json[last..m.Index]);
            output.Write("\"compactDomTree\": ");
            output.Write(files.TryGetValue(m.Groups[1].Value, out var path) && File.Exists(path)
                ? ctx.Redactor.ScrubJson(File.ReadAllText(path), dom: true)
                : "null");
            last = m.Index + m.Length;
        }
        output.Write(json[last..]);
    }

    public static string BuildMetadataJson(TraceContext ctx) => ctx.Redactor.ScrubJson(JsonSerializer.Serialize(BuildMetadata(ctx, null), Json));

    /// <summary>The content of metadata.json on one line, for a test whose trace isn't saved.</summary>
    public static string BuildRecordLine(TraceContext ctx, string? saveError)
        => ctx.Redactor.ScrubJson(JsonSerializer.Serialize(BuildMetadata(ctx, saveError), OneLine));

    private static object BuildTraceDocument(TraceContext ctx)
    {
        var run = ctx.Run;
        return new
        {
            schemaVersion = TraceSchema.Version,
            metadata = new
            {
                run.RunId, run.TraceId, run.TestId,
                run.TestName, run.SuiteName, run.RecordingName, run.FrameworkName,
                run.SeleniumVersion, run.BrowserName, run.BrowserVersion,
                run.Platform, run.Os, run.MachineName,
                startedAtUtc = run.StartedAtUtc,
                endedAtUtc = run.EndedAtUtc,
                run.BaseUrl, run.Viewport, run.DeviceScaleFactor, run.UserAgent,
                status = run.Status.ToString(),
                testOutcome = run.TestOutcome.ToString(),
                run.TestErrorMessage, run.TestStackTrace,
                run.TraceDetail,
            },
            pages = ctx.Pages.Select(p => new
            {
                p.PageId, p.WindowHandle, p.InitialUrl, p.CurrentUrl,
                p.Title, p.Viewport, p.CreatedAt, p.ClosedAt
            }),
            actions = ctx.Actions.Select(a => new
            {
                a.ActionId, a.ParentActionId, a.PageId, a.Title, a.Category, a.Step,
                a.SeleniumCommandName,
                a.LocatorStrategy, a.LocatorValue, a.DisplaySelector,
                a.StartTime, a.EndTime, durationMs = a.DurationMs,
                status = a.Status.ToString(),
                a.ErrorType, a.ErrorMessage, a.StackTrace,
                a.SourceFile, a.SourceLine, a.SourceMember, a.SourceType,
                a.BeforeSnapshotId, a.InputSnapshotId, a.AfterSnapshotId,
                a.BeforeScreenshotId, a.InputScreenshotId, a.AfterScreenshotId,
                a.BeforeDialog, a.AfterDialog,
                a.ClickPoint, a.ElementRect, a.Params,
            }),
            snapshots = ctx.Snapshots.Select(s => new
            {
                s.SnapshotId, s.ActionId, phase = s.Phase.ToString(),
                s.PageId, s.FrameId, s.FrameUrl, s.IsMainFrame,
                s.Timestamp, s.WallTime, s.Doctype, s.Viewport,
                compactDomTree = s.DomFile != null ? DomPlaceholder + s.SnapshotId : s.CompactDomTree,
                s.CollectionDurationMs,
            }),
            screenshots = ctx.Screenshots.Select(s => new
            {
                s.ScreenshotId, s.ActionId, phase = s.Phase.ToString(),
                s.PageId, s.Timestamp, s.Width, s.Height, s.MimeType,
                resourcePath = $"resources/{s.ResourcePath}",
                s.Sha1,
            }),
            console = ctx.ConsoleMessages.Select(m => new
            {
                m.MessageId, m.PageId, m.ActionId, m.Timestamp,
                level = m.Level.ToString().ToLowerInvariant(),
                m.Text, m.Url, m.Line, m.Column,
            }),
            network = ctx.NetworkEntries.Select(n => new
            {
                n.RequestId, n.PageId, n.ActionId, n.StartedDateTime, n.MonotonicTime,
                n.Method, n.Url, n.Status, n.StatusText, n.MimeType,
                n.ResourceType, n.FromCache, n.FailureText,
                request = new { headers = n.RequestHeaders, postData = n.RequestPostData },
                response = new { headers = n.ResponseHeaders, bodySize = n.BodySize },
                bodyPath = n.BodySha1 != null ? $"resources/{n.BodySha1}" : null,
                timings = n.Timings,
            }),
            commands = ctx.Commands.OrderBy(c => c.StartTime).Select(c => new
            {
                c.CommandId, c.Name, c.Title, c.Step, c.Params, c.Result, c.Error,
                c.StartTime, c.EndTime, durationMs = c.DurationMs,
                status = c.Status.ToString(), c.ActionId, c.IsInternal,
            }),
            errors = ctx.Actions.Where(a => a.Status == TraceStatus.Failed).Select(a => new
            {
                a.ActionId, a.Title, a.ErrorType, a.ErrorMessage, a.StackTrace,
                timestamp = a.EndTime,
            }),
            attachments = ctx.Attachments.Select(a => new
            {
                a.AttachmentId, a.ActionId, a.Name, a.ContentType, a.Sha1,
                resourcePath = a.ResourcePath != null ? $"resources/{a.ResourcePath}" : null,
            }),
        };
    }

    /// <summary>
    /// What a list of traces needs to show, so it never has to read trace.json: which test and run,
    /// when, how it went and why it failed.
    /// </summary>
    private static object BuildMetadata(TraceContext ctx, string? saveError)
    {
        var run = ctx.Run;
        return new
        {
            traceSchemaVersion = TraceSchema.Version,
            generator = "Selenium-trace-viewer",
            exportedAt = DateTimeOffset.UtcNow,
            run.RunId, run.TraceId, run.TestId,
            run.TestName, run.SuiteName, run.RecordingName, run.FrameworkName,
            run.BrowserName, run.BrowserVersion, run.Platform,
            status = run.Status.ToString(),
            testOutcome = run.TestOutcome.ToString(),
            errorMessage = ErrorSummary(ctx),
            saveError,
            startedAtUtc = run.StartedAtUtc,
            endedAtUtc = run.EndedAtUtc,
            actionCount = ctx.Actions.Count,
            snapshotCount = ctx.Snapshots.Count,
            screenshotCount = ctx.Screenshots.Count,
            consoleCount = ctx.ConsoleMessages.Count,
            networkCount = ctx.NetworkEntries.Count,
            commandCount = ctx.Commands.Count,
            failureCount = ctx.Actions.Count(a => a.Status == TraceStatus.Failed),
        };
    }

    private const int MaxErrorSummary = 2000;

    private static string? ErrorSummary(TraceContext ctx)
    {
        if (ctx.Run.Status != TraceStatus.Failed) return null;
        var message = ctx.Run.TestErrorMessage;
        if (string.IsNullOrWhiteSpace(message) && TraceSession.UnrecoveredFailure(ctx.Actions) is { } action)
            message = $"{action.ErrorType}: {action.ErrorMessage}";
        if (string.IsNullOrWhiteSpace(message)) return null;
        // Mask before cutting: half a secret would no longer be recognized.
        message = ctx.Redactor.Scrub(message!);
        return message.Length > MaxErrorSummary ? message[..MaxErrorSummary] + "…" : message;
    }
}
