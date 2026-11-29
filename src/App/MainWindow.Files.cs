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

// Opening files: dialogs, drag-drop, command line, and the model list.
public partial class MainWindow : Window
{
    private void ShowModelPicker(object? sender, RoutedEventArgs e)
    {
        SidebarTabs.SelectedItem = ModelsTab;
        GameDataExpander.IsExpanded = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (SidebarTabs.SelectedItem != ModelsTab) return;
            ModelsScroll.ScrollToHome();
            if (_dataLocator is null)
                SelectDataFolderButton.Focus();
            else if (!SearchModelsButton.IsEnabled && BuildCatalogButton.IsEnabled)
                BuildCatalogButton.Focus();
            else
            {
                ModelSearchBox.Focus();
                ModelSearchBox.SelectAll();
            }
        }, DispatcherPriority.Loaded);
    }

    private async void OpenFiles(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L(AppText.ModelPickerTitle),
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(L(AppText.ModelPickerType))
                {
                    Patterns = ["*.aqp", "*.aqn", "*.ice"],
                },
            ],
        });
        await LoadPathsAsync(files.Select(file => file.Path.LocalPath));
    }

    private async void FilesDropped(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles();
        if (files is null)
        {
            return;
        }

        e.Handled = true;
        await LoadPathsAsync(files.Select(file => file.Path.LocalPath));
    }

    private async void LoadCommandLineFiles(object? sender, EventArgs e)
    {
        Opened -= LoadCommandLineFiles;
        var arguments = Environment.GetCommandLineArgs().Skip(1).ToArray();
        var dataArgument = arguments.FirstOrDefault(argument =>
            argument.StartsWith("--data=", StringComparison.OrdinalIgnoreCase));
        if (dataArgument is not null)
        {
            await ConfigureDataFolderAsync(
                dataArgument[7..],
                rebuild: arguments.Contains("--rebuild-catalog", StringComparer.OrdinalIgnoreCase));
        }
        else
        {
            await RestoreDataFolderAsync();
        }

        var languageArgument = arguments.FirstOrDefault(argument =>
            argument.StartsWith("--language=", StringComparison.OrdinalIgnoreCase));
        if (languageArgument is not null)
        {
            SetLanguage(AppLocalizer.ParseLanguage(languageArgument[11..]));
            await SaveSettingsAsync();
        }

        var paths = arguments
            .Where(path => !path.StartsWith("--", StringComparison.Ordinal) && IsSupportedPath(path))
            .ToArray();
        if (paths.Length > 0)
        {
            await LoadPathsAsync(paths);
        }

        var searchArgument = arguments.FirstOrDefault(argument =>
            argument.StartsWith("--search=", StringComparison.OrdinalIgnoreCase));
        if (searchArgument is not null && _catalog is not null)
        {
            ModelSearchBox.Text = searchArgument[9..];
            await SearchModelsAsync();
        }

        foreach (var argument in arguments)
        {
            if (argument.StartsWith("--breast=", StringComparison.OrdinalIgnoreCase) &&
                float.TryParse(argument[9..], out var breast))
            {
                SetUniformDiagnosticScale("breast", breast);
            }
            else if (argument.StartsWith("--waist=", StringComparison.OrdinalIgnoreCase) &&
                     float.TryParse(argument[8..], out var waist))
            {
                SetUniformDiagnosticScale("waist", waist);
            }
        }

        if (arguments.Contains("--stress", StringComparer.OrdinalIgnoreCase))
        {
            StartStressTest();
        }
    }

    /// <param name="bodyColorMappings">
    /// Each model file's colour channels, from its catalog record. Left out,
    /// files opened directly are looked up in the catalog instead.
    /// </param>
    /// <param name="legLength">
    /// The CMX ground-contact factor of the outfit being loaded, or null when
    /// it is unknown or irrelevant (a character file). Left out together with
    /// the mappings, it comes from the catalog as well. It is only adopted
    /// when this load actually brings in geometry, so opening a character
    /// file keeps the outfit's value instead of clearing it.
    /// </param>
    private async Task LoadPathsAsync(
        IEnumerable<string> inputPaths,
        IReadOnlyDictionary<string, Pso2ColorMapping>? bodyColorMappings = null,
        float? legLength = null)
    {
        var paths = inputPaths
            .Where(path => !string.IsNullOrWhiteSpace(path) && IsSupportedPath(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (paths.Length == 0)
        {
            return;
        }

        if (bodyColorMappings is null && legLength is null)
        {
            (bodyColorMappings, legLength) = ResolveOpenedWear(paths);
        }

        IsEnabled = false;
        StatusText.Text = L(AppText.ReadingFiles);
        try
        {
            var shownSkeleton = _skeleton;
            var shownCloth = _clothData;
            var result = await Task.Run(() => LoadFiles(paths, bodyColorMappings, shownSkeleton, shownCloth));
            if (result.Skeleton is not null || result.ClothData is not null)
            {
                _cloth = result.Cloth;
                _clothData = result.ClothData;
            }

            if (result.Skeleton is not null)
            {
                _skeleton = result.Skeleton;
                RebuildSliderGroups();
            }

            if (result.Proportions is not null)
            {
                _proportions = result.Proportions;
            }

            if (result.Colors is not null)
            {
                _characterColors = result.Colors;
                _characterColorsFromFile = true;
                Viewport.SetCharacterColors(_characterColors);
            }

            if (result.Surface is { } surface)
            {
                _characterSurface = surface;
                Viewport.SetCharacterSurface(_characterSurface);
            }

            var explicitAqm = paths.Any(path => Extension(path) == ".aqm");
            if (result.ShapeAdjust is not null &&
                (explicitAqm || (!_document.KeepForPreview && !IsDocumentDirty)))
            {
                CommitPendingShapeEdit();
                var before = CaptureShapeState();
                _document = new AqmDocument
                {
                    Name = result.ShapeName,
                    Nodes = result.ShapeAdjust.StandaloneNodeNames(),
                    KeepForPreview = explicitAqm,
                    SavedAdjust = result.ShapeAdjust
                };
                _shapeAdjust = result.ShapeAdjust;
                if (_skeleton is null) RebuildSliderGroups();
                _profile = result.ShapeAdjust.ToProfile(ActiveShapeGroups());
                RecordShapeEdit(before);
                _document.Opened = _profile.Clone();
                _document.Saved = _profile.Clone();
                SetEditorsFromProfile();
            }

            foreach (var model in result.Models)
            {
                var entry = new ModelEntry(model, _language);
                entry.VisibilityChanged += ModelVisibilityChanged;
                Models.Add(entry);
            }

            if (result.Models.Count > 0)
            {
                _outfitLegLength = legLength;
            }

            RefreshOrnamentControls();
            RefreshViewportModels();
            RebuildPose();
            UpdateCommandAvailability();

            var parts = new List<string>();
            if (result.Models.Count > 0) parts.Add(L(AppText.ModelsCount, result.Models.Count));
            var textureCount = result.Models.Sum(model => model.TextureCount);
            if (textureCount > 0) parts.Add(L(AppText.TexturesCount, textureCount));
            if (result.ArchiveDdsCount > 0) parts.Add(L(AppText.IceDdsCount, result.ArchiveDdsCount));
            if (result.ArchiveEntryCount > 0) parts.Add(L(AppText.IceEntriesCount, result.ArchiveEntryCount));
            if (_skeleton is not null) parts.Add(L(AppText.BonesCount, _skeleton.Bones.Count));
            if (result.Cloth is not null) parts.Add(L(AppText.ClothParticlesCount, result.Cloth.ParticleCount));
            if (result.ClothProblem is not null) parts.Add(L(AppText.ClothUnavailable, result.ClothProblem));
            if (result.Proportions is not null)
            {
                parts.Add(L(AppText.CharacterBonesCount, result.Proportions.Bones.Count));
            }
            if (result.ShapeAdjust is not null)
            {
                parts.Add(L(AppText.AqmAdjustmentsCount, result.ShapeAdjust.Adjustments.Count));
            }
            StatusText.Text = parts.Count > 0 ? string.Join(" · ", parts) : L(AppText.NoLoadableData);
        }
        catch (Exception exception)
        {
            StatusText.Text = L(AppText.LoadFailed, exception.Message);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private LoadResult LoadFiles(
        IReadOnlyList<string> paths,
        IReadOnlyDictionary<string, Pso2ColorMapping>? bodyColorMappings,
        AqnSkeleton? existingSkeleton,
        byte[]? existingClothData)
    {
        ProportionResult? proportions = null;
        CharacterColorPalette? colors = null;
        CharacterSurfaceSettings? surface = null;
        ShapeAdjustFile? shapeAdjust = null;
        string? shapeName = null;
        byte[]? clothData = null;
        var archiveEntryCount = 0;
        var archiveDdsCount = 0;
        var explicitAqm = paths.FirstOrDefault(path => Extension(path) == ".aqm");

        // Every model is posed on one skeleton: the one already shown, merged
        // with each loaded model's own AQN (see AqnSkeleton.Merge).
        var merged = existingSkeleton;
        var skeletonChanged = false;

        var aqnPath = paths.FirstOrDefault(path => Extension(path) == ".aqn");
        if (aqnPath is not null)
        {
            Adopt(AqnSkeleton.Load(aqnPath));
        }

        var models = new List<RenderModel>();
        foreach (var path in paths.Where(IsArchivePath))
        {
            var mapping = bodyColorMappings is not null &&
                          bodyColorMappings.TryGetValue(path, out var configuredMapping)
                ? configuredMapping
                : (Pso2ColorMapping?)null;
            var archive = ModelArchiveLoader.Load(path, mapping);
            var map = archive.Skeleton is null ? null : Adopt(archive.Skeleton);
            models.AddRange(map is null
                ? archive.Models
                : archive.Models.Select(model => model.WithRemappedBones(map)));
            clothData ??= archive.ClothData;
            if (shapeAdjust is null && archive.ShapeAdjustData is { } shapeBytes)
            {
                shapeAdjust = ShapeAdjustFile.Load(shapeBytes);
                shapeName = archive.ShapeAdjustName;
            }
            archiveEntryCount += archive.EntryCount;
            archiveDdsCount += archive.DdsCount;
        }

        foreach (var path in paths.Where(path => Extension(path) == ".aqp"))
        {
            var adjacentAqn = Path.ChangeExtension(path, ".aqn");
            int[]? map = null;
            if (File.Exists(adjacentAqn))
            {
                map = Adopt(AqnSkeleton.Load(adjacentAqn));
            }
            else if (merged is null)
            {
                throw new FileNotFoundException(L(AppText.AqnMissing), adjacentAqn);
            }

            var model = AqpLoader.Load(path);
            models.Add(map is null ? model : model.WithRemappedBones(map));
            var adjacentCloth = Path.ChangeExtension(path, ".fltd");
            if (clothData is null && File.Exists(adjacentCloth))
            {
                clothData = File.ReadAllBytes(adjacentCloth);
            }
            if (explicitAqm is null && shapeAdjust is null)
            {
                var adjacentShape = Path.Combine(
                    Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "_sa.aqm");
                if (File.Exists(adjacentShape))
                {
                    shapeAdjust = ShapeAdjustFile.Load(adjacentShape);
                    shapeName = Path.GetFileName(adjacentShape);
                }
            }
        }

        var characterPath = paths.FirstOrDefault(CharacterFile.IsSupportedPath);
        if (characterPath is not null)
        {
            var character = CharacterFile.Load(characterPath);
            proportions = Proportions.Compute(character);
            colors = CharacterColorPalette.FromCharacter(character);
            surface = CharacterSurfaceSettings.FromCharacter(character);
        }

        if (explicitAqm is not null)
        {
            shapeAdjust = ShapeAdjustFile.Load(explicitAqm);
            shapeName = Path.GetFileName(explicitAqm);
        }

        // The newest FLTD drives the cloth, as before. A skeleton that grew
        // rebuilds the shown one on it: the simulation is index based.
        var clothSource = clothData ?? (skeletonChanged ? existingClothData : null);
        string? clothProblem = null;
        var cloth = merged is not null && clothSource is not null
            ? ClothSimulation.TryCreate(clothSource, merged, out clothProblem)
            : null;

        return new LoadResult(
            skeletonChanged ? merged : null,
            models,
            proportions,
            colors,
            surface,
            shapeAdjust,
            shapeName,
            archiveEntryCount,
            archiveDdsCount,
            cloth,
            clothProblem,
            clothSource);

        int[] Adopt(AqnSkeleton loaded)
        {
            if (merged is null)
            {
                merged = loaded;
                skeletonChanged = true;
                return Enumerable.Range(0, loaded.Bones.Count).ToArray();
            }

            var grown = merged.Merge(loaded, out var map);
            skeletonChanged |= !ReferenceEquals(grown, merged);
            merged = grown;
            return map;
        }
    }

    private void ModelVisibilityChanged(object? sender, EventArgs e) => RefreshViewportModels();

    private void RemoveModel(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ModelEntry entry })
        {
            return;
        }

        entry.VisibilityChanged -= ModelVisibilityChanged;
        if (!Models.Remove(entry))
        {
            return;
        }

        if (Models.Count == 0)
        {
            _outfitLegLength = null;
            RebuildPose();
        }

        RefreshOrnamentControls();
        RefreshViewportModels();
        StatusText.Text = L(AppText.ModelRemoved, entry.DisplayName);
        e.Handled = true;
    }

    private void RefreshViewportModels()
    {
        RefreshWorkbench();
        Viewport.SetModels(Models.Where(entry => entry.Visible).Select(entry => entry.Model));
        UpdateGroundLift();
    }

    private static bool IsSupportedPath(string path)
    {
        var extension = Extension(path);
        return extension is ".aqp" or ".aqn" or ".aqm" or ".ice" ||
               IsArchivePath(path) ||
               CharacterFile.IsSupportedPath(path);
    }

    private static bool IsArchivePath(string path)
    {
        if (Extension(path) == ".ice")
        {
            return true;
        }

        var name = Path.GetFileName(path);
        return Path.GetExtension(name).Length == 0 &&
               name.Length == 32 &&
               name.All(Uri.IsHexDigit);
    }

    private static string Extension(string path) => Path.GetExtension(path).ToLowerInvariant();

    private static Vector3 ToVector3(IReadOnlyList<double> value) =>
        new((float)value[0], (float)value[1], (float)value[2]);
}
