using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using UpTextApi.Endpoints;

namespace UpTextApi.Tests;

public class SqlImageFuncTests
{
    // One red pixel in an uncompressed 24-bit BMP.
    private static readonly byte[] Bmp = Convert.FromHexString(
        "424D3A0000000000000036000000280000000100000001000000010018000000000004000000000000000000000000000000000000000000FF00");

    [Test]
    public void EmbeddedBmp_ReturnsPngWithOriginalPixel()
    {
        var (bytes, type) = SqlImageFunc.PrepareImage([1, 2, .. Bmp], false, NullLogger.Instance, default);
        Assert.That(type, Is.EqualTo("image/png"));
        Assert.That(bytes[..8], Is.EqualTo(Convert.FromHexString("89504E470D0A1A0A")));
        using var result = SKBitmap.Decode(bytes);
        Assert.That(result.GetPixel(0, 0), Is.EqualTo(SKColors.Red));
    }

    [Test]
    public void RawRequest_ReturnsExtractedBmp()
    {
        var (bytes, type) = SqlImageFunc.PrepareImage([1, 2, .. Bmp], true, NullLogger.Instance, default);
        Assert.That(type, Is.EqualTo("application/octet-stream"));
        Assert.That(bytes, Is.EqualTo(Bmp));
    }

    [Test]
    public void InvalidEmbeddedBmp_ReturnsOriginalBlob()
    {
        byte[] blob = [1, 2, 0x42, 0x4D, 0];
        var (bytes, type) = SqlImageFunc.PrepareImage(blob, false, NullLogger.Instance, default);
        Assert.That(type, Is.EqualTo("application/octet-stream"));
        Assert.That(bytes, Is.EqualTo(blob));
    }
}
