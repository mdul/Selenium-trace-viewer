using SeleniumTraceViewer.Model;

namespace SeleniumTraceViewer.Tests;

[TestFixture]
[Category("Unit")]
[NonParallelizable] // touches the process-wide defaults
public class ConfigurationTests
{
    [TearDown]
    public void Reset() => SeleniumTrace.ResetConfiguration();

    private static Func<string, string?> Env(params (string Name, string Value)[] vars)
        => name => vars.FirstOrDefault(v => v.Name == name).Value;

    [Test]
    public void Defaults_AreRetainOnFailureAndLight()
    {
        var o = SeleniumTrace.Resolve(null, Env());
        Assert.That(o.Mode, Is.EqualTo(TraceMode.RetainOnFailure));
        Assert.That(o.Detail, Is.EqualTo(TraceDetail.Light));
        Assert.That(o.ExportHtml, Is.False);
        Assert.That(((FileSystemTraceStorage)o.Storage).DirectoryTemplate, Is.EqualTo(TraceOptions.DefaultDirectory));
    }

    [Test]
    public void Configure_SetsDefaults_PerDriverOverrides_EnvironmentWins()
    {
        SeleniumTrace.Configure(o => { o.Mode = TraceMode.On; o.Detail = TraceDetail.Full; o.SaveTo("from-configure"); });

        var fromDefaults = SeleniumTrace.Resolve(null, Env());
        Assert.That(fromDefaults.Mode, Is.EqualTo(TraceMode.On));
        Assert.That(fromDefaults.Detail, Is.EqualTo(TraceDetail.Full));

        var perDriver = SeleniumTrace.Resolve(o => o.Detail = TraceDetail.Light, Env());
        Assert.That(perDriver.Mode, Is.EqualTo(TraceMode.On));
        Assert.That(perDriver.Detail, Is.EqualTo(TraceDetail.Light));

        var withEnv = SeleniumTrace.Resolve(o => o.Detail = TraceDetail.Light, Env(
            (SeleniumTrace.ModeVariable, "off"), (SeleniumTrace.DetailVariable, "full"), (SeleniumTrace.DirectoryVariable, "from-env")));
        Assert.That(withEnv.Mode, Is.EqualTo(TraceMode.Off));
        Assert.That(withEnv.Detail, Is.EqualTo(TraceDetail.Full));
        Assert.That(((FileSystemTraceStorage)withEnv.Storage).DirectoryTemplate, Is.EqualTo("from-env"));
    }

    [Test]
    public void PerDriverChanges_DoNotLeakIntoDefaults()
    {
        SeleniumTrace.Resolve(o => o.Mode = TraceMode.Off, Env());
        Assert.That(SeleniumTrace.Resolve(null, Env()).Mode, Is.EqualTo(TraceMode.RetainOnFailure));
    }

    [TestCase("retain-on-failure", TraceMode.RetainOnFailure)]
    [TestCase("ON", TraceMode.On)]
    [TestCase(" off ", TraceMode.Off)]
    public void ModeVariable_IsParsed(string value, TraceMode expected)
        => Assert.That(SeleniumTrace.Resolve(null, Env((SeleniumTrace.ModeVariable, value))).Mode, Is.EqualTo(expected));

    [Test]
    public void RunId_FromConfigure_IsOverriddenByTheEnvironment()
    {
        SeleniumTrace.Configure(o => o.RunId = "build-41");
        Assert.That(SeleniumTrace.Resolve(null, Env()).RunId, Is.EqualTo("build-41"));
        Assert.That(SeleniumTrace.Resolve(null, Env((SeleniumTrace.RunIdVariable, "nightly"))).RunId, Is.EqualTo("nightly"));
        Assert.That(SeleniumTrace.Resolve(null, Env((SeleniumTrace.RunIdVariable, " "))).RunId, Is.EqualTo("build-41"), "blank is not set");
    }

    [Test]
    public void NamedRecordingFilter_IsIsolatedAndTheEnvironmentReplacesIt()
    {
        SeleniumTrace.Configure(o => o.RecordingNames.Add("cart"));
        var options = SeleniumTrace.Resolve(o => o.RecordingNames.Add("login"),
            Env((SeleniumTrace.RecordingsVariable, " Checkout , pay, PAY "), (SeleniumTrace.DiagnosticsVariable, "on")));
        Assert.That(options.RecordingNames, Has.Count.EqualTo(2));
        Assert.That(options.RecordingNames.Contains("checkout"), Is.True);
        Assert.That(options.RecordingNames.Contains("pay"), Is.True);
        Assert.That(options.DiagnosticLog, Is.Not.Null);
        var defaults = SeleniumTrace.Resolve(null, Env());
        Assert.That(defaults.RecordingNames, Is.EquivalentTo(new[] { "cart" }));
        Assert.That(defaults.DiagnosticLog, Is.Null);
        Assert.That(SeleniumTrace.Resolve(o => o.DiagnosticLog = _ => { },
            Env((SeleniumTrace.DiagnosticsVariable, "off"))).DiagnosticLog, Is.Null);
    }

