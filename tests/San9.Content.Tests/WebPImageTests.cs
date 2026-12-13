using System.Text;
using San9.Content.Images;

namespace San9.Content.Tests;

/// <summary>WebP container validation without a pixel decoder dependency.</summary>
public sealed class WebPImageTests
{
    // 7x11 tiny WebP samples (RGB lossy, RGBA lossy with ALPH, RGB lossless, RGBA lossless).
    private const string RgbLossy = "UklGRj4AAABXRUJQVlA4IDIAAAAQAgCdASoHAAsAAIAIJaACdLoB+AH6AAPIAP7kAX/6rEPkYIf9ZRf/e6V6Q1Rf97JAAA==";
    private const string RgbaLossy = "UklGRl4AAABXRUJQVlA4WAoAAAAQAAAABgAACgAAQUxQSAUAAAABKGBEBABWUDggMgAAABACAJ0BKgcACwAAgAgloAJ0ugH4AfoAA8gA/uQBf/qsQ+Rgh/1lF/97pXpDVF/3skAA";
    private const string RgbLossless = "UklGRh4AAABXRUJQVlA4TBEAAAAvBoACAAdQsiJXpv+BiOh/AAA=";
    private const string RgbaLossless = "UklGRh4AAABXRUJQVlA4TBEAAAAvBoACEAdQsiJXpoCBiOh/AAA=";

    [Theory]
    [InlineData(RgbLossy, 3)]
    [InlineData(RgbaLossy, 4)]
    [InlineData(RgbLossless, 3)]
    [InlineData(RgbaLossless, 4)]
    public void ContainerReportsDeclaredPixelLayout(string sample, int channels)
    {
        var (width, height, actualChannels) = WebPImage.Describe(Convert.FromBase64String(sample));
        Assert.Equal((7, 11, channels), (width, height, actualChannels));
    }

    [Fact]
    public void MalformedContainersAreRejected()
    {
        byte[] valid = Convert.FromBase64String(RgbLossy);
        Assert.Throws<InvalidDataException>(() => WebPImage.Describe([]));
        Assert.Throws<InvalidDataException>(() => WebPImage.Describe(Encoding.ASCII.GetBytes("RIFF0000WEBP0000")));
        Assert.Throws<InvalidDataException>(() => WebPImage.Describe(valid.AsSpan(0, valid.Length - 1)));
        byte[] truncated = valid.AsSpan(0, 20).ToArray();
        truncated[4] = 0; truncated[5] = 0; truncated[6] = 0; truncated[7] = 0;
        Assert.Throws<InvalidDataException>(() => WebPImage.Describe(truncated));
    }

    [Fact]
    public async Task VerifyAsyncAcceptsWebpAndRejectsDeclaredMismatch()
    {
        string root = Path.Combine(Path.GetTempPath(), "san9-webp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            byte[] bytes = Convert.FromBase64String(RgbaLossless);
            const string path = "114.webp";
            File.WriteAllBytes(Path.Combine(root, path), bytes);
            var asset = new ImageAsset("114", path, 7, 11, 4);
            await ImageAssetFiles.VerifyAsync(root, [asset]);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ImageAssetFiles.VerifyAsync(root, [asset with { File = asset.File with { Channels = 3 } }]));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ImageAssetFiles.VerifyAsync(root, [asset with { File = asset.File with { Width = 8 } }]));
            // The CPU pixel path stays PNG-only and fails loudly instead of silently returning garbage.
            Assert.Throws<InvalidDataException>(() => ImageAssetFiles.LoadFile(root, asset.File));
        }
        finally { Directory.Delete(root, true); }
    }
}
