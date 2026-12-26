using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace DemoShop;

/// <summary>
/// Serves the Demo Shop on a free localhost port for the duration of a test run. Pages, CSS and
/// images are embedded resources; the /api endpoints are answered in memory. No internet needed.
/// </summary>
public sealed class DemoShopServer : IDisposable
{
    public const string Password = "secret";

    private static readonly Product[] Catalog =
    [
        new(1, "Apples", "Fruit", 2.40m, "apples.svg", true),
        new(2, "Bananas", "Fruit", 1.90m, "bananas.svg", true),
        new(3, "Carrots", "Vegetables", 1.20m, "carrots.svg", true),
        new(4, "Tomatoes", "Vegetables", 2.80m, "tomatoes.svg", true),
        new(5, "Sourdough bread", "Bakery", 4.50m, "sourdough.svg", true),
        new(6, "Croissants", "Bakery", 3.20m, "croissants.svg", false),
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private int _orderNumber = 1000;

    public Uri BaseUrl { get; }

    private DemoShopServer()
    {
        // Not "localhost": on Linux that can listen on IPv6 only, and a browser driver could then get the
        // same port on IPv4. Browsers would open the driver instead of the shop.
        BaseUrl = new Uri($"http://127.0.0.1:{FreePort()}/");
        _listener.Prefixes.Add(BaseUrl.ToString());
        _listener.Start();
        _ = Task.Run(AcceptLoop);
    }

    public static DemoShopServer Start() => new();

    public Uri Url(string path) => new(BaseUrl, path);

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch when (_stop.IsCancellationRequested) { return; }
            catch (HttpListenerException) { return; }
            _ = Task.Run(() => Handle(ctx));
        }
    }

    private async Task Handle(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            var path = req.Url!.AbsolutePath;
            switch (req.HttpMethod, path)
            {
                case ("GET", "/api/products"):
                    await Task.Delay(400); // long enough that tests must wait for results
                    var q = req.QueryString["q"]?.Trim() ?? "";
                    var category = req.QueryString["category"] ?? "";
                    var products = Catalog.Where(p =>
                        (q.Length == 0 || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) &&
                        (category.Length == 0 || p.Category == category));
                    await WriteJson(res, 200, products);
                    break;

                case ("POST", "/api/login"):
                    await Task.Delay(250);
                    var login = await ReadJson<LoginRequest>(req);
                    if (login is { Password: Password } && !string.IsNullOrWhiteSpace(login.Username))
                        await WriteJson(res, 200, new { name = login.Username!.Trim() });
                    else
                        await WriteJson(res, 401, new { error = "Wrong username or password" });
                    break;

                case ("GET", "/api/recommendations"):
                    // Always fails: shows a failed request and a console error in the traces.
                    await WriteJson(res, 503, new { error = "Recommendation service unavailable" });
                    break;

                case ("POST", "/api/orders"):
                    await Task.Delay(300);
                    await WriteJson(res, 201, new { orderId = $"DS-{Interlocked.Increment(ref _orderNumber)}" });
                    break;

                case ("GET", _):
                    await WriteFile(res, path == "/" ? "index.html" : path.TrimStart('/'));
                    break;

                default:
                    res.StatusCode = 405;
                    break;
            }
        }
        catch (Exception ex)
        {
            try { await WriteJson(res, 500, new { error = ex.Message }); } catch { }
        }
        finally
        {
            try { res.Close(); } catch { }
        }
    }

    private static async Task WriteFile(HttpListenerResponse res, string relativePath)
    {
        var name = "site/" + relativePath.Replace('\\', '/');
        var assembly = typeof(DemoShopServer).Assembly;
        // LogicalName keeps the folder separator of the build machine.
        var resource = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.Replace('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase));
        if (resource == null) { res.StatusCode = 404; return; }

        res.ContentType = Path.GetExtension(relativePath).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".svg" => "image/svg+xml",
            _ => "application/octet-stream",
        };
        res.Headers["Cache-Control"] = "no-store";
        using var stream = assembly.GetManifestResourceStream(resource)!;
        await stream.CopyToAsync(res.OutputStream);
    }

    private static async Task WriteJson(HttpListenerResponse res, int status, object body)
    {
        res.StatusCode = status;
        res.ContentType = "application/json; charset=utf-8";
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, Json));
        await res.OutputStream.WriteAsync(bytes);
    }

    private static async Task<T?> ReadJson<T>(HttpListenerRequest req)
    {
        using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
        var text = await reader.ReadToEndAsync();
        try { return JsonSerializer.Deserialize<T>(text, Json); } catch { return default; }
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { }
    }

    private sealed record Product(int Id, string Name, string Category, decimal Price, string Image, bool InStock);
    private sealed record LoginRequest(string? Username, string? Password);
}
