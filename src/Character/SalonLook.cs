namespace Pso2ShapeStudio.Character;

// Always edit a copy. A look without a character file can still dress a local AQP.
public sealed class SalonLook
{
    private readonly Dictionary<string, int> _overrides = [];
    public CharacterFile? Character { get; }
    public string? SourcePath { get; }
    public string Expression { get; set; } = "faceNatural";

    public SalonLook(CharacterFile? character = null, string? sourcePath = null)
    {
        Character = character?.Copy();
        SourcePath = sourcePath;
    }

    public SalonLook Copy()
    {
        var copy = new SalonLook(Character, SourcePath) { Expression = Expression };
        foreach (var (key, value) in _overrides) copy._overrides[key] = value;
        return copy;
    }

    public int Get(string field) => _overrides.TryGetValue(field, out var value)
        ? value : Character?.Number(field) ?? 0;

    public void Set(string field, int value)
    {
        if (Character?.FindField(field) is { } key)
            Character[key] = value;
        else if (Character is null)
            _overrides[field] = value;
        else
            throw new InvalidDataException($"Unknown character field {field}");
    }

    public int[] Values(string field) =>
        Character?.FindField(field) is { } key && Character[key] is object[] array
            ? array.Select(Convert.ToInt32).ToArray() : [];

    public void SetComponent(string field, int index, int value)
    {
        var values = Values(field);
        if (Character?.FindField(field) is not { } key || (uint)index >= values.Length)
            throw new ArgumentOutOfRangeException(nameof(index));
        values[index] = value;
        Character[key] = values;
    }

    public string? ColorHex(Pso2ColorChannel channel)
    {
        var bgr = Values(CharacterColorPalette.Field(channel));
        return bgr.Length < 3 ? null : $"#{bgr[2]:X2}{bgr[1]:X2}{bgr[0]:X2}";
    }

    public void SetColor(Pso2ColorChannel channel, string hex)
    {
        if (!CharacterColorPalette.TryParseSrgbHex(hex, out _)) throw new FormatException();
        var field = CharacterColorPalette.Field(channel);
        var bgr = Values(field);
        if (Character == null || bgr.Length < 3) throw new InvalidDataException(field);
        var rgb = Convert.FromHexString(hex.Trim().TrimStart('#'));
        (bgr[2], bgr[1], bgr[0]) = (rgb[0], rgb[1], rgb[2]);
        Character[field] = bgr;
    }

    public int[] LayerOrder
    {
        get
        {
            int[] order = [Get("priority1"), Get("priority2"), Get("priority3")];
            return order.Order().SequenceEqual([0, 1, 2]) ? order : [0, 1, 2];
        }
        set
        {
            if (!value.Order().SequenceEqual([0, 1, 2])) throw new ArgumentException("Invalid layer order.");
            for (var i = 0; i < 3; i++) Set($"priority{i + 1}", value[i]);
        }
    }

    public bool Hidden(string field, int bit) =>
        Get(field) != 0 || (Get("ngsVISI0") & (1 << bit)) != 0;

    public bool HideInnerwear
    {
        get => Hidden("hideInnerwear", 7);
        set
        {
            if (Character?.Contains("ngsVISI0") == true)
                Set("ngsVISI0", (Get("ngsVISI0") & 0x7F) | (value ? 0x80 : 0));
            else Set("hideInnerwear", value ? 1 : 0);
        }
    }

    public string? ExpressionField(string name)
    {
        if (Character == null) return null;
        var prefix = Expression.Replace("Custom", "Unused") + ".";
        return Character.Fields.FirstOrDefault(field =>
            (field.StartsWith(Expression + ".", StringComparison.Ordinal) ||
             field.StartsWith(prefix, StringComparison.Ordinal)) &&
            field.EndsWith("." + name, StringComparison.Ordinal));
    }

    public int ExpressionValue(string name) =>
        ExpressionField(name) is { } field ? Get(field) : 0;
}
