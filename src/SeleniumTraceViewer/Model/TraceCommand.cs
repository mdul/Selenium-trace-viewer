namespace SeleniumTraceViewer.Model;

/// <summary>
/// One raw WebDriver command sent to the browser driver (findElement, clickElement,
/// getElementText, screenshot, ...). Recorded for every command, traced or not.
/// </summary>
public class TraceCommand
{
    public string CommandId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    /// <summary>The enclosing named step for a standalone WebDriver call.</summary>
    public string? Step { get; set; }
    public string? Params { get; set; }
    public string? Result { get; set; }
    public string? Error { get; set; }
    public double StartTime { get; set; }
    public double EndTime { get; set; }
    public double DurationMs => EndTime - StartTime;
    public TraceStatus Status { get; set; }

    /// <summary>The traced action that was running when the command was sent, if any.</summary>
    public string? ActionId { get; set; }

    /// <summary>True when the tracer itself issued the command (screenshots, DOM capture, logs).</summary>
    public bool IsInternal { get; set; }
}
