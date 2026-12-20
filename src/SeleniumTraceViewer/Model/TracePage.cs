namespace SeleniumTraceViewer.Model;

public class TracePage
{
    public string PageId { get; set; } = string.Empty;
    public string WindowHandle { get; set; } = string.Empty;
    public string InitialUrl { get; set; } = string.Empty;
    public string CurrentUrl { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public ViewportSize Viewport { get; set; } = new();
    public double CreatedAt { get; set; }
    public double? ClosedAt { get; set; }
}
