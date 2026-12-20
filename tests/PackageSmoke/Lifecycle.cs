using System;
using OpenQA.Selenium.Chrome;
using SeleniumTraceViewer;
#if NUnit
using NUnit.Framework;
using Case = NUnit.Framework.TestAttribute;
#elif MSTest
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Case = Microsoft.VisualStudio.TestTools.UnitTesting.TestMethodAttribute;
#elif Xunit
using Xunit;
using Case = Xunit.FactAttribute;
#endif

#if MSTest
[TestClass]
#endif
public class Lifecycle
#if Xunit
    : IDisposable
#endif
{
    private TracedDriver? _driver;

    private static TracedDriver Start()
    {
        var options = new ChromeOptions();
        options.AddArgument("--headless=new");
        var driver = new ChromeDriver(options).WithTracing();
        driver.Navigate().GoToUrl("data:text/html,<title>Package smoke test</title>");
        return driver;
    }

    [Case]
    public void UsingInBody()
    {
        using var driver = Start();
        Assert.Fail("deliberate assertion");
    }

    [Case]
    public void ThrowInBody()
    {
        using var driver = Start();
        throw new InvalidOperationException("deliberate exception");
    }

    [Case]
    public void CleanupAfterBody()
    {
        _driver = Start();
        Assert.Fail("deliberate assertion");
    }

    [Case]
    public void ShouldPass()
    {
        using var driver = Start();
    }

#if NUnit
    [TearDown]
#elif MSTest
    [TestCleanup]
#endif
    public void Dispose()
    {
        _driver?.Quit();
        _driver = null;
    }
}
