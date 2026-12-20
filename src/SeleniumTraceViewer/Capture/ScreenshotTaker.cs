using OpenQA.Selenium;

namespace SeleniumTraceViewer.Capture;

/// <summary>
/// Takes the trace's screenshots: WebDriver PNG screenshots on every browser.
/// </summary>
/// <remarks>
/// JPEG via Chromium DevTools (<c>Page.captureScreenshot</c>) was measured as an alternative.
/// It was only a few ms faster per screenshot (the browser producing the frame dominates,
/// not the encoding), and for typical test UIs, which are mostly flat colour and text, PNG files
/// were smaller and sharper.
/// </remarks>
internal sealed class ScreenshotTaker
{
    public (byte[] Bytes, string Extension, string MimeType) Take(ITakesScreenshot driver)
        => (driver.GetScreenshot().AsByteArray, ".png", "image/png");
}
