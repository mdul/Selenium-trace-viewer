namespace SeleniumTraceViewer.Model;

public class TraceSnapshot
{
    public string SnapshotId { get; set; } = string.Empty;
    public string ActionId { get; set; } = string.Empty;
    public SnapshotPhase Phase { get; set; }
    public string PageId { get; set; } = string.Empty;
    public string FrameId { get; set; } = "main";
    public string FrameUrl { get; set; } = string.Empty;
    public bool IsMainFrame { get; set; } = true;
    public double Timestamp { get; set; }
    public long WallTime { get; set; }
    public string Doctype { get; set; } = "html";
    public ViewportSize Viewport { get; set; } = new();
    public string RawHtml { get; set; } = string.Empty;
    public object? CompactDomTree { get; set; }

    /// <summary>Where the DOM tree was written while recording, instead of keeping it in memory.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? DomFile { get; set; }
    public double CollectionDurationMs { get; set; }
}
