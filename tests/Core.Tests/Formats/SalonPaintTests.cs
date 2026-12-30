using System.Numerics;
using Pso2ShapeStudio.Character;
using Pso2ShapeStudio.Formats;

namespace Pso2ShapeStudio.Core.Tests.Formats;

public sealed class SalonPaintTests
{
    private static RenderTexture Pixel(params byte[] rgba) => new("test", 1, 1, rgba);

    [Fact]
    public void PaintOrderAndIndependentCoverageMatchTheRenderer()
    {
        var red = Pixel(255, 0, 0, 255);
        var blue = Pixel(0, 0, 255, 255);
        var basePaint = new SalonPaint(new(red, Normal: blue, Multi: red), default);
        var top = new SalonPaint(new(blue, Normal: red, Multi: blue, Coverage: Pixel(128, 0, 255, 0)), default);
        var mixed = SalonPaint.Composite([basePaint, top], CharacterColorPalette.Default)!;
        Assert.Equal(new byte[] { 127, 0, 128, 255 }, mixed.Diffuse!.RgbaPixels);
        Assert.Equal(blue.RgbaPixels, mixed.Normal!.RgbaPixels);
        Assert.Equal(blue.RgbaPixels, mixed.Multi!.RgbaPixels);
        Assert.Equal(new byte[] { 255, 255, 255, 0 }, mixed.Mask!.RgbaPixels);
        var reverse = SalonPaint.Composite([top, basePaint], CharacterColorPalette.Default)!;
        Assert.Equal(red.RgbaPixels, reverse.Diffuse!.RgbaPixels);
        Assert.Equal(red.RgbaPixels, reverse.Multi!.RgbaPixels);
    }

    [Fact]
    public void FacePaintIsClippedToItsAtlasRectAndUsesDiffuseAlpha()
    {
        var face = new RenderTexture("face", 2, 2, new byte[16]);
        var layer = new SalonPaint(new(Pixel(255, 0, 0, 128), Coverage: Pixel(0, 0, 0, 0)), default,
            0.5f, new Vector4(0.5f, 0, 0.5f, 0.5f));
        var result = SalonPaint.Composite([layer], CharacterColorPalette.Default, face)!;
        Assert.Equal(64, result.Diffuse!.RgbaPixels[4]);
        Assert.Equal(64, result.Mask!.RgbaPixels[4]);
        Assert.Equal(64, result.Mask.RgbaPixels.Sum(b => b));
        Assert.Null(result.Normal);
        Assert.Null(result.Multi);
        Assert.All(face.RgbaPixels, value => Assert.Equal(0, value));
        Assert.Null(SalonPaint.Composite([], CharacterColorPalette.Default));
    }

    [Fact]
    public void AHighlightCanChangeOnlyTheMaterialResponse()
    {
        var red = Pixel(255, 0, 0, 255);
        var paint = new SalonPaint(new(red, Multi: red, Coverage: Pixel(0, 0, 255, 0)), default);
        var result = SalonPaint.Composite([paint], CharacterColorPalette.Default)!;
        Assert.All(result.Diffuse!.RgbaPixels, v => Assert.Equal(0, v));
        Assert.Equal(new byte[] {0, 0, 255, 0}, result.Mask!.RgbaPixels);
        Assert.Equal(red.RgbaPixels, result.Multi!.RgbaPixels);
    }
}