    [TestCase(SeleniumTrace.RecordingsVariable, " , , ")]
    [TestCase(SeleniumTrace.DiagnosticsVariable, "verbose")]
    public void InvalidRecordingSettings_AreRejected(string variable, string value)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => SeleniumTrace.Resolve(null, Env((variable, value))));
        Assert.That(ex!.Message, Does.Contain(variable));
    }

    [Test]
    public void InvalidVariable_FailsWithAClearMessage()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => SeleniumTrace.Resolve(null, Env((SeleniumTrace.DetailVariable, "medium"))));
        Assert.That(ex!.Message, Does.Contain(SeleniumTrace.DetailVariable).And.Contain("light or full"));
    }

    [Test]
    public void DirectoryVariable_DoesNotReplaceCustomStorage()
    {
        var custom = new RecordingStorage();
        var o = SeleniumTrace.Resolve(o => o.UseStorage(custom), Env((SeleniumTrace.DirectoryVariable, "from-env")));
        Assert.That(o.Storage, Is.SameAs(custom));
    }

    [Test]
    public void UnrecoveredFailure_IgnoresFailuresARetrySucceededAt()
    {
        TraceAction A(string selector, TraceStatus status) =>
            new() { SeleniumCommandName = "FindElement", DisplaySelector = selector, Title = "Find " + selector, Status = status };

        // WebDriverWait polling: fails twice, then finds the element.
        Assert.That(TraceSession.HasUnrecoveredFailure([A("#x", TraceStatus.Failed), A("#x", TraceStatus.Failed), A("#x", TraceStatus.Passed)]), Is.False);
        // A failure followed only by other actions (e.g. teardown steps) still counts.
        Assert.That(TraceSession.HasUnrecoveredFailure([A("#x", TraceStatus.Failed), A("#y", TraceStatus.Passed)]), Is.True);
        Assert.That(TraceSession.HasUnrecoveredFailure([A("#y", TraceStatus.Passed)]), Is.False);
    }

    internal sealed class RecordingStorage : ITraceStorage
    {
        public List<TraceArtifact> Saved { get; } = new();
        public Task<StoredTrace> SaveAsync(TraceArtifact artifact, CancellationToken cancellationToken = default)
        {
            Saved.Add(artifact);
            return Task.FromResult(new StoredTrace("memory://" + artifact.Name));
        }
    }
}

[TestFixture]
[Category("Unit")]
public class StorageTests
{
    private string _dir = "";

    [SetUp]
    public void SetUp() => _dir = Path.Combine(Path.GetTempPath(), "stv-storage-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static TraceInfo Info(string test = "Logs in", string cls = "LoginTests", bool failed = false) => new()
    {
        TestName = test, ClassName = cls, Failed = failed, Browser = "chrome", RunId = "run-1", TraceId = "trace-1",
        StartedAt = new DateTimeOffset(2026, 12, 19, 14, 5, 9, TimeSpan.Zero),
    };

    [Test]
    public void Template_ExpandsTokensCaseInsensitively_AndKeepsUnknownOnes()
    {
        var local = new DateTimeOffset(2026, 12, 19, 14, 5, 9, TimeSpan.Zero).ToLocalTime();
        var expanded = PathTemplate.Expand("t/{date}/{ClassName}/{TESTNAME}-{Outcome}-{Browser}-{Nope}", Info(failed: true));
        Assert.That(expanded, Is.EqualTo($"t/{local:yyyy-MM-dd}/LoginTests/Logs in-Failed-chrome-{{Nope}}"));
    }

    [Test]
    public void Template_ExpandsTheIds_AndFallsBackToTheTestName()
    {
        var info = Info();
        Assert.That(PathTemplate.Expand("{RunId}/{TestId}/{TraceId}", info), Is.EqualTo("run-1/Logs in/trace-1"));
        info.TestId = "TC/1042";
        Assert.That(PathTemplate.Expand("{RunId}/{TestId}", info), Is.EqualTo("run-1/TC_1042"));
    }

    [Test]
    public void Template_ValuesCannotEscapeTheFolder()
    {
        var expanded = PathTemplate.Expand("root/{TestName}", Info(test: @"..\..\evil/name:1"));
        Assert.That(expanded, Is.EqualTo("root/.._.._evil_name_1"));
    }

    [Test]
    public async Task Save_WritesFiles_AndNeverOverwrites()
    {
        var storage = new FileSystemTraceStorage(Path.Combine(_dir, "{ClassName}"));
        var src = Path.Combine(Path.GetTempPath(), "stv-src-" + Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllText(src, "zip");
        try
        {
            var artifact = new TraceArtifact(Info(), "LoginTests.Logs in", src, htmlPath: null);
            var first = await storage.SaveAsync(artifact);
            var second = await storage.SaveAsync(artifact);

            Assert.That(first.TraceLocation, Is.EqualTo(Path.Combine(_dir, "LoginTests", "LoginTests.Logs in.trace.zip")));
            Assert.That(second.TraceLocation, Is.EqualTo(Path.Combine(_dir, "LoginTests", "LoginTests.Logs in-2.trace.zip")));
            Assert.That(first.ViewerLocation, Is.Null);
            Assert.That(File.ReadAllText(second.TraceLocation), Is.EqualTo("zip"));
            Assert.That(Directory.GetFiles(Path.Combine(_dir, "LoginTests")), Has.Length.EqualTo(2), "no temporary files are left");
        }
        finally { File.Delete(src); }
    }

    [Test]
    public async Task Save_WithViewer_NumbersTheTraceAndViewerAlike()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "T.html"), "someone else's file");
        var src = Path.Combine(_dir, "src.bin");
        File.WriteAllText(src, "content");
        var stored = await new FileSystemTraceStorage(_dir).SaveAsync(new TraceArtifact(Info(), "T", src, htmlPath: src));

