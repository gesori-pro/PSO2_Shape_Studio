using System.Numerics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Pso2ShapeStudio.App.Localization;
using Pso2ShapeStudio.Character;
using Pso2ShapeStudio.Formats;
using Pso2ShapeStudio.GameData;
using Pso2ShapeStudio.Rigging;

namespace Pso2ShapeStudio.App;

public partial class MainWindow
{
    private SalonLook _look = new();
    private SalonPreview? _salon;
    private (Pso2DataLocator? Locator, SalonIndex? Index) _salonData;
    private readonly Dictionary<ModelEntry, (string Slot, int Offset, int Count)> _salonEntries = [];
    private bool _updatingSalon;

    private RenderModel DisplayedModel(ModelEntry entry)
    {
        var model = entry.Model;
        if (_salonEntries.TryGetValue(entry, out var part))
            return model.WithRemappedBones(Enumerable.Range((_skeleton?.Bones.Count ?? 0) + part.Offset, part.Count).ToArray());
        if (_salon?.BodyPaint is not { } paint) return model;
        return model with { Materials = model.Materials.Select(m => m.UsesSkinTexture ? m with { Paint = paint } : m).ToArray() };
    }

    private async Task<bool> ImportSalonAsync(string path, string[] files)
    {
        try
        {
            var look = new SalonLook(CharacterFile.Load(path), path);
            var keep = KeepWearCheck.IsChecked == true && Models.Any(entry => !_salonEntries.ContainsKey(entry));
            if (!await ApplySalonAsync(look, !keep, files)) return false;
            SidebarTabs.SelectedItem = SalonTab;
            SalonScroll.ScrollToHome();
            return true;
        }
        catch (Exception ex)
        {
            StatusText.Text = L(AppText.LoadFailed, ex.Message);
            return false;
        }
    }

    private List<string> SalonWear(SalonLook look, ModelCatalog catalog, Pso2DataLocator locator, SalonIndex index)
    {
        var files = new List<string>();
        void Add(string type, int id)
        {
            if (id <= 0 || index.Find(catalog, type, id) is not { } record ||
                locator.Resolve(record.FileName) is not { } file) return;
            files.Add(file.Path);
            files.AddRange(ResolveLinkedWear(record).Select(item => item.Path));
        }

        var outfit = look.Get("costumePart");
        if (SalonIndex.HasOuterwear(outfit))
        {
            Add("cast_body", outfit);
            if (files.Count != 0)
            {
                Add("cast_arms", look.Get("armPart"));
                Add("cast_legs", look.Get("legPart"));
                return files;
            }
            Add("costume", outfit);
            if (files.Count != 0) return files;
        }
        var baseId = look.Get("basewearPart");
        Add("basewear", baseId);
        // Setwear owns its outer layer. The saved outerwear slot can refer to a previous outfit.
        if (SalonIndex.HasOuterwear(outfit) && index.Find(catalog, "basewear", baseId)?.ObjectType != "setwear")
            Add("outerwear", outfit);
        return files;
    }

    private SalonIndex GetSalonIndex(Pso2DataLocator locator)
    {
        if (_salonData.Locator != locator) _salonData = (locator, new SalonIndex(locator));
        return _salonData.Index!;
    }

