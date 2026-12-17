using VRCVideoCacher.API;
using Xunit;

namespace VRCVideoCacher.Tests;

// Whoever passes this check can overwrite the YouTube cookie file yt-dlp signs in with,
// so any other installed extension or web page must be refused.
public class CookieOriginTests
{
    private const string PairedFirefox = "moz-extension://11111111-1111-1111-1111-111111111111";

    [Theory]
    [InlineData("https://www.youtube.com")]
    [InlineData("chrome-extension://kfgelknbegappcajiflgfbjbdpbpokge")]
    [InlineData("chrome-extension://jeoihiakhglcdnoodjonofgnhihbnmin")]
    public void AcceptsYouTubeAndOurChromeExtensions(string origin)
    {
        Assert.True(ApiController.IsAllowedCookieOrigin(origin, PairedFirefox));
    }

    [Theory]
    [InlineData("chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("chrome-extension://kfgelknbegappcajiflgfbjbdpbpokge.evil")]
    [InlineData("https://evil.example")]
    public void RejectsOtherChromeExtensionsAndSites(string origin)
    {
        Assert.False(ApiController.IsAllowedCookieOrigin(origin, string.Empty));
    }

    [Fact]
    public void FirefoxPairsOnFirstUseThenRefusesOthers()
    {
        const string other = "moz-extension://22222222-2222-2222-2222-222222222222";

        // Nothing paired yet: a Firefox extension can deliver the first cookies.
        Assert.True(ApiController.IsAllowedCookieOrigin(other, string.Empty));

        Assert.True(ApiController.IsAllowedCookieOrigin(PairedFirefox, PairedFirefox));
        Assert.False(ApiController.IsAllowedCookieOrigin(other, PairedFirefox));
    }
}
