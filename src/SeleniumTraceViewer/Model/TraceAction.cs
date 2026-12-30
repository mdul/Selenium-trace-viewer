namespace SeleniumTraceViewer.Model;

public class TraceAction
{
    public string ActionId { get; set; } = string.Empty;
    public string? ParentActionId { get; set; }
    public string PageId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    /// <summary>The enclosing named step, including any parent steps.</summary>
    public string? Step { get; set; }
    public string Category { get; set; } = string.Empty;
    public string SeleniumCommandName { get; set; } = string.Empty;
    public string LocatorStrategy { get; set; } = string.Empty;
    public string LocatorValue { get; set; } = string.Empty;
    public string DisplaySelector { get; set; } = string.Empty;
    public double StartTime { get; set; }
    public double EndTime { get; set; }
    public double DurationMs => (EndTime - StartTime);
    public TraceStatus Status { get; set; }
    public string? ErrorType { get; set; }
    public string? ErrorMessage { get; set; }
    public string? StackTrace { get; set; }
    public string? SourceFile { get; set; }
    public int? SourceLine { get; set; }
    public string? SourceMember { get; set; }
    /// <summary>The test class (short name) the action was issued from.</summary>
    public string? SourceType { get; set; }
    public string? BeforeSnapshotId { get; set; }
    public string? InputSnapshotId { get; set; }
    public string? AfterSnapshotId { get; set; }
    public string? BeforeScreenshotId { get; set; }
    public string? InputScreenshotId { get; set; }
    public string? AfterScreenshotId { get; set; }
    /// <summary>
    /// Text of the JavaScript dialog that was open before the action, or null. The page can't be
    /// captured while a dialog is open.
    /// </summary>
    public string? BeforeDialog { get; set; }
    /// <summary>Text of the JavaScript dialog that was open after the action, or null.</summary>
    public string? AfterDialog { get; set; }
    public ClickPoint? ClickPoint { get; set; }
    public ElementRect? ElementRect { get; set; }
    public Dictionary<string, object?> Params { get; set; } = new();
    public List<string> Logs { get; set; } = new();
    public List<string> AttachmentIds { get; set; } = new();
}

public class ClickPoint
{
    public double X { get; set; }
    public double Y { get; set; }
}

public class ElementRect
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
}