    private async Task<bool> ApplySalonAsync(SalonLook look, bool loadWear = false, string[]? files = null)
    {
        IsEnabled = false;
        StatusText.Text = L(AppText.ReadingFiles);
        try
        {
            var character = look.Character;
            var colors = character == null ? _characterColors : CharacterColorPalette.FromCharacter(character);
            var proportions = character == null ? null : Proportions.Compute(character);
            var surface = character == null ? _characterSurface : CharacterSurfaceSettings.FromCharacter(character);
            var paths = files?.ToList() ?? [];
            var explicitWear = paths.Any(path => IsArchivePath(path) || Extension(path) == ".aqp");
            var replace = loadWear || explicitWear;
            SalonPreview? preview = null;
            if (_dataLocator is { } locator && _catalog is { Exists: true } catalog)
            {
                preview = await Task.Run(() =>
                {
                    var previous = files == null && _salonData.Locator == locator ? _salon : null;
                    var index = GetSalonIndex(locator);
                    if (loadWear && !explicitWear) paths.AddRange(SalonWear(look, catalog, locator, index));
                    return SalonPreview.Load(look, colors, catalog, locator, index, previous);
                });
            }

            if (replace && !paths.Any(path => IsArchivePath(path) || Extension(path) == ".aqp"))
            {
                if (_skeleton == null || preview != null)
                    throw new InvalidDataException(L(preview == null ? AppText.DataFolderHelp : AppText.NoLoadableData));
                replace = false;
            }
            if (paths.Count > 0 && !await LoadPathsAsync(paths, replaceWear: replace, optionalPartners: !explicitWear))
                return false;

            if (files != null) ResetSalonSearch();
            _look = look;
            _salon = preview;
            if (character != null)
            {
                _proportions = proportions;
                _characterColors = colors;
                _characterColorsFromFile = true;
                _characterSurface = surface;
                Viewport.SetCharacterColors(colors);
                Viewport.SetCharacterSurface(surface);
                BasewearOrnament1CheckBox.IsChecked = !look.Hidden("hideBasewearOrnament1", 0);
                BasewearOrnament2CheckBox.IsChecked = !look.Hidden("hideBasewearOrnament2", 1);
                OuterwearOrnamentCheckBox.IsChecked = !look.Hidden("hideOuterwearOrnament", 6);
            }
            var skin = look.Get("skinTextureSet");
            if (skin != 0)
            {
                _applyingSkinSelections = true;
                try
                {
                    if (SkinType1Options.FirstOrDefault(s => s.Id == skin) is { } skin1 && SkinType1ComboBox.SelectedItem != skin1)
                    {
                        SkinType1ComboBox.SelectedItem = skin1;
                        await ApplySkinSelectionAsync(Pso2BodyType.Type1, saveSettings: false);
                    }
                    if (SkinType2Options.FirstOrDefault(s => s.Id == skin) is { } skin2 && SkinType2ComboBox.SelectedItem != skin2)
                    {
                        SkinType2ComboBox.SelectedItem = skin2;
                        await ApplySkinSelectionAsync(Pso2BodyType.Type2, saveSettings: false);
                    }
                }
                finally { _applyingSkinSelections = false; }
            }

            var hidden = _salonEntries.Where(p => !p.Key.Visible).Select(p => p.Value.Slot).ToHashSet();
            foreach (var entry in _salonEntries.Keys)
            {
                entry.VisibilityChanged -= ModelVisibilityChanged;
                Models.Remove(entry);
            }
            _salonEntries.Clear();
            var offset = 0;
            foreach (var part in preview?.Parts ?? [])
            {
                var entry = new ModelEntry(part.Model, _language) { Visible = replace || !hidden.Contains(part.Slot) };
                entry.VisibilityChanged += ModelVisibilityChanged;
                Models.Add(entry);
                var count = part.Rig.Skeleton.Bones.Count;
                _salonEntries[entry] = (part.Slot, offset, count);
                offset += count;
            }
            RefreshOrnamentControls();
            RefreshViewportModels();
            RebuildPose();
            Viewport.FrameCharacter = character != null;
            if (replace && character != null) Viewport.ResetCamera();
            UpdateCommandAvailability();
            SyncSalon();
            StatusText.Text = SalonStatus.Text?.Replace("\n", "   ");
            return true;
        }
        catch (Exception ex)
        {
            StatusText.Text = L(AppText.LoadFailed, ex.Message);
            SyncSalon();
            return false;
        }
        finally { IsEnabled = true; }
    }

