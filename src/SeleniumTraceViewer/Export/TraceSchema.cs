namespace SeleniumTraceViewer.Export;

/// <summary>The version of trace.json and metadata.json.</summary>
internal static class TraceSchema
{
    /// <summary>
    /// 1.2: <c>runId</c> is shared by all traces of a run, <c>traceId</c> is unique for each trace
    /// (before, <c>runId</c> was), and <c>testId</c> is the caller's own ID. metadata.json also has the
    /// outcome, error and times.
    /// </summary>
    public const string Version = "1.2";

    /// <summary>Versions the viewer opens.</summary>
    public static bool IsSupported(string? version) => version is "1.0" or "1.1" or Version;

    /// <summary>Whether <c>runId</c> names a whole run. In older traces it's different for every trace.</summary>
    public static bool HasSharedRunId(string? version) => version is not ("1.0" or "1.1");
}