        Assert.That(stored.TraceLocation, Is.EqualTo(Path.Combine(_dir, "T-2.trace.zip")));
        Assert.That(stored.ViewerLocation, Is.EqualTo(Path.Combine(_dir, "T-2.html")));
        Assert.That(File.ReadAllText(stored.ViewerLocation!), Is.EqualTo("content"));
        Assert.That(File.ReadAllText(Path.Combine(_dir, "T.html")), Is.EqualTo("someone else's file"));
    }

    [Test]
    public void Save_InParallel_NeverSharesAName()
    {
        Directory.CreateDirectory(_dir);
        var src = Path.Combine(_dir, "src.bin");
        File.WriteAllText(src, "content");
        var storage = new FileSystemTraceStorage(Path.Combine(_dir, "out"));
        var saved = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, 40, _ => saved.Add(storage.SaveAsync(new TraceArtifact(Info(), "T", src, null)).Result.TraceLocation));

        Assert.That(saved.Distinct().Count(), Is.EqualTo(40));
        Assert.That(Directory.GetFiles(Path.Combine(_dir, "out")), Has.Length.EqualTo(40));
    }

    [Test]
    public void SaveTo_Delegate_DecidesTheFolder()
    {
        var o = new TraceOptions().SaveTo(info => Path.Combine(_dir, info.Failed ? "failed" : "passed"));
        var dir = ((FileSystemTraceStorage)o.Storage).ResolveDirectory(Info(failed: true));
        Assert.That(dir, Is.EqualTo(Path.Combine(_dir, "failed")));
    }
}

[TestFixture]
[Category("Unit")]
public class SourcePathTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "stv-root-" + Guid.NewGuid().ToString("N"));

    [OneTimeSetUp]
    public void CreateRepo()
    {
        Directory.CreateDirectory(Path.Combine(Root, "tests", "Shop"));
        File.WriteAllText(Path.Combine(Root, "Shop.slnx"), "<Solution />");
    }

    [OneTimeTearDown]
    public void DeleteRepo() => Directory.Delete(Root, true);

    [Test]
    public void PathsInsideTheDetectedRoot_BecomeRelative()
    {
        var paths = new Capture.SourcePaths(null, keepFullPaths: false);
        Assert.That(paths.Relativize(Path.Combine(Root, "tests", "Shop", "LoginTests.cs")), Is.EqualTo("tests/Shop/LoginTests.cs"));
    }

    [Test]
    public void StackTraces_LoseTheRoot()
    {
        var paths = new Capture.SourcePaths(Root, keepFullPaths: false);
        var file = Path.Combine(Root, "tests", "Shop", "LoginTests.cs");
        var stack = $"   at Shop.LoginTests.Logs_in() in {file}:line 12";
        Assert.That(paths.CleanStackTrace(stack), Is.EqualTo("   at Shop.LoginTests.Logs_in() in tests/Shop/LoginTests.cs:line 12"));
    }

    [Test]
    public void StackTraces_LoseTheRoot_EvenBeforeAnyActionWasRecorded()
    {
        // A test that fails or is skipped before its first browser call: no root was seen yet.
        var paths = new Capture.SourcePaths(null, keepFullPaths: false);
        var inRepo = Path.Combine(Root, "tests", "Shop", "LoginTests.cs");
        var outside = Path.Combine(Path.GetTempPath(), "elsewhere", "Helpers.cs");
        var stack = $"   at Shop.Helpers.Wait() in {outside}:line 3{Environment.NewLine}   at Shop.LoginTests.Logs_in() in {inRepo}:line 12";
        Assert.That(paths.CleanStackTrace(stack), Is.EqualTo(
            $"   at Shop.Helpers.Wait() in Helpers.cs:line 3{Environment.NewLine}   at Shop.LoginTests.Logs_in() in tests/Shop/LoginTests.cs:line 12"));
    }

    [Test]
    public void FilesOutsideTheRoot_KeepOnlyTheirName()
    {
        var paths = new Capture.SourcePaths(Root, keepFullPaths: false);
        var outside = Path.Combine(Path.GetTempPath(), "elsewhere", "Helpers.cs");
        Assert.That(paths.Relativize(outside), Is.EqualTo("Helpers.cs"));
    }

    [Test]
    public void KeepFullSourcePaths_LeavesPathsAlone()
    {
        var file = Path.Combine(Root, "tests", "Shop", "LoginTests.cs");
        Assert.That(new Capture.SourcePaths(null, keepFullPaths: true).Relativize(file), Is.EqualTo(file));
    }
}
