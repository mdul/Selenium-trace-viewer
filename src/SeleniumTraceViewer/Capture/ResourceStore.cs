using System.Security.Cryptography;

namespace SeleniumTraceViewer.Capture;

internal class ResourceStore
{
    private readonly string _resourceDir;

    public ResourceStore(string resourceDir, bool createDirectory = true)
    {
        _resourceDir = resourceDir;
        if (createDirectory) Directory.CreateDirectory(resourceDir);
    }

    public string SaveBytes(string prefix, string extension, byte[] data)
    {
        var sha1 = ComputeSha1(data);
        var filename = $"{prefix}-{sha1[..8]}{extension}";
        var fullPath = Path.Combine(_resourceDir, filename);
        if (!File.Exists(fullPath))
            File.WriteAllBytes(fullPath, data);
        return filename;
    }

    public string SaveText(string prefix, string extension, string text)
        => SaveBytes(prefix, extension, System.Text.Encoding.UTF8.GetBytes(text));

    public string ResourceDir => _resourceDir;

    public static string ComputeSha1(byte[] data)
    {
        using var sha1 = SHA1.Create();
        var hash = sha1.ComputeHash(data);
        return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
    }
}
