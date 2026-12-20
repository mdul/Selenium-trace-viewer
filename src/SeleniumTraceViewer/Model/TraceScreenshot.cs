namespace SeleniumTraceViewer.Model;

public class TraceScreenshot
{
    public string ScreenshotId { get; set; } = string.Empty;
    public string ActionId { get; set; } = string.Empty;
    public SnapshotPhase Phase { get; set; }
    public string PageId { get; set; } = string.Empty;
    public double Timestamp { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string MimeType { get; set; } = "image/png";
    public string ResourcePath { get; set; } = string.Empty;
    public string Sha1 { get; set; } = string.Empty;
}
