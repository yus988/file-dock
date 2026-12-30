using System.Buffers.Binary;
using MiruDock.Documents.Images;

namespace MiruDock.Documents.Tests;

public sealed class PsdTests : TempDirTest
{
    private PsdImage? Read(byte[] bytes, int max = 4096) => PsdComposite.Read(Write("a.psd", bytes), max, CancellationToken.None);

    private static (byte B, byte G, byte R, byte A) At(PsdImage image, int x, int y)
    {
        var i = (y * image.Width + x) * 4;
        return (image.Bgra[i], image.Bgra[i + 1], image.Bgra[i + 2], image.Bgra[i + 3]);
    }

    [Theory]
    [InlineData(1, 8, false)]
    [InlineData(1, 8, true)]
    [InlineData(1, 16, true)]
    [InlineData(2, 8, true)] // PSB
    public void Rgb(int version, int depth, bool rle)
    {
        // 左半分が赤、右半分が青
        var image = Read(PsdBuilder.Build(version, 3, 8, 4, depth, 3, rle, (c, x, _) => c == 0 ? x < 4 ? 255 : 0 : c == 2 ? x < 4 ? 0 : 255 : 0))!;
        Assert.Equal((8, 4, false), (image.Width, image.Height, image.HasAlpha));
        Assert.Equal(((byte)0, (byte)0, (byte)255, (byte)255), At(image, 0, 0));
        Assert.Equal(((byte)255, (byte)0, (byte)0, (byte)255), At(image, 7, 3));
    }

    [Fact]
    public void GrayscaleAndCmyk()
    {
        var gray = Read(PsdBuilder.Build(1, 1, 3, 3, 8, 1, true, (_, _, _) => 100))!;
        Assert.Equal(((byte)100, (byte)100, (byte)100, (byte)255), At(gray, 1, 1));
        // 反転して入っている: C = 0（インクあり 100%）、M・Y・K はインクなし
        var cmyk = Read(PsdBuilder.Build(1, 4, 2, 2, 8, 4, false, (c, _, _) => c == 0 ? 0 : 255))!;
        Assert.Equal(((byte)255, (byte)255, (byte)0, (byte)255), At(cmyk, 0, 0));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void Alpha_OnlyWhenTheLayerCountIsNegative(int depth)
    {
        int Sample(int c, int x, int y) => c == 3 ? y == 0 ? 0 : 255 : 255;
        var transparent = Read(PsdBuilder.Build(1, 4, 2, 2, depth, 3, true, Sample, layerCount: -1))!;
        Assert.True(transparent.HasAlpha);
        Assert.Equal(0, At(transparent, 0, 0).A);
        Assert.Equal(255, At(transparent, 0, 1).A);
        // 4 つ目の面が保存した選択範囲のときは透明にしない
        Assert.False(Read(PsdBuilder.Build(1, 4, 2, 2, depth, 3, true, Sample, layerCount: 1))!.HasAlpha);
    }

    [Fact]
    public void Downscales()
    {
        var image = Read(PsdBuilder.Build(1, 3, 1000, 500, 8, 3, true, (_, x, _) => x % 2 == 0 ? 0 : 255), max: 100)!;
        Assert.Equal((100, 50, 1000, 500), (image.Width, image.Height, image.SourceWidth, image.SourceHeight));
        Assert.InRange(At(image, 50, 25).R, 126, 129);
    }

    [Fact]
    public void UnsupportedOrMissingCompositeGivesNull()
    {
        Assert.Null(Read(PsdBuilder.Build(1, 3, 2, 2, 8, 9, false, (_, _, _) => 0))); // Lab
        Assert.Null(Read(PsdBuilder.Build(1, 3, 2, 2, 32, 3, false, (_, _, _) => 0)));
        Assert.Null(Read(PsdBuilder.Build(1, 3, 2, 2, 8, 3, false, (_, _, _) => 0, merged: false)));
    }

    [Fact]
    public void BrokenFilesGiveOneLineReason()
    {
        var good = PsdBuilder.Build(1, 3, 16, 16, 8, 3, true, (_, x, y) => x * y);
        Assert.Throws<DocumentReadException>(() => Read(good[..(good.Length - 10)]));
        Assert.Throws<DocumentReadException>(() => Read(new byte[100]));
        // 大きさの欄が巨大でも、領域を確保する前に断る
        var huge = (byte[])good.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(14), 300_000);
        BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(18), 300_000);
        Assert.Throws<DocumentReadException>(() => Read(huge));

        var random = new Random(3);
        for (var n = 0; n < 200; n++)
        {
            var broken = (byte[])good.Clone();
            for (var i = 0; i < 4; i++) broken[random.Next(4, 80)] = (byte)random.Next(256);
            try
            {
                Read(broken, 64);
            }
            catch (DocumentReadException)
            {
            }
        }
    }
}
