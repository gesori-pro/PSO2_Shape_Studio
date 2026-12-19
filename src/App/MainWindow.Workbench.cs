using System.Numerics;
using Avalonia.Controls;
using Pso2ShapeStudio.App.Localization;
using Pso2ShapeStudio.Rigging;

namespace Pso2ShapeStudio.App;

public partial class MainWindow
{
    // History entries share their document, so undoing an edit after Save As
    // compares against the file actually written, even across document loads.
    private sealed class AqmDocument
    {
        public string? Name { get; set; }
        public IReadOnlyDictionary<int, string>? Nodes { get; init; }
        public bool KeepForPreview { get; set; }
        public string? PreferredGroup { get; set; }
        public ShapeProfile Opened { get; set; } = new();
        public ShapeProfile Saved { get; set; } = new();
        public ShapeAdjustFile? SavedAdjust { get; set; }
        public ShapeHistoryState? Draft { get; set; }
        public bool IsDirty(ShapeProfile profile, ShapeAdjustFile? shape) =>
            !profile.ValueEquals(Saved) || shape != SavedAdjust;
    }

    private AqmDocument _document = new();
    private readonly Dictionary<ModelEntry, AqmDocument> _castParts = [];
    private bool IsDocumentDirty => _document.IsDirty(_profile, _shapeAdjust);
    private bool _syncingControls;
    private NumericUpDown[] _fields = [];
    private int _axisIndex;
    private ShapeGroupViewModel? SelectedGroup => GroupList.SelectedItem as ShapeGroupViewModel;

    private void InitializeWorkbench()
    {
        _fields = [ScaleXInput, ScaleYInput, ScaleZInput, PositionXInput, PositionYInput,
            PositionZInput, RotationXInput, RotationYInput, RotationZInput];
        foreach (var field in _fields)
        {
            field.GotFocus += (_, _) =>
            {
                _axisIndex = Array.IndexOf(_fields, field);
                RefreshAxis();
            };
        }

        GroupFilter.TextChanged += (_, _) => RefreshGroupList();
        GroupList.SelectionChanged += (_, _) =>
        {
            // Changing a numeric field's range can coerce its previous value
            // while Avalonia reconnects the two-way bindings to another bone.
            var updating = _updatingEditors;
            _updatingEditors = true;
            try
            {
                TransformGrid.DataContext = SelectedGroup;
                if (SelectedGroup is { } group) group.SetValue(_profile[group.Key]);
            }
            finally { _updatingEditors = updating; }
            RefreshWorkbench();
        };
        AxisSlider.ValueChanged += (_, _) =>
        {
            if (!_syncingControls && SelectedGroup is not null)
                SetAxisValue((decimal)AxisSlider.Value);
        };
        DecreaseAxis.Click += (_, _) => StepAxis(-1);
        IncreaseAxis.Click += (_, _) => StepAxis(1);
        RestoreAxis.Click += (_, _) =>
        {
            if (SelectedGroup is { } group)
                SetAxisValue((decimal)Component(_document.Opened[group.Key], _axisIndex));
        };
        RootLayout.SizeChanged += (_, _) => RootLayout.ColumnDefinitions[3].MaxWidth =
            Math.Clamp(RootLayout.Bounds.Width - 494, 400, 760);
        Viewport.CameraChanged += (_, _) => UpdateBoneMarker();
        Viewport.SizeChanged += (_, _) => UpdateBoneMarker();
    }

    private void LocalizeWorkbench()
    {
        GroupHeading.Text = L(AppText.BoneGroups);
        GroupFilter.PlaceholderText = L(AppText.FindBone);
        PreviewTitle.Text = L(AppText.ModelPreview);
        PreviewModelHeading.Text = L(AppText.TabModels);
        RestoreAxis.Content = L(AppText.RestoreOpenedValue);
    }

    private void RefreshGroupList(string? preferred = null)
    {
        preferred ??= SelectedGroup?.Key ?? "waist";
        var search = GroupFilter.Text?.Trim() ?? "";
        var groups = SliderGroups.Where(group => group.Label.Contains(search, StringComparison.OrdinalIgnoreCase)
            || group.Definition.LeftBone.Contains(search, StringComparison.OrdinalIgnoreCase)
            || group.Definition.RightBone?.Contains(search, StringComparison.OrdinalIgnoreCase) == true
            || group.Definition.NodeIds.Any(bone => bone.Key.Contains(search, StringComparison.OrdinalIgnoreCase)
                || bone.Value.ToString() == search)).ToArray();
        var sections = groups.GroupBy(group => group.Key switch
        {
            "clav" or "waist" or "spine2" or "hip" or "pelvis" or "hiptw" or "breast" or "breast2" or "cbreast2" => AppText.TorsoGroups,
            "upperarm" or "upperarmtw" or "forearm" or "hand" => AppText.ArmGroups,
            "bodyroot" or "thigh" or "thightw" or "thightw2" or "calf0" or "calf" or "foot" => AppText.LegGroups,
            _ => AppText.CustomGroups
        }).OrderBy(section => section.Key);
        groups = sections.SelectMany(section => section.Select((group, index) =>
        {
            group.SetSection(index == 0 ? L(section.Key) : null);
            return group;
        })).ToArray();
        GroupList.ItemsSource = groups;
        GroupList.SelectedItem = groups.FirstOrDefault(group => group.Key == preferred) ?? groups.FirstOrDefault();
    }

