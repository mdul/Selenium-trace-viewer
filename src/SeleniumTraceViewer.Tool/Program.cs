using System.Diagnostics;
using System.Net;
using System.Reflection;

namespace SeleniumTraceViewer.Tool;

internal static class Program
{
    private const string Usage = """
        Browse Selenium traces in your browser.

        Usage: selenium-trace view [<folder or .trace.zip> ...] [options]

          Without a path: the current folder and its subfolders.

        Options:
          --port <number>   Use this port instead of a free one.
          --no-open         Only print the address; don't open the browser.
          --version         Print the version.
          -h, --help        Print this text.
        """;

    internal sealed record Options(IReadOnlyList<string> Paths, int Port, bool Open);

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args.Any(a => a is "-h" or "--help" or "help"))
        {
            Console.WriteLine(Usage);
            return 0;
        }
        if (args[0] == "--version")
        {
            Console.WriteLine(typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]);
            return 0;
        }

        Options options;
        try { options = Parse(args); }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine("Run selenium-trace --help for the options.");
            return 2;
        }
        return await View(options);
    }

    internal static Options Parse(string[] args)
    {
        if (args[0] != "view") throw new ArgumentException($"Unknown command '{args[0]}'.");
        var paths = new List<string>();
        var (port, open) = (0, true);
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--no-open") open = false;
            else if (args[i] == "--port")
            {
                if (++i >= args.Length || !int.TryParse(args[i], out port) || port is < 1 or > 65535)
                    throw new ArgumentException("--port needs a number from 1 to 65535.");
            }
            else if (args[i].StartsWith('-')) throw new ArgumentException($"Unknown option '{args[i]}'.");
            else if (Directory.Exists(args[i]) || (File.Exists(args[i]) && args[i].EndsWith(".trace.zip", StringComparison.OrdinalIgnoreCase))) paths.Add(args[i]);
            else throw new ArgumentException(File.Exists(args[i]) ? $"Not a .trace.zip file: {args[i]}" : $"Not found: {args[i]}");
        }
        if (paths.Count == 0) paths.Add(".");
        return new Options(paths, port, open);
    }

    private static async Task<int> View(Options options)
    {
        var index = new TraceIndex(options.Paths);
        var tests = index.Scan();
        if (tests.Count == 0)
        {
            Console.Error.WriteLine($"No traces found in {string.Join(", ", options.Paths.Select(Path.GetFullPath))}.");
            return 1;
        }

        ViewServer server;
        try { server = ViewServer.Start(index, options.Port); }
        catch (HttpListenerException ex)
        {
            Console.Error.WriteLine($"Can't use port {options.Port}: {ex.Message}");
            return 1;
        }

        using (server)
        {
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                server.Dispose();
            };
            // One trace: skip the list.
            var address = tests is [{ Key: { } key }] ? new Uri(server.Address, "trace/" + key) : server.Address;
            Console.WriteLine($"{tests.Count} test{(tests.Count == 1 ? "" : "s")}, {tests.Count(t => t.Status == "failed")} failed");
            Console.WriteLine($"{address}  (Ctrl+C to stop)");
            if (options.Open) OpenBrowser(address);
            await server.RunAsync();
        }
        return 0;
    }

    private static void OpenBrowser(Uri address)
    {
        try { Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Console.Error.WriteLine($"Couldn't open the browser ({ex.Message}). Open the address yourself."); }
    }
}
