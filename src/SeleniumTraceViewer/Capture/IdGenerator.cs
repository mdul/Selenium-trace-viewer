namespace SeleniumTraceViewer.Capture;

internal class IdGenerator
{
    private int _actionCounter;
    private int _snapshotCounter;
    private int _screenshotCounter;
    private int _consoleCounter;
    private int _networkCounter;
    private int _attachmentCounter;
    private int _pageCounter;
    private int _commandCounter;

    public string NextActionId() => $"call-{Interlocked.Increment(ref _actionCounter):D4}";
    public string NextSnapshotId() => $"snap-{Interlocked.Increment(ref _snapshotCounter):D4}";
    public string NextScreenshotId() => $"screen-{Interlocked.Increment(ref _screenshotCounter):D4}";
    public string NextConsoleId() => $"con-{Interlocked.Increment(ref _consoleCounter):D4}";
    public string NextNetworkId() => $"net-{Interlocked.Increment(ref _networkCounter):D4}";
    public string NextAttachmentId() => $"att-{Interlocked.Increment(ref _attachmentCounter):D4}";
    public string NextPageId() => $"page-{Interlocked.Increment(ref _pageCounter):D4}";
    public string NextCommandId() => $"cmd-{Interlocked.Increment(ref _commandCounter):D4}";
    public static string NewRunId() => $"run-{Guid.NewGuid():N}";
}
