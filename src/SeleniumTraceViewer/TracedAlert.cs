using OpenQA.Selenium;
using SeleniumTraceViewer.Capture;

namespace SeleniumTraceViewer;

/// <summary>An alert, confirm or prompt whose answers are recorded as actions.</summary>
public class TracedAlert : IAlert
{
    private readonly IAlert _inner;
    private readonly TracedDriver _driver;

    public TracedAlert(IAlert inner, TracedDriver driver)
    {
        _inner = inner;
        _driver = driver;
    }

    public string? Text => _inner.Text;

    public void Accept() => Answer("Accept dialog", "Alert.Accept", _inner.Accept);

    public void Dismiss() => Answer("Dismiss dialog", "Alert.Dismiss", _inner.Dismiss);

    public void SendKeys(string keysToSend)
    {
        // Nothing tells whether a prompt asks for a secret, so its text is treated as one.
        var redactor = _driver.Context.Redactor;
        var secret = _driver.Trace.TracksSecrets && redactor.Enabled;
        if (secret) redactor.AddTypedSecret(keysToSend);
        var shown = secret ? Redactor.Mask : redactor.Scrub(keysToSend ?? "");
        Answer($"Type {(secret ? shown : $"\"{Shorten(shown, 30)}\"")} into dialog", "Alert.SendKeys",
            () => _inner.SendKeys(keysToSend!), new() { ["text"] = shown });
    }

    private void Answer(string title, string command, Action answer, Dictionary<string, object?>? parameters = null)
    {
        string? text = null;
        if (_driver.Trace.IsRecording)
            using (_driver.Context.BeginInternal()) text = Dialogs.OpenText(_driver.WrappedDriver);
        if (!string.IsNullOrEmpty(text)) title += $": {Shorten(_driver.Context.Redactor.Scrub(text!), 50)}";

        using var scope = _driver.CreateScope(title, command, parameters);
        scope.Action.BeforeDialog = text;
        scope.CaptureBeforeArtifacts();
        try
        {
            answer();
            if (_driver.Trace.IsRecording)
                using (_driver.Context.BeginInternal()) Dialogs.WaitForNext(_driver.WrappedDriver);
            scope.Complete();
        }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    private static string Shorten(string s, int max)
    {
        s = string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length <= max ? s : s[..max] + "…";
    }
}
