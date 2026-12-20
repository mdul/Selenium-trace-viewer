using NUnit.Framework;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using SeleniumTraceViewer.Model;
using SeleniumTraceViewer.NUnit;

namespace SeleniumTraceViewer.Tests;

/// <summary>
/// Offline tests against the local pages in Pages/: actions, console capture and failures.
/// Output: bin/Debug/net10.0/selenium-traces/OfflineTraceTests.&lt;test-name&gt;.html
/// </summary>
[TestFixture]
[Category("Offline")]
public class OfflineTraceTests : NUnitTraceTestBase
{
    protected override IWebDriver CreateDriver() => TestDrivers.Chrome();

    // Keep every trace from these tests so they can be inspected.
    protected override void ConfigureTrace(TraceOptions options)
    {
        options.Mode = TraceMode.On;
        options.ExportHtml = true;
    }

    // ── Static page scenario ──────────────────────────────────────

    [Test]
    public void StaticPage_ClickButtonAndFillForm_ProducesTrace()
    {
        var url = TestDrivers.PageUrl("static-page.html");

        Driver.Navigate().GoToUrl(url);

        var primaryBtn = Driver.FindElement(By.Id("btn-primary"));
        primaryBtn.Click();

        var usernameInput = Driver.FindElement(By.Id("username"));
        usernameInput.SendKeys("testuser");

        var passwordInput = Driver.FindElement(By.Id("password"));
        passwordInput.SendKeys("secret");

        var loginBtn = Driver.FindElement(By.CssSelector("[data-testid='login-button']"));
        loginBtn.Click();

        var result = Driver.FindElement(By.Id("result"));
        Assert.That(result.Text, Does.Contain("testuser"), "Result should mention the username");
    }

    // ── Dynamic page scenario ─────────────────────────────────────

    [Test]
    public void DynamicPage_AddItemsAndTriggerConsole_CapturesConsoleMessages()
    {
        var url = TestDrivers.PageUrl("dynamic-page.html");

        Driver.Navigate().GoToUrl(url);

        var addBtn = Driver.FindElement(By.CssSelector("[data-testid='add-item']"));
        addBtn.Click();
        addBtn.Click();
        addBtn.Click();

        var logBtn = Driver.FindElement(By.CssSelector("[data-testid='trigger-log']"));
        logBtn.Click();

        var warnBtn = Driver.FindElement(By.CssSelector("[data-testid='trigger-warn']"));
        warnBtn.Click();

        var errorBtn = Driver.FindElement(By.CssSelector("[data-testid='trigger-error']"));
        errorBtn.Click();

        var count = Driver.FindElement(By.Id("item-count"));
        Assert.That(count.Text, Does.Contain("3"), "Should have 3 items");

        var messages = Driver.Context.ConsoleMessages;
        TestContext.Out.WriteLine($"Console messages captured: {messages.Count}");
        Assert.Multiple(() =>
        {
            Assert.That(messages.Count(m => m.Text.StartsWith("Added item")), Is.EqualTo(3), "one log per added item");
            Assert.That(messages.Any(m => m.Level == ConsoleLevel.Log && m.Text.StartsWith("Info message")), "console.log");
            Assert.That(messages.Any(m => m.Level == ConsoleLevel.Warning), "console.warn");
            Assert.That(messages.Any(m => m.Level == ConsoleLevel.Error), "console.error");
            Assert.That(messages.All(m => m.ActionId != null), "every message is attributed to an action");
        });
    }

    [Test]
    public void ConsoleMessagesLoggedDuringPageLoad_AreCaptured()
    {
        Driver.Navigate().GoToUrl("data:text/html,<script>console.log('logged while loading')</script><p id='p'>hi</p>");
        Driver.FindElement(By.Id("p"));

        Assert.That(Driver.Context.ConsoleMessages.Select(m => m.Text), Does.Contain("logged while loading"));
    }

    [Test]
    public void Actions_RecordTestSourceLocation()
    {
        var url = TestDrivers.PageUrl("static-page.html");
        Driver.Navigate().GoToUrl(url);
        Driver.FindElement(By.Id("username")).SendKeys("x");

        Assert.That(Driver.Context.Actions, Has.Count.EqualTo(3));
        foreach (var action in Driver.Context.Actions)
        {
            Assert.That(action.SourceFile, Is.EqualTo("tests/SeleniumTraceViewer.Tests/OfflineTraceTests.cs"), action.Title);
            Assert.That(action.SourceMember, Is.EqualTo(nameof(Actions_RecordTestSourceLocation)), action.Title);
            Assert.That(action.SourceLine, Is.GreaterThan(0), action.Title);
        }
    }

