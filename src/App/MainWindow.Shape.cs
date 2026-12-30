using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Pso2ShapeStudio.App.Localization;
using Pso2ShapeStudio.App.Rendering;
using Pso2ShapeStudio.Character;
using Pso2ShapeStudio.GameData;
using Pso2ShapeStudio.Formats;
using Pso2ShapeStudio.Rigging;
using Pso2ShapeStudio.Rigging.Cloth;

namespace Pso2ShapeStudio.App;

// Shape sliders, undo/redo history, and pose rebuilding.
public partial class MainWindow : Window
{
    /// <summary>The bone the game scales to stand a character on the floor.</summary>
    private const string GroundContactBone = "body_root";

    private async void LoadCharacter(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L(AppText.CharacterPickerTitle),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(L(AppText.CharacterPickerType))
                {
                    Patterns = CharacterFile.SupportedExtensions
                        .Select(extension => $"*{extension}")
                        .ToArray(),
                },
            ],
        });
        await LoadPathsAsync(files.Select(file => file.Path.LocalPath));
    }

    private async void LoadAqm(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L(AppText.AqmLoadTitle),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(L(AppText.AqmFileType)) { Patterns = ["*.aqm"] }],
        });
        await LoadPathsAsync(files.Select(file => file.Path.LocalPath));
    }

    private async void SaveAqm(object? sender, RoutedEventArgs e)
    {
        if (_skeleton is null && _document.Nodes is null) return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L(AppText.AqmSaveTitle),
            SuggestedFileName = _document.Name ?? SuggestedShapeFileName(),
            DefaultExtension = "aqm",
            FileTypeChoices = [new FilePickerFileType(L(AppText.AqmFileType)) { Patterns = ["*.aqm"] }],
        });
        if (file is null)
        {
            return;
        }

        await WriteAqmAsync(file.Path.LocalPath);
    }

    private async Task WriteAqmAsync(string path)
    {
        try
        {
            var saving = CaptureShapeState();
            var groups = ActiveShapeGroups();
            var output = _shapeAdjust is not null && _document.Nodes is not null
                ? _shapeAdjust.WithEdits(_profile, groups)
                : ShapeAdjustFile.Build(EditableNodes()!, _profile, _shapeAdjust?.Adjustments, groups);
            IsEnabled = false;
            await Task.Run(() => output.Save(path));
            _document.Saved = saving.Profile;
            _document.SavedAdjust = saving.ShapeAdjust;
            _document.KeepForPreview = true;
            _document.Name = Path.GetFileName(path);
            RefreshWorkbench();
            StatusText.Text = L(
                AppText.AqmSaved, Path.GetFileName(path), output.Adjustments.Count);
        }
        catch (Exception exception)
        {
            StatusText.Text = L(AppText.AqmSaveFailed, exception.Message);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    /// <summary>
    /// The game only picks up the adjustment when the file keeps the name of
    /// the entry inside the outfit's ICE, so the save dialog suggests
    /// "pl_rbd_XXXXXX_bw_sa.aqm" derived from the first loaded model instead
    /// of a generic name the user would have to correct by hand.
    /// </summary>
    private string SuggestedShapeFileName()
    {
        var sourcePath = Models.FirstOrDefault()?.Model.SourcePath;
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return "shape_sa.aqm";
        }

        var marker = sourcePath.LastIndexOf("::", StringComparison.Ordinal);
        var entryName = marker >= 0
            ? sourcePath[(marker + 2)..]
            : Path.GetFileName(sourcePath);
        var stem = Path.GetFileNameWithoutExtension(entryName);
        return string.IsNullOrWhiteSpace(stem) ? "shape_sa.aqm" : $"{stem}_sa.aqm";
    }

    private void ResetShape(object? sender, RoutedEventArgs e)
    {
        CommitPendingShapeEdit();
        var before = CaptureShapeState();
        _shapeAdjust = null;
        _profile = new ShapeProfile();
        RecordShapeEdit(before);
        SetEditorsFromProfile();
        RebuildPose();
        StatusText.Text = L(AppText.ShapeReset);
    }

    private void SliderValueChanged(object? sender, EventArgs e)
    {
        if (_updatingEditors || sender is not ShapeGroupViewModel editor)
        {
            return;
        }

        var value = editor.ToValue();
        if (_profile[editor.Key] == value) return;
        _pendingShapeEdit ??= CaptureShapeState();
        _profile[editor.Key] = value;
        RefreshWorkbench();
        _shapeEditTimer.Stop();
        _shapeEditTimer.Start();
        RebuildPose();
    }

    private ShapeHistoryState CaptureShapeState() => new(_profile.Clone(), _shapeAdjust, _document);

    private void CommitPendingShapeEdit()
    {
        _shapeEditTimer.Stop();
        if (_pendingShapeEdit is null)
        {
            return;
        }

        var before = _pendingShapeEdit;
        _pendingShapeEdit = null;
        RecordShapeEdit(before);
        UpdateHistoryButtons();
    }

    private void UpdateHistoryButtons()
    {
        UndoButton.IsEnabled = _pendingShapeEdit is not null || _shapeUndo.Count > 0;
        RedoButton.IsEnabled = _pendingShapeEdit is null && _shapeRedo.Count > 0;
    }

    private void RecordShapeEdit(ShapeHistoryState before)
    {
        if (before.Document == _document && before.Profile.ValueEquals(_profile) && before.ShapeAdjust == _shapeAdjust)
        {
            return;
        }

        PushShapeState(_shapeUndo, before);
        _shapeRedo.Clear();
    }

    private static void PushShapeState(List<ShapeHistoryState> history, ShapeHistoryState state)
    {
        history.Add(state);
        if (history.Count > ShapeHistoryLimit)
        {
            history.RemoveAt(0);
        }
    }

    private void UndoShapeEdit()
    {
        CommitPendingShapeEdit();
        if (_shapeUndo.Count == 0)
        {
            return;
        }

        PushShapeState(_shapeRedo, CaptureShapeState());
        RestoreShapeState(PopShapeState(_shapeUndo));
        StatusText.Text = L(AppText.ShapeUndone);
    }

    private void RedoShapeEdit()
    {
        CommitPendingShapeEdit();
        if (_shapeRedo.Count == 0)
        {
            return;
        }

        PushShapeState(_shapeUndo, CaptureShapeState());
        RestoreShapeState(PopShapeState(_shapeRedo));
        StatusText.Text = L(AppText.ShapeRedone);
    }

    private static ShapeHistoryState PopShapeState(List<ShapeHistoryState> history)
    {
        var index = history.Count - 1;
        var state = history[index];
        history.RemoveAt(index);
        return state;
    }

    private void OpenShapeDocument(AqmDocument document)
    {
        CommitPendingShapeEdit();
        var before = CaptureShapeState();
        _document.Draft = before;
        _document.PreferredGroup = SelectedGroup?.Key;
        _document = document;
        _shapeAdjust = document.Draft is { } draft ? draft.ShapeAdjust : document.SavedAdjust;
        _profile = new ShapeProfile();
        RebuildSliderGroups(document.PreferredGroup);
        _profile = document.Draft?.Profile.Clone() ?? _shapeAdjust?.ToProfile(ActiveShapeGroups()) ?? new ShapeProfile();
        if (document.Draft is null)
        {
            document.OpenedAdjust = _shapeAdjust;
            document.Opened = _profile.Clone();
            document.Saved = _profile.Clone();
        }
        RecordShapeEdit(before);
        SetEditorsFromProfile();
    }

    private void RestoreShapeState(ShapeHistoryState state)
    {
        var documentChanged = _document != state.Document;
        if (documentChanged) _document.Draft = CaptureShapeState();
        _document = state.Document;
        _shapeAdjust = state.ShapeAdjust;
        if (documentChanged) RebuildSliderGroups(_document.PreferredGroup);
        _profile = state.Profile.Clone();
        UpdateCommandAvailability();
        SetEditorsFromProfile();
        RebuildPose();
    }

    private void SetEditorsFromProfile()
    {
        _updatingEditors = true;
        try
        {
            foreach (var editor in SliderGroups)
            {
                editor.SetValue(_profile[editor.Key]);
            }
        }
        finally
        {
            _updatingEditors = false;
        }
        RefreshWorkbench();
    }

    private void SetUniformDiagnosticScale(string key, float value)
    {
        var editor = SliderGroups.FirstOrDefault(group => group.Key == key);
        if (editor is null)
        {
            return;
        }
        editor.SetValue(new ShapeValue(new Vector3(value), Vector3.Zero, Vector3.Zero));
        _profile[key] = editor.ToValue();
        RebuildPose();
    }

    private void RebuildPose()
    {
        if (_skeleton is null)
        {
            return;
        }

        var composer = new BodyPoseComposer(_skeleton);
        if (_proportions is not null)
        {
            foreach (var (name, value) in _proportions.Bones)
            {
                var scale = ToVector3(value.Scale);
                if (_outfitLegLength is float legLength &&
                    string.Equals(name, GroundContactBone, StringComparison.OrdinalIgnoreCase))
                {
                    scale *= legLength;
                }

                composer.SetProportion(name, new BoneDelta(
                    scale, ToVector3(value.Pos),
                    Quaternion.Normalize(new Quaternion(
                        (float)value.RotQuat[0], (float)value.RotQuat[1],
                        (float)value.RotQuat[2], (float)value.RotQuat[3]))));
            }
        }

        var activeGroups = ActiveShapeGroups();
        var profile = _showOpened ? _document.Opened : _profile;
        var shape = _showOpened ? _document.OpenedAdjust : _shapeAdjust;
        if (shape is not null)
        {
            var adjustments = _showOpened ? shape.Adjustments : shape.EditedBones(profile, activeGroups);
            foreach (var entry in adjustments.Values)
            {
                composer.SetShape(entry.Name, new BoneDelta(
                    entry.Scale ?? Vector3.One,
                    entry.Position ?? Vector3.Zero,
                    entry.Rotation ?? Quaternion.Identity));
            }
        }
        else
        {
            foreach (var group in activeGroups)
                ShapeSliders.ApplyGroup(composer, group, profile[group.Key]);
        }

        var pose = composer.Build();
        if (_showCreatorIdle && CreatorIdle() is { } shownIdle)
        {
            // Diagnostic (--show-creator-idle): show the idle pose itself.
            pose.ReplaceWorld(shownIdle.Apply(_skeleton, pose));
        }

        if (_cloth is not null && ClothPhysicsCheckBox.IsChecked == true)
        {
            var idle = ClothIdleCheckBox.IsChecked == true ? CreatorIdle() : null;
            pose.ReplaceWorld(idle is null
                ? _cloth.Settle(pose.WorldMatrices)
                : _cloth.Settle(pose.WorldMatrices, idle.Apply(_skeleton, pose)));
        }

        _skinMatrices = _salon == null ? pose.SkinMatrices : SalonRig.Pose(_skeleton, pose, _salon.Rigs);
        Viewport.SetSkinMatrices(_skinMatrices);
        UpdateGroundLift();
    }

    /// <summary>
    /// The creator's idle for the loaded character's gender (female without
    /// a character file), read once from the game data folder. Null when the
    /// folder is not set or the motion is missing; the cloth then settles in
    /// the shown pose and the status line says so.
    /// </summary>
    private IdlePose? CreatorIdle()
    {
        var male = _proportions?.Source.Contains("_mh_", StringComparison.OrdinalIgnoreCase) == true;
        if (_dataLocator is null)
        {
            // Not cached: the data folder may still be restoring at startup.
            return null;
        }

        if (!_idlePoses.TryGetValue(male, out var idle))
        {
            try
            {
                var archive = _dataLocator.ResolveHash(IdlePose.ArchiveHash);
                idle = archive is null ? null : IdlePose.FromArchive(archive, male);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
                idle = null;
            }

            _idlePoses[male] = idle;
            if (idle is null)
            {
                StatusText.Text = L(AppText.ClothIdleMissing);
            }
        }

        return idle;
    }

    /// <summary>
    /// Stands the shown models on their soles. The legLength already in the
    /// pose gets most outfits there; this takes up what it misses.
    /// </summary>
    private void UpdateGroundLift()
    {
        var lift = _skeleton is not null && _skinMatrices is not null
            ? GroundContact.Lift(
                Models.Where(entry => entry.Visible && !_salonEntries.ContainsKey(entry)).Select(entry => entry.Model),
                _skeleton,
                _skinMatrices)
            : null;
        Viewport.SetGroundLift(lift ?? 0f);
        UpdateBoneMarker();
    }
}
