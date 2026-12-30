using AquaModelLibrary.Data.Utility;
using System.Numerics;

namespace Pso2ShapeStudio.GameData;

// Keep the small set of salon metadata separate from the searchable catalog.
// Existing databases can be used without a rebuild.
public sealed class SalonIndex
{
    public Dictionary<(string Type, int Id), ModelColorMapping> Colors { get; } = [];
    public Dictionary<int, Vector4> PaintRects { get; } = [];
    public Dictionary<int, int> Scalp { get; } = [];
    public Dictionary<int, (int Id, string Name, float Yaw)> FaceMotions { get; } = [];
    public Dictionary<int, (string Bone, string Node)[]> Attachments { get; } = [];

    private readonly Dictionary<(string Type, int Id), int> _links = [];

    public int BaseId(string type, int id) => _links.GetValueOrDefault((type, id), id);

    public ModelCatalogRecord? Find(ModelCatalog catalog, string type, int id)
    {
        if (id <= 0) return null;
        // Saved colour variants can have only a link entry and no searchable catalog row.
        var actual = BaseId(type, id);
        return catalog.FindByTypeAndId(type, actual)
               ?? type switch
               {
                   "basewear" => catalog.FindByTypeAndId("setwear", actual),
                   // The game stores CAST head parts in the hairstyle slot.
                   "hair" when IsCastHead(actual) => catalog.FindByTypeAndId("face", actual),
                   _ => null
               };
    }

    // The two "None" selections have real Classic archives, even when linked from NGS setwear.
    public static bool HasOuterwear(int? id) => id is > 0 and not (20000 or 30000);

    public static bool IsCastHead(int id) => id is >= 40000 and < 60000 or >= 300000 and < 500000;

    public SalonIndex(Pso2DataLocator locator)
    {
        var cmx = ReferenceGenerator.ExtractCMX(locator.BinPath)
            ?? throw new InvalidDataException("Missing character making index.");
        foreach (var (type, links) in new[]
        {
            ("basewear", cmx.baseWearIdLink), ("outerwear", cmx.outerWearIdLink),
            ("innerwear", cmx.innerWearIdLink), ("costume", cmx.costumeIdLink),
            ("cast_body", cmx.costumeIdLink), ("cast_arms", cmx.castArmIdLink),
            ("cast_legs", cmx.clegIdLink), ("accessory", cmx.accessoryIdLink),
        })
        foreach (var (id, link) in links) _links[(type, id)] = link.bcln.fileId;
        foreach (var (type, items) in new[] { ("bodypaint", cmx.bodyPaintDict), ("innerwear", cmx.innerWearDict) })
        foreach (var (id, item) in items)
        {
            var map = item.bbly.maskColorMapping;
            Colors[(type, id)] = new((int)map.redIndex, (int)map.greenIndex, 0, 0);
        }
        foreach (var (id, item) in cmx.fcpDict)
        {
            var f = item.fcp;
            Colors[("facepaint", id)] = new(f.unkInt0, f.unkInt1, 0, 0);
            var rect = new Vector4(BitConverter.Int32BitsToSingle(f.unkInt2), BitConverter.Int32BitsToSingle(f.unkInt3),
                BitConverter.Int32BitsToSingle(f.unkInt4), BitConverter.Int32BitsToSingle(f.unkInt5));
            if (rect.X >= 0 && rect.Y >= 0 && rect.Z > 0 && rect.W > 0 &&
                rect.X + rect.Z <= 1.001f && rect.Y + rect.W <= 1.001f)
                PaintRects[id] = rect;
        }
        foreach (var (id, item) in cmx.ngsEarDict)
        {
            var map = item.ngsEar.maskColorMapping;
            Colors[("ear", id)] = new((int)map.redIndex, (int)map.greenIndex, (int)map.blueIndex, (int)map.alphaIndex);
        }
        foreach (var (id, item) in cmx.hairDict)
        {
            var map = item.hair.maskColorMapping;
            Colors[("hair", id)] = new(map.redIndex, map.greenIndex, map.blueIndex, map.alphaIndex);
            if (item.hair.unkInt1 > 0 && cmx.fcpDict.ContainsKey(item.hair.unkInt1))
                Scalp[id] = item.hair.unkInt1;
        }
        foreach (var (id, item) in cmx.faceDict)
        {
            var motion = item.face2.unkInt3;
            if (motion <= 0) continue;
            var yaw = BitConverter.Int32BitsToSingle(item.face2Split.unkInt6);
            FaceMotions[id] = (motion, cmx.fcmnDict.GetValueOrDefault(motion)?.proportionAnim ?? "",
                yaw is > 0 and <= MathF.PI / 4 ? yaw : 0);
        }
        foreach (var (id, a) in cmx.accessoryDict)
        {
            (string Bone, string Node)[] pairs = [
                (a.nodeAttach1, a.nodeAttach6), (a.nodeAttach2, a.nodeAttach7),
                (a.nodeAttach3, a.nodeAttach8), (a.nodeAttach4, a.nodeAttach9),
                (a.nodeAttach5, a.nodeAttach10)];
            Attachments[id] = pairs.Where(p => !string.IsNullOrWhiteSpace(p.Bone)
                && !string.IsNullOrWhiteSpace(p.Node)).ToArray();
        }
    }
}