    private static readonly (string Field, string Type, int Slot)[] Slots =
    [
        ("bodyPaintPart", "bodypaint", 1), ("bodyPaint2Part", "bodypaint", 2), ("innerwearPart", "innerwear", 0),
        ("makeup1Part", "facepaint", 1), ("makeup2Part", "facepaint", 2),
        ("faceTypePart", "face", 0), ("hairPart", "hair", 0), ("faceTexPart", "face_texture", 0),
        ("eyePart", "eye", 1), ("leftEyePart", "eye", 2),
        ("eyebrowPart", "eyebrow", 0), ("eyelashPart", "eyelash", 0),
        ("earsPart", "ear", 0), ("hornPart", "horn", 0), ("teethPart", "teeth", 0),
        ("skinTextureSet", "skin", 0), ("basewearPart", "basewear", 0), ("costumePart", "outerwear", 0),
        .. Enumerable.Range(1, 18).Select(i => ($"acc{i}Part", "accessory", i))
    ];
    private static readonly int[][] Orders = [[0,1,2], [0,2,1], [1,0,2], [1,2,0], [2,0,1], [2,1,0]];
    private static readonly string[] Expressions =
        ["faceNatural", "faceSmile", "faceAngry", "faceSad", "faceSus", "faceEyesClosed",
         "faceSmile2", "faceWink", "faceCustom1", "faceCustom2", "faceCustom3"];
    private readonly List<(string Field, int Component, string Label)> _salonFields = [];
    private Pso2ColorChannel SelectedChannel => (Pso2ColorChannel)(SalonChannel.SelectedIndex + 1);

