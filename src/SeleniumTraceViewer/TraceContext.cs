using SeleniumTraceViewer.Capture;
using SeleniumTraceViewer.Model;

namespace SeleniumTraceViewer;

public class TraceContext
{
    public TraceRun Run { get; }
    internal IdGenerator Ids { get; }
    internal ResourceStore Resources { get; }
    internal Redactor Redactor { get; set; } = Redactor.None;
    internal Action<string>? DiagnosticLog { get; set; }

    // Only fixed reasons and generated IDs go to the log. Browser exceptions can contain secrets.
    internal void Diagnose(string reason)
    {
        if (DiagnosticLog == null) return;
        try { DiagnosticLog($"Selenium trace [{CurrentActionId ?? Run.TraceId}] {reason}"); }
        catch { /* a logging failure must never fail a test */ }
    }

    private readonly List<StepScope> _steps = new();
    internal string? CurrentStep { get; private set; }

    internal IDisposable BeginStep(string name)
    {
        var scope = new StepScope(this, name);
        _steps.Add(scope);
        UpdateStep();
        return scope;
    }

    private void UpdateStep() => CurrentStep = _steps.Count == 0 ? null : string.Join(" › ", _steps.Select(s => s.Name));

    private sealed class StepScope(TraceContext context, string name) : IDisposable
    {
        public string Name { get; } = name;
        public void Dispose()
        {
            if (context._steps.Remove(this)) context.UpdateStep();
        }
    }

    /// <summary>DOM snapshots are written here as they're captured (next to the resource folder).</summary>
    internal string DomDir => Path.Combine(Path.GetDirectoryName(Resources.ResourceDir)!, "dom");

    // Null means the command came from an element outside our wrapper. Its target is unknown.
    internal bool? MaskTypedText { get; set; }
    internal string CurrentPageId { get; set; } = "";

    /// <summary>The handle of the window the driver is on, also when the test switched on the unwrapped driver.</summary>
    internal string? CurrentWindow { get; set; }

    private readonly List<TracePage> _pages = new();
    private readonly List<TraceAction> _actions = new();
    private readonly List<TraceSnapshot> _snapshots = new();
    private readonly List<TraceScreenshot> _screenshots = new();
    private readonly List<TraceConsoleMessage> _consoleMsgs = new();
    private readonly List<TraceNetworkEntry> _networkEntries = new();
    private readonly List<TraceAttachment> _attachments = new();
    private readonly List<TraceCommand> _commands = new();
    private int _internalDepth;

    public IReadOnlyList<TracePage> Pages => _pages;
    public IReadOnlyList<TraceAction> Actions => _actions;
    public IReadOnlyList<TraceSnapshot> Snapshots => _snapshots;
    public IReadOnlyList<TraceScreenshot> Screenshots => _screenshots;
    public IReadOnlyList<TraceConsoleMessage> ConsoleMessages => _consoleMsgs;
    public IReadOnlyList<TraceNetworkEntry> NetworkEntries => _networkEntries;
    public IReadOnlyList<TraceAttachment> Attachments => _attachments;
    public IReadOnlyList<TraceCommand> Commands => _commands;

    /// <summary>The traced action currently executing, if any.</summary>
    public string? CurrentActionId { get; internal set; }

    /// <summary>True while the tracer issues its own WebDriver commands.</summary>
    public bool IsInternal => Volatile.Read(ref _internalDepth) > 0;

    internal TraceContext(TraceRun run, string resourceDir, bool createDirectory = true, IdGenerator? ids = null)
    {
        Run = run;
        Ids = ids ?? new IdGenerator();
        Resources = new ResourceStore(resourceDir, createDirectory);
    }

    internal void AddPage(TracePage page) { lock (_pages) _pages.Add(page); }
    internal void AddAction(TraceAction action) { lock (_actions) _actions.Add(action); }
    internal void AddSnapshot(TraceSnapshot snap) { lock (_snapshots) _snapshots.Add(snap); }
    internal void AddScreenshot(TraceScreenshot ss) { lock (_screenshots) _screenshots.Add(ss); }
    internal void AddConsoleMessage(TraceConsoleMessage msg) { lock (_consoleMsgs) _consoleMsgs.Add(msg); }
    internal void AddNetworkEntry(TraceNetworkEntry entry)
    {
        Redactor.MaskHeaders(entry);
        lock (_networkEntries) _networkEntries.Add(entry);
    }
    internal void AddAttachment(TraceAttachment att) { lock (_attachments) _attachments.Add(att); }
    internal void AddCommand(TraceCommand cmd) { lock (_commands) _commands.Add(cmd); }

    /// <summary>Marks WebDriver commands sent until disposal as issued by the tracer.</summary>
    internal IDisposable BeginInternal()
    {
        Interlocked.Increment(ref _internalDepth);
        return new InternalScope(this);
    }

    private sealed class InternalScope(TraceContext ctx) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Decrement(ref ctx._internalDepth);
        }
    }

    public TracePage? GetPage(string pageId) => _pages.FirstOrDefault(p => p.PageId == pageId);

    internal void Finalize(TraceStatus status)
    {
        Run.Status = status;
        Run.EndedAtUtc ??= Clock.UtcNow();
    }
}
