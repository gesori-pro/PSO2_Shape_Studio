using System.Numerics;
using Pso2ShapeStudio.Character;

namespace Pso2ShapeStudio.Formats;

public sealed record SalonMaps(RenderTexture Diffuse, RenderTexture? Mask = null,
    RenderTexture? Normal = null, RenderTexture? Multi = null, RenderTexture? Coverage = null, RenderTexture? Glint = null)
{
    public static SalonMaps Load(string path, int adjustedId)
    {
        var entries = IceArchive.Load(path).Entries
            .Where(e => e.Name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.Name.Contains($"_{adjustedId}_", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        RenderTexture? Read(char channel)
        {
            var entry = entries.FirstOrDefault(e => AqpLoader.ChannelStem(e.Name).EndsWith($"_{channel}", StringComparison.OrdinalIgnoreCase));
            return entry is null ? null : DdsTextureDecoder.Decode(entry.Name, entry.Data);
        }
        return new(Read('d') ?? throw new InvalidDataException($"Missing diffuse DDS for {adjustedId}."),
            Read('m'), Read('n'), Read('s'), Read('l'), Read('v'));
    }
}

// Rectangles are in DDS coordinates (top left). The renderer flips the finished maps once.
public sealed record SalonPaint(SalonMaps Maps, Pso2ColorMapping Colors, float Opacity = 1, Vector4? Rect = null)
{
    // Precompose once per change. _l.r/g/b cover the diffuse, normal and multi maps independently.
    // Premultiplied channels also avoid dark borders when the GPU filters the finished texture.
    public static RenderTextureSet? Composite(IReadOnlyList<SalonPaint> bottomToTop,
        CharacterColorPalette palette, RenderTexture? face = null)
    {
        if (bottomToTop.Count == 0) return null;
        var width = face?.Width ?? bottomToTop.Max(p => p.Maps.Diffuse.Width);
        var height = face?.Height ?? bottomToTop.Max(p => p.Maps.Diffuse.Height);
        RenderTexture Make(string name) => new(name, width, height, new byte[checked(width * height * 4)]);
        var color = Make("salon_d");
        var factors = Make("salon_l");
        var normals = face is null && bottomToTop.Any(p => p.Maps.Normal != null) ? Make("salon_n") : null;
        var multi = face is null && bottomToTop.Any(p => p.Maps.Multi != null) ? Make("salon_s") : null;
        foreach (var paint in bottomToTop)
        {
            var maps = paint.Maps;
            var rect = paint.Rect ?? new Vector4(0, 0, 1, 1);
            var x0 = (int)MathF.Round(rect.X * width);
            var y0 = (int)MathF.Round(rect.Y * height);
            var w = (int)MathF.Round(rect.Z * width);
            var h = (int)MathF.Round(rect.W * height);
            if (w <= 0 || h <= 0) continue;
            var r = Tint(paint.Colors.Red);
            var g = Tint(paint.Colors.Green);
            Parallel.For(Math.Max(0, y0), Math.Min(height, y0 + h), y =>
            {
                for (var x = Math.Max(0, x0); x < Math.Min(width, x0 + w); x++)
                {
                    var target = 4 * (y * width + x);
                    var u = (x - x0 + 0.5f) / w;
                    var v = (y - y0 + 0.5f) / h;
                    var source = Sample(maps.Diffuse, u, v);
                    var coverage = face is null && maps.Coverage is { } layer
                        ? Sample(layer, u, v) : new Vector4(source.W);
                    if (coverage.X > 0)
                    {
                        if (maps.Mask is { } mask && paint.Colors.UsesAny)
                        {
                            var tint = Sample(mask, u, v);
                            if (paint.Colors.Red != 0) source = Vector4.Lerp(source, r, tint.X);
                            if (paint.Colors.Green != 0) source = Vector4.Lerp(source, g, tint.Y);
                        }
                        Over(color, target, source, Math.Clamp(coverage.X * paint.Opacity, 0, 1), factors, 0);
                    }
                    if (coverage.Y > 0 && maps.Normal != null && normals != null)
                        Over(normals, target, Sample(maps.Normal, u, v), coverage.Y, factors, 1);
                    if (coverage.Z > 0 && maps.Multi != null && multi != null)
                        Over(multi, target, Sample(maps.Multi, u, v), coverage.Z, factors, 2);
                }
            });
        }
        return new(color, factors, normals, multi);

        Vector4 Tint(Pso2ColorChannel channel)
        {
            var c = palette[channel];
            static float Encode(float value) => 0.005f + 0.99f * (value < 0.0031308f
                ? 12.92f * value : 1.055f * MathF.Pow(value, 1f / 2.4f) - 0.055f);
            return new(Encode(c.X), Encode(c.Y), Encode(c.Z), 1);
        }
    }

    private static Vector4 Sample(RenderTexture map, float u, float v)
    {
        var i = 4 * ((int)(v * map.Height) * map.Width + (int)(u * map.Width));
        return Read(map.RgbaPixels, i);
    }

    private static Vector4 Read(byte[] a, int i) => new Vector4(a[i], a[i + 1], a[i + 2], a[i + 3]) / 255f;

    private static void Over(RenderTexture output, int i, Vector4 value, float alpha, RenderTexture factors, int channel)
    {
        var bytes = output.RgbaPixels;
        var mixed = Vector4.Lerp(Read(bytes, i), value, alpha) * 255f + new Vector4(0.5f);
        bytes[i] = (byte)mixed.X;
        bytes[i + 1] = (byte)mixed.Y;
        bytes[i + 2] = (byte)mixed.Z;
        bytes[i + 3] = (byte)mixed.W;
        ref var coverage = ref factors.RgbaPixels[i + channel];
        coverage = (byte)(coverage + (255 - coverage) * alpha + 0.5f);
    }
}
