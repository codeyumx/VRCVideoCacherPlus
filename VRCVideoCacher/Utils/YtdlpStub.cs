using System.Text;

namespace VRCVideoCacher.Utils;

public static class YtdlpStub
{
    // Every yt-dlp-stub build carries this message (as a UTF-16 string literal), so a stub left
    // behind by an older build is recognised even though its hash differs from today's stub.
    private static readonly byte[] Marker = Encoding.Unicode.GetBytes("[VRCVideoCacher]");

    /// <summary>
    /// Whether <paramref name="content"/> is a yt-dlp-stub, this build's or an older one, as
    /// opposed to the game's own yt-dlp.
    /// </summary>
    public static bool IsStub(byte[] content) => content.AsSpan().IndexOf(Marker) >= 0;
}
