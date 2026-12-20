namespace SeleniumTraceViewer.Model;

public class TraceNetworkEntry
{
    public string RequestId { get; set; } = string.Empty;
    public string PageId { get; set; } = string.Empty;
    public string? ActionId { get; set; }
    public string StartedDateTime { get; set; } = string.Empty;
    public double MonotonicTime { get; set; }
    public string Method { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public Dictionary<string, string> RequestHeaders { get; set; } = new();
    public string? RequestPostData { get; set; }
    public int Status { get; set; }
    public string StatusText { get; set; } = string.Empty;
    public Dictionary<string, string> ResponseHeaders { get; set; } = new();
    public string MimeType { get; set; } = string.Empty;
    public long BodySize { get; set; }
    public string? BodySha1 { get; set; }
    public NetworkTimings Timings { get; set; } = new();
    public string ResourceType { get; set; } = string.Empty;
    public bool FromCache { get; set; }
    public string? FailureText { get; set; }
}

public class NetworkTimings
{
    public double Blocked { get; set; }
    public double Send { get; set; }
    public double Wait { get; set; }
    public double Receive { get; set; }
}
