using System.Numerics;
using Pso2ShapeStudio.Character;
using Pso2ShapeStudio.Formats;
using Pso2ShapeStudio.GameData;
using Pso2ShapeStudio.Rigging;

namespace Pso2ShapeStudio.App;

internal sealed record SalonPart(string Slot, SalonRig Rig, RenderModel Model);

internal sealed class SalonPreview
{
    public List<SalonPart> Parts { get; } = [];
    public List<(string Type, string Details)> Missing { get; } = [];
    public HashSet<int> FixedAccessories { get; } = [];
    public RenderTextureSet? BodyPaint { get; private set; }
    public int[] LoadedLayers { get; private set; } = [];
    public int MakeupCount { get; private set; }
    public IReadOnlyList<SalonRig> Rigs { get; private set; } = [];
    // Keep only inputs used by this look. Swapping one part reuses the other decoded archives.
    private readonly List<SalonPaint> _bodyLayers = [];
    private readonly List<SalonPaint> _makeup = [];
    private RenderTexture? _face;
    private RenderTextureSet? _facePaint;
    private CharacterColorPalette _palette = CharacterColorPalette.Default;
    private readonly Dictionary<string, object> _assets = new(StringComparer.OrdinalIgnoreCase);

    public static SalonPreview Load(SalonLook look, CharacterColorPalette palette, ModelCatalog catalog,
        Pso2DataLocator locator, SalonIndex index, SalonPreview? previous)
    {
        var scene = new SalonPreview { _palette = palette };
        bool Unchanged(List<SalonPaint> layers, List<SalonPaint> old) =>
            layers.SequenceEqual(old) && layers.All(p =>
                palette[p.Colors.Red] == previous!._palette[p.Colors.Red] &&
                palette[p.Colors.Green] == previous._palette[p.Colors.Green]);
        T? Read<T>(string type, int id, Func<string, int, T> load) where T : class
        {
            if (id <= 0) return null;
            try
            {
                var record = index.Find(catalog, type, id);
                if (record != null && locator.Resolve(record.FileName) is { } file)
                {
                    var path = file.Path;
                    if (!scene._assets.TryGetValue(path, out var asset))
                    {
                        if (previous == null || !previous._assets.TryGetValue(path, out asset))
                            asset = load(path, record.AdjustedId);
                        scene._assets[path] = asset;
                    }
                    return (T)asset;
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                scene.Missing.Add((type, $"{id} ({e.Message})"));
                return null;
            }
            scene.Missing.Add((type, id.ToString()));
            return null;
        }

        SalonMaps? Maps(string type, int id) => Read(type, id, SalonMaps.Load);
        Pso2ColorMapping Colors(string type, int id)
        {
            var mapping = index.Colors.GetValueOrDefault((type, index.BaseId(type, id)));
            return new(Channel(mapping.Red), Channel(mapping.Green), Channel(mapping.Blue), Channel(mapping.Alpha));
        }

        var paint = scene._bodyLayers;
        var layers = new List<int>();
        foreach (var slot in look.LayerOrder.Reverse())
        {
            var type = slot == 0 ? "innerwear" : "bodypaint";
            var id = look.Get(slot switch { 0 => "innerwearPart", 1 => "bodyPaintPart", _ => "bodyPaint2Part" });
            if (slot == 0 ? look.HideInnerwear : id == 10000) continue;
            // Classic paint uses a different UV atlas. Never map it onto the NGS skin.
            if (id is > 0 and < 100000)
            {
                scene.Missing.Add((type, $"{id} (PSO2 Classic)"));
                continue;
            }
            if (Maps(type, id) is not { } maps) continue;
            layers.Add(slot);
            paint.Add(new SalonPaint(maps, Colors(type, id)));
        }
        scene.LoadedLayers = layers.ToArray();
        scene.BodyPaint = previous != null && Unchanged(paint, previous._bodyLayers)
            ? previous.BodyPaint : SalonPaint.Composite(paint, palette);

        var attach = look.Values("accessoryAttach");
        var choices = look.Values("accessoryColorChoices");
        var castHead = index.Find(catalog, "hair", look.Get("hairPart"))?.ObjectType == "face";
        if (!castHead)
        {
            Add("faceTypePart", "face");
            Add("earsPart", "ear");
            Add("teethPart", "teeth");
            Add("hornPart", "horn");
        }
        Add("hairPart", "hair");
        for (var i = 0; i < 18; i++) Add($"acc{i + 1}Part", "accessory", i);
        scene.Rigs = scene.Parts.Select(p => p.Rig).ToArray();
        return scene;

        void Add(string field, string type, int slot = 0)
        {
            var id = look.Get(field);
            var archive = Read(type, id, (path, _) => ModelArchiveLoader.Load(path));
            if (archive == null) return;
            if (archive.Skeleton is not { } skeleton)
            {
                scene.Missing.Add((type, $"{id} (AQN)"));
                return;
            }
            var motion = archive.FigureData;
            var yaw = 0f;
            var locals = new Dictionary<string, Matrix4x4>();
            try
            {
                if (type == "face" && index.FaceMotions.TryGetValue(id, out var face))
                {
                    yaw = face.Yaw;
                    var file = locator.Resolve($"character/making_reboot/pl_fm_{face.Id}.ice");
                    if (file != null)
                    {
                        if (previous?._assets.GetValueOrDefault(file.Path) is byte[] cached) motion = cached;
                        else
                        {
                            var name = string.IsNullOrEmpty(face.Name) ? $"pl_rfm_{face.Id}_00.aqm" : face.Name;
                            motion = IceArchive.Load(file.Path).Entries.FirstOrDefault(e =>
                                e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Data;
                        }
                        if (motion != null) scene._assets[file.Path] = motion;
                    }
                    if (motion == null) scene.Missing.Add((type, $"AQM {face.Id}"));
                }
                if (motion != null) locals = SalonMotion.Locals(motion, look, type, yaw, slot);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                scene.Missing.Add((type, $"{id} AQM ({e.Message})"));
            }
            var accessory = type == "accessory";
            if (accessory && motion == null) scene.FixedAccessories.Add(slot + 1);
            var rig = new SalonRig(type, skeleton, locals,
                accessory ? index.Attachments.GetValueOrDefault(index.BaseId(type, id)) ?? [] : [],
                accessory ? attach.ElementAtOrDefault(slot) : 0);
            foreach (var original in archive.Models)
            {
                var model = original;
                if (type == "face") model = Face(original);
                if (accessory)
                {
                    var tint = new Pso2ColorMapping(Channel(choices.ElementAtOrDefault(2 * slot)),
                        Channel(choices.ElementAtOrDefault(2 * slot + 1)));
                    if (tint.UsesAny) model = model with
                    {
                        Materials = model.Materials.Select(m => m with { ColorMapping = tint }).ToArray()
                    };
                }
                if (type is "hair" or "ear" or "horn")
                {
                    var hide = look.Hidden("hideHeadPartOrnament", 2);
                    var channels = Colors(type, id);
                    model = model with
                    {
                        Materials = model.Materials.Select(m => type switch
                        {
                            "hair" when castHead => m with
                            {
                                ColorMapping = new(Pso2ColorChannel.Cast1, Pso2ColorChannel.Cast2,
                                    Pso2ColorChannel.Cast3, Pso2ColorChannel.Cast4)
                            },
                            "ear" => m with { ColorMapping = channels.UsesAny ? channels : Skin, MultiplyColor = true },
                            "hair" when m.Name.StartsWith("skin", StringComparison.OrdinalIgnoreCase)
                                => m with { ColorMapping = Skin, MultiplyColor = true },
                            "hair" when m.HairAlpha != null && channels.UsesAny => m with { ColorMapping = channels },
                            _ => m
                        }).ToArray(),
                        Meshes = model.Meshes.Where(m => !hide || m.Part != Pso2MeshPart.HeadOrnament).ToArray()
                    };
                }
                scene.Parts.Add(new SalonPart(field, rig, model));
            }
        }

        RenderModel Face(RenderModel model)
        {
            var eye = Maps("eye", look.Get("eyePart"));
            var left = Maps("eye", look.Get("leftEyePart")) ?? eye;
            var brow = Maps("eyebrow", look.Get("eyebrowPart"));
            var lash = Maps("eyelash", look.Get("eyelashPart"));
            // NGS faces embed their own maps. A leftover Classic faceTexPart uses a different UV layout.
            var skin = look.Get("faceTypePart") < 100000 ? Maps("face_texture", look.Get("faceTexPart")) : null;
            var diffuse = skin?.Diffuse ?? model.Materials.FirstOrDefault(m => IsFace(m.Name))?.DiffuseTexture;
            var makeup = scene._makeup;
            foreach (var i in new[] { 0, 1, 2 })
            {
                var id = i == 0 ? index.Scalp.GetValueOrDefault(look.Get("hairPart")) : look.Get($"makeup{i}Part");
                if (Maps("facepaint", id) is not { } maps || diffuse == null) continue;
                var opacity = i == 0 ? 1 : 1 + Math.Clamp(look.Get($"facePaint{i}Opacity"), -127, 127) / 127f;
                var rect = index.PaintRects.TryGetValue(id, out var bounds) ? bounds : new Vector4(
                    0, 0.75f - (float)maps.Diffuse.Height / diffuse.Height,
                    (float)maps.Diffuse.Width / diffuse.Width, (float)maps.Diffuse.Height / diffuse.Height);
                makeup.Add(new SalonPaint(maps, Colors("facepaint", id), opacity, rect));
                if (i > 0) scene.MakeupCount++;
            }
            scene._face = diffuse;
            scene._facePaint = diffuse == null ? null :
                previous?._face == diffuse && Unchanged(makeup, previous._makeup)
                    ? previous._facePaint : SalonPaint.Composite(makeup, palette, diffuse);
            var size = IrisScale(look.Get("eyeSize")) * IrisScale(look.ExpressionValue("irisSize"));
            var pupil = look.ExpressionValue("pupilShape");
            var amount = Math.Min(1f, Math.Abs((float)pupil) / 127f);
            var scale = size * new Vector2(1 + 1.5f * amount, 1 - 0.1f * amount);
            if (pupil > 0) scale = new Vector2(scale.Y, scale.X);
            var materials = model.Materials.Select(material =>
            {
                var name = material.Name.ToLowerInvariant();
                if (IsFace(name))
                    return Replace(material, skin, Skin) with { MultiplyColor = true, Paint = scene._facePaint };
                if (name.Contains("tear_") || name.Contains("eye_"))
                {
                    var isLeft = name.Contains("_l");
                    var iris = isLeft ? left : eye;
                    if (name.Contains("tear_"))
                        return material with { DiffuseTexture = iris?.Glint, EyeGlint = (isLeft ? -0.5f : 0.5f) * (scale.X + scale.Y) };
                    return Replace(material, iris,
                        new(isLeft ? Pso2ColorChannel.LeftEye : Pso2ColorChannel.RightEye, 0));
                }
                if (name.Contains("eyebrow"))
                    return Replace(material, brow, new(Pso2ColorChannel.Eyebrow, 0)) with
                    {
                        AlphaScale = 1 + Math.Clamp(look.Get("eyebrowDensity"), -100, 100) / 100f
                    };
                if (name.Contains("eyelash") && !name.Contains("shadow"))
                    return Replace(material, lash, new(Pso2ColorChannel.Eyelash, 0));
                return material;
            }).ToArray();

            var neck = model.Meshes.Where(m => IsFace(materials[m.MaterialIndex].Name) && (int)m.Part is >= 1 and <= 4)
                .Select(m => (int)m.Part).DefaultIfEmpty().Min();
            var meshes = new List<RenderMesh>();
            foreach (var mesh in model.Meshes)
            {
                var name = materials[mesh.MaterialIndex].Name.ToLowerInvariant();
                if (IsFace(name) && (int)mesh.Part is >= 1 and <= 4 && (int)mesh.Part != neck) continue;
                if (name.Contains("tear_") && materials[mesh.MaterialIndex].DiffuseTexture == null) continue;
                if (name.Contains("eye_"))
                    meshes.Add(mesh with { Uv = mesh.Uv.Select(uv => (uv - new Vector2(0.5f)) * scale + new Vector2(0.5f)).ToArray() });
                else meshes.Add(mesh);
            }
            return model with { Materials = materials, Meshes = meshes.ToArray() };
        }
    }

    private static readonly Pso2ColorMapping Skin = new(Pso2ColorChannel.MainSkin, Pso2ColorChannel.SubSkin);
    private static bool IsFace(string name) => name.StartsWith("face", StringComparison.OrdinalIgnoreCase);
    private static Pso2ColorChannel Channel(int id) => id is >= 1 and <= 18 ? (Pso2ColorChannel)id : 0;
    private static float IrisScale(int slider) => 1 - Math.Clamp(slider, -127, 127) / (slider < 0 ? 508f : 762f);

    private static RenderMaterial Replace(RenderMaterial mat, SalonMaps? maps, Pso2ColorMapping mapping) =>
        mat with
        {
            UsesSkinTexture = false, ColorMapping = mapping,
            DiffuseTexture = maps?.Diffuse ?? mat.DiffuseTexture, MaskTexture = maps?.Mask ?? mat.MaskTexture,
            NormalTexture = maps?.Normal ?? mat.NormalTexture, MultiTexture = maps?.Multi ?? mat.MultiTexture
        };
}
