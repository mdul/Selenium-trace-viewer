using System.Text.Json;

namespace SeleniumTraceViewer.Export;

/// <summary>One test in the list: a saved trace, or the record of a test whose trace wasn't kept.</summary>
internal sealed record TraceEntry
{
    /// <summary>Identifies the trace in the page's links. Null when there's nothing to open.</summary>
    public string? Key { get; init; }

    /// <summary>Unique for each trace, so a copy of a trace has the same one. Empty if unknown.</summary>
    public string TraceId { get; init; } = "";

    /// <summary>The run's ID. Null for traces from before runs had one: those are grouped by folder.</summary>
    public string? RunId { get; init; }
    public string Folder { get; init; } = "";
    public string File { get; init; } = "";
    public string TestId { get; init; } = "";
    public string TestName { get; init; } = "";
    public string ClassName { get; init; } = "";
    public string RecordingName { get; init; } = "";
    public string Browser { get; init; } = "";
    /// <summary><c>failed</c>, <c>passed</c>, <c>skipped</c>, or <c>unreadable</c> for a damaged file.</summary>
    public string Status { get; init; } = "";
    public string? Error { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public double? DurationMs { get; init; }

    /// <summary>Reads metadata.json, a line of a .tests.jsonl file, or the metadata part of an older trace.json.</summary>
    public static TraceEntry FromMetadata(JsonElement m, string? schemaVersion)
    {
        if (m.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Not a trace's metadata.");
        var start = Time(m, "startedAtUtc");
        var end = Time(m, "endedAtUtc");
        var error = Text(m, "errorMessage") ?? Text(m, "testErrorMessage");
        if (Text(m, "saveError") is { } saveError)
            error = $"The trace could not be saved: {saveError}" + (error == null ? "" : $"\n{error}");
        var sharedRunId = TraceSchema.HasSharedRunId(schemaVersion);
        return new TraceEntry
        {
            TraceId = Text(m, sharedRunId ? "traceId" : "runId") ?? "", // until 1.2, runId was the trace's own
            RunId = sharedRunId && Text(m, "runId") is { Length: > 0 } run ? run : null,
            TestId = Text(m, "testId") ?? "",
            TestName = Text(m, "testName") ?? "",
            ClassName = Text(m, "suiteName") ?? "",
            RecordingName = Text(m, "recordingName") ?? "",
            Browser = $"{Text(m, "browserName")} {Text(m, "browserVersion")?.Split('.')[0]}".Trim(),
            Status = Text(m, "status")?.ToLowerInvariant() is "failed" or "passed" or "skipped" ? Text(m, "status")!.ToLowerInvariant() : "passed",
            Error = error,
            StartedAt = start,
            DurationMs = start != null && end >= start ? (end - start).Value.TotalMilliseconds : null,
        };
    }

    /// <summary>Writes the entry for the page. By hand, as reflection is off in "dotnet run view.cs".</summary>
    public void WriteTo(Utf8JsonWriter json)
    {
        json.WriteStartObject();
        json.WriteString("key", Key);
        json.WriteString("runId", RunId);
        json.WriteString("folder", Folder);
        json.WriteString("file", File);
        json.WriteString("testId", TestId);
        json.WriteString("testName", TestName);
        json.WriteString("className", ClassName);
        json.WriteString("recordingName", RecordingName);
        json.WriteString("browser", Browser);
        json.WriteString("status", Status);
        json.WriteString("error", Error);
        if (StartedAt is { } start) json.WriteString("startedAt", start);
        if (DurationMs is { } duration) json.WriteNumber("durationMs", duration);
        json.WriteEndObject();
    }

    public static string? Text(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // Redaction can change any text, so a time isn't necessarily one.
    private static DateTimeOffset? Time(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var t) ? t : null;
}