    [Test]
    public void FindElementInsideElement_IsTraced()
    {
        var url = TestDrivers.PageUrl("static-page.html");
        Driver.Navigate().GoToUrl(url);
        var form = Driver.FindElement(By.XPath("//input[@id='username']/.."));
        form.FindElement(By.Id("username"));

        var child = Driver.Context.Actions.Last();
        Assert.That(child.Title, Does.Contain("id=username").Or.Contain("css selector=#username"));
        Assert.That(child.Title, Does.Contain(" in "));
        Assert.That(child.Status, Is.EqualTo(TraceStatus.Passed));
    }

    // ── Failure scenario ───────────────────────────────────────────

    [Test]
    public void FailurePage_MissingElement_CapturesFailureArtifacts()
    {
        var url = TestDrivers.PageUrl("failure-page.html");

        Driver.Navigate().GoToUrl(url);

        // This succeeds — captured as passing action
        var existing = Driver.FindElement(By.Id("existing-button"));
        existing.Click();

        // This deliberately fails — the tracer should capture screenshot + DOM at failure
        Assert.Throws<NoSuchElementException>(() =>
        {
            Driver.FindElement(By.Id("missing-button"));
        });

        // Verify the failure was recorded in the trace
        var failedActions = Driver.Context.Actions
            .Where(a => a.Status == TraceStatus.Failed)
            .ToList();

        Assert.That(failedActions, Is.Not.Empty, "Should have at least one failed action");
        Assert.That(failedActions[0].ErrorType, Does.Contain("NoSuchElement"),
            "Error type should indicate NoSuchElementException");
        Assert.That(failedActions[0].AfterSnapshotId, Is.Not.Null,
            "Failure action should have a failure DOM snapshot");
    }

    // ── Commands outside traced actions ────────────────────────────────────────

    [Test]
    public void ReadingElementText_IsRecordedInCommandLog()
    {
        var url = TestDrivers.PageUrl("failure-page.html");

        Driver.Navigate().GoToUrl(url);

        var actualTextEl = Driver.FindElement(By.Id("actual-text"));
        var text = actualTextEl.Text;

        Assert.That(text, Does.Contain("Hello World"));

        // .Text isn't a traced action, but the WebDriver command log still records it.
        var textCommand = Driver.Context.Commands.LastOrDefault(c => c.Name == "getElementText");
        Assert.That(textCommand, Is.Not.Null, "getElementText should be in the command log");
        Assert.That(textCommand!.IsInternal, Is.False);
        Assert.That(textCommand.Result, Does.Contain("Hello World"));
    }
}

/// <summary>
/// Standalone usage without a base class: WithTracing() and Quit().
/// </summary>
[TestFixture]
[Category("Offline")]
public class ManualTraceSessionTests
{
    [Test]
    public void WithTracing_SavesTraceOnQuit()
    {
        var dir = Path.Combine(Path.GetTempPath(), "stv-manual-" + Guid.NewGuid().ToString("N"));
        var driver = TestDrivers.Chrome().WithTracing(o =>
        {
            o.Mode = TraceMode.On;
            o.ExportHtml = true;
            o.SaveTo(dir);
        });
        try
        {
            driver.Navigate().GoToUrl("data:text/html,<h1 id='title'>Hello Trace</h1><button id='btn'>Click me</button>");
            Assert.That(driver.FindElement(By.Id("title")).Text, Is.EqualTo("Hello Trace"));
            driver.FindElement(By.Id("btn")).Click();
        }
        finally
        {
            driver.Quit();
        }

        var saved = driver.Trace.Result;
        Assert.That(saved, Is.Not.Null);
        Assert.That(saved!.TraceLocation, Is.EqualTo(Path.Combine(dir, "ManualTraceSessionTests.WithTracing_SavesTraceOnQuit.trace.zip")));
        Assert.That(File.Exists(saved.TraceLocation));
        Assert.That(File.Exists(saved.ViewerLocation));
        Directory.Delete(dir, true);
    }
}
