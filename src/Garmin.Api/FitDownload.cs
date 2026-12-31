using System.IO.Compression;

namespace Garmin.Api;

/// <summary>Opens the original file of an activity, which Garmin sends as a zip or as a plain FIT file.</summary>
public static class FitDownload
{
    public static string Container(byte[] bytes) =>
        bytes.AsSpan().StartsWith("PK\u0003\u0004"u8) ? "ZIP"
        : bytes.Length >= 12 && bytes.AsSpan(8, 4).SequenceEqual(".FIT"u8) ? "FIT"
        : "unknown";

    /// <summary>The FIT files of the download, in memory only. Any other content is returned as is and fails in decoding.</summary>
    public static List<byte[]> FitFiles(byte[] download) =>
        Container(download) == "ZIP" ? Unzip(download) : [download];

    private static List<byte[]> Unzip(byte[] download)
    {
        using var zip = new ZipArchive(new MemoryStream(download));
        return [.. zip.Entries.Where(e => e.Name.EndsWith(".fit", StringComparison.OrdinalIgnoreCase)).Select(entry =>
        {
            using var stream = entry.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        })];
    }
}
