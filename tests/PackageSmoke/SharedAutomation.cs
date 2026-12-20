using OpenQA.Selenium;
using SeleniumTraceViewer;

// A shared library compiled against the installed netstandard2.0 package.
public static class SharedAutomation
{
    public static TracedDriver Trace(IWebDriver driver) => driver.WithTracing();

    public static string ExportViewer(StoredTrace trace) =>
        TraceViewer.ExportHtml(trace.TraceLocation, trace.TraceLocation + ".html");
}
