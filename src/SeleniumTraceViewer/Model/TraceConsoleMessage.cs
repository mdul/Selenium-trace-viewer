namespace SeleniumTraceViewer.Model;

public class TraceConsoleMessage
{
    public string MessageId { get; set; } = string.Empty;
    public string PageId { get; set; } = string.Empty;
    public string? ActionId { get; set; }
    public double Timestamp { get; set; }
    public ConsoleLevel Level { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? Url { get; set; }
    public int? Line { get; set; }
    public int? Column { get; set; }
    public List<string> ArgsPreview { get; set; } = new();
}
