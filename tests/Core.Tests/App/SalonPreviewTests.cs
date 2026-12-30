using Pso2ShapeStudio.App;
using Pso2ShapeStudio.Character;
using Pso2ShapeStudio.GameData;

namespace Pso2ShapeStudio.Core.Tests.App;

public sealed class SalonPreviewTests
{
    [ExternalDataFact("PSO2_GAME_DIR")]
    public void FreshCatalogLoadsLinkedInnerwearFaceAndBothPaintLayers()
    {
        var folder = Directory.CreateTempSubdirectory("salon-");
        try
        {
            var data = new Pso2DataLocator(TestPaths.GameDirectory);
            var catalog = new ModelCatalog(Path.Combine(folder.FullName, "objects.db"));
            ModelCatalog.BuildFromGame(data, catalog.DatabasePath);
            var index = new SalonIndex(data);
            var look = new SalonLook { LayerOrder = [1, 0, 2] };
            look.Set("bodyPaintPart", 501812);
            look.Set("bodyPaint2Part", 500091);
            look.Set("innerwearPart", 201581);
            look.Set("faceTypePart", 200090);
            look.Set("makeup1Part", 100420);
            look.Set("makeup2Part", 100371);
            look.Set("hairPart", 101240);
            look.Set("acc1Part", 104450);

            SalonPreview Preview(SalonPreview? previous) =>
                SalonPreview.Load(look, CharacterColorPalette.Default, catalog, data, index, previous);
            var first = Preview(null);
            Assert.Empty(first.Missing);
            Assert.Equal(new[] { 2, 0, 1 }, first.LoadedLayers);
            Assert.NotNull(first.BodyPaint?.Diffuse);
            Assert.Equal(2, first.MakeupCount);
            Assert.Contains(first.Parts, p => p.Slot == "faceTypePart" && p.Model.Materials.Any(m => m.Paint != null));
            Assert.Contains(first.Parts, p => p.Slot == "hairPart" && p.Model.Materials.Any(m => m.HairAlpha != null));
            Assert.Contains(first.Parts, p => p.Slot == "acc1Part");

            look.Set("acc1Part", 0);
            var next = Preview(first);
            Assert.DoesNotContain(next.Parts, p => p.Slot == "acc1Part");
            Assert.Same(first.BodyPaint, next.BodyPaint);
            look.HideInnerwear = true;
            var hidden = Preview(next);
            Assert.Equal(new[] { 2, 1 }, hidden.LoadedLayers);
            Assert.NotSame(first.BodyPaint, hidden.BodyPaint);

            look.Set("bodyPaintPart", 9999);
            var classic = Preview(hidden);
            Assert.Contains(classic.Missing, p => p.Type == "bodypaint" && p.Details.Contains("9999"));
            Assert.Equal(new[] { 2 }, classic.LoadedLayers);
        }
        finally { folder.Delete(recursive: true); }
    }
}