    private void InitializeSalon()
    {
        PickPaint1.Click += (_, _) => ChooseSlot(0);
        PickPaint2.Click += (_, _) => ChooseSlot(1);
        PickInner.Click += (_, _) => ChooseSlot(2);
        SalonSlot.SelectionChanged += (_, _) =>
        {
            if (_updatingSalon || SalonSlot.SelectedIndex < 0) return;
            SalonQuery.Text = "";
            ResetSalonSearch();
            ShowSalonItem();
            UpdateSalonGroups(Slots[SalonSlot.SelectedIndex].Type == "accessory");
        };
        SalonSearch.Click += async (_, _) => await SearchSalon();
        SalonQuery.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; await SearchSalon(); }
        };
        SalonResults.SelectionChanged += (_, _) => SalonApply.IsEnabled = SalonResults.SelectedItem != null;
        SalonResults.DoubleTapped += async (_, _) => await SetSalonItem(false);
        SalonApply.Click += async (_, _) => await SetSalonItem(false);
        SalonClear.Click += async (_, _) => await SetSalonItem(true);
        PaintOrder.SelectionChanged += async (_, _) =>
        {
            if (_updatingSalon || PaintOrder.SelectedIndex < 0) return;
            var look = _look.Copy();
            look.LayerOrder = Orders[PaintOrder.SelectedIndex];
            await ApplySalonAsync(look);
        };
        HideInnerCheck.Click += async (_, _) =>
        {
            var look = _look.Copy();
            look.HideInnerwear = HideInnerCheck.IsChecked == true;
            await ApplySalonAsync(look);
        };
        FaceCamera.Click += (_, _) => FocusSalonFace();
        ExpressionBox.SelectionChanged += async (_, _) =>
        {
            if (_updatingSalon || ExpressionBox.SelectedIndex < 0) return;
            var look = _look.Copy();
            look.Expression = Expressions[ExpressionBox.SelectedIndex];
            await ApplySalonAsync(look);
        };
        SalonChannel.SelectionChanged += (_, _) => ShowSalonColor();
        SalonHex.TextChanged += (_, _) =>
        {
            OptionsWindow.UpdateColorPreview(SalonHex.Text, SalonSwatch);
            SalonColorApply.IsEnabled = CharacterColorPalette.TryParseSrgbHex(SalonHex.Text, out _);
        };
        SalonColorApply.Click += async (_, _) =>
        {
            if (!CharacterColorPalette.TryParseSrgbHex(SalonHex.Text, out _)) return;
            var look = _look.Copy();
            look.SetColor(SelectedChannel, SalonHex.Text!);
            await ApplySalonAsync(look);
        };
        SalonGroup.SelectionChanged += (_, _) =>
        {
            if (!_updatingSalon) UpdateSalonFields(0);
        };
        SalonField.SelectionChanged += (_, _) => ShowSalonField();
        SalonSlider.ValueChanged += (_, _) => SalonNumber.Value = (decimal)Math.Round(SalonSlider.Value);
        SalonNumber.ValueChanged += (_, _) => SalonSlider.Value = (double)(SalonNumber.Value ?? 0);
        SalonChange.Click += async (_, _) =>
        {
            if (SalonField.SelectedIndex < 0 || SalonNumber.Value is not decimal value) return;
            var look = _look.Copy();
            var (field, component, _) = _salonFields[SalonField.SelectedIndex];
            if (component < 0) look.Set(field, (int)value);
            else look.SetComponent(field, component, (int)value);
            await ApplySalonAsync(look);
        };
    }

    private void LocalizeSalon()
    {
        _updatingSalon = true;
        SalonTab.Header = L(AppText.Salon);
        SalonOpen.Content = L(AppText.LoadCharacter);
        SalonSave.Content = L(AppText.SalonSave);
        KeepWearCheck.Content = L(AppText.SalonKeep);
        PaintTitle.Text = L(AppText.SalonPaint);
        var layers = new[] { AppLocalizer.ObjectTypeName(_language, "innerwear"),
            L(AppText.PaintSlot, 1), L(AppText.PaintSlot, 2) };
        PickInner.Content = layers[0];
        PickPaint1.Content = layers[1];
        PickPaint2.Content = layers[2];
        OrderTitle.Text = L(AppText.PaintOrder);
        PaintOrder.ItemsSource = Orders.Select(order => string.Join("  ›  ", order.Select(i => layers[i]))).ToArray();
        HideInnerCheck.Content = L(AppText.HideInner);
        var slot = SalonSlot.SelectedIndex;
        SalonSlot.ItemsSource = Slots.Select(s => s.Type == "eye"
            ? L(s.Slot == 1 ? AppText.SalonRightEye : AppText.SalonLeftEye)
            : AppLocalizer.ObjectTypeName(_language, s.Type) + (s.Slot > 0 ? $" {s.Slot}" : "")).ToArray();
        SalonSlot.SelectedIndex = Math.Max(0, slot);
        SalonSearch.Content = L(AppText.Search);
        SalonQuery.PlaceholderText = L(AppText.SearchPlaceholder);
        SalonApply.Content = SalonChange.Content = SalonColorApply.Content = L(AppText.SalonApply);
        SalonColors.Header = L(AppText.SalonColors);
        var channel = SalonChannel.SelectedIndex;
        SalonChannel.ItemsSource = L(AppText.SalonChannels).Split(',');
        SalonChannel.SelectedIndex = channel < 0 ? (int)Pso2ColorChannel.Hair1 - 1 : channel;
        SalonClear.Content = L(AppText.SalonClear);
        FaceCamera.Content = L(AppText.FaceCamera);
        SalonAdjust.Header = L(AppText.SalonAdjust);
        foreach (var result in SalonResults.Items.OfType<ModelSearchResultViewModel>()) result.SetLanguage(_language);
        SyncSalon();
    }

    private void SyncSalon()
    {
        _updatingSalon = true;
        try
        {
            var character = _look.Character;
            SalonSave.IsEnabled = character != null;
            PaintOrder.SelectedIndex = Array.FindIndex(Orders, order => order.SequenceEqual(_look.LayerOrder));
            HideInnerCheck.IsChecked = _look.HideInnerwear;
            var expressionNames = L(AppText.SalonExpressions).Split(',');
            ExpressionBox.ItemsSource = character is { Version: < 16 } ? expressionNames.Take(10).ToArray() : expressionNames;
            ExpressionBox.SelectedIndex = Array.IndexOf(Expressions, _look.Expression);
            ExpressionBox.IsEnabled = character != null && _salon?.Parts.Any(p => p.Slot == "faceTypePart") == true;
            FaceCamera.IsEnabled = _skeleton != null;
            SalonStatus.Text = (_look.SourcePath == null ? "" : Path.GetFileName(_look.SourcePath) + "\n") +
                (_salon == null ? L(AppText.SalonStart) : L(AppText.SalonStatus,
                    _salon.LoadedLayers.Count(i => i > 0), _salon.MakeupCount,
                    _salon.Parts.Count(p => p.Rig.Part == "accessory")));
            SalonMissing.IsVisible = _salon?.Missing.Count > 0;
            SalonMissing.Text = _salon == null ? "" : L(AppText.SalonMissing, string.Join(", ",
                _salon.Missing.Distinct().Select(p => $"{AppLocalizer.ObjectTypeName(_language, p.Type)} {p.Details}")));
            ShowSalonItem();
            SalonAdjust.IsVisible = SalonColors.IsVisible = character != null;
            ShowSalonColor();
            UpdateSalonGroups();
        }
        finally { _updatingSalon = false; }
    }

    private void ShowSalonColor()
    {
        if (_look.Character == null || SalonChannel.SelectedIndex < 0) return;
        var hex = _look.ColorHex(SelectedChannel);
        SalonHex.IsEnabled = hex != null;
        SalonHex.Text = hex;
    }

    private void UpdateSalonGroups(bool selectAccessory = false)
    {
        if (_look.Character == null || SalonSlot.SelectedIndex < 0) return;
        var (field, type, slot) = Slots[SalonSlot.SelectedIndex];
        var accessory = type == "accessory" && _look.Get(field) > 0 &&
            _salon?.FixedAccessories.Contains(slot) == false && _look.Values("posSliders").Length >= 3 * slot;
        var groups = L(AppText.SalonGroups).Split(',');
        var group = accessory && selectAccessory ? 3 : SalonGroup.SelectedIndex;
        var selected = group == SalonGroup.SelectedIndex ? SalonField.SelectedIndex : 0;
        if (accessory) groups[3] += $" {slot}";
        SalonAdjust.Header = accessory ? groups[3] + " / " + L(AppText.SalonAdjust) : L(AppText.SalonAdjust);
        var wasUpdating = _updatingSalon;
        _updatingSalon = true;
        SalonGroup.ItemsSource = accessory ? groups : groups[..3];
        SalonGroup.SelectedIndex = group is 1 or 2 || (accessory && group == 3) ? group : 0;
        _updatingSalon = wasUpdating;
        UpdateSalonFields(selected);
    }

    private void UpdateSalonFields(int selected)
    {
        if (_look.Character is not { } character || SalonGroup.SelectedIndex < 0) return;
        _salonFields.Clear();
        if (SalonGroup.SelectedIndex == 3)
        {
            var offset = (Slots[SalonSlot.SelectedIndex].Slot - 1) * 3;
            var labels = L(AppText.SalonTransforms).Split(',');
            string[] fields = ["posSliders", "rotSliders", "scaleSliders"];
            for (var i = 0; i < fields.Length; i++)
            for (var axis = 0; axis < 3; axis++)
                _salonFields.Add((fields[i], offset + axis, $"{labels[i]} {"XYZ"[axis]}"));
        }
        else
        {
            IEnumerable<string> fields = SalonGroup.SelectedIndex switch
            {
                1 => SalonMotion.FaceSliders.Select(s => s.Field).Where(f => f.StartsWith('@')).Concat(["@irisSize", "@pupilShape"]),
                2 => (_proportions?.Sliders.Select(s => s.Field) ?? []).Concat(["baseDOC.muscleMass", "skinGloss"]),
                _ => SalonMotion.FaceSliders.Select(s => s.Field).Where(f => f.Length > 0 && !f.StartsWith('@'))
                    .Concat(["eyeSize", "eyebrowDensity", "hairAdjust", "facePaint1Opacity", "facePaint2Opacity",
                        "ear_hornVerts.X", "ear_hornVerts.Y", "ear_hornVerts.Z", "horns.X", "horns.Y", "horns.Z"])
            };
            foreach (var f in fields.Distinct())
            {
                var field = f.StartsWith('@') ? _look.ExpressionField(f[1..]) : character.FindField(f);
                if (field == null) continue;
                var parts = field.Split('.');
                var axis = parts[^1] is "X" or "Y" or "Z" ? " " + parts[^1] : "";
                var name = axis.Length == 0 ? parts[^1] : parts[^2];
                _salonFields.Add((field, -1, AppLocalizer.ShapeName(_language, "salon." + name, name) + axis));
            }
        }
        SalonField.ItemsSource = _salonFields.Select(f => f.Label).ToArray();
        SalonField.SelectedIndex = _salonFields.Count == 0 ? -1 : Math.Clamp(selected, 0, _salonFields.Count - 1);
        ShowSalonField();
    }

    private void FocusSalonFace()
    {
        var head = _skeleton?.Bones.FirstOrDefault(b => b.Name == "head") ??
                   _skeleton?.Bones.FirstOrDefault(b => b.Name == "neck");
        if (head != null && _skinMatrices != null)
            Viewport.FocusFace(Vector3.Transform(head.WorldBind.Translation, _skinMatrices[head.Index]));
    }

    private void ShowSalonField()
    {
        var i = SalonField.SelectedIndex;
        SalonChange.IsEnabled = i >= 0 && i < _salonFields.Count;
        if (!SalonChange.IsEnabled) return;
        var (field, component, _) = _salonFields[i];
        var minimum = SalonMotion.FaceSliders.Any(s => s.Field.StartsWith('@') && s.Low == 0 &&
            field.EndsWith("." + s.Field[1..], StringComparison.Ordinal)) ? 0 : -127;
        var maximum = 127;
        if (field == "baseDOC.muscleMass") (minimum, maximum) = (0, (int)CharacterSurfaceSettings.MaximumMuscleMass);
        if (field == "eyebrowDensity") (minimum, maximum) = (-100, 100);
        SalonSlider.Maximum = maximum;
        SalonNumber.Maximum = maximum;
        SalonSlider.Minimum = minimum;
        SalonNumber.Minimum = minimum;
        SalonNumber.Value = component < 0 ? _look.Get(field) : _look.Values(field)[component];
    }

    private async void ChooseSlot(int index)
    {
        SalonSlot.SelectedIndex = index;
        SalonQuery.Text = "";
        await SearchSalon();
        SalonQuery.Focus();
    }

    private void ResetSalonSearch()
    {
        SalonResults.ItemsSource = null;
        SalonResults.IsVisible = SalonApply.IsVisible = false;
    }

    private void ShowSalonItem()
    {
        if (SalonSlot.SelectedIndex < 0) return;
        var (field, type, slot) = Slots[SalonSlot.SelectedIndex];
        var id = _look.Get(field);
        if (type == "face_texture" && _look.Get("faceTypePart") >= 100000)
        {
            CurrentSalonItem.Text = L(AppText.SalonEmbeddedFace);
            SalonClear.IsEnabled = SalonSearch.IsEnabled = SalonQuery.IsEnabled = false;
            return;
        }
        if ((type == "bodypaint" && id == 10000) || (type == "outerwear" && !SalonIndex.HasOuterwear(id))) id = 0;
        if (type == "outerwear" && _catalog is { Exists: true } data && _salonData.Index is { } index &&
            (index.Find(data, "basewear", _look.Get("basewearPart"))?.ObjectType == "setwear" ||
             index.Find(data, "cast_body", id) != null || index.Find(data, "costume", id) != null))
        {
            CurrentSalonItem.Text = L(AppText.SalonOnePiece);
            SalonClear.IsEnabled = SalonSearch.IsEnabled = SalonQuery.IsEnabled = false;
            return;
        }
        var usable = _look.Character == null || _look.Character.FindField(field) != null;
        SalonClear.IsEnabled = usable && id > 0 && type is not ("basewear" or "face" or "eye" or "skin");
        SalonSearch.IsEnabled = SalonQuery.IsEnabled = usable;
        var item = _catalog is { Exists: true } catalog ? _salonData.Index?.Find(catalog, type, id) : null;
        CurrentSalonItem.Text = id == 0 ? L(AppText.SalonNone) : item == null ? id.ToString()
            : $"{new ModelSearchResultViewModel(item, null, _language).DisplayName}   #{id}";
        if (type == "accessory" && _salon?.FixedAccessories.Contains(slot) == true)
            CurrentSalonItem.Text += "\n" + L(AppText.SalonFixed);
    }

    private async Task SearchSalon()
    {
        ResetSalonSearch();
        if (_catalog is not { Exists: true } || _dataLocator == null)
        {
            StatusText.Text = L(AppText.DataFolderHelp);
            return;
        }
        try
        {
            var (_, type, _) = Slots[SalonSlot.SelectedIndex];
            var query = (SalonQuery.Text ?? "").Trim();
            string[] types = type switch
            {
                "basewear" => ["basewear", "setwear"],
                "hair" when query.Length > 0 => ["hair", "face"],
                _ => [type]
            };
            IEnumerable<ModelCatalogRecord> records = _catalog.Search(query, 100, types, preferNgs: true);
            if (int.TryParse(query, out var id) && id > 0 && !records.Any(r => r.Id == id))
            {
                // An outfit opened directly has not populated the character's CMX links yet.
                var locator = _dataLocator;
                IsEnabled = false;
                try
                {
                    var index = await Task.Run(() => GetSalonIndex(locator));
                    if (index.Find(_catalog, type, id) is { } variant)
                        records = records.Prepend(variant with { Id = id });
                }
                finally { IsEnabled = true; }
            }
            var items = records.Where(r => r.ObjectType != "face" || SalonIndex.IsCastHead(r.Id) == (type == "hair"))
                .Where(r => type is not ("bodypaint" or "innerwear" or "skin") || r.Id >= 100000)
                .Select(record => new ModelSearchResultViewModel(record, _dataLocator.Resolve(record.FileName), _language))
                .Where(s => s.ResolvedPath != null).ToArray();
            SalonResults.ItemsSource = items;
            SalonResults.IsVisible = SalonApply.IsVisible = items.Length > 0;
            var current = _look.Get(Slots[SalonSlot.SelectedIndex].Field);
            var selected = Array.FindIndex(items, item => item.Record.Id == current);
            SalonResults.SelectedIndex = items.Length == 1 || (items.Length > 0 && items[0].Record.Id == id) ? 0 : selected;
            SalonApply.IsEnabled = SalonResults.SelectedItem != null;
            StatusText.Text = L(AppText.SearchResultCount, items.Length);
        }
        catch (Exception ex) { StatusText.Text = L(AppText.ModelSearchFailed, ex.Message); }
    }

    private async Task SetSalonItem(bool clear)
    {
        if (!IsEnabled || SalonSlot.SelectedIndex < 0) return;
        var item = SalonResults.SelectedItem as ModelSearchResultViewModel;
        if (item == null && !clear) return;
        var (field, type, _) = Slots[SalonSlot.SelectedIndex];
        if (_look.Character is { } c && c.FindField(field) == null) return;
        var look = _look.Copy();
        var noOuter = look.Get("baseDOC.gender") == 0 ? 20000 : 30000;
        var empty = type == "bodypaint" ? 10000 : type == "outerwear" ? noOuter : 0;
        look.Set(field, clear ? empty : item!.Record.Id);
        if (type == "basewear" && _catalog is { } data && _salonData.Index is { } index)
        {
            var outfit = look.Get("costumePart");
            if (item?.Record.ObjectType == "setwear" || index.Find(data, "cast_body", outfit) != null ||
                index.Find(data, "costume", outfit) != null) look.Set("costumePart", noOuter);
        }
        if (await ApplySalonAsync(look, type is "basewear" or "outerwear"))
            ResetSalonSearch();
    }

    private async void SaveSalonCopy(object? sender, RoutedEventArgs e)
    {
        if (_look.Character is not { } character || _look.SourcePath is not { } path) return;
        var ext = Extension(path).TrimEnd('u');
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L(AppText.SalonSave),
            SuggestedFileName = Path.GetFileNameWithoutExtension(path) + "_salon" + ext,
            DefaultExtension = ext[1..],
            FileTypeChoices = [new FilePickerFileType(L(AppText.CharacterPickerType)) { Patterns = ["*" + ext] }],
        });
        if (file == null) return;
        try
        {
            var target = file.Path.LocalPath;
            if (Extension(target) != ext) throw new InvalidDataException();
            character.Save(target, overwrite: false);
            StatusText.Text = L(AppText.SalonSaved, target);
        }
        catch (Exception ex) { StatusText.Text = L(AppText.SalonSaveError, ext, ex.Message); }
    }
}
