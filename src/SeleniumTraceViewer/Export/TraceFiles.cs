namespace SeleniumTraceViewer.Export;

/// <summary>Turns a finished recording into the files that a storage gets.</summary>
internal static class TraceFiles
{
    /// <summary>The trace in the work folder. It's left there when saving it elsewhere fails.</summary>
    public static string ZipPath(string workDir) => Path.Combine(workDir, "trace.zip");

    /// <summary>Writes the trace, and the viewer if it's asked for, to the work folder.</summary>
    public static TraceArtifact Write(TraceContext context, TraceInfo info, string workDir, bool exportHtml)
    {
        var resourceDir = context.Resources.ResourceDir;
        var jsonPath = Path.Combine(workDir, "trace.json");
        using (var writer = new StreamWriter(jsonPath, append: false, new System.Text.UTF8Encoding(false)))
            TraceDocument.WriteTraceJson(context, writer);
        var metadataJson = TraceDocument.BuildMetadataJson(context);
        context.Redactor.ScrubResources(resourceDir);

        var zipPath = ZipPath(workDir);
        TraceArchive.Write(zipPath, jsonPath, metadataJson, resourceDir);
        var htmlPath = exportHtml ? Path.Combine(workDir, "trace.html") : null;
        if (htmlPath != null) HtmlViewerGenerator.Write(htmlPath, jsonPath, resourceDir);
        return new TraceArtifact(info, NameFor(info), zipPath, htmlPath);
    }

    private static string NameFor(TraceInfo info)
    {
        // Test frameworks report full class names; the short name keeps file names readable.
        var cls = info.ClassName;
        var dot = cls.LastIndexOf('.');
        if (dot >= 0) cls = cls[(dot + 1)..];
        var name = string.IsNullOrEmpty(cls) ? info.TestName : $"{cls}.{info.TestName}";
        // The ID goes first: long names are cut off at the end.
        if (info.TestId.Length > 0 && name != info.TestId) name = $"{info.TestId}.{name}";
        return PathTemplate.SafeName(info.RecordingName.Length == 0 ? name : $"{name}.{info.RecordingName}");
    }
}
