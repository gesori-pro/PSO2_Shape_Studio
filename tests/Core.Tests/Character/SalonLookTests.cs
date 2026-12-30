using System.Buffers.Binary;
using Pso2ShapeStudio.Character;

namespace Pso2ShapeStudio.Core.Tests.Character;

public sealed class SalonLookTests
{
    [Theory]
    [InlineData(10, 940)]
    [InlineData(13, 1096)]
    [InlineData(15, 1180)]
    [InlineData(16, 1240)]
    public void ACopyEditsOnlyTheChosenSlotsAndVisibility(int version, int bodyLength)
    {
        using var temp = new TemporarySalonFiles();
        var raw = new byte[16 + bodyLength];
        BinaryPrimitives.WriteInt32LittleEndian(raw, version);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(4), bodyLength);
        File.WriteAllBytes(temp.Source, raw);
        var original = CharacterFile.Load(temp.Source);
        var look = new SalonLook(original, temp.Source);
        if (version == 16) look.Set("ngsVISI0", 65);
        look.Set("bodyPaintPart", 501812);
        look.Set("baseDOC.muscleMass", 45000);
        if (version == 16) look.Set("eyebrowDensity", -90);
        look.Set("bodyPaint2Part", 500091);
        look.Set("innerwearPart", 201581);
        look.LayerOrder = [1, 0, 2];
        look.HideInnerwear = true;
        look.SetComponent("posSliders", 3, -64);
        look.SetComponent("ngsCOL2.hairColor1", 3, 239);
        look.SetColor(Pso2ColorChannel.Hair1, "#11A037");
        Assert.Throws<FormatException>(() => look.SetColor(Pso2ColorChannel.Hair1, "#0z0fff"));
        var iris = Assert.IsType<string>(look.ExpressionField("irisSize"));
        look.Set(iris, -55);
        var copy = look.Copy();
        copy.HideInnerwear = false;
        copy.Set("bodyPaint2Part", 10000);
        Assert.True(look.HideInnerwear);
        Assert.False(copy.HideInnerwear);
        if (version == 16) Assert.Equal(65, copy.Get("ngsVISI0"));
        Assert.Equal(0, original.Number("bodyPaintPart"));
        Assert.Throws<IOException>(() => copy.Character!.Save(temp.Source, overwrite: false));
        Assert.Equal(raw, File.ReadAllBytes(temp.Source));
        look.Character!.Save(temp.Target, overwrite: false);
        var loaded = new SalonLook(CharacterFile.Load(temp.Target));
        Assert.Equal(version, loaded.Character!.Version);
        Assert.Equal(501812, loaded.Get("bodyPaintPart"));
        Assert.Equal(0.75f, CharacterSurfaceSettings.FromCharacter(loaded.Character).Muscularity);
        if (version == 16) Assert.Equal(-90, loaded.Get("eyebrowDensity"));
        Assert.Equal(500091, loaded.Get("bodyPaint2Part"));
        Assert.Equal(201581, loaded.Get("innerwearPart"));
        Assert.Equal(new[] {1, 0, 2}, loaded.LayerOrder);
        Assert.True(loaded.HideInnerwear);
        Assert.Equal(-64, loaded.Values("posSliders")[3]);
        Assert.Equal(new[] { 55, 160, 17, 239 }, loaded.Values("ngsCOL2.hairColor1"));
        Assert.Equal("#11A037", loaded.ColorHex(Pso2ColorChannel.Hair1));
        Assert.Equal("#000000", new SalonLook(original).ColorHex(Pso2ColorChannel.Hair1));
        Assert.Equal(-55, loaded.ExpressionValue("irisSize"));
        Assert.Throws<IOException>(() => copy.Character!.Save(temp.Target, overwrite: false));
    }

    [Fact]
    public void InvalidOrderCannotDuplicateOrDropAPaint()
    {
        var look = new SalonLook();
        Assert.Equal(new[] {0, 1, 2}, look.LayerOrder);
        Assert.Throws<ArgumentException>(() => look.LayerOrder = [1, 1, 0]);
        look.LayerOrder = [2, 0, 1];
        Assert.Equal(new[] {2, 0, 1}, look.Copy().LayerOrder);
    }

    private sealed class TemporarySalonFiles : IDisposable
    {
        public string Source { get; } = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.fnpu");
        public string Target => Path.ChangeExtension(Source, ".fnp");
        public void Dispose()
        {
            File.Delete(Target);
            File.Delete(Source);
        }
    }
}