    private void RefreshWorkbench()
    {
        var dirty = IsDocumentDirty;
        DocumentName.Text = _document.Name ?? (_skeleton is null ? L(AppText.NoDocument) : SuggestedShapeFileName());
        DocumentStatus.Text = dirty ? L(AppText.UnsavedChanges) : "";
        DocumentStatus.IsVisible = dirty;
        foreach (var (entry, part) in _castParts)
        {
            var active = part == _document;
            entry.SetAqmState(active, active ? dirty :
                part.Draft is { } draft && part.IsDirty(draft.Profile, draft.ShapeAdjust));
        }
        var model = Models.FirstOrDefault(m => m.EditingAqm) ?? Models.FirstOrDefault(m => m.Visible);
        ModelSummary.Text = model?.DisplayName ?? "—";
        ToolTip.SetTip(ModelSummary, model?.Model.SourcePath);
        var group = SelectedGroup;
        GroupName.Text = group?.Label ?? L(AppText.NoMatchingGroups);
        BoneNames.Text = group?.Definition is { } def
            ? string.Join(" / ", new[] { def.LeftBone, def.RightBone }.OfType<string>()
                .Select(name => def.NodeIds.TryGetValue(name, out var id) ? $"{name}  [{id}]" : name)) : "";
        TransformGrid.IsVisible = AxisDetail.IsVisible = group is not null;
        var changed = SliderGroups.Where(g => _profile[g.Key] != _document.Saved[g.Key])
            .Select(g => g.Label).ToArray();
        ChangedGroups.Text = L(AppText.ChangedGroups, changed.Length) +
            (changed.Length == 0 ? "" : $"  {string.Join(", ", changed)}");
        RefreshAxis();
        UpdateBoneMarker();
    }

    private static bool SupportsAxis(ShapeGroupViewModel group, int index) => index switch
    {
        0 => group.SupportsScaleX,
        1 => group.SupportsScaleY,
        2 => group.SupportsScaleZ,
        < 6 => group.SupportsPosition,
        _ => group.ShowsRotation && group.SupportsRotation
    };

    private static float Component(ShapeValue value, int index) =>
        (index switch { < 3 => value.Scale, < 6 => value.Position, _ => value.EulerDegrees })[index % 3];

    private void RefreshAxis()
    {
        if (SelectedGroup is not { } group) return;
        if (!SupportsAxis(group, _axisIndex))
            _axisIndex = Enumerable.Range(0, 9).First(i => SupportsAxis(group, i));
        var row = _axisIndex / 3;
        foreach (var field in _fields)
            field.Classes.Set("selectedAxis", field == _fields[_axisIndex]);
        var (min, max, step, large) = row switch
        {
            0 => (group.ScaleMinimum, group.ScaleMaximum, group.ScaleStep, 0.1),
            1 => (-1d, 1d, 0.001, 0.01),
            _ => (-180d, 180d, 0.01, 0.1)
        };
        var current = Component(group.ToValue(), _axisIndex);
        var opened = Component(_document.Opened[group.Key], _axisIndex);
        _syncingControls = true;
        try
        {
            AxisSlider.Minimum = min;
            AxisSlider.Maximum = max;
            AxisSlider.ZeroSnapThreshold = row == 2 ? 1 : 0;
            AxisSlider.TickFrequency = AxisSlider.SmallChange = step;
            AxisSlider.LargeChange = large;
            AxisSlider.Value = current;
        }
        finally { _syncingControls = false; }
        var kind = row switch { 0 => group.ScaleLabel, 1 => group.PositionLabel, _ => group.RotationLabel };
        AxisHeading.Text = $"{kind}  {"XYZ"[_axisIndex % 3]}";
        AxisComparison.Text = L(AppText.AxisComparison, opened, current);
        RestoreAxis.IsEnabled = opened != current;
    }

    private void SetAxisValue(decimal value)
    {
        var field = _fields[_axisIndex];
        field.SetCurrentValue(NumericUpDown.ValueProperty, Math.Clamp(value, field.Minimum, field.Maximum));
    }

    private void StepAxis(int direction)
    {
        var field = _fields[_axisIndex];
        if (field.Value is { } value) SetAxisValue(value + direction * field.Increment);
    }

    private void UpdateBoneMarker()
    {
        var group = SelectedGroup;
        var bone = group is null ? null : _skeleton?.Bones.FirstOrDefault(b =>
            string.Equals(b.Name, group.Definition.LeftBone, StringComparison.OrdinalIgnoreCase));
        if (bone is null || _skinMatrices is null || bone.Index >= _skinMatrices.Count ||
            !Models.Any(m => m.Visible) || Viewport.ProjectBone(
                Vector3.Transform(bone.WorldBind.Translation, _skinMatrices[bone.Index])) is not { } point)
        {
            BoneMarker.IsVisible = false;
            return;
        }

        Canvas.SetLeft(BoneMarker, point.X - BoneMarker.Width / 2);
        Canvas.SetTop(BoneMarker, point.Y - BoneMarker.Height / 2);
        BoneMarker.IsVisible = true;
    }
}
