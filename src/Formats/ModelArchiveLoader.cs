namespace Pso2ShapeStudio.Formats;

using Pso2ShapeStudio.Character;

/// <summary>
/// Everything a model ICE yields in one pass. The shape-adjust and cloth
/// entries stay raw bytes: parsing them is the rigging module's business,
/// and keeping it out of here is what keeps Formats free of a dependency cycle.
/// </summary>
public sealed record GameModelArchive(
    string SourcePath,
    IReadOnlyList<RenderModel> Models,
    AqnSkeleton? Skeleton,
    byte[]? ShapeAdjustData,
    int EntryCount,
    int DdsCount,
    byte[]? ClothData = null,
    string? ShapeAdjustName = null,
    byte[]? FigureData = null);

public static class ModelArchiveLoader
{
    public static GameModelArchive Load(
        string path,
        Pso2ColorMapping? bodyColorMapping = null) =>
        LoadIfModel(path, bodyColorMapping)
        ?? throw new InvalidDataException($"ICE archive contains no AQP model: {path}");

    // Some linked underwear archives carry only DDS layers.
    public static GameModelArchive? LoadIfModel(string path, Pso2ColorMapping? bodyColorMapping)
    {
        var archive = IceArchive.Load(path);
        var entries = archive.Entries;
        var textures = entries
            .Where(entry => Extension(entry.Name) == ".dds")
            .GroupBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.First().Data,
                StringComparer.OrdinalIgnoreCase);

        var aqpEntries = entries.Where(entry => Extension(entry.Name) == ".aqp").ToArray();
        // Hair and accessories often include lower-detail copies in the same ICE.
        var stems = aqpEntries.Select(entry => Path.GetFileNameWithoutExtension(entry.Name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        aqpEntries = aqpEntries.Where(entry =>
        {
            var stem = Path.GetFileNameWithoutExtension(entry.Name);
            return !(stem.EndsWith("_l2", StringComparison.OrdinalIgnoreCase) ||
                     stem.EndsWith("_l3", StringComparison.OrdinalIgnoreCase)) || !stems.Contains(stem[..^3]);
        }).ToArray();
        if (aqpEntries.Length == 0) return null;

        var aqnEntries = entries.Where(entry => Extension(entry.Name) == ".aqn").ToArray();
        var models = aqpEntries.Select(entry => AqpLoader.Load(
            entry.Data,
            $"{archive.SourcePath}::{entry.Name}",
            textures,
            bodyColorMapping)).ToArray();

        var primaryStem = Path.GetFileNameWithoutExtension(aqpEntries[0].Name);
        var skeletonEntry = aqnEntries.FirstOrDefault(entry =>
                                string.Equals(
                                    Path.GetFileNameWithoutExtension(entry.Name),
                                    primaryStem,
                                    StringComparison.OrdinalIgnoreCase))
                            ?? aqnEntries.FirstOrDefault();
        var skeleton = skeletonEntry is null
            ? null
            : AqnSkeleton.Load(
                skeletonEntry.Data,
                $"{archive.SourcePath}::{skeletonEntry.Name}");

        var shapeEntry = entries.FirstOrDefault(entry =>
            entry.Name.EndsWith("_sa.aqm", StringComparison.OrdinalIgnoreCase));
        var clothEntries = entries.Where(entry => Extension(entry.Name) == ".fltd").ToArray();
        var clothEntry = clothEntries.FirstOrDefault(entry =>
                             string.Equals(
                                 Path.GetFileNameWithoutExtension(entry.Name),
                                 primaryStem,
                                 StringComparison.OrdinalIgnoreCase))
                         ?? clothEntries.FirstOrDefault();

        return new GameModelArchive(
            archive.SourcePath,
            models,
            skeleton,
            shapeEntry?.Data,
            entries.Count,
            textures.Count,
            clothEntry?.Data,
            shapeEntry?.Name,
            entries.FirstOrDefault(e => e.Name.EndsWith("_fig.aqm", StringComparison.OrdinalIgnoreCase))?.Data);
    }

    private static string Extension(string name) => Path.GetExtension(name).ToLowerInvariant();
}
