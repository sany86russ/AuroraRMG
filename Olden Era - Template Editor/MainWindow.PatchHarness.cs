using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Olden_Era___Template_Editor.Models;
using Olden_Era___Template_Editor.Services;
using Olden_Era___Template_Editor.Services.Analysis;
using Olden_Era___Template_Editor.Services.Export;
using Olden_Era___Template_Editor.Services.GameData;

namespace Olden_Era___Template_Editor;

public partial class MainWindow
{
    private void InitializePatchHarness(string[] arguments)
    {
        int index = Array.FindIndex(arguments, App.IsPatchVerificationCommand);
        if (index < 0) return;
        if (index + 1 >= arguments.Length) throw new ArgumentException("The verification command requires an output directory.");
        ShowActivated = false; WindowStartupLocation = WindowStartupLocation.Manual; Left = -6000; Top = 100;
        string command = arguments[index].ToLowerInvariant(), directory = Path.GetFullPath(arguments[index + 1]);
        ContentRendered += async (_, _) =>
        {
            try
            {
                if (command == "--repair-kit")
                {
                    var catalog = await CurrentPatchCatalog(true);
                    var source = catalog.Source ?? throw new InvalidOperationException("Installed game required.");
                    ExportDestination.EnsureOutsideGame(directory, source);
                    if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
                        throw new IOException("Use a new or empty repair directory.");
                    Directory.CreateDirectory(directory);
                    var references = catalog.GetReferenceCatalog();
                    var paths = PatchAcceptanceSuite.EnumerateCorpus(source.TemplatesPath);
                    if (!references.IsComplete || paths.Length == 0) throw new InvalidOperationException("Incomplete reference catalog or empty template directory.");
                    foreach (var (id, options) in new[] { ("technical", new RepairOptions()), ("reviewed", new RepairOptions(true, true, true, true, RelatedLimits: true)) })
                    {
                        var report = await TemplateRepairBatch.InspectAsync(paths, references, options);
                        AtomicFile.WriteAllText(Path.Combine(directory, id + ".json"), JsonSerializer.Serialize(report, JsonOptions), overwrite: false);
                        if (report.Copies > 0) await TemplateRepairBatch.SaveAsync(Path.Combine(directory, id + ".zip"), report, references);
                    }
                }
                else if (command == "--make-patch-kit")
                {
                    var receipt = await PatchAcceptanceSuite.RunAsync(directory, await CurrentPatchCatalog(true));
                    if (!receipt.OfflinePassed) throw new InvalidOperationException("Offline acceptance did not pass.");
                }
                else if (command == "--gen-readymaps")
                {
                    var references = (await CurrentPatchCatalog(true)).GetReferenceCatalog();
                    await Task.Run(() => ReadyMapExporter.Generate(directory, references));
                }
                else
                {
                    await VerifyPatchUiAsync(directory);
                    if (command == "--shoot-docs") await CaptureDocumentationAsync(directory);
                }
                Application.Current.Shutdown(0);
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(AppDataPaths.Root, "verification-error.txt"), ex.ToString());
                Application.Current.Shutdown(1);
            }
        };
    }

    private async Task VerifyPatchUiAsync(string directory)
    {
        Services.Export.ExportDestination.EnsureOutsideGame(directory);
        Directory.CreateDirectory(directory);
        var checks = new List<string>();
        string releaseTag = $"v{Services.Update.UpdateService.CurrentVersion}";
        Require(TxtVersionBadge.Text == releaseTag && TxtAppTitle.Text == $"AuroraRMG {releaseTag}",
            "The main window is missing part of the release version.");
        checks.Add($"Version: main window and badge show {releaseTag}.");
        var catalog = await CurrentPatchCatalog(true);
        SetMode(advanced: false, persist: false);
        CmbSimpleType.SelectedIndex = 0; ApplySimplePlayerSelection(5, false);
        Require(CmbSimpleType.SelectedIndex == 1 && SldSimplePlayers.Value == 5, "Duel options silently clamped the new player count.");
        int previousVictory = CmbSimpleVictory.SelectedIndex;
        CmbSimpleType.SelectedIndex = 5;
        Require(!CmbSimpleVictory.IsEnabled && BuildQuickOptions().VictoryCondition == "win_condition_5", "Solo victory was editable or incorrect.");
        ApplySimplePlayerSelection(2, false);
        Require(CmbSimpleVictory.IsEnabled && CmbSimpleVictory.SelectedIndex == previousVictory, "Leaving Solo changed victory.");
        Require(CmbSimpleType.SelectedIndex == 1 && SldSimplePlayers.Value == 2, "Solo options silently clamped the new player count.");
        checks.Add("Simple: options can change Duel to five players and Solo to two without clamping.");
        var soloSettings = CaptureSimpleSettings();
        soloSettings.Type = (int)QuickGameType.Solo;
        soloSettings.Victory = Array.IndexOf(OldenEraTemplateEditor.Models.KnownValues.VictoryConditionIds, "win_condition_8");
        soloSettings.CaptureStableIds();
        ApplySimpleState(soloSettings);
        CmbSimpleType.SelectedIndex = (int)QuickGameType.FreeForAll;
        Require(CmbSimpleVictory.SelectedIndex == soloSettings.Victory, "A loaded Solo document restored a different document's victory.");
        CmbSimpleVictory.SelectedIndex = previousVictory;
        checks.Add("Simple: leaving a restored Solo document brings back its own victory setting.");
        _simpleProfileOptions = GenerationProfileOptions.CurrentDefaults();
        _simpleProfileOptions.AlgorithmVersion = GenerationProfileOptions.PreviousAlgorithm;
        RefreshSimpleProfile();
        CmbSimpleType.SelectedIndex = 4; SldSimplePlayers.Value = 4; TxtSimpleSeed.Text = "000006C1";
        BtnSimpleGenerate_Click(this, new());
        Require(_lastQuickSettings?.Topology == MapTopology.Lanes && _generatedSettingsSnapshot?.Topology == MapTopology.Lanes
            && _generatedTopology == MapTopology.Default && TxtSimpleSummary.Text.Contains(L.Get("S.Topo.Ring")),
            "Simple preview/summary did not use the effective tempo topology while preserving the Lanes input.");
        L.Toggle();
        Require(TxtSimpleSummary.Text.Contains(L.Get("S.Topo.Ring")), "Switching language restored the original topology label.");
        L.Toggle();
        Require(TxtSimpleSummary.Text.Contains(L.Get("S.Topo.Ring")) && _generatedSettingsSnapshot?.Topology == MapTopology.Lanes,
            "Restoring language changed the topology summary or captured input.");
        checks.Add("Preview: effective tempo topology is shown in both languages while the original Lanes input remains captured.");
        _simpleProfileOptions = GenerationProfileOptions.CurrentDefaults();
        RefreshSimpleProfile();
        CmbQuickRichness.SelectedIndex = (int)MapRichness.Rich;
        CmbQuickChallenge.SelectedIndex = (int)MapChallenge.Hard;
        CmbQuickTempo.SelectedIndex = (int)MapTempo.Exploration;
        BtnSimpleGenerate_Click(this, new());
        Require(_generatedTopology == MapTopology.Lanes && TxtSimpleSummary.Text.Contains(L.Get("S.Topo.Lanes"))
            && _generatedTemplate?.Variants?[0].Connections?.Any(c => c.Name?.StartsWith("Lane", StringComparison.Ordinal) == true) == true,
            "Current pacing replaced the requested lanes.");
        checks.Add("Simple: current pacing preserves the selected lanes in the graph and summary.");
        Require(_generatedSettingsSnapshot?.ProfileOptions is { Richness: MapRichness.Rich, Challenge: MapChallenge.Hard, Tempo: MapTempo.Exploration }
            && QuickMetrics.Visibility == Visibility.Visible, "Quick profile controls did not reach the generated snapshot or metrics.");
        if (SimplePreviewBox.Visibility != Visibility.Visible) BtnSimpleTogglePreview_Click(this, new());
        await CaptureMainPatchAsync(directory, "current-lanes");
        var comparisonInput = BuildQuickOptions();
        comparisonInput.GameType = QuickGameType.FreeForAll;
        comparisonInput.VictoryCondition = "win_condition_5";
        var originalTemplate = _generatedTemplate;
        string originalSeed = TxtSimpleSeed.Text;
        var compare = new SeedComparisonWindow(comparisonInput, catalog.GetReferenceCatalog());
        await compare.Loading;
        await CapturePatchWindowAsync(compare, directory, "seed-comparison", _ =>
        {
            Require(compare.Choices.Items.Count == QuickSeedComparison.Count && compare.ApplyButton.IsEnabled &&
                compare.PlayerRows.Items.Count == 4 && compare.Preview.Source != null, "Candidate ranking or preview was missing.");
            compare.OriginalButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(compare.Choices.SelectedItem is SeedCandidate { IsOriginal: true }, "Could not return to the original seed.");
            var initial = (SeedCandidate)compare.Choices.SelectedItem;
            compare.SameSize.IsChecked = compare.SameLayout.IsChecked = true;
            Require(ReferenceEquals(compare.Choices.SelectedItem, initial) && compare.Choices.Items.Count > 0 && compare.Choices.Items.Cast<SeedCandidate>()
                .All(c => c.Topology == initial.Topology && c.Settings.MapSize == initial.Settings.MapSize), "Comparison filters changed the reference seed.");
            compare.SameSize.IsChecked = compare.SameLayout.IsChecked = false;
            compare.Choices.SelectedIndex = 0;
        });
        Require(compare.Selection == null && ReferenceEquals(originalTemplate, CurrentGeneratedTemplate) &&
            originalSeed == TxtSimpleSeed.Text, "Closing a comparison changed the active document.");
        var apply = new SeedComparisonWindow(BuildQuickOptions(), catalog.GetReferenceCatalog())
            { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, Top = 100 };
        await apply.Loading;
        apply.Width = apply.MinWidth;
        apply.Height = apply.MinHeight;
        apply.ContentRendered += (_, _) =>
        {
            if (apply.Choices.Items.Count < 2) { apply.Close(); return; }
            apply.Choices.SelectedItem = apply.Choices.Items.Cast<SeedCandidate>().First(c => !c.IsOriginal);
            if (!apply.ApplyButton.IsEnabled) { apply.Close(); return; }
            apply.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Require(apply.ShowDialog() == true && apply.Selection != null, "The selected seed could not be applied.");
        var picked = apply.Selection!;
        AcceptQuickResult(picked.Options, picked.Settings, picked.Template, picked.Topology);
        Require(TxtSimpleSeed.Text == picked.Hex && _generatedSettingsSnapshot?.Seed == picked.Options.Seed &&
            ReferenceEquals(CurrentGeneratedTemplate, picked.Template) && BtnSimpleSave.IsEnabled, "The selected map and saved seed disagree.");
        checks.Add("Seed comparison: valid candidates, original selection, preview, cancel and apply match the displayed seed.");
        var exportFolder = Path.Combine(directory, "seed-export");
        Directory.CreateDirectory(exportFolder);
        string mapPath = Path.Combine(exportFolder, picked.Template.Name + ".rmg.json");
        string recipePath = Path.Combine(exportFolder, picked.Template.Name + ".oetgs");
        var selectedJson = JsonSerializer.Serialize(CurrentGeneratedTemplate, JsonOptions);
        AtomicFile.WriteAllText(mapPath, selectedJson);
        AtomicFile.WriteAllText(recipePath, JsonSerializer.Serialize(GatherSettings(simple: true), JsonOptions));
        var savedInput = ReadAdvancedSettings(recipePath).Snapshot
            ?? throw new InvalidDataException("A seed comparison must preserve the complete generator input.");
        var replay = TemplateGenerator.Generate(savedInput);
        Require(File.ReadAllText(mapPath) == JsonSerializer.Serialize(replay, JsonOptions),
            "The saved settings do not reproduce the selected seed.");
        checks.Add($"Seed comparison: replaying {picked.Hex} from its .oetgs reproduces the saved .rmg.json.");
        CmbQuickChallenge.SelectedIndex = (int)MapChallenge.Easy;
        Require(QuickMetrics.Visibility == Visibility.Collapsed && !BtnSimpleSave.IsEnabled, "Outdated quick metrics or export remained available.");
        checks.Add("Simple: quick controls reach the snapshot and invalidate metrics and export on edit.");
        var manualOptions = GenerationProfileOptions.CurrentDefaults();
        manualOptions.Alliances = new() { Enabled = true, Preset = "auto", Slots = [new() { Player = 1, Alliance = 1, Locked = true }, new() { Player = 2, Alliance = 2, Locked = false }] };
        var manualDialog = new GenerationOptionsWindow(manualOptions, 2);
        manualDialog.CommitDraft();
        Require(manualDialog.ResultOptions.Alliances.Slots.Count == 2 && manualDialog.ResultOptions.Alliances.Slots[0].Locked && !manualDialog.ResultOptions.Alliances.Slots[1].Locked,
            "Unchanged options lost manual slots or individual alliance locks.");
        manualDialog.Close();
        checks.Add("Options: unchanged manual assignments retain individual alliance locks.");
        var inactivePreset = GenerationProfileOptions.CurrentDefaults(); inactivePreset.Alliances.Preset = "2v2";
        var inactiveDialog = new GenerationOptionsWindow(inactivePreset, 5); inactiveDialog.CommitDraft();
        Require(inactiveDialog.ResultPlayerCount == 5, "Opening options applied an inactive team preset to the player count.");
        inactiveDialog.Close();
        checks.Add("Options: an inactive team preset does not change five players on open/apply.");
        var automaticOptions = GenerationProfileOptions.CurrentDefaults(); automaticOptions.TemplateSeed = 1729; automaticOptions.Alliances.Enabled = true;
        var automaticSlots = Services.Generation.AlliancePlan.Resolve(5, automaticOptions.Alliances, 1729).Slots;
        var automaticDialog = new GenerationOptionsWindow(automaticOptions, 5); automaticDialog.DebugSetAllianceSlot(1, -1); automaticDialog.CommitDraft();
        Require(automaticDialog.ResultOptions.Alliances.Slots.Count == 5 && automaticDialog.ResultOptions.Alliances.Slots[0].Alliance == -1
            && automaticDialog.ResultOptions.Alliances.Slots.Skip(1).All(slot => automaticSlots.Single(original => original.Player == slot.Player).Alliance == slot.Alliance),
            "Editing one automatic slot discarded other players' assignments.");
        automaticDialog.Close();
        checks.Add("Options: editing one automatic assignment retains the other four players.");
        var bonusSettings = new GeneratorSettings { Seed = 1729, ProfileOptions = GenerationProfileOptions.CurrentDefaults(), HeroSettings = new() { HeroCountMin = 1, HeroCountMax = 10, HeroCountIncrement = 1 }, Bonuses = [new() { PresetType = OldenEraTemplateEditor.Models.BonusPresetType.StartingGold, Param = "1500" }] };
        var bonusTemplate = TemplateGenerator.Generate(bonusSettings);
        var bonusSnapshot = SettingsSnapshotMapper.FromGeneratorSettings(bonusSettings);
        Require(JsonSerializer.Serialize(bonusTemplate, JsonExport.Options) == JsonSerializer.Serialize(TemplateGenerator.Generate(Presets.ToGeneratorSettings(bonusSnapshot)), JsonExport.Options),
            "Real WPF bonuses cannot be generated or reproduced in Balanced tempo.");
        checks.Add("WPF bonus: Balanced tempo and restored settings produce identical JSON.");
        _simpleProfileOptions = GenerationProfileOptions.CurrentDefaults();
        RefreshSimpleProfile();
        CmbSimpleType.SelectedIndex = 3; SldSimplePlayers.Value = 5; TxtSimpleSeed.Text = "00ABC123";
        _simpleProfileOptions.Alliances = new() { Enabled = true, Preset = "2v2v1", Layout = AllianceLayout.TeamRegions };
        SetMode(false); BtnSimpleGenerate_Click(this, new());
        Require(_generatedTemplate is not null && !_templateOutdated && _generatedSettingsSnapshot is not null, "Simple generation did not finish.");
        Require(_generatedTemplate!.SpawnInfos?.Count == 5, "Odd team assignment was lost in Simple.");
        // These examples are also visible in the bilingual user guide.
        bool english = L.CurrentLanguage == Services.Localization.AppLanguage.En;
        RenameGeneratedTemplate(english ? "Crossroads 2v2v1" : "Перекрёсток 2v2v1");
        Require(!_templateOutdated && _generatedSettingsSnapshot!.TemplateName == _generatedTemplate.Name && _lastQuickSettings?.TemplateName == _generatedTemplate.Name,
            "Renaming a generated template did not update its reproducible input.");
        var generated = _generatedSettingsSnapshot!;
        var file = SettingsSnapshotMapper.FromGeneratorSettings(generated);
        var regenerated = TemplateGenerator.Generate(Presets.ToGeneratorSettings(file));
        Require(JsonSerializer.Serialize(regenerated, JsonExport.Options) == JsonSerializer.Serialize(_generatedTemplate, JsonExport.Options), "Captured Simple settings do not reproduce the template.");
        checks.Add("Simple: 5 players, 2v2v1 teams, full settings snapshot reproduces JSON.");
        checks.Add("Name: renaming a Simple template updates its reproducible snapshot.");
        SetMode(advanced: false, persist: false);
        if (SimplePreviewBox.Visibility != Visibility.Visible) BtnSimpleTogglePreview_Click(this, new());
        Require(ImgSimplePreview.Source is not null, "Showing the Simple preview did not render the generated graph.");
        await CaptureMainPatchAsync(directory, "main-simple");
        var (originalWidth, originalHeight) = (Width, Height);
        Width = MinWidth; Height = MinHeight;
        await CaptureMainPatchAsync(directory, "main-compact");
        Require(ImgSimplePreview.ActualHeight > 60 && BtnSimpleOpenAdvanced.TransformToAncestor((FrameworkElement)Content)
            .Transform(new Point(0, BtnSimpleOpenAdvanced.ActualHeight)).Y <= ActualHeight, "Compact layout clipped the preview or actions.");
        Width = originalWidth; Height = originalHeight;
        checks.Add("Simple: compact preview and actions fit at minimum size.");
        ChkSimplePortals.IsChecked = !ChkSimplePortals.IsChecked;
        Require(_templateOutdated && !BtnSimpleSave.IsEnabled && !BtnSimpleSaveToGame.IsEnabled && !await CanExportGeneratedTemplate(), "Simple stale export was not blocked.");
        checks.Add("Simple: changing portals marks output stale and blocks both export paths.");
        ReplaceSettings(file, path: null, dirty: false);
        var restored = BuildSettings();
        Require(JsonSerializer.Serialize(TemplateGenerator.Generate(restored), JsonExport.Options) == JsonSerializer.Serialize(regenerated, JsonExport.Options), "Opening the captured settings changed generation.");
        checks.Add("Advanced: opening captured settings retains the complete generator input.");
        CmbMapView.SelectedIndex = Array.FindIndex(TopologyOptions, t => t.Topology == MapTopology.SharedWeb);
        ChkNoDirectPlayerConn.IsChecked = true;
        Require(CmbMapView.SelectedIndex >= 0 && CmbTopology.SelectedIndex == CmbMapView.SelectedIndex &&
            BuildSettings().Topology == MapTopology.SharedWeb && ChkNoDirectPlayerConn.Visibility == Visibility.Visible,
            "The shared web or advanced isolation setting is missing from the topology selector.");
        ApplySettings(file);
        checks.Add("Advanced: shared web and the isolation control are available on both topology selectors.");
        ChkSingleHeroMode.IsChecked = false;
        SldPlayerCastles.Value = 2;
        ChkPlayerStartsWithCastles.IsChecked = true;
        SldHeroMax.Value = 12;
        SldHeroMin.Value = 3;
        SldHeroIncrement.Value = 2;
        Require(!Validate() && !BtnPreview.IsEnabled && LstValidation.Items.Cast<ValidationMessage>()
            .Any(m => m.Text == L.Get("S.Repair.HeroCapacity", 2, 2, 4L, 3)), "Owned-town capacity should block invalid hero settings.");
        SldHeroMin.Value = 4;
        Require(Validate() && BtnPreview.IsEnabled && LstValidation.Items.Cast<ValidationMessage>()
            .Any(m => m.Text == L.Get("S.Repair.ExtendedHeroes", 12)), "Extended hero settings should warn without blocking the preview.");
        ApplySettings(file);
        checks.Add("Advanced: owned-town hero capacity and the extended maximum are checked before generation.");
        _advancedProfileOptions.TemplateSeed = 424242;
        var changedSeedFile = GatherSettings();
        Require(changedSeedFile.Seed == 424242 && SettingsSnapshotMapper.RestoreSnapshot(changedSeedFile)?.Seed == 424242,
            "Advanced saved a different seed in its legacy fields and canonical snapshot.");
        ApplySettings(file);
        BtnPreview_Click(this, new());
        Require(!_templateOutdated && _generatedTemplate is not null && ImgPreview.Source is not null,
            "Advanced generation did not produce a current preview.");
        Require(_generatedTopology == Services.Generation.GenerationProfileApplier.Prepare(restored).Topology,
            "Advanced preview uses the original topology instead of the generated tempo topology.");
        Require(JsonSerializer.Serialize(_generatedTemplate, JsonExport.Options) == JsonSerializer.Serialize(regenerated, JsonExport.Options),
            "Advanced generation changed the captured Simple input.");
        checks.Add("Advanced: restored inputs generate the same current template and preview.");

        var bitmap = _generatedPreview ?? throw new InvalidOperationException("Advanced did not cache its rendered preview.");
        bool previewWasEnabled = ChkSavePreviewImage.IsChecked == true;
        bool wasDirty = _advancedDocument.IsDirty;
        ChkSavePreviewImage.IsChecked = !previewWasEnabled;
        ChkSavePreviewImage_Click(ChkSavePreviewImage, new());
        Require(CurrentGeneratedTemplate is not null && BtnSaveGenerated.IsEnabled && _advancedDocument.IsDirty == wasDirty,
            "Changing preview visibility/PNG output invalidated the template.");
        ChkSavePreviewImage.IsChecked = previewWasEnabled;
        ChkSavePreviewImage_Click(ChkSavePreviewImage, new());
        var cached = GetGeneratedPreview(_generatedTemplate!);
        string cachedPng = Path.Combine(directory, "cached-preview.png");
        TemplatePreviewPngWriter.Save(cached, cachedPng);
        Require(ReferenceEquals(bitmap, cached) && File.ReadAllBytes(cachedPng).SequenceEqual(TemplatePreviewPngWriter.Encode(cached)),
            "The display bitmap was replaced or direct and package previews encoded different pixels.");
        checks.Add("Preview: visibility/PNG options keep the generated result current and both outputs reuse the display bitmap.");

        _advancedProfileOptions.TemplateSeed = 424242;
        MarkDirty();
        Require(CurrentGeneratedTemplate is null, "Changing the Advanced seed did not mark its result stale.");
        Require(ApplySettingsDecision(simple: false, MessageBoxResult.No, restoreOnDiscard: true)
            && CurrentGeneratedTemplate is not null && BtnSaveGenerated.IsEnabled && ReferenceEquals(_generatedPreview, bitmap),
            "Discard did not reactivate the already-generated result after restoring the same settings.");
        checks.Add("Settings: discarding an edit reactivates the existing Advanced result when its complete input matches.");
        await CaptureMainPatchAsync(directory, "main-advanced");

        var previousPreview = ImgPreview.Source;
        SetMode(advanced: false, persist: false);
        TxtSimpleSeed.Text = "00067932";
        BtnSimpleGenerate_Click(this, new());
        var quickResult = CurrentGeneratedTemplate;
        Require(quickResult is not null, "Simple did not produce a second result.");
        SetMode(advanced: true, persist: false);
        Require(ImgPreview.Source is not null && !ReferenceEquals(ImgPreview.Source, previousPreview)
            && ReferenceEquals(ImgPreview.Source, _generatedPreview) && CurrentGeneratedTemplate is null && !BtnSaveGenerated.IsEnabled,
            "Advanced showed or exported the wrong result after switching from Simple.");
        SetMode(advanced: false, persist: false);
        BtnSimpleOpenAdvanced_Click(this, new());
        Require(ReferenceEquals(CurrentGeneratedTemplate, quickResult) && BtnSaveGenerated.IsEnabled,
            "Transferring Simple settings did not activate the matching Advanced result.");
        SldBorderGuardStrength.Value = SldBorderGuardStrength.Value < SldBorderGuardStrength.Maximum
            ? SldBorderGuardStrength.Value + 25 : SldBorderGuardStrength.Value - 25;
        Require(_templateOutdated && CurrentGeneratedTemplate is null && !BtnSaveGenerated.IsEnabled,
            "The stale result remained usable by export or the editor.");
        checks.Add("Mode switching: both previews use the latest result, and only matching settings allow export or editing.");

        string settingsPath = Path.Combine(directory, "settings-workflow.oetgs");
        WriteSettingsDocument(settingsPath, simple: false);
        string savedSettings = File.ReadAllText(settingsPath);
        TxtTemplateName.Text = "Unsaved settings test";
        Require(_advancedDocument.IsDirty && !AcceptSettingsTransition(MessageBoxResult.Cancel, () => throw new InvalidOperationException("Cancel tried to save."))
            && AcceptSettingsTransition(MessageBoxResult.No, () => throw new InvalidOperationException("Discard tried to save.")),
            "Cancel or discard did not preserve the save/discard choice.");
        bool saveFailed = false;
        try { WriteSettingsDocument(directory, simple: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { saveFailed = true; }
        Require(saveFailed && _advancedDocument.IsDirty && _advancedDocument.Path == settingsPath && File.ReadAllText(settingsPath) == savedSettings
            && !AcceptSettingsTransition(MessageBoxResult.Yes, () => false),
            "A failed save replaced the active settings path, touched the saved document or allowed the transition.");
        Require(AcceptSettingsTransition(MessageBoxResult.Yes, () => SaveToPath(settingsPath, simple: false)) && !_advancedDocument.IsDirty,
            "Saving before transition did not commit the selected settings.");
        savedSettings = File.ReadAllText(settingsPath);
        var advanced = GatherSettings(simple: false);
        advanced.Extra = new() { ["privateAdvancedMetadata"] = JsonSerializer.SerializeToElement("advanced-only test value") };
        ReplaceSettings(advanced, settingsPath, dirty: false);
        var advancedSeed = BuildSettings().Seed;
        SetMode(advanced: false, persist: false);
        Require(_simpleDocument.Path is null, "Simple settings reused the Advanced document path.");
        string quickPath = Path.Combine(directory, english ? "Four roads.oetgs" : "Четыре дороги.oetgs");
        WriteSettingsDocument(quickPath, simple: true);
        string savedQuickSeed = TxtSimpleSeed.Text;
        Require(!File.ReadAllText(quickPath).Contains("privateAdvancedMetadata", StringComparison.Ordinal),
            "A new Simple file copied unrelated Advanced metadata.");
        _simpleProfileOptions.TemplateSeed = 34;
        TxtSimpleSeed.Text = "00000022";
        Require(ApplySettingsDecision(simple: true, MessageBoxResult.No, restoreOnDiscard: true)
            && TxtSimpleSeed.Text == savedQuickSeed && _simpleDocument.Path == quickPath && !_simpleDocument.IsDirty
            && BuildSettings().Seed == advancedSeed && _advancedDocument.Path == settingsPath,
            "Discard failed to restore the Simple seed or changed the Advanced document.");

        string invalidPath = Path.Combine(directory, "settings-invalid.oetgs");
        File.WriteAllText(invalidPath, "{\"templateName\":\"Rejected settings\",\"seed\":777,\"playerZoneContentRows\":[null]}");
        bool rejected = false;
        try { ReplaceAdvancedSettings(ReadAdvancedSettings(invalidPath), invalidPath, dirty: false); }
        catch (JsonException) { rejected = true; }
        Require(rejected && BuildSettings().Seed == advancedSeed && _advancedDocument.Path == settingsPath &&
            !_advancedDocument.IsDirty && File.ReadAllText(settingsPath) == savedSettings,
            "A failed settings import mutated Advanced controls or its previous file.");
        ResetSimpleToDefaults();
        Require(_simpleDocument.Path is null && !_simpleDocument.IsDirty && CurrentGeneratedTemplate is null
            && ImgSimplePreview.Source is null && File.ReadAllText(settingsPath) == savedSettings
            && _simpleProfileOptions.ProfileId == GenerationProfileOptions.CurrentProfile
            && BuildSettings().Seed == advancedSeed && _loadedSettingsMetadata?.ContainsKey("privateAdvancedMetadata") == true,
            "Simple reset lost the Advanced document or did not use the current default profile.");
        WriteSettingsDocument(quickPath, simple: true);
        ReplaceAdvancedSettings(ReadAdvancedSettings(quickPath), quickPath, dirty: false);
        Require(_advancedDocument.Path == quickPath && _simpleDocument.Path is null,
            "Opening one file in Advanced allowed both modes to overwrite it via ordinary Save.");
        checks.Add("Settings: save/discard/cancel and Simple reset isolate document paths, seeds and metadata, including a rejected import.");

        var ownedEditor = new TemplateEditorWindow(regenerated)
        {
            Owner = this, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, Top = 100
        };
        try
        {
            ownedEditor.Show();
            ownedEditor.DebugMarkDirtyForClose();
            var cancelled = await RequestShutdownApprovalAsync(
                editor => editor.RequestCloseApprovalAsync(() => MessageBoxResult.Cancel),
                _ => throw new InvalidOperationException("Settings would be prompted after an owned editor cancelled."));
            var failed = await RequestShutdownApprovalAsync(
                editor => editor.RequestCloseApprovalAsync(() => MessageBoxResult.Yes, () => Task.FromResult(false)),
                _ => throw new InvalidOperationException("Shutdown proceeded after an owned editor failed to save."));
            var accepted = await RequestShutdownApprovalAsync(
                editor => editor.RequestCloseApprovalAsync(() => MessageBoxResult.No),
                _ => MessageBoxResult.OK);
            Require(cancelled is null && failed is null && ownedEditor.IsLoaded && accepted?.Editors.Contains(ownedEditor) == true,
                "Owner shutdown ignored Cancel or a failed save, or failed to recognize explicit discard.");
        }
        finally { ownedEditor.DebugDiscardAndClose(); }
        checks.Add("Shutdown: a modeless dirty editor can cancel Close/Update; save failure vetoes shutdown and explicit discard authorizes it.");

        var availableSkills = catalog.Search(kind: GameContentKind.Skill).ToArray();
        Require(availableSkills.Length > 0, "The installed game catalog did not expose any skills.");
        string skillId = availableSkills[0].Sid;
        await CapturePatchWindowAsync(new GenerationOptionsWindow(generated.ProfileOptions, 5, AppSettings.Current.GameInstallPath, catalog.Source,
            catalog.GetReferenceCatalog().CustomAI, availableSkills), directory, "options", window =>
        {
            var options = (GenerationOptionsWindow)window;
            options.DebugSelectPatchRules(ChampionSelection.HellLightSpire, skillId);
            options.CommitDraft();
            Require(options.ResultOptions.ChampionSelection == ChampionSelection.HellLightSpire
                && options.ResultOptions.BannedSkills?.Contains(skillId) == true,
                "The options dialog did not retain the selected champion rule and installed skill.");
        });
        checks.Add("Options: the champion rule and a real skill selected from the installed catalog survive Apply.");
        var rewardObject = catalog.Search("", GameContentKind.Object, true).Where(entry => entry.RewardVariants.Count > 0)
            .OrderByDescending(entry => entry.Sid.Contains("scroll", StringComparison.OrdinalIgnoreCase)).First();
        await CapturePatchWindowAsync(new GameContentCatalogWindow(catalog), directory, "catalog", window => ((GameContentCatalogWindow)window).DebugSelectRewardObject(rewardObject.Sid));
        checks.Add("Catalog: RMG-only object search selects the actual configured reward variants.");
        await CapturePatchWindowAsync(new NativeSchemaEditorWindow(catalog.Source?.SchemaPath, catalog.Source?.InstallPath), directory, "native",
            window =>
            {
                var native = (NativeSchemaEditorWindow)window;
                native.DebugSelectConditionalParameter();
                native.DebugVerifyConditionalParameterEdit();
            });
        checks.Add("Native editor: selecting the actual conditional row fills controls without changing source JSON.");
        checks.Add("Native editor: applying a real conditional row preserves its selection and branches; duplicate raw properties are rejected.");
        await CapturePatchWindowAsync(new TemplatePropertiesWindow(regenerated), directory, "properties");
        await CapturePatchWindowAsync(new TemplateBulkEditWindow(regenerated), directory, "bulk");
        var examplePool = new OldenEraTemplateEditor.Models.GamePool { Name = "aurora_scrolls", Groups = [new() { Weight = 1.5, Content = [new() { Sid = rewardObject.Sid, Weight = .25, Variant = -1 }] }] };
        await CapturePatchWindowAsync(new ContentPoolCreatorWindow(regenerated, examplePool), directory, "pool-creator");
        await CapturePatchWindowAsync(new TemplateEditorWindow(regenerated), directory, "editor", window =>
        {
            var editor = (TemplateEditorWindow)window;
            editor.DebugVerifySavedInspectorEditing();
            editor.DebugVerifyJsonFieldDuplicateRejection();
            editor.DebugVerifyVariantEditing();
            editor.DebugVerifyLayoutOnlySave(directory);
        });
        checks.Add("Editor: committing the saved copy retains live inspector bindings for subsequent edits.");
        checks.Add("Editor: duplicate raw portal JSON is rejected; correcting it clears the save blocker.");
        checks.Add("Editor: selected variant edits and history are scoped to the active graph.");
        checks.Add("Editor: a graph-only drag saves the active layout sidecar without touching gameplay JSON.");

        var tournamentSettings = new GeneratorSettings
        {
            Seed = 1729, PlayerCount = 2, ProfileOptions = GenerationProfileOptions.CurrentDefaults(),
            GameEndConditions = new() { VictoryCondition = "win_condition_6" }
        };
        tournamentSettings.ZoneCfg.Advanced.Enabled = true;
        tournamentSettings.ZoneCfg.Advanced.NeutralMediumNoCastleCount = 2;
        var tournamentEditor = new TemplateEditorWindow(TemplateGenerator.Generate(tournamentSettings));
        try
        {
            var findings = tournamentEditor.DebugValidateWithReferences(catalog.GetReferenceCatalog());
            Require(findings.Count == 0, "The editor warned on an intact tournament with installed reference data: " + string.Join("; ", findings));
        }
        finally { tournamentEditor.DebugDiscardAndClose(); }
        checks.Add("Editor: validation uses installed identifiers and respects separate tournament starts.");
        if (catalog.Source is { Profile.Id: GenerationProfileOptions.CurrentProfile } source)
        {
            string[] repairSample = ["All Around", "Anarchy", "Eye of the Storm", "Highway", "Jebus Arena",
                "Jebus Outcast", "Jebus Outcast B x4", "Junction", "Nuclear", "Sworn", "Symphony"];
            var samplePaths = repairSample.Select(n => Path.Combine(source.TemplatesPath, n + ".rmg.json")).Where(File.Exists).ToArray();
            if (samplePaths.Length > 0)
            {
                var repairs = new TemplateRepairWindow(catalog, samplePaths);
                await repairs.Loading;
                Require(repairs.Batch != null && !repairs.Batch.Options.Capitals && !repairs.Batch.Options.Content &&
                    !repairs.Batch.Options.Objectives && !repairs.Batch.Options.HeroLimit && !repairs.Batch.Options.RelatedLimits,
                    "Repair preview must start with technical changes only.");
                repairs.Capitals.IsChecked = repairs.ContentFix.IsChecked = repairs.Objectives.IsChecked = true;
                repairs.Capitals.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(repairs.Batch == null && !repairs.SaveAll.IsEnabled && !repairs.SaveOne.IsEnabled,
                    "Repair export stayed enabled after the preview settings changed.");
                repairs.Recheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await repairs.Loading;
                Require(repairs.Batch?.Files.Count == samplePaths.Length, "Rechecking templates lost an input.");
                repairs.Search.Text = "not-a-template-name-1234";
                Require(repairs.Files.Items.Count == 0 && !repairs.SaveOne.IsEnabled && !repairs.SaveAll.IsEnabled, "Filtering exposed an outdated selection.");
                repairs.Search.Text = "Eye of the Storm";
                repairs.Search.Clear();
                await CapturePatchWindowAsync(repairs, directory, "template-repair", _ =>
                {
                    Require(repairs.Files.Items.Count > 0 && repairs.SaveAll.IsEnabled == (repairs.Batch!.Copies > 0),
                        "The repair review list or export state is inconsistent.");
                });
                checks.Add("Repairs: opt-in gameplay settings, stale export protection, full recheck, search and selection.");
                var compact = new TemplateRepairWindow(catalog, samplePaths);
                compact.Width = compact.MinWidth;
                compact.Height = compact.MinHeight;
                await compact.Loading;
                await CapturePatchWindowAsync(compact, directory, "template-repair-compact", _ =>
                    Require(compact.Files.ActualHeight > 120 && compact.DetailScroll.ActualHeight > 120,
                        "The compact repairs window has no room for reviewing changes."));
                checks.Add("Repairs: original issues and suggested changes fit at the minimum window size.");
            }
            var pandora = catalog.Search("pandora_box", GameContentKind.Object, rmgReferenced: true).Single(entry => entry.Sid == "pandora_box");
            Require(pandora.RewardVariants.Any(reward => reward.RewardApplyType == "OnlySelected")
                && pandora.RewardVariants.Any(reward => reward.RollChance == 0)
                && catalog.Search("gladiator_spire", GameContentKind.Object, rmgReferenced: true).Any(entry => entry.Sid == "gladiator_spire"),
                "Pandora reward modes or the mandatory Hell Light Spire are missing from the installed RMG catalog.");
            await CapturePatchWindowAsync(new GameContentCatalogWindow(catalog), directory, "catalog-pandora",
                window => ((GameContentCatalogWindow)window).DebugSelectRewardObject(pandora.Sid, variantIndex: 55));
            checks.Add("Catalog: Pandora shows the configured choice mode and weight, and the RMG filter includes the mandatory Hell Light Spire.");

            var artifacts = BuildArtifactBanEntries(catalog);
            const string newArtifact = "orb_of_poisons_artifact";
            Require(artifacts.ContainsKey(newArtifact) && artifacts["ambassadors_word_ambassadors_robe_artifact"].AvailabilityResource is not null,
                "The artifact picker is missing a new artifact or the random-map availability status.");
            await CapturePatchWindowAsync(new ItemPickerWindow(artifacts.Values, [], "S.CB.BanItems"), directory, "artifact-picker",
                window => ((ItemPickerWindow)window).DebugToggleEntry(newArtifact));
            checks.Add("Artifact picker: a new installed-game artifact is selectable and excluded random-map content is labeled.");

            string stockPath = Path.Combine(source.TemplatesPath, "Jebus Cross.rmg.json");
            if (File.Exists(stockPath))
            {
                var stock = TemplateJsonReader.Deserialize(File.ReadAllText(stockPath), JsonExport.Options)
                    ?? throw new InvalidOperationException("The stock Jebus Cross template could not be opened.");
                await CapturePatchWindowAsync(new TemplateEditorWindow(stock), directory, "editor-stock-variant",
                    window => ((TemplateEditorWindow)window).DebugSelectVariant(1));
                checks.Add("Editor: Jebus Cross's second stock variant renders in the active graph.");
                await CapturePatchWindowAsync(new TemplateBulkEditWindow(stock, 1), directory, "bulk-stock-variant",
                    window =>
                    {
                        var bulk = (TemplateBulkEditWindow)window;
                        Require(bulk.SelectedVariantIndex == 1, "Mass editing did not start on the graph's active variant.");
                        bulk.DebugSelectFirstZone();
                    });
                stock.Variants![0] = null!;
                var gapped = new TemplateBulkEditWindow(stock);
                Require(gapped.SelectedVariantIndex == 1, "A missing first variant blocked bulk editing of valid variants.");
                gapped.Close();
                checks.Add("Bulk editor: the active stock variant is selected and missing variants are skipped.");
            }
        }
        using (var stream = File.Create(Path.Combine(directory, "teams-preview.png")))
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(TemplatePreviewPngWriter.Render(regenerated, generated.Topology))); encoder.Save(stream);
        }
        checks.Add("WPF: all new dialogs rendered off screen in the active language.");
        File.WriteAllLines(Path.Combine(directory, "ui-verification.txt"), checks);
    }

    private async Task CaptureDocumentationAsync(string directory)
    {
        File.Copy(Path.Combine(directory, "main-simple.png"), Path.Combine(directory, "ui-simple.png"));
        _simpleProfileOptions = GenerationProfileOptions.CurrentDefaults();
        _simpleProfileOptions.Tempo = MapTempo.Legacy;
        _simpleProfileOptions.TemplateSeed = 1234;
        SetMode(advanced: false, persist: false);
        CmbSimpleType.SelectedIndex = Array.IndexOf(SimpleTypeKeys, "S.Simple.Type.Lanes");
        ApplySimplePlayerSelection(4, false);
        TxtSimpleSeed.Text = "1234ABCD";
        BtnSimpleGenerate_Click(this, new());
        Require(!_templateOutdated && _generatedTemplate is not null, "The documentation example did not generate.");
        if (SimplePreviewBox.Visibility != Visibility.Visible) BtnSimpleTogglePreview_Click(this, new());
        Require(ImgSimplePreview.Source is not null, "The Lanes documentation preview is empty.");
        await CaptureMainPatchAsync(directory, "ui-simple-lanes");
        var documentationSettings = _lastQuickSettings ?? throw new InvalidOperationException("The documentation example has no captured input.");
        SyncAdvancedFromSettings(documentationSettings);
        SetMode(advanced: true, persist: false);
        BtnPreview_Click(this, new());
        Require(!_templateOutdated && _generatedTemplate is not null, "The Advanced documentation example did not generate.");
        foreach (var (index, file) in ShootTabs)
        {
            Require(index < MainTabs.Items.Count, "A documentation tab is missing: " + file);
            MainTabs.SelectedIndex = index;
            await SettlePatchLayoutAsync((FrameworkElement)Content);
            BtnPreview_Click(this, new());
            Require(!_templateOutdated && _generatedTemplate is not null, "The documentation tab has a stale preview: " + file);
            await CaptureMainPatchAsync(directory, file);
        }
        var template = _generatedTemplate!;
        var variant = template.Variants![0];
        await CapturePatchWindowAsync(new TemplateEditorWindow(template, documentationSettings.Topology), directory, "ui-editor", window =>
        {
            var editor = (TemplateEditorWindow)window;
            editor.DebugSelectZone(variant.Zones![0].Name);
            editor.DebugFitForCapture();
        });
        await CapturePatchWindowAsync(new JsonPreviewWindow(template, JsonExport.Options), directory, "ui-tool-json");
        await CapturePatchWindowAsync(new ConnectionManagerWindow(variant.Connections!), directory, "ui-tool-connections");
        await CapturePatchWindowAsync(new OrientationWindow(variant, variant.Zones!.Select(zone => zone.Name).ToList()), directory, "ui-tool-orientation");
        await CapturePatchWindowAsync(new EditorHelpWindow(), directory, "ui-tool-help");
        await CapturePatchWindowAsync(new MirrorSettingsWindow(true, true), directory, "ui-tool-mirror-settings");
        await CapturePatchWindowAsync(new HotkeySettingsWindow(), directory, "ui-tool-hotkeys");
        await CapturePatchWindowAsync(new ImageImportWindow(), directory, "ui-tool-sketch");
        var documentationCaptures = ShootTabs.Select(tab => tab.File).Concat(new[] { "ui-simple", "ui-simple-lanes", "ui-editor",
            "ui-tool-json", "ui-tool-connections", "ui-tool-orientation", "ui-tool-help", "ui-tool-mirror-settings", "ui-tool-hotkeys", "ui-tool-sketch" }).ToArray();
        foreach (string name in documentationCaptures)
            Require(new FileInfo(Path.Combine(directory, name + ".png")).Length > 100, "A documentation capture is empty: " + name);
        int uiChecks = File.ReadLines(Path.Combine(directory, "ui-verification.txt")).Count();
        File.WriteAllText(Path.Combine(directory, "documentation-verification.txt"),
            $"Captured {documentationCaptures.Length} documentation screenshots after {uiChecks} UI checks passed.");
    }

    private async Task CaptureMainPatchAsync(string directory, string name)
    {
        var root = (FrameworkElement)Content;
        await SettlePatchLayoutAsync(root);
        if (name == "main-advanced")
        {
            var previewContainer = (FrameworkElement)VisualTreeHelper.GetParent(ImgPreview);
            Require(ImgPreview.ActualWidth > 0 && ImgPreview.ActualHeight > 0
                && ImgPreview.ActualWidth <= previewContainer.ActualWidth + 1 && ImgPreview.ActualHeight <= previewContainer.ActualHeight + 1,
                "The Advanced preview exceeds its available area.");
        }
        CapturePatchRoot(root, directory, name);
    }

    private static async Task SettlePatchLayoutAsync(FrameworkElement root)
    {
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        foreach (var element in VisualDescendants(root).OfType<FrameworkElement>().Prepend(root).Where(element => element.IsVisible))
            element.InvalidateVisual();
        root.UpdateLayout();
        await Task.Delay(250);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        root.UpdateLayout();
    }

    private static void VerifyPatchDialogActions(Window window, FrameworkElement root)
    {
        if (window is not (TemplatePropertiesWindow or GenerationOptionsWindow or SeedComparisonWindow)) return;
        var actions = VisualDescendants(root).OfType<Button>().Where(button => button.IsCancel || button.IsDefault).ToArray();
        Require(actions.Length == 2, "The dialog action buttons are missing.");
        foreach (var button in actions)
        {
            Require(button.IsVisible && button.ActualWidth > 0 && button.ActualHeight > 0, "A dialog action button is hidden.");
            var bounds = button.TransformToAncestor(root).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
            Require(bounds.Left >= -1 && bounds.Top >= -1 && bounds.Right <= root.ActualWidth + 1 && bounds.Bottom <= root.ActualHeight + 1,
                "A dialog action button is outside the visible client area.");
        }
    }

    private static void CapturePatchRoot(FrameworkElement root, string directory, string name)
    {
        FrameworkElement surface = Window.GetWindow(root) is { } window ? window : root;
        Rect bounds = ReferenceEquals(root, surface) ? new Rect(root.RenderSize)
            : root.TransformToAncestor(surface).TransformBounds(new Rect(root.RenderSize));
        int left = (int)Math.Floor(bounds.Left), top = (int)Math.Floor(bounds.Top);
        int right = (int)Math.Ceiling(bounds.Right), bottom = (int)Math.Ceiling(bounds.Bottom);
        Require(left >= 0 && top >= 0 && right > left && bottom > top, "Invalid capture bounds.");
        var full = new RenderTargetBitmap((int)Math.Ceiling(Math.Max(surface.ActualWidth, bounds.Right)),
            (int)Math.Ceiling(Math.Max(surface.ActualHeight, bounds.Bottom)), 96, 96, PixelFormats.Pbgra32);
        // Render the live surface directly; a cyclic VisualBrush can omit off-screen subtrees.
        full.Render(surface);
        var cropped = new CroppedBitmap(full, new Int32Rect(left, top, right - left, bottom - top));
        const int padding = 16;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Window.GetWindow(root)?.Background ?? Brushes.Transparent, null,
                new Rect(0, 0, cropped.PixelWidth + padding * 2, cropped.PixelHeight + padding * 2));
            drawing.DrawImage(cropped, new Rect(padding, padding, cropped.PixelWidth, cropped.PixelHeight));
        }
        var bitmap = new RenderTargetBitmap(cropped.PixelWidth + padding * 2, cropped.PixelHeight + padding * 2, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(directory, name + ".png"))) encoder.Save(stream);
        if (Window.GetWindow(root) is not (TemplatePropertiesWindow or GenerationOptionsWindow)) return;
        foreach (var action in VisualDescendants(root).OfType<Button>().Where(button => button.IsCancel || button.IsDefault))
        {
            Rect actionBounds = action.TransformToAncestor(surface).TransformBounds(new Rect(action.RenderSize));
            int x = padding + (int)Math.Floor(actionBounds.Left) - left, y = padding + (int)Math.Floor(actionBounds.Top) - top;
            var region = new Int32Rect(x, y, (int)Math.Ceiling(actionBounds.Width), (int)Math.Ceiling(actionBounds.Height));
            Require(x >= 0 && y >= 0 && x + region.Width <= bitmap.PixelWidth && y + region.Height <= bitmap.PixelHeight,
                "Dialog action pixels are outside the capture.");
            byte[] pixels = new byte[region.Width * region.Height * 4]; bitmap.CopyPixels(region, pixels, region.Width * 4, 0);
            int visibleTextPixels = 0;
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i] >= 90 && pixels[i + 1] >= 90 && pixels[i + 2] >= 90 && pixels[i + 3] >= 200) visibleTextPixels++;
            Require(visibleTextPixels >= 12, "The dialog action text is absent from the capture: " + name);
        }
    }

    private async Task CapturePatchWindowAsync(Window window, string directory, string name, Action<Window>? verify = null)
    {
        window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -6000; window.Top = 100;
        var rendered = new TaskCompletionSource();
        window.ContentRendered += (_, _) => rendered.TrySetResult();
        window.Show();
        try
        {
            await rendered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await Task.Delay(600); await Dispatcher.Yield(DispatcherPriority.Background);
            verify?.Invoke(window);
            await Dispatcher.Yield(DispatcherPriority.Background);
            var root = (FrameworkElement)window.Content;
            await SettlePatchLayoutAsync(root); VerifyPatchDialogActions(window, root);
            CapturePatchRoot(root, directory, name);
            foreach (var tabs in VisualDescendants(root).OfType<TabControl>().Take(1))
            {
                for (int i = 0; i < tabs.Items.Count; i++)
                {
                    tabs.SelectedIndex = i;
                    await SettlePatchLayoutAsync(root); VerifyPatchDialogActions(window, root);
                    CapturePatchRoot(root, directory, name + "-tab-" + i);
                }
            }
            Require(new FileInfo(Path.Combine(directory, name + ".png")).Length > 100, "A dialog capture is empty: " + name);
        }
        finally { if (window is TemplateEditorWindow editor) editor.DebugDiscardAndClose(); else window.Close(); }
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i); yield return child;
            foreach (var descendant in VisualDescendants(child)) yield return descendant;
        }
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
