namespace SeleniumTraceViewer.Model;

public class TraceAttachment
{
    public string AttachmentId { get; set; } = string.Empty;
    public string? ActionId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public string? ResourcePath { get; set; }
    public string? Sha1 { get; set; }
    public string? Base64 { get; set; }
}
