using Microsoft.Win32;
using Olden_Era___Template_Editor.Models;
using Olden_Era___Template_Editor.Services;
using OldenEraTemplateEditor.Models;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using OldenEraTemplateEditor.Services.ContentManagement;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace Olden_Era___Template_Editor
{
    public partial class MainWindow : Window
    {
        // The engine handles ≥ 48 zones (stock "Full Hire" template). Simple zone settings stay at 32
        // (single-slider path, no need for more); the per-tier advanced path allows the full 48.
        private const int SimpleModeMaxZones = 32;
        private const int AdvancedModeMaxZones = 48;

        // Literal UTF-8 (no \uXXXX), UTF-8 no-BOM via File.WriteAllText. See Services.JsonExport.
        private static readonly JsonSerializerOptions JsonOptions = Services.JsonExport.Options;

        private readonly SettingsDocument _simpleDocument = new();
        private readonly SettingsDocument _advancedDocument = new();
        private SettingsFile? _savedAdvancedSettings;
        private (Services.GameData.SimpleModeState Options, string Seed, SettingsFile? File)? _savedSimpleSettings;
        private bool IsSimpleMode => SimpleView?.Visibility == Visibility.Visible;
        private SettingsDocument ActiveSettingsDocument => SettingsDocumentFor(IsSimpleMode);
        private SettingsDocument SettingsDocumentFor(bool simple) => simple ? _simpleDocument : _advancedDocument;

        private sealed class SettingsDocument
        {
            public string? Path { get; set; }
            public bool IsDirty { get; set; }
            public bool TemplateOutdated { get; set; }
        }

        private bool _applyingSettings;
        private bool _settingsCloseApproved;
        private bool _shutdownInProgress;

        // Ban lists
        private readonly ObservableCollection<BanEntry>   _bannedItems  = [];
        private readonly ObservableCollection<BanEntry>   _bannedMagics = [];
        private readonly ObservableCollection<BanEntry>   _bannedHeroes = [];
        private readonly ObservableCollection<BonusEntry> _bonuses      = [];
        private bool _suppressAssetToggle;
        private bool _refreshingLists;
        private bool _isRefreshingMapSizes = false;
        private string _baseTitle = string.Empty;

        private ZoneMandatoryContent _playerZoneMandatoryContent = new();
        private ZoneMandatoryContent _lowNeutralMandatoryContent = new();
        private ZoneMandatoryContent _mediumNeutralMandatoryContent = new();
        private ZoneMandatoryContent _highNeutralMandatoryContent = new();
        private ZoneMandatoryContent _hubZoneMandatoryContent = new();

        // Option-combo sources. The string fields hold LOCALIZATION KEYS (resolved via L.Get),
        // not literal text. The enum is the stable value; combos map back by SelectedIndex.
        private static readonly (MapTopology Topology, string Label, string Description)[] TopologyOptions =
        [
            (MapTopology.Balanced,    "S.Topo.Balanced", "S.TopoDesc.Balanced"),
            (MapTopology.Random,      "S.Topo.Random",   "S.TopoDesc.Random"),
            (MapTopology.Default,     "S.Topo.Ring",     "S.TopoDesc.Ring"),
            (MapTopology.HubAndSpoke, "S.Topo.Hub",      "S.TopoDesc.Hub"),
            (MapTopology.Chain,       "S.Topo.Chain",    "S.TopoDesc.Chain"),
            (MapTopology.Lanes,       "S.Topo.Lanes",    "S.TopoDesc.Lanes"),
            (MapTopology.SharedWeb,   "S.Topo.SharedWeb", "S.TopoDesc.SharedWeb"),
        ];

        private static readonly (TerrainTheme Theme, string Label)[] TerrainOptions =
        [
            (TerrainTheme.FactionBased, "S.Terrain.FactionBased"),
            (TerrainTheme.Random,       "S.Terrain.Random"),
            (TerrainTheme.Grass,        "S.Terrain.Grass"),
            (TerrainTheme.Snow,         "S.Terrain.Snow"),
            (TerrainTheme.Lava,         "S.Terrain.Lava"),
            (TerrainTheme.Sand,         "S.Terrain.Sand"),
            (TerrainTheme.Dirt,         "S.Terrain.Dirt"),
            (TerrainTheme.Deathland,    "S.Terrain.Deathland"),
            (TerrainTheme.Autumn,       "S.Terrain.Autumn"),
        ];

        private static readonly (MonsterAggression Level, string Label)[] AggressionOptions =
        [
            (MonsterAggression.Passive,    "S.Aggr.Passive"),
            (MonsterAggression.Normal,     "S.Aggr.Normal"),
            (MonsterAggression.Aggressive, "S.Aggr.Aggressive"),
        ];

        private static readonly (WaterLevel Level, string Label)[] WaterOptions =
        [
            (WaterLevel.None,   "S.Water.None"),
            (WaterLevel.Small,  "S.Water.Small"),
            (WaterLevel.Medium, "S.Water.Medium"),
            (WaterLevel.Large,  "S.Water.Large"),
        ];

        /// <summary>Shorthand for the localization manager.</summary>
        private static Services.Localization.LocalizationManager L =>
            Services.Localization.LocalizationManager.Instance;

        public MainWindow()
        {
            InitializeComponent();
            Services.GameData.GameInstallationService.Instance.ManualInstallPath = Services.GameData.AppSettings.Current.GameInstallPath;

            // Launch quietly when started with --minimized (e.g. from a shortcut while gaming):
            // start in the taskbar without grabbing focus, so it never pops over a fullscreen game.
            var cmdLine = Environment.GetCommandLineArgs();
            _settingsCloseApproved = cmdLine.Any(arg => arg.StartsWith("--shoot", StringComparison.OrdinalIgnoreCase) || App.IsPatchVerificationCommand(arg));
            bool startMinimized = cmdLine.Any(a =>
                a.Equals("--minimized", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("-m", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("/min", StringComparison.OrdinalIgnoreCase));
            if (startMinimized)
            {
                ShowActivated = false;            // do not steal foreground from a fullscreen game
                WindowState = WindowState.Minimized;
            }

            // --shoot <dir>: documentation screenshot mode. Render each tab to a PNG via
            // RenderTargetBitmap (renders the visual tree to a bitmap with NO need to show
            // the window on-screen), then exit. Never activates / never pops over a game.
            int shootIdx = Array.FindIndex(cmdLine, a => a.Equals("--shoot", StringComparison.OrdinalIgnoreCase));
            if (shootIdx >= 0 && shootIdx + 1 < cmdLine.Length)
            {
                ShowActivated = false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -5000; Top = 100;
                string shotDir = cmdLine[shootIdx + 1];
                // ContentRendered fires after the visual tree has actually rendered once,
                // so Content/MainTabs are guaranteed live (Loaded was too early off-screen).
                ContentRendered += async (_, _) => await ShootTabsAsync(shotDir);
            }

            // --shoot-editor <dir>: render the visual zone editor to a PNG (off-screen), then exit.
            int shootEditorIdx = Array.FindIndex(cmdLine, a => a.Equals("--shoot-editor", StringComparison.OrdinalIgnoreCase));
            if (shootEditorIdx >= 0 && shootEditorIdx + 1 < cmdLine.Length)
            {
                ShowActivated = false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -5000; Top = 100;
                string editorShotDir = cmdLine[shootEditorIdx + 1];
                ContentRendered += async (_, _) => await ShootEditorAsync(editorShotDir);
            }

            // --shoot-mirror <dir>: verification pass for the editor's mirror mode (PNG + text report).
            int shootMirrorIdx = Array.FindIndex(cmdLine, a => a.Equals("--shoot-mirror", StringComparison.OrdinalIgnoreCase));
            if (shootMirrorIdx >= 0 && shootMirrorIdx + 1 < cmdLine.Length)
            {
                ShowActivated = false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -5000; Top = 100;
                string mirrorShotDir = cmdLine[shootMirrorIdx + 1];
                ContentRendered += async (_, _) => await ShootMirrorAsync(mirrorShotDir);
            }

            // --shoot-tools <dir>: render the 4 new editor tool windows to PNGs (off-screen), then exit.
            int shootToolsIdx = Array.FindIndex(cmdLine, a => a.Equals("--shoot-tools", StringComparison.OrdinalIgnoreCase));
            if (shootToolsIdx >= 0 && shootToolsIdx + 1 < cmdLine.Length)
            {
                ShowActivated = false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -5000; Top = 100;
                string toolsShotDir = cmdLine[shootToolsIdx + 1];
                ContentRendered += async (_, _) => await ShootToolsAsync(toolsShotDir);
            }

            // Clamp startup size to the available work area so the window never
            InitializePatchHarness(cmdLine);

            // Clamp startup size to the available work area so the window never
            // overflows the screen at high-DPI scaling (e.g. 125 %, 150 %, 200 %).
            var area = SystemParameters.WorkArea;
            MinHeight = Math.Min(MinHeight, area.Height);
            MinWidth = Math.Min(MinWidth, area.Width);
            Height = Math.Min(Height, area.Height);
            Width = Math.Min(Width, area.Width);

            // Stamp version from assembly metadata into all visible locations.
            var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            string versionLabel = version != null ? FormatVersion(version) : "v?";
            _baseTitle = $"AuroraRMG {versionLabel}";           // taskbar / window title
            TxtVersionBadge.Text = versionLabel;                 // badge next to the wordmark
            TxtAppTitle.Text = $"AuroraRMG {versionLabel}";
            TxtWipWarning.Text = L.Get("S.CB.Wip");

            CmbGameMode.ItemsSource = KnownValues.GameModes;
            CmbGameMode.SelectedIndex = 0;
            RefreshMapSizeOptions(160);
            RefreshLocalizedLists();      // fills the option combos in the current language
            CmbVictory.SelectedIndex = 0; // Classic (win_condition_1)
            CmbTopology.SelectedIndex = 0;
            CmbMapView.SelectedIndex = 0;
            CmbTerrain.SelectedIndex = 0; // Faction-based
            CmbMonsterAggression.SelectedIndex = 1; // Normal
            CmbWaterLevel.SelectedIndex = 0; // None
            BuildPresetMenu();
            Services.Localization.LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
            Closed += (_, _) => Services.Localization.LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
            UpdateValueLabels();
            UpdateAdvancedZoneSettingsVisibility();
            UpdatePlayerCastleFactionVisibility();

            // Wire ban-list ObservableCollections to the ListBoxes.
            LbBannedItems.ItemsSource  = _bannedItems;
            LbBannedMagics.ItemsSource = _bannedMagics;
            LbBannedHeroes.ItemsSource = _bannedHeroes;
            LbBonuses.ItemsSource      = _bonuses;

            // Game-asset integration is opt-in (default OFF → fully works out of the box).
            _suppressAssetToggle = true;
            ChkUseGameAssets.IsChecked = Services.GameData.AppSettings.Current.UseGameAssets;
            _suppressAssetToggle = false;
            if (Services.GameData.AppSettings.Current.UseGameAssets)
                _ = PrimeGameCatalogAsync(); // warm names/icons only when the user has opted in

            UpdateLanguageButtons();
            InitSimpleMode();   // populate simple-mode combos/seed + apply the saved Simple/Advanced mode
            InitializePatchControls();

            InitializeZoneContentPresets();
            InitializeDefaultPlayerZoneContents();
            InitializeDefaultLowNeutralContents();
            InitializeDefaultMediumNeutralContents();
            InitializeDefaultHighNeutralContents();
            InitializeDefaultHubZoneContents();
            DataContext = new
            {
                MineContentItems = _playerZoneMandatoryContent.mines,
                TreasureContentItems = _playerZoneMandatoryContent.treasures,
                UnitRecruitmentContentItems = _playerZoneMandatoryContent.unitRecruitment,
                ResourceBankContentItems = _playerZoneMandatoryContent.resourceBanks,
                UtilityStructureContentItems = _playerZoneMandatoryContent.utilityStructures,
                HeroImprovementStructureContentItems = _playerZoneMandatoryContent.heroImprovementStructures,
                LowNeutralMineContentItems = _lowNeutralMandatoryContent.mines,
                LowNeutralTreasureContentItems = _lowNeutralMandatoryContent.treasures,
                LowNeutralUnitRecruitmentContentItems = _lowNeutralMandatoryContent.unitRecruitment,
                LowNeutralResourceBankContentItems = _lowNeutralMandatoryContent.resourceBanks,
                LowNeutralUtilityStructureContentItems = _lowNeutralMandatoryContent.utilityStructures,
                LowNeutralHeroImprovementStructureContentItems = _lowNeutralMandatoryContent.heroImprovementStructures,
                MediumNeutralMineContentItems = _mediumNeutralMandatoryContent.mines,
                MediumNeutralTreasureContentItems = _mediumNeutralMandatoryContent.treasures,
                MediumNeutralUnitRecruitmentContentItems = _mediumNeutralMandatoryContent.unitRecruitment,
                MediumNeutralResourceBankContentItems = _mediumNeutralMandatoryContent.resourceBanks,
                MediumNeutralUtilityStructureContentItems = _mediumNeutralMandatoryContent.utilityStructures,
                MediumNeutralHeroImprovementStructureContentItems = _mediumNeutralMandatoryContent.heroImprovementStructures,
                HighNeutralMineContentItems = _highNeutralMandatoryContent.mines,
                HighNeutralTreasureContentItems = _highNeutralMandatoryContent.treasures,
                HighNeutralUnitRecruitmentContentItems = _highNeutralMandatoryContent.unitRecruitment,
                HighNeutralResourceBankContentItems = _highNeutralMandatoryContent.resourceBanks,
                HighNeutralUtilityStructureContentItems = _highNeutralMandatoryContent.utilityStructures,
                HighNeutralHeroImprovementStructureContentItems = _highNeutralMandatoryContent.heroImprovementStructures,
                HubZoneMineContentItems = _hubZoneMandatoryContent.mines,
                HubZoneTreasureContentItems = _hubZoneMandatoryContent.treasures,
                HubZoneUnitRecruitmentContentItems = _hubZoneMandatoryContent.unitRecruitment,
                HubZoneResourceBankContentItems = _hubZoneMandatoryContent.resourceBanks,
                HubZoneUtilityStructureContentItems = _hubZoneMandatoryContent.utilityStructures,
                HubZoneHeroImprovementStructureContentItems = _hubZoneMandatoryContent.heroImprovementStructures,
            };

            TxtTemplateName.TextChanged += (_, _) => { MarkDirtyNameOnly(); Validate(); };
            _simpleDocument.IsDirty = _advancedDocument.IsDirty = false;
            _savedAdvancedSettings = GatherSettings(simple: false);
            _savedSimpleSettings = (CaptureSimpleSettings(), TxtSimpleSeed.Text, null);
            UpdateTitle();
            TxtWindowTitle.Text = Title;

            // Ctrl+Tab / Ctrl+Shift+Tab cycle the top navigation tabs (works regardless of focus).
            PreviewKeyDown += OnGlobalPreviewKeyDown;
        }

        private void OnGlobalPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (IsSimpleMode || e.Key != System.Windows.Input.Key.Tab) return;
            var mods = System.Windows.Input.Keyboard.Modifiers;
            if ((mods & System.Windows.Input.ModifierKeys.Control) != System.Windows.Input.ModifierKeys.Control) return;
            int n = MainTabs.Items.Count;
            if (n == 0) return;
            bool back = (mods & System.Windows.Input.ModifierKeys.Shift) == System.Windows.Input.ModifierKeys.Shift;
            int idx = MainTabs.SelectedIndex < 0 ? 0 : MainTabs.SelectedIndex;
            MainTabs.SelectedIndex = back ? (idx - 1 + n) % n : (idx + 1) % n;
            e.Handled = true;
        }
        private void InitializeDefaultPlayerZoneContents()
        {
            // ── Basic mines — guarded, anchored near the player castle (every template). ──
            _playerZoneMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineWood, nearCastle: true, roadDistance: "Near"));
            _playerZoneMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineOre, nearCastle: true, roadDistance: "Near"));
            // ── Gold mine (Exodus/Staircase/Yin Yang pattern). ──
            _playerZoneMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineGold, roadDistance: "Near"));
            // ── Rare mines spread along roads (Exodus/Staircase/Yin Yang pattern). ──
            _playerZoneMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineCrystals, roadDistance: "Next To"));
            _playerZoneMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineMercury, roadDistance: "Next To"));
            _playerZoneMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineGemstones, roadDistance: "Next To"));
            _playerZoneMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.AlchemyLab, roadDistance: "Next To"));
            // ── Loot — epic items + army pandora (Exodus/Blitz pattern). ──
            _playerZoneMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.PandoraBox));
            _playerZoneMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.RandomItemEpic));

            // ── Hiring — low-tier × 2 + high-tier × 1 + full pool × 1 (Kerberos + Universe blend). ──
            _playerZoneMandatoryContent.unitRecruitment.Add(CreateZoneContentItem(IncludeListIds.RandomHiresLowTier, count: 2));
            _playerZoneMandatoryContent.unitRecruitment.Add(CreateZoneContentItem(IncludeListIds.RandomHiresHighTier));
            _playerZoneMandatoryContent.unitRecruitment.Add(CreateZoneContentItem(IncludeListIds.RandomHiresAllTier));

            // ── Guarded resource banks — tier 1 × 2 + tier 2 × 1 (Exodus pattern). ──
            _playerZoneMandatoryContent.resourceBanks.Add(CreateZoneContentItem(IncludeListIds.ResourceBanksTier1, count: 2));
            _playerZoneMandatoryContent.resourceBanks.Add(CreateZoneContentItem(IncludeListIds.ResourceBanksTier2));

            // ── Utility buildings (Blitz/Kerberos/Exodus pattern). ──
            _playerZoneMandatoryContent.utilityStructures.Add(CreateZoneContentItem(ContentIds.Watchtower));
            _playerZoneMandatoryContent.utilityStructures.Add(CreateZoneContentItem(ContentIds.Market, roadDistance: "Near"));
            _playerZoneMandatoryContent.utilityStructures.Add(CreateZoneContentItem(ContentIds.ManaWell, roadDistance: "Near"));
            
            // ── Hero training — tier-2 stat building (fort/university/orb_observatory) ──
            //    + uncommon hero bank (university/wise_owl/tree_of_knowledge) (Blitz/Exodus pattern).
            _playerZoneMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.HeroStatsAndSkillsTier2));
            _playerZoneMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.HeroImprovementUncommon));

        }

        private void InitializeDefaultLowNeutralContents()
        {
            // Mines — biome rare mine + one random rare mine
            _lowNeutralMandatoryContent.mines.Add(CreateZoneContentItem(IncludeListIds.RandomRareMinesBiomeRestricted));
            _lowNeutralMandatoryContent.mines.Add(CreateZoneContentItem(IncludeListIds.RandomRareMines));
            // Utility — guarded market + vision building
            _lowNeutralMandatoryContent.utilityStructures.Add(CreateZoneContentItem(ContentIds.Market));
            _lowNeutralMandatoryContent.utilityStructures.Add(CreateZoneContentItem(IncludeListIds.VisionBuildingsTier1));
            // Buff buildings — two hero buff tier-1 picks
            _lowNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.HeroBuffTier1));
            _lowNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.HeroBuffTier1));
            // Hero stat building — tier-1
            _lowNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.HeroStatsAndSkillsTier1));
            // Hiring — two low-tier random hires
            _lowNeutralMandatoryContent.unitRecruitment.Add(CreateZoneContentItem(IncludeListIds.RandomHiresLowTier, count: 2));
            // Loot — pandora box + random pickup item
            _lowNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.PandoraBox));
            _lowNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(IncludeListIds.RandomPickupItems));
            // Magic buildings — tier 1
            _lowNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.MagicBuildingsTier1));
        }

        private void InitializeDefaultMediumNeutralContents()
        {
            // Mines — full rare set + gold + alchemy lab
            _mediumNeutralMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineCrystals, roadDistance: "Next To"));
            _mediumNeutralMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineMercury, roadDistance: "Next To"));
            _mediumNeutralMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineGemstones, roadDistance: "Next To"));
            _mediumNeutralMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.AlchemyLab, roadDistance: "Next To"));
            _mediumNeutralMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineGold, roadDistance: "Near"));
            // Utility — guarded watchtower + vision building
            _mediumNeutralMandatoryContent.utilityStructures.Add(CreateZoneContentItem(ContentIds.Watchtower));
            _mediumNeutralMandatoryContent.utilityStructures.Add(CreateZoneContentItem(IncludeListIds.VisionBuildingsTier1));
            // Buff buildings
            _mediumNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.HeroBuffTier1));
            // Hero stats — tier 1 + tier 2
            _mediumNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.HeroStatsAndSkillsTier1));
            _mediumNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.HeroStatsAndSkillsTier2));
            // Magic buildings — tier 1 + tier 2
            _mediumNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.MagicBuildingsTier1));
            _mediumNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.MagicBuildingsTier2));
            // Hiring — low + high tier
            _mediumNeutralMandatoryContent.unitRecruitment.Add(CreateZoneContentItem(IncludeListIds.RandomHiresLowTier));
            _mediumNeutralMandatoryContent.unitRecruitment.Add(CreateZoneContentItem(IncludeListIds.RandomHiresHighTier));
            // Unit banks — biome-restricted
            _mediumNeutralMandatoryContent.resourceBanks.Add(CreateZoneContentItem(IncludeListIds.GuardedUnitBanksBiomeRestricted));
            // Guarded resource banks — tier 2
            _mediumNeutralMandatoryContent.resourceBanks.Add(CreateZoneContentItem(IncludeListIds.ResourceBanksTier2));
            // Loot — epic items + pandora boxes
            _mediumNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.RandomItemEpic));
            _mediumNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.RandomItemEpic));
            _mediumNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.PandoraBox));
            _mediumNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.PandoraBox));
            _mediumNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(IncludeListIds.PandoraBoxArmyLowTier));
        }

        private void InitializeDefaultHighNeutralContents()
        {
            // Epic encounters — utopias + epic resource banks
            _highNeutralMandatoryContent.resourceBanks.Add(CreateZoneContentItem(IncludeListIds.UtopiaBuildings, count: 2));
            _highNeutralMandatoryContent.resourceBanks.Add(CreateZoneContentItem(IncludeListIds.EpicGuardedResourceBanks, count: 2));
            // Utility — vision + buff buildings
            _highNeutralMandatoryContent.utilityStructures.Add(CreateZoneContentItem(IncludeListIds.VisionBuildingsTier1));
            _highNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.HeroBuffTier1));
            // Hero stats — tier 2 + tier 3 × 2
            _highNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.HeroStatsAndSkillsTier2));
            _highNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.HeroStatsAndSkillsTier3, count: 2));
            // Magic buildings — tier 2 × 2
            _highNeutralMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.MagicBuildingsTier2, count: 2));
            // Hiring — high-tier × 2 + all-tier
            _highNeutralMandatoryContent.unitRecruitment.Add(CreateZoneContentItem(IncludeListIds.RandomHiresHighTier, count: 2));
            _highNeutralMandatoryContent.unitRecruitment.Add(CreateZoneContentItem(IncludeListIds.RandomHiresAllTier));
            // Unit banks — biome-restricted + no-restriction × 2
            _highNeutralMandatoryContent.resourceBanks.Add(CreateZoneContentItem(IncludeListIds.GuardedUnitBanksBiomeRestricted));
            _highNeutralMandatoryContent.resourceBanks.Add(CreateZoneContentItem(IncludeListIds.GuardedUnitBanksNoBiome, count: 2));
            // Guarded resource banks — tier 2 + tier 3
            _highNeutralMandatoryContent.resourceBanks.Add(CreateZoneContentItem(IncludeListIds.ResourceBanksTier2));
            _highNeutralMandatoryContent.resourceBanks.Add(CreateZoneContentItem(IncludeListIds.GuardedBanksTier3));
            // Loot — mythic scrolls × 2, legendary × 2, epic, pandoras + high-tier army × 2
            _highNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(IncludeListIds.MythicScrollBoxPickup, count: 2));
            _highNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.RandomItemLegendary));
            _highNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.RandomItemLegendary));
            _highNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.RandomItemEpic));
            _highNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.PandoraBox));
            _highNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.PandoraBox));
            _highNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.PandoraBox));
            _highNeutralMandatoryContent.treasures.Add(CreateZoneContentItem(IncludeListIds.PandoraBoxArmyHighTier, count: 2));
            // Mines — gold-heavy with full rare set
            _highNeutralMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineGold, count: 3));
            _highNeutralMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineCrystals));
            _highNeutralMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineMercury));
            _highNeutralMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineGemstones));
            _highNeutralMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.AlchemyLab, count: 2));
        }

        private void InitializeDefaultHubZoneContents()
        {
            // Hub zones are connector/transit zones; give them medium-quality defaults
            // as a sensible starting point (user can customize from here)
            _hubZoneMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineGold));
            _hubZoneMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineCrystals));
            _hubZoneMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineMercury));
            _hubZoneMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.MineGemstones));
            _hubZoneMandatoryContent.mines.Add(CreateZoneContentItem(ContentIds.AlchemyLab));
            _hubZoneMandatoryContent.utilityStructures.Add(CreateZoneContentItem(ContentIds.Watchtower));
            _hubZoneMandatoryContent.utilityStructures.Add(CreateZoneContentItem(IncludeListIds.VisionBuildingsTier1));
            _hubZoneMandatoryContent.unitRecruitment.Add(CreateZoneContentItem(IncludeListIds.RandomHiresLowTier));
            _hubZoneMandatoryContent.unitRecruitment.Add(CreateZoneContentItem(IncludeListIds.RandomHiresHighTier));
            _hubZoneMandatoryContent.resourceBanks.Add(CreateZoneContentItem(IncludeListIds.ResourceBanksTier2));
            _hubZoneMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.HeroStatsAndSkillsTier1));
            _hubZoneMandatoryContent.heroImprovementStructures.Add(CreateZoneContentItem(IncludeListIds.MagicBuildingsTier1));
            _hubZoneMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.RandomItemEpic));
            _hubZoneMandatoryContent.treasures.Add(CreateZoneContentItem(ContentIds.PandoraBox));
        }

        // Registered content pick-lists, so their displayed names can be re-localized on language change.
        private readonly List<(ComboBox Combo, ComboBox? Sticky, List<SidMapping> Group)> _contentMenus = [];

        private void PopulateZoneContentMenu(ComboBox comboBox, ComboBox? comboBoxSticky, List<SidMapping> contentGroup)
        {
            _contentMenus.Add((comboBox, comboBoxSticky, contentGroup));
            SetContentMenuItems(comboBox, comboBoxSticky, contentGroup);
            if (comboBoxSticky != null)
            {
                comboBox.SelectionChanged       += (_, _) => comboBoxSticky.SelectedIndex = comboBox.SelectedIndex;
                comboBoxSticky.SelectionChanged += (_, _) => comboBox.SelectedIndex       = comboBoxSticky.SelectedIndex;
            }
        }

        /// <summary>(Re)fills a content pick-list with current-language names, preserving the selection.</summary>
        private void SetContentMenuItems(ComboBox comboBox, ComboBox? sticky, List<SidMapping> group)
        {
            bool en = L.CurrentLanguage == Services.Localization.AppLanguage.En;
            var names = group.Select(sm => OldenEraTemplateEditor.Services.ContentManagement.ContentNamesEn.Of(sm, en)).ToList();
            int sel = comboBox.SelectedIndex;
            comboBox.ItemsSource = names;
            comboBox.SelectedIndex = sel >= 0 && sel < names.Count ? sel : (names.Count > 0 ? 0 : -1);
            if (sticky != null)
            {
                int ss = sticky.SelectedIndex;
                sticky.ItemsSource = names;
                sticky.SelectedIndex = ss >= 0 && ss < names.Count ? ss : (names.Count > 0 ? 0 : -1);
            }
        }

        /// <summary>Re-localizes all registered content pick-lists (called on language change).</summary>
        private void RefreshContentMenuLanguage()
        {
            foreach (var (combo, sticky, group) in _contentMenus)
                SetContentMenuItems(combo, sticky, group);
        }

        private void InitializeZoneContentPresets()
        {
            /* Populate the Mines dropdown menu */
            PopulateZoneContentMenu(CmbZoneContentPreset, CmbZoneContentPresetSticky, ContentItemGroup.Mines);
            /* Populate the Treasures dropdown menu */
            PopulateZoneContentMenu(CmbTreasureContentPreset, CmbTreasureContentPresetSticky, ContentItemGroup.Treasures);
            /* Populate the Unit Recruitment dropdown menu */
            PopulateZoneContentMenu(CmbUnitRecruitmentContentPreset, CmbUnitRecruitmentContentPresetSticky, ContentItemGroup.UnitRecruitment);
             /* Populate the Resource Banks dropdown menu */
            PopulateZoneContentMenu(CmbResourceBankContentPreset, CmbResourceBankContentPresetSticky, ContentItemGroup.ResourceBanks);
            /* Populate the Utility Structures dropdown menu */
            PopulateZoneContentMenu(CmbUtilityStructureContentPreset, CmbUtilityStructureContentPresetSticky, ContentItemGroup.UtilityStructures);
            /* Populate the Hero Improvement Structures dropdown menu */
            PopulateZoneContentMenu(CmbHeroImprovementContentPreset, CmbHeroImprovementContentPresetSticky, ContentItemGroup.HeroImprovementStructures);
            /* Populate Low Neutral dropdowns */
            PopulateZoneContentMenu(CmbLowNeutralMineContentPreset,               null, ContentItemGroup.Mines);
            PopulateZoneContentMenu(CmbLowNeutralTreasureContentPreset,           null, ContentItemGroup.Treasures);
            PopulateZoneContentMenu(CmbLowNeutralUnitRecruitmentContentPreset,    null, ContentItemGroup.UnitRecruitment);
            PopulateZoneContentMenu(CmbLowNeutralResourceBankContentPreset,       null, ContentItemGroup.ResourceBanks);
            PopulateZoneContentMenu(CmbLowNeutralUtilityStructureContentPreset,   null, ContentItemGroup.UtilityStructures);
            PopulateZoneContentMenu(CmbLowNeutralHeroImprovementContentPreset,    null, ContentItemGroup.HeroImprovementStructures);
            /* Populate Medium Neutral dropdowns */
            PopulateZoneContentMenu(CmbMediumNeutralMineContentPreset,            null, ContentItemGroup.Mines);
            PopulateZoneContentMenu(CmbMediumNeutralTreasureContentPreset,        null, ContentItemGroup.Treasures);
            PopulateZoneContentMenu(CmbMediumNeutralUnitRecruitmentContentPreset, null, ContentItemGroup.UnitRecruitment);
            PopulateZoneContentMenu(CmbMediumNeutralResourceBankContentPreset,    null, ContentItemGroup.ResourceBanks);
            PopulateZoneContentMenu(CmbMediumNeutralUtilityStructureContentPreset,null, ContentItemGroup.UtilityStructures);
            PopulateZoneContentMenu(CmbMediumNeutralHeroImprovementContentPreset, null, ContentItemGroup.HeroImprovementStructures);
            /* Populate High Neutral dropdowns */
            PopulateZoneContentMenu(CmbHighNeutralMineContentPreset,              null, ContentItemGroup.Mines);
            PopulateZoneContentMenu(CmbHighNeutralTreasureContentPreset,          null, ContentItemGroup.Treasures);
            PopulateZoneContentMenu(CmbHighNeutralUnitRecruitmentContentPreset,   null, ContentItemGroup.UnitRecruitment);
            PopulateZoneContentMenu(CmbHighNeutralResourceBankContentPreset,      null, ContentItemGroup.ResourceBanks);
            PopulateZoneContentMenu(CmbHighNeutralUtilityStructureContentPreset,  null, ContentItemGroup.UtilityStructures);
            PopulateZoneContentMenu(CmbHighNeutralHeroImprovementContentPreset,   null, ContentItemGroup.HeroImprovementStructures);
            /* Populate Hub Zone dropdowns */
            PopulateZoneContentMenu(CmbHubZoneMineContentPreset,                  null, ContentItemGroup.Mines);
            PopulateZoneContentMenu(CmbHubZoneTreasureContentPreset,              null, ContentItemGroup.Treasures);
            PopulateZoneContentMenu(CmbHubZoneUnitRecruitmentContentPreset,       null, ContentItemGroup.UnitRecruitment);
            PopulateZoneContentMenu(CmbHubZoneResourceBankContentPreset,          null, ContentItemGroup.ResourceBanks);
            PopulateZoneContentMenu(CmbHubZoneUtilityStructureContentPreset,      null, ContentItemGroup.UtilityStructures);
            PopulateZoneContentMenu(CmbHubZoneHeroImprovementContentPreset,       null, ContentItemGroup.HeroImprovementStructures);
        }


        // Formats a Version as "vMajor.Minor" or "vMajor.Minor.Build" when build > 0.
        private static string FormatVersion(Version v)
            => v.Build > 0 ? $"v{v.Major}.{v.Minor}.{v.Build}" : $"v{v.Major}.{v.Minor}";


        private void MarkDirty()
        {
            if (!IsInitialized || _refreshingLists || _applyingSettings) return;
            var document = ActiveSettingsDocument;
            document.IsDirty = true;
            document.TemplateOutdated = _generatedTemplate is not null;
            UpdateOutdatedWarning();
            UpdateTitle();
        }

        private void MarkDirtyNameOnly()
        {
            if (!IsInitialized || _applyingSettings) return;
            _advancedDocument.IsDirty = true;
            string name = TxtTemplateName.Text.Trim();
            if (_generatedForAdvancedSettings && !_advancedDocument.TemplateOutdated && _lastQuickSettings is null)
                RenameGeneratedTemplate(name);
            else if (_generatedForAdvancedSettings && _lastQuickSettings is not null)
                _advancedDocument.TemplateOutdated = true;
            UpdateOutdatedWarning();
            UpdateTitle();
        }

        private void UpdateOutdatedWarning()
        {
            if (TxtOutdatedWarning == null) return;
            bool hasAdvancedResult = _generatedForAdvancedSettings && !_advancedDocument.TemplateOutdated;
            bool hasSimpleResult = _lastQuickSettings is not null && !_simpleDocument.TemplateOutdated;
            TxtOutdatedWarning.Visibility = _generatedTemplate is not null && !hasAdvancedResult ? Visibility.Visible : Visibility.Collapsed;
            TxtOutdatedWarning.SetResourceReference(TextBlock.TextProperty,
                _advancedDocument.TemplateOutdated ? "S.M.113" : "S.Settings.PreviewFromSimple");
            if (BtnSaveGenerated != null)
                BtnSaveGenerated.IsEnabled = hasAdvancedResult;
            if (BtnSimpleSave != null) BtnSimpleSave.IsEnabled = hasSimpleResult;
            if (BtnSimpleSaveToGame != null) BtnSimpleSaveToGame.IsEnabled = hasSimpleResult;
            if (BtnSimpleOpenAdvanced != null) BtnSimpleOpenAdvanced.IsEnabled = hasSimpleResult;
            if (_simpleDocument.TemplateOutdated && _lastQuickSettings is not null && TxtSimpleSummary != null)
            {
                TxtSimpleSummary.Text = L.Get("S.M.113");
                QuickMetrics.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateTitle()
        {
            var document = ActiveSettingsDocument;
            string file = document.Path is { } path
                ? System.IO.Path.GetFileName(path)
                : L.Get("S.CB.Untitled");
            string fileLabel = document.IsDirty ? $"{file}*" : file;
            // Taskbar / OS window title keeps the full brand + version + file.
            Title = $"{_baseTitle}  —  {fileLabel}";
            // In-app header shows only the current file (brand & version are separate elements).
            if (IsInitialized) TxtWindowTitle.Text = fileLabel;
        }

        private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
                ToggleMaximize();
            else if (e.ClickCount == 1)
                DragMove();
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState.Minimized;

        private void BtnMaximize_Click(object sender, RoutedEventArgs e) =>
            ToggleMaximize();

        private void ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (BtnMaximize == null) return;
            if (WindowState == WindowState.Maximized)
            {
                BtnMaximize.Content = "🗗";
                BtnMaximize.ToolTip = L.Get("S.CB.Restore");
            }
            else
            {
                BtnMaximize.Content = "🗖";
                BtnMaximize.ToolTip = L.Get("S.CB.Maximize");
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) =>
            Close();

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!_settingsCloseApproved)
            {
                e.Cancel = true;
                if (!_shutdownInProgress)
                {
                    _shutdownInProgress = true;
                    Dispatcher.BeginInvoke(new Action(async () =>
                    {
                        try
                        {
                            if (await RequestShutdownApprovalAsync() is not { } approval) return;
                            CommitShutdownApproval(approval);
                            Close();
                        }
                        finally { _shutdownInProgress = false; }
                    }));
                }
            }
            base.OnClosing(e);
        }

        // Keep value labels in sync with slider positions.
        private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsInitialized) return;

            UpdateValueLabels();
            UpdatePlayerCastleFactionVisibility();
            UpdateAdvancedZoneSettingsVisibility();
            MarkDirty();
            Validate();
        }

        // ── Free numeric entry for hero-count fields ──────────────────────────────
        // The editable TextBoxes feed their value into the backing slider (the single
        // source of truth read everywhere else). The slider's ValueChanged then
        // normalises the TextBox text. Commit on Enter or focus loss.
        private void HeroBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                CommitHeroBox(sender as System.Windows.Controls.TextBox);
                e.Handled = true;
            }
        }

        private void HeroBox_LostFocus(object sender, RoutedEventArgs e)
            => CommitHeroBox(sender as System.Windows.Controls.TextBox);

        // Stepper (−/+) buttons. Tag is "+SldHeroMin" / "-SldHeroMin" etc.
        private void HeroStep_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized || ChkSingleHeroMode.IsChecked == true) return;
            if (sender is not System.Windows.Controls.Button { Tag: string tag } || tag.Length < 2) return;
            int dir = tag[0] == '+' ? 1 : -1;
            if (FindName(tag[1..]) is not System.Windows.Controls.Slider slider) return;
            slider.Value = System.Math.Clamp(slider.Value + dir, slider.Minimum, slider.Maximum);
        }

        private void CommitHeroBox(System.Windows.Controls.TextBox? box)
        {
            if (box is null || !IsInitialized) return;
            var slider = box.Name switch
            {
                nameof(TxtHeroMin)       => SldHeroMin,
                nameof(TxtHeroMax)       => SldHeroMax,
                nameof(TxtHeroIncrement) => SldHeroIncrement,
                _                        => null,
            };
            if (slider is null) return;

            if (int.TryParse(box.Text.Trim(), out int value))
                slider.Value = System.Math.Clamp(value, (int)slider.Minimum, (int)slider.Maximum);

            // Re-sync the text to the (possibly clamped / corrected) slider value.
            box.Text = ((int)slider.Value).ToString();
        }

        private void UpdateValueLabels()
        {
            TxtPlayers.Text = ((int)SldPlayers.Value).ToString();
            TxtHeroMin.Text = ((int)SldHeroMin.Value).ToString();
            TxtHeroMax.Text = ((int)SldHeroMax.Value).ToString();
            TxtHeroIncrement.Text = ((int)SldHeroIncrement.Value).ToString();
            TxtNeutral.Text = ((int)SldNeutral.Value).ToString();
            TxtPlayerCastles.Text = ((int)SldPlayerCastles.Value).ToString();
            TxtNeutralCastles.Text = ((int)SldNeutralCastles.Value).ToString();
            TxtResourceDensity.Text = $"{(int)SldResourceDensity.Value}%";
            TxtStructureDensity.Text = $"{(int)SldStructureDensity.Value}%";
            TxtNeutralStackStrength.Text = $"{(int)SldNeutralStackStrength.Value}%";
            TxtBorderGuardStrength.Text = $"{(int)SldBorderGuardStrength.Value}%";
            TxtFactionLawsExp.Text = $"{(int)SldFactionLawsExp.Value}%";
            TxtAstrologyExp.Text = $"{(int)SldAstrologyExp.Value}%";
            TxtNeutralLowNoCastle.Text = ((int)SldNeutralLowNoCastle.Value).ToString();
            TxtNeutralLowCastle.Text = ((int)SldNeutralLowCastle.Value).ToString();
            TxtNeutralMediumNoCastle.Text = ((int)SldNeutralMediumNoCastle.Value).ToString();
            TxtNeutralMediumCastle.Text = ((int)SldNeutralMediumCastle.Value).ToString();
            TxtNeutralHighNoCastle.Text = ((int)SldNeutralHighNoCastle.Value).ToString();
            TxtNeutralHighCastle.Text = ((int)SldNeutralHighCastle.Value).ToString();
            TxtMinNeutralBetweenPlayers.Text = ((int)SldMinNeutralBetweenPlayers.Value).ToString();
            TxtPlayerZoneSize.Text = $"{SldPlayerZoneSize.Value:F2}x";
            TxtNeutralZoneSize.Text = $"{SldNeutralZoneSize.Value:F2}x";
            TxtHubZoneSize.Text = $"{SldHubZoneSize.Value:F2}x";
            TxtHubCastles.Text = ((int)SldHubCastles.Value).ToString();
            TxtGuardRandomization.Text = $"{(int)SldGuardRandomization.Value}%";
            TxtLostStartCityDay.Text = ((int)SldLostStartCityDay.Value).ToString();
            TxtCityHoldDays.Text = ((int)SldCityHoldDays.Value).ToString();
            TxtGladiatorDelay.Text = ((int)SldGladiatorDelay.Value).ToString();
            TxtGladiatorCountDay.Text = ((int)SldGladiatorCountDay.Value).ToString();
            TxtTournamentPointsToWin.Text = ((int)SldTournamentPointsToWin.Value).ToString();
            TxtTournamentFirstTournamentDay.Text = ((int)SldTournamentFirstTournamentDay.Value).ToString();
            TxtTournamentInterval.Text = ((int)SldTournamentInterval.Value).ToString();
            TxtDiplomacy.Text = $"{SldDiplomacy.Value / 100.0:F2}";
            TxtTerrainRoughness.Text = $"{(int)SldTerrainRoughness.Value}%";
            TxtLakeAmount.Text = $"{(int)SldLakeAmount.Value}%";
        }

        private record ValidationMessage(string Text, System.Windows.Media.Brush Foreground);

        private void SetValidationMessages(IEnumerable<ValidationMessage> messages)
        {
            var list = messages.ToList();
            LstValidation.ItemsSource = list;
            PnlValidation.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SetValidationError(string text)
        {
            SetValidationMessages([new ValidationMessage(text, (System.Windows.Media.Brush)FindResource("BrushError"))]);
        }

        private bool Validate()
        {
            if (_bonuses.Any(b => !b.HasValidParameters()))
            {
                SetValidationError(L.Get("S.Bonus.InvalidNumber"));
                BtnPreview.IsEnabled = false;
                return false;
            }
            int heroMin = (int)SldHeroMin.Value;
            int heroMax = (int)SldHeroMax.Value;
            int players = (int)SldPlayers.Value;
            int neutral = TotalNeutralZonesFromUi();

            if (ChkSingleHeroMode.IsChecked != true && heroMin > heroMax)
            {
                SetValidationError(L.Get("S.CB.V.HeroMinMax"));
                BtnPreview.IsEnabled = false;
                return false;
            }

            int maxZones = _advancedZoneSettings ? AdvancedModeMaxZones : SimpleModeMaxZones;
            if (players + neutral > maxZones)
            {
                SetValidationError(L.Get("S.CB.V.MaxZones", maxZones));
                BtnPreview.IsEnabled = false;
                return false;
            }

            if (string.IsNullOrWhiteSpace(TxtTemplateName.Text))
            {
                SetValidationError(L.Get("S.CB.V.NameEmpty"));
                BtnPreview.IsEnabled = false;
                return false;
            }

            var warnBrush = (System.Windows.Media.Brush)FindResource("BrushWarnText");
            var warnings = new System.Collections.Generic.List<ValidationMessage>();

            if (TxtTemplateName.Text.Trim().Equals(L.Get("S.M.014"), StringComparison.OrdinalIgnoreCase))
                warnings.Add(new ValidationMessage(L.Get("S.CB.V.DefaultName"), warnBrush));

            // Use the generator's owned-town arithmetic before starting generation.
            int heroIncrement = (int)SldHeroIncrement.Value;
            if (ChkSingleHeroMode.IsChecked != true)
            {
                int towns = TemplateGenerator.StartingTownCount(ChkPlayerStartsWithCastles.IsChecked == true, (int)SldPlayerCastles.Value);
                long grant = TemplateGenerator.StartingTownGrant(towns, heroIncrement);
                if (_advancedProfileOptions.UsesVersionedRules && grant > heroMin)
                {
                    SetValidationError(L.Get("S.Repair.HeroCapacity", towns, heroIncrement, grant, heroMin));
                    BtnPreview.IsEnabled = false;
                    return false;
                }
                if (heroIncrement > heroMin)
                    warnings.Add(new ValidationMessage(L.Get("S.CB.V.HeroIncrementHigh", heroMin, heroIncrement), warnBrush));
                if (heroMax > 10)
                    warnings.Add(new ValidationMessage(L.Get("S.Repair.ExtendedHeroes", heroMax), warnBrush));
            }

            // Experimental single-player: no official RMG template ships with one spawn, so warn that the
            // resulting map must be tested in-game (it may or may not launch as a no-AI solo scenario).
            if (players <= 1)
                warnings.Add(new ValidationMessage(L.Get("S.Solo.ExpWarn"), warnBrush));

            int selectedMapSize = SelectedMapSize();
            int totalZones = players + neutral;
            var selectedTopology = CmbTopology.SelectedIndex >= 0 ? TopologyOptions[CmbTopology.SelectedIndex].Topology : MapTopology.Default;
            // Hub layout has an extra central zone that also occupies map area.
            bool tournament = CmbVictory.SelectedIndex == Array.IndexOf(KnownValues.VictoryConditionIds, "win_condition_6");
            int totalZonesIncludingHub = totalZones + (selectedTopology == MapTopology.HubAndSpoke ? (tournament ? 2 : 1) : 0);
            if (_advancedProfileOptions.UsesRoutePlanning)
            {
                var inputs = new GeneratorSettings
                {
                    PlayerCount = players, Topology = selectedTopology, ProfileOptions = _advancedProfileOptions,
                    NoDirectPlayerConnections = ChkNoDirectPlayerConn.IsChecked == true,
                    MinNeutralZonesBetweenPlayers = _advancedZoneSettings ? (int)SldMinNeutralBetweenPlayers.Value : 0,
                    ZoneCfg = new() { NeutralZoneCount = neutral },
                    TournamentRules = new() { Enabled = tournament },
                    GameEndConditions = new() { CityHold = ChkCityHold.IsChecked == true }
                };
                try
                {
                    var plan = Services.Generation.AlliancePlan.Resolve(players, _advancedProfileOptions.Alliances, _advancedProfileOptions.TemplateSeed);
                    Services.Generation.RoutePlan.Prepare(inputs, plan, tournament);
                    int effective = Services.Generation.RoutePlan.TeamZoneCount(inputs, plan,
                        players + inputs.ZoneCfg.NeutralZoneCount + Services.Generation.RoutePlan.HubCount(inputs));
                    if (effective > AdvancedModeMaxZones)
                    {
                        SetValidationError(L.Get("S.CB.V.MaxZones", AdvancedModeMaxZones));
                        BtnPreview.IsEnabled = false;
                        return false;
                    }
                    if (effective > totalZonesIncludingHub)
                        warnings.Add(new ValidationMessage(L.Get("S.Plan.ExtraZones", effective), warnBrush));
                    totalZonesIncludingHub = effective;
                }
                catch (ArgumentException ex)
                {
                    SetValidationError(ex.Message);
                    BtnPreview.IsEnabled = false;
                    return false;
                }
            }
            if (totalZonesIncludingHub > 0 && (selectedMapSize * selectedMapSize) / totalZonesIncludingHub < 1024)
                warnings.Add(new ValidationMessage(L.Get("S.CB.V.ZoneTooSmall"), warnBrush));

            if (selectedMapSize > KnownValues.MaxOfficialMapSize)
                warnings.Add(new ValidationMessage(L.Get("S.CB.V.ExpSize"), warnBrush));

            if (totalZones > 10)
            {
                int playerCastles = (int)SldPlayerCastles.Value;
                int neutralCastles = (int)SldNeutralCastles.Value;
                if (playerCastles > 1 || neutralCastles > 1)
                    warnings.Add(new ValidationMessage(L.Get("S.CB.V.ManyCastles"), warnBrush));
            }

            int minNeutralBetweenPlayers = (int)SldMinNeutralBetweenPlayers.Value;
            if (minNeutralBetweenPlayers > 0 && !_advancedProfileOptions.UsesRoutePlanning)
            {
                var separationSettings = new GeneratorSettings
                {
                    PlayerCount = players,
                    Topology = selectedTopology,
                    RandomPortals = ChkRandomPortals.IsChecked == true,
                    MinNeutralZonesBetweenPlayers = minNeutralBetweenPlayers
                };

                if (!TemplateGenerator.CanHonorNeutralSeparation(separationSettings, neutral))
                        warnings.Add(new ValidationMessage(L.Get("S.CB.V.MinSepIgnored"), warnBrush));
            }

            bool cityHoldActive = ChkCityHold.IsChecked == true;
            if (cityHoldActive && !_advancedProfileOptions.UsesRoutePlanning)
            {
                if (selectedTopology != MapTopology.HubAndSpoke && neutral == 0)
                {
                    SetValidationError(L.Get("S.CB.V.CityHoldNeedNeutral"));
                    BtnPreview.IsEnabled = false;
                    return false;
                }
            }

            if (!_advancedProfileOptions.UsesRoutePlanning && ChkNoDirectPlayerConn.IsChecked == true && neutral == 0 && selectedTopology != MapTopology.HubAndSpoke)
            {
                SetValidationError(L.Get("S.CB.V.NeutralOnlyNeed"));
                BtnPreview.IsEnabled = false;
                return false;
            }

            string selectedVictoryCondition = CmbVictory.SelectedIndex >= 0 && CmbVictory.SelectedIndex < KnownValues.VictoryConditionIds.Length
                ? KnownValues.VictoryConditionIds[CmbVictory.SelectedIndex]
                : "win_condition_1";
            if (selectedVictoryCondition == "win_condition_6" && players != 2)
            {
                SetValidationError(L.Get("S.CB.V.Tournament2"));
                BtnPreview.IsEnabled = false;
                return false;
            }

            if (selectedVictoryCondition == "win_condition_6")
            {
                // Each neutral zone tier must be divisible by 2 so both players get an identical cluster.
                var oddTiers = new System.Collections.Generic.List<string>();
                if ((int)SldNeutralLowNoCastle.Value    % 2 != 0) oddTiers.Add(L.Get("S.CB.Tier.WeakNo"));
                if ((int)SldNeutralLowCastle.Value      % 2 != 0) oddTiers.Add(L.Get("S.CB.Tier.WeakYes"));
                if ((int)SldNeutralMediumNoCastle.Value % 2 != 0) oddTiers.Add(L.Get("S.CB.Tier.MedNo"));
                if ((int)SldNeutralMediumCastle.Value   % 2 != 0) oddTiers.Add(L.Get("S.CB.Tier.MedYes"));
                if ((int)SldNeutralHighNoCastle.Value   % 2 != 0) oddTiers.Add(L.Get("S.CB.Tier.StrongNo"));
                if ((int)SldNeutralHighCastle.Value     % 2 != 0) oddTiers.Add(L.Get("S.CB.Tier.StrongYes"));
                if (oddTiers.Count > 0)
                {
                    SetValidationError(L.Get("S.CB.V.TournamentEven", string.Join(", ", oddTiers)));
                    BtnPreview.IsEnabled = false;
                    return false;
                }
            }

            if ((int)SldBorderGuardStrength.Value > 100)
                warnings.Add(new ValidationMessage(L.Get("S.CB.V.GuardHigh"), warnBrush));

            SetValidationMessages(warnings);

            BtnPreview.IsEnabled = true;
            return true;
        }

        private int TotalNeutralZonesFromUi()
        {
            return (int)SldNeutralLowNoCastle.Value
                + (int)SldNeutralLowCastle.Value
                + (int)SldNeutralMediumNoCastle.Value
                + (int)SldNeutralMediumCastle.Value
                + (int)SldNeutralHighNoCastle.Value
                + (int)SldNeutralHighCastle.Value;
        }

        private int SelectedMapSize() =>
            CmbMapSize.SelectedItem is string sizeStr && int.TryParse(sizeStr.Split('x')[0], out int parsedSize)
                ? parsedSize
                : 160;

        private static string FormatMapSize(int size) =>
            KnownValues.IsExperimentalMapSize(size)
                ? $"{size}x{size} ({KnownValues.MapSizeLabel(size)}) {L.Get("S.MapExp")}"
                : $"{size}x{size} ({KnownValues.MapSizeLabel(size)})";

        private static double GuardRandomizationPercent(double guardRandomization)
        {
            if (double.IsNaN(guardRandomization) || double.IsInfinity(guardRandomization))
                return 5.0;

            return Math.Clamp(guardRandomization * 100.0, 0.0, 50.0);
        }

        private void RefreshMapSizeOptions(int? requestedSize = null)
        {
            if (CmbMapSize == null) return;

            int selectedSize = requestedSize ?? SelectedMapSize();
            bool includeExperimental = ChkExperimentalMapSizes?.IsChecked == true;
            int[] sizes = includeExperimental ? KnownValues.AllMapSizes : KnownValues.MapSizes;

            if (!includeExperimental && KnownValues.IsExperimentalMapSize(selectedSize))
                selectedSize = KnownValues.MaxOfficialMapSize;
            else if (!sizes.Contains(selectedSize))
                selectedSize = KnownValues.MapSizes.Contains(selectedSize) ? selectedSize : 160;

            _isRefreshingMapSizes = true;
            try
            {
                CmbMapSize.ItemsSource = sizes.Select(FormatMapSize).ToList();
                CmbMapSize.SelectedItem = FormatMapSize(selectedSize);
                if (CmbMapSize.SelectedIndex < 0)
                    CmbMapSize.SelectedItem = FormatMapSize(160);
            }
            finally
            {
                _isRefreshingMapSizes = false;
            }

            UpdateExperimentalMapSizeWarningVisibility();
        }

        private void CmbTopology_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsInitialized) return;
            int idx = CmbTopology.SelectedIndex;
            if (idx >= 0 && idx < TopologyOptions.Length)
                TxtTopologyDesc.Text = L.Get(TopologyOptions[idx].Description);

            var topo = idx >= 0 && idx < TopologyOptions.Length ? TopologyOptions[idx].Topology : MapTopology.Default;
            if (!_advancedProfileOptions.UsesRoutePlanning && topo != MapTopology.Random && !_refreshingLists && !_applyingSettings)
                ChkNoDirectPlayerConn.IsChecked = false;
            UpdateIsolateDescVisibility();
            UpdateAdvancedZoneSettingsVisibility();
            PnlHubZoneSize.Visibility = topo == MapTopology.HubAndSpoke ? Visibility.Visible : Visibility.Collapsed;
            PnlHubCastles.Visibility  = topo == MapTopology.HubAndSpoke ? Visibility.Visible : Visibility.Collapsed;

            SyncMapViewFromTopology(idx);
            MarkDirty();
            Validate();
        }

        private bool _suppressTopologySync;

        /// <summary>"Вид карты" in the Template block mirrors the topology combo on the Zones tab.</summary>
        private void CmbMapView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsInitialized || _suppressTopologySync) return;
            int idx = CmbMapView.SelectedIndex;
            if (idx >= 0 && idx < CmbTopology.Items.Count && idx != CmbTopology.SelectedIndex)
            {
                _suppressTopologySync = true;
                CmbTopology.SelectedIndex = idx;   // drives CmbTopology_SelectionChanged (desc, panels, dirty)
                _suppressTopologySync = false;
            }
        }

        /// <summary>Keeps the "Вид карты" combo in sync when the topology changes on the Zones tab.</summary>
        private void SyncMapViewFromTopology(int idx)
        {
            if (_suppressTopologySync || CmbMapView == null) return;
            if (idx >= 0 && idx < CmbMapView.Items.Count && CmbMapView.SelectedIndex != idx)
            {
                _suppressTopologySync = true;
                CmbMapView.SelectedIndex = idx;
                _suppressTopologySync = false;
            }
        }

        /// <summary>"Нежелательные герои" jumps to the Bonuses &amp; Bans tab (hero-ban list).</summary>
        private void BtnUnwantedHeroes_Click(object sender, RoutedEventArgs e)
        {
            MainTabs.SelectedItem = TabBonusesBans;
        }

        private void HeroLighting_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            if (TxtHeroLightingDay != null)
                TxtHeroLightingDay.IsEnabled = ChkHeroLighting.IsChecked == true;
            MarkDirty();
        }

        private void HeroLightingDay_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            TxtHeroLightingDay.Text = HeroLightingDayValue().ToString();
            MarkDirty();
        }

        /// <summary>Parses the heroLightingDay box, clamped to 1..30 (default 1).</summary>
        private int HeroLightingDayValue() =>
            int.TryParse(TxtHeroLightingDay?.Text, out int d) ? Math.Clamp(d, 1, 30) : 1;

        private void BansOverrides_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsInitialized) return;
            MarkDirty();
        }

        private void BtnPickValueOverride_Click(object sender, RoutedEventArgs e)
        {
            // Collect SIDs already in the text box so the picker hides them
            var existing = TxtValueOverrides.Text
                .Split('\n')
                .Select(l => { var eq = l.IndexOf('='); return eq > 0 ? l[..eq].Trim() : ""; })
                .Where(s => s.Length > 0)
                .ToHashSet();

            var picker = new ValueOverridePickerWindow(existing) { Owner = this };
            if (picker.ShowDialog() == true && picker.ResultLines.Count > 0)
            {
                var current = TxtValueOverrides.Text.TrimEnd('\r', '\n');
                var appended = string.Join("\n", picker.ResultLines);
                TxtValueOverrides.Text = string.IsNullOrEmpty(current)
                    ? appended
                    : current + "\n" + appended;
                MarkDirty();
            }
        }

        // ── Ban list picker helpers ───────────────────────────────────────────────

        /// <summary>Builds a BanEntry from an artifact ID using the catalog, or a plain fallback entry.</summary>
        private static BanEntry ItemEntryFromId(string id)
        {
            var known = System.Array.Find(KnownValues.BannableItems, b => b.Id == id);
            if (known != null)
                return new BanEntry { Id = id, DisplayName = known.DisplayName, Category = known.Category };
            return new BanEntry { Id = id, DisplayName = KnownValues.SidToDisplayName(id), Category = "Misc" };
        }

        /// <summary>Builds a BanEntry from a spell ID using the catalog, or a plain fallback entry.</summary>
        private static BanEntry MagicEntryFromId(string id)
        {
            var known = System.Array.Find(KnownValues.KnownSpells, s => s.Id == id);
            if (known != null)
                return new BanEntry { Id = id, DisplayName = known.Name, Category = "Spell" };
            return new BanEntry { Id = id, DisplayName = KnownValues.SidToDisplayName(id), Category = "Spell" };
        }

        /// <summary>
        /// Builds a BanEntry from a hero ID. Prefers the live game catalog (real localized name +
        /// faction), then the built-in verified list, then a pattern-derived fallback.
        /// </summary>
        private static BanEntry HeroEntryFromId(string id)
        {
            if (Services.GameData.GameCatalogService.Instance.TryResolveHero(id, out var liveName, out var liveFaction, out var iconSid))
                return new BanEntry
                {
                    Id = id, DisplayName = liveName, Category = liveFaction,
                    Icon = Services.GameData.IconResolver.Resolve(iconSid),
                };
            var known = System.Array.Find(KnownValues.BannableHeroes, h => h.Id == id);
            if (known != null)
                return new BanEntry { Id = id, DisplayName = known.DisplayName, Category = known.Category };
            var (displayName, faction) = KnownValues.DescribeHeroSid(id);
            return new BanEntry { Id = id, DisplayName = displayName, Category = faction };
        }

        /// <summary>Reloads an ObservableCollection from a newline-separated string of IDs.</summary>
        private static void LoadBanList(System.Collections.ObjectModel.ObservableCollection<BanEntry> col,
                                        string raw, System.Func<string, BanEntry> factory)
        {
            col.Clear();
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (var id in raw.Split('\n'))
            {
                var trimmed = id.Trim();
                if (trimmed.Length == 0) continue;
                col.Add(factory(trimmed));
            }
        }

        private bool _openingArtifactPicker;

        internal static IReadOnlyDictionary<string, BanEntry> BuildArtifactBanEntries(Services.GameData.GameCatalog catalog)
        {
            var entries = KnownValues.BannableItems.ToDictionary(item => item.Id,
                item => new BanEntry { Id = item.Id, DisplayName = item.DisplayName, Category = item.Category }, StringComparer.Ordinal);
            foreach (var artifact in catalog.GetMapArtifacts())
            {
                entries.TryGetValue(artifact.Sid, out var existing);
                bool disabledInCurrentGame = catalog.Source?.Profile.Id == GenerationProfileOptions.CurrentProfile
                    && artifact.Sid is ("ambassadors_word_ambassadors_robe_artifact" or "ambassadors_word_ambassadors_sash_artifact"
                        or "ambassadors_word_diplomatic_gifts_artifact");
                entries[artifact.Sid] = new BanEntry
                {
                    Id = artifact.Sid,
                    DisplayName = existing?.DisplayName ?? KnownValues.SidToDisplayName(artifact.Sid),
                    GameNameRu = artifact.NameRu,
                    GameNameEn = artifact.NameEn,
                    Category = existing?.Category ?? "InstalledArtifacts",
                    AvailabilityResource = disabledInCurrentGame ? "S.Patch08210.ArtifactExcludedFromRandomMaps" : null,
                };
            }
            return entries;
        }

        private async void BtnAddBannedItem_Click(object sender, RoutedEventArgs e)
        {
            if (_openingArtifactPicker) return;
            _openingArtifactPicker = true;
            try
            {
                var catalog = await Services.GameData.GameCatalogService.Instance.GetCatalogAsync();
                if (!IsLoaded) return;
                var entries = BuildArtifactBanEntries(catalog);
                var picker = new ItemPickerWindow(entries.Values, _bannedItems.Select(b => b.Id), "S.CB.BanItems") { Owner = this };
                if (picker.ShowDialog() != true) return;
                foreach (var id in picker.SelectedIds)
                    if (!_bannedItems.Any(e => e.Id == id))
                        _bannedItems.Add(entries.TryGetValue(id, out var entry) ? entry : ItemEntryFromId(id));
                MarkDirty();
            }
            finally { _openingArtifactPicker = false; }
        }

        private void BtnAddBannedMagic_Click(object sender, RoutedEventArgs e)
        {
            var picker = new SpellPickerWindow(_bannedMagics.Select(b => b.Id), showMakeFree: false) { Owner = this };
            if (picker.ShowDialog() == true)
            {
                foreach (var id in picker.SelectedIds)
                    if (!_bannedMagics.Any(e => e.Id == id))
                        _bannedMagics.Add(MagicEntryFromId(id));
                MarkDirty();
            }
        }

        private void RemoveBannedItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string id })
            {
                var entry = _bannedItems.FirstOrDefault(b => b.Id == id);
                if (entry != null) { _bannedItems.Remove(entry); MarkDirty(); }
            }
        }

        private void RemoveBannedMagic_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string id })
            {
                var entry = _bannedMagics.FirstOrDefault(b => b.Id == id);
                if (entry != null) { _bannedMagics.Remove(entry); MarkDirty(); }
            }
        }

        private async void BtnAddBannedHero_Click(object sender, RoutedEventArgs e)
        {
            // Full roster with real localized names from the installed game ONLY if the user
            // opted into game assets; otherwise the built-in verified subset (out-of-the-box).
            var catalog = Services.GameData.AppSettings.Current.UseGameAssets
                ? await Services.GameData.GameCatalogService.Instance.GetCatalogAsync()
                : new Services.GameData.GameCatalog();
            IEnumerable<BanEntry> entries = catalog.Heroes.Count > 0
                ? catalog.Heroes.Select(h => new BanEntry
                  {
                      Id = h.Sid, DisplayName = h.Name, Category = h.Faction,
                      Icon = Services.GameData.IconResolver.Resolve(h.IconSid),
                  })
                : KnownValues.BannableHeroes.Select(h => new BanEntry { Id = h.Id, DisplayName = h.DisplayName, Category = h.Category });

            var picker = new ItemPickerWindow(entries, _bannedHeroes.Select(b => b.Id), "S.CB.BanHeroes") { Owner = this };
            if (picker.ShowDialog() == true)
            {
                foreach (var id in picker.SelectedIds)
                    if (!_bannedHeroes.Any(e => e.Id == id))
                        _bannedHeroes.Add(HeroEntryFromId(id));
                MarkDirty();
            }
        }

        private void RemoveBannedHero_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string id })
            {
                var entry = _bannedHeroes.FirstOrDefault(b => b.Id == id);
                if (entry != null) { _bannedHeroes.Remove(entry); MarkDirty(); }
            }
        }

        /// <summary>Opt-in toggle for reading installed-game assets (full hero roster + icons).</summary>
        private async void ChkUseGameAssets_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized || _suppressAssetToggle) return;

            if (ChkUseGameAssets.IsChecked == true)
            {
                var ok = MessageBox.Show(this,
                    L.Get("S.GA.DisclaimerMsg"),
                    L.Get("S.GA.DisclaimerTitle"),
                    MessageBoxButton.OKCancel, MessageBoxImage.Information);

                if (ok != MessageBoxResult.OK)
                {
                    _suppressAssetToggle = true;
                    ChkUseGameAssets.IsChecked = false;
                    _suppressAssetToggle = false;
                    return;
                }

                Services.GameData.AppSettings.Current.UseGameAssets = true;
                Services.GameData.AppSettings.Current.Save();

                await PrimeGameCatalogAsync();
                var catalog = await Services.GameData.GameCatalogService.Instance.GetCatalogAsync();
                if (catalog.Heroes.Count == 0)
                    MessageBox.Show(this,
                        L.Get("S.GA.NotFoundMsg"),
                        L.Get("S.GA.NotFoundTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                else
                    MessageBox.Show(this,
                        L.Get("S.GA.ConnectedMsg", catalog.Heroes.Count),
                        L.Get("S.GA.ConnectedTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                Services.GameData.AppSettings.Current.UseGameAssets = false;
                Services.GameData.AppSettings.Current.Save();
            }
        }

        /// <summary>Refreshes hero names after reading the installed catalog, including the offline fallback.</summary>
        private async Task PrimeGameCatalogAsync()
        {
            try
            {
                await Services.GameData.GameCatalogService.Instance.GetCatalogAsync();
                if (_bannedHeroes.Count > 0)
                    RefreshBannedHeroNames();
            }
            catch { /* catalog is best-effort */ }
        }

        /// <summary>Re-resolves every loaded hero-ban row through the (now warm) catalog.</summary>
        private void RefreshBannedHeroNames()
        {
            for (int i = 0; i < _bannedHeroes.Count; i++)
                _bannedHeroes[i] = HeroEntryFromId(_bannedHeroes[i].Id);
        }

        // ── Bonus list handlers ───────────────────────────────────────────────────

        private void BtnAddBonus_Click(object sender, RoutedEventArgs e)
        {
            var picker = new BonusPickerWindow(_bonuses) { Owner = this };
            if (picker.ShowDialog() == true)
            {
                foreach (var entry in picker.Results)
                    _bonuses.Add(entry);
                MarkDirty();
            }
        }

        private void RemoveBonus_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: BonusEntry entry })
            {
                _bonuses.Remove(entry);
                MarkDirty();
            }
        }

        private void LoadBonusList(string raw)
        {
            _bonuses.Clear();
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (var line in raw.Split('\n'))
            {
                var entry = BonusEntry.FromString(line.Trim());
                if (entry != null) _bonuses.Add(entry);
            }
        }

        private void CmbMapSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsInitialized || _isRefreshingMapSizes) return;
            UpdateExperimentalMapSizeWarningVisibility();
            MarkDirty();
            Validate();
        }

        private void ChkOption_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            UpdateIsolateDescVisibility();
            UpdatePlayerCastleFactionVisibility();
            UpdateWinConditionDetailVisibility();
            MarkDirty();
            Validate();
        }

        private void ChkRandomPortals_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            PnlMaxPortals.Visibility = ChkRandomPortals.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            MarkDirty();
            Validate();
        }

        /// <summary>Shared handler for the environment combo boxes (terrain, aggression, water).</summary>
        private void EnvironmentOption_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!IsInitialized) return;
            MarkDirty();
            Validate();
        }

        /// <summary>Builds the grouped preset menu (one submenu per mode group) attached to the Пресет button.</summary>
        private void BuildPresetMenu()
        {
            bool en = L.CurrentLanguage == Services.Localization.AppLanguage.En;
            var menu = new ContextMenu();
            foreach (var (key, presets) in new[] { ("S.Patch.CurrentPresets", PatchPresets.Current), ("S.Patch.TeamPresets", PatchPresets.Cooperative) })
            {
                var section = new MenuItem { Header = L.Get(key) };
                foreach (var preset in presets)
                {
                    var entry = new MenuItem { Header = en ? preset.NameEn : preset.NameRu, ToolTip = en ? preset.DescriptionEn : preset.DescriptionRu };
                    entry.Click += (_, _) => ApplyPresetSettings(PatchPresets.Clone(preset.Settings));
                    section.Items.Add(entry);
                }
                menu.Items.Add(section);
            }
            var legacy = new MenuItem { Header = L.Get("S.Patch.LegacyPresets") };
            foreach (var group in Presets.All.GroupBy(p => p.GroupKey))
            {
                var groupItem = new MenuItem { Header = L.Get(group.Key) };
                foreach (var preset in group)
                {
                    var item = new MenuItem { Header = preset.ShortNameLocalized(en), Tag = preset, ToolTip = preset.DescriptionLocalized(en) };
                    item.Click += PresetMenuItem_Click;
                    groupItem.Items.Add(item);
                }
                legacy.Items.Add(groupItem);
            }
            menu.Items.Add(legacy);
            BtnPreset.ContextMenu = menu;
        }

        private void BtnPreset_Click(object sender, RoutedEventArgs e)
        {
            if (BtnPreset.ContextMenu is { } m)
            {
                m.PlacementTarget = BtnPreset;
                m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                m.IsOpen = true;
            }
        }

        private void PresetMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: Presets.Preset preset })
                ApplyPresetSettings(preset.Settings);
        }

        /// <summary>Loads a built-in quick-start preset into the whole UI.</summary>
        private void ApplyPresetSettings(SettingsFile settings)
        {
            if (!IsInitialized || !ResolveUnsavedSettings(simple: false)) return;
            ReplaceSettings(settings, path: null, dirty: true);
            Validate();
        }

        private readonly Random _presetRng = new();
        private string? _lastRandomPreset;

        /// <summary>
        /// "🎲" — picks a random built-in preset whose player count matches the slider and applies it
        /// (size, name, heroes, view, etc. come from the preset). Repeated clicks cycle the matching pool
        /// without immediately repeating the last pick. A plain slider drag never triggers this.
        /// </summary>
        private void BtnRandomPreset_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            int players = (int)SldPlayers.Value;
            var matches = Presets.All.Where(p => p.Settings.PlayerCount == players).ToList();
            if (matches.Count == 0) matches = [.. Presets.All];
            if (matches.Count == 0) return;
            var pool = matches.Count > 1 && _lastRandomPreset != null
                ? matches.Where(p => p.Name != _lastRandomPreset).ToList()
                : matches;
            if (pool.Count == 0) pool = matches;
            var pick = pool[_presetRng.Next(pool.Count)];
            _lastRandomPreset = pick.Name;
            ApplyPresetSettings(pick.Settings);
        }

        private void SldMaxPortals_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsInitialized) return;
            LblMaxPortals.Text = ((int)SldMaxPortals.Value).ToString();
            MarkDirty();
        }

        private void WinConditionOption_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            UpdateWinConditionDetailVisibility();
            MarkDirty();
            Validate();
        }

        private void ChkSingleHeroMode_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            bool single = ChkSingleHeroMode.IsChecked == true;
            SldHeroMin.IsEnabled = !single;
            SldHeroMax.IsEnabled = !single;
            SldHeroIncrement.IsEnabled = !single;
            TxtHeroMin.IsEnabled = !single;
            TxtHeroMax.IsEnabled = !single;
            TxtHeroIncrement.IsEnabled = !single;
            if (single)
            {
                TxtHeroMin.Text = "1";
                TxtHeroMax.Text = "1";
                TxtHeroIncrement.Text = "1";
                ChkLostStartHero.IsChecked = true;
            }
            else
            {
                UpdateValueLabels();
                // Restore the checkbox to unchecked unless a win condition forces it
                ChkLostStartHero.IsChecked = false;
                UpdateWinConditionDetailVisibility();
            }
            MarkDirty();
            Validate();
        }
        private bool _advancedZoneSettings = false;

        private void BtnAdvancedZoneSettings_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            _advancedZoneSettings = ChkAdvancedZoneSettings.IsChecked == true;
            UpdateAdvancedZoneSettingsVisibility();
            UpdateValueLabels();
            MarkDirty();
            Validate();
        }

        private void ChkExperimentalMapSizes_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            RefreshMapSizeOptions();
            MarkDirty();
            Validate();
        }

        private int TotalAdvancedNeutralZonesFromSliders() =>
            (int)SldNeutralLowNoCastle.Value
            + (int)SldNeutralLowCastle.Value
            + (int)SldNeutralMediumNoCastle.Value
            + (int)SldNeutralMediumCastle.Value
            + (int)SldNeutralHighNoCastle.Value
            + (int)SldNeutralHighCastle.Value;

        private void UpdateAdvancedZoneSettingsVisibility()
        {
            if (PnlAdvancedNeutralZones == null) return;
            bool advanced = _advancedZoneSettings;
            // Neutral zone quality panels are always visible — advanced mode is always used for zone generation.
            PnlAdvancedNeutralZones.Visibility = Visibility.Visible;
            PnlSimpleNeutralCountLabel.Visibility = Visibility.Collapsed;
            SldNeutral.Visibility = Visibility.Collapsed;
            // Zone size / guard tuning remain gated by the Advanced settings checkbox.
            PnlAdvancedZoneSizes.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
            if (ChkAdvancedZoneSettings != null)
                ChkAdvancedZoneSettings.IsChecked = advanced;
        }

        private void CmbVictory_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsInitialized) return;

            int idx = CmbVictory.SelectedIndex;
            if (idx >= 0 && idx < KnownValues.VictoryConditionIds.Length)
                ApplyVictoryPreset(KnownValues.VictoryConditionIds[idx]);

            UpdateWinConditionDetailVisibility();
            MarkDirty();
            Validate();
        }

        private void ApplyVictoryPreset(string victoryCondition)
        {
            ChkLostStartCity.IsChecked = false;
            if (ChkSingleHeroMode.IsChecked != true) ChkLostStartHero.IsChecked = false;            ChkCityHold.IsChecked = false;
            ChkGladiatorArena.IsChecked = false;
            ChkTournament.IsChecked = false;

            SldLostStartCityDay.Value = 3;
            SldCityHoldDays.Value = 6;
            SldGladiatorDelay.Value = 30;
            SldGladiatorCountDay.Value = 3;

            SldTournamentPointsToWin.Value = 2;
            SldTournamentInterval.Value = 7;
            SldTournamentFirstTournamentDay.Value = 14;
            ChkTournamentSaveArmy.IsChecked = true;

            switch (victoryCondition)
            {
                case "win_condition_3":
                    ChkLostStartCity.IsChecked = true;
                    break;
                case "win_condition_4":
                    ChkLostStartHero.IsChecked = true;
                    ChkGladiatorArena.IsChecked = true;
                    break;
                case "win_condition_5":
                    ChkCityHold.IsChecked = true;
                    break;
                case "win_condition_6":
                    ChkLostStartHero.IsChecked = true;
                    ChkTournament.IsChecked = true;
                    SldGladiatorDelay.Value = 21;
                    SldGladiatorCountDay.Value = 8;
                    break;
            }
        }

        private void UpdateWinConditionDetailVisibility()
        {
            if (PnlLostStartCityDetails == null) return;

            string selectedVictoryCondition = CmbVictory.SelectedIndex >= 0 && CmbVictory.SelectedIndex < KnownValues.VictoryConditionIds.Length
                ? KnownValues.VictoryConditionIds[CmbVictory.SelectedIndex]
                : "win_condition_1";

            bool isTournament = selectedVictoryCondition == "win_condition_6";

            if (isTournament)
            {
                // Tournament is exclusive — force it on and disable all other conditions.
                ChkTournament.IsChecked = true;
                ChkLostStartCity.IsChecked = false;
                ChkCityHold.IsChecked = false;
                ChkGladiatorArena.IsChecked = false;
            }
            else
            {
                // Tournament is unavailable outside of the Tournament win condition.
                ChkTournament.IsChecked = false;
                if (selectedVictoryCondition == "win_condition_3")
                    ChkLostStartCity.IsChecked = true;
                if (selectedVictoryCondition == "win_condition_4")
                {
                    ChkLostStartHero.IsChecked = true;
                    ChkGladiatorArena.IsChecked = true;
                }
                if (selectedVictoryCondition == "win_condition_5")
                    ChkCityHold.IsChecked = true;
            }

            ChkLostStartCity.IsEnabled = !isTournament && selectedVictoryCondition != "win_condition_3";
            ChkLostStartHero.IsEnabled = ChkSingleHeroMode.IsChecked != true && selectedVictoryCondition != "win_condition_4";
            if (ChkSingleHeroMode.IsChecked == true) ChkLostStartHero.IsChecked = true;
            ChkCityHold.IsEnabled = !isTournament && selectedVictoryCondition != "win_condition_5";
            ChkGladiatorArena.IsEnabled = !isTournament && selectedVictoryCondition != "win_condition_4";
            ChkTournament.IsChecked = isTournament;
            ChkTournament.IsEnabled = isTournament;

            PnlLostStartCityDetails.Visibility = ChkLostStartCity.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PnlCityHoldDetails.Visibility = ChkCityHold.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PnlGladiatorDetails.Visibility = ChkGladiatorArena.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PnlTournamentDetails.Visibility = isTournament ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateExperimentalMapSizeWarningVisibility()
        {
            if (TxtExperimentalMapSizeWarning == null) return;
            bool includeExperimental = ChkExperimentalMapSizes?.IsChecked == true;
            TxtExperimentalMapSizeWarning.Visibility = includeExperimental ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdatePlayerCastleFactionVisibility()
        {
            if (PnlPlayerCastleFactionOption == null || SldPlayerCastles == null) return;
            bool hasExtraCastles = (int)SldPlayerCastles.Value > 1;
            PnlPlayerCastleFactionOption.Visibility = hasExtraCastles ? Visibility.Visible : Visibility.Collapsed;
            if (!hasExtraCastles)
            {
                ChkMatchPlayerCastleFactions.IsChecked = false;
                ChkPlayerStartsWithCastles.IsChecked = false;
            }
        }

        private void UpdateIsolateDescVisibility()
        {
            if (TxtIsolateDesc == null || ChkNoDirectPlayerConn == null) return;
            bool planned = _advancedProfileOptions.UsesRoutePlanning;
            int index = CmbTopology.SelectedIndex;
            bool random = index >= 0 && index < TopologyOptions.Length && TopologyOptions[index].Topology == MapTopology.Random;
            ChkNoDirectPlayerConn.Visibility = planned || random || ChkNoDirectPlayerConn.IsChecked == true
                ? Visibility.Visible : Visibility.Collapsed;
            ChkNoDirectPlayerConn.SetResourceReference(ContentControl.ContentProperty, planned ? "S.Seeds.NoDirect" : "S.M.046");
            TxtIsolateDesc.SetResourceReference(TextBlock.TextProperty, planned ? "S.Seeds.Separation" : "S.M.047");
            TxtIsolateDesc.Visibility = ChkNoDirectPlayerConn.IsChecked == true && ChkNoDirectPlayerConn.Visibility == Visibility.Visible
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void AddZoneContentItemFromName(ObservableCollection<ZoneContentItemUI> collection, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;

            SidMapping? mapping = GlobalContent.GetByName(name);
            if (mapping == null)
                return;
            
            collection.Add(CreateZoneContentItem(mapping));
            MarkDirty();
        }

        private void BtnAddMineContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;

            string name = CmbZoneContentPreset.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_playerZoneMandatoryContent.mines, name);
        }

        private void BtnAddTreasureContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;

            string name = CmbTreasureContentPreset.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_playerZoneMandatoryContent.treasures, name);
        }

        private void BtnAddUnitRecruitmentContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;

            string name = (FindName("CmbUnitRecruitmentContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_playerZoneMandatoryContent.unitRecruitment, name);
        }

        private void BtnAddResourceBankContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;

            string name = (FindName("CmbResourceBankContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty; 
            AddZoneContentItemFromName(_playerZoneMandatoryContent.resourceBanks, name);   
        }

        private void BtnAddUtilityStructureContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;

            string name = (FindName("CmbUtilityStructureContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_playerZoneMandatoryContent.utilityStructures, name);
        }

        private void BtnAddHeroImprovementContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;

            string name = (FindName("CmbHeroImprovementContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_playerZoneMandatoryContent.heroImprovementStructures, name);
        }

        private void BtnRemoveZoneContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;

            if (sender is not Button button || button.DataContext is not ZoneContentItemUI item)
                return;


            if(_playerZoneMandatoryContent.Remove(item))
                MarkDirty();
            else if (_lowNeutralMandatoryContent.Remove(item))
                MarkDirty();
            else if (_mediumNeutralMandatoryContent.Remove(item))
                MarkDirty();
            else if (_highNeutralMandatoryContent.Remove(item))
                MarkDirty();
            else if (_hubZoneMandatoryContent.Remove(item))
                MarkDirty();
        }

        private void BtnResetPlayerZoneContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;

            _playerZoneMandatoryContent.Clear();

            InitializeDefaultPlayerZoneContents();
            MarkDirty();
        }

        private void BtnResetLowNeutralContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            _lowNeutralMandatoryContent.Clear();
            InitializeDefaultLowNeutralContents();
            MarkDirty();
        }

        private void BtnResetMediumNeutralContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            _mediumNeutralMandatoryContent.Clear();
            InitializeDefaultMediumNeutralContents();
            MarkDirty();
        }

        private void BtnResetHighNeutralContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            _highNeutralMandatoryContent.Clear();
            InitializeDefaultHighNeutralContents();
            MarkDirty();
        }

        private void BtnResetHubZoneContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            _hubZoneMandatoryContent.Clear();
            InitializeDefaultHubZoneContents();
            MarkDirty();
        }

        // -- Low Neutral add handlers --
        private void BtnAddLowNeutralMineContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbLowNeutralMineContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_lowNeutralMandatoryContent.mines, name);
        }
        private void BtnAddLowNeutralTreasureContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbLowNeutralTreasureContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_lowNeutralMandatoryContent.treasures, name);
        }
        private void BtnAddLowNeutralUnitRecruitmentContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbLowNeutralUnitRecruitmentContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_lowNeutralMandatoryContent.unitRecruitment, name);
        }
        private void BtnAddLowNeutralResourceBankContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbLowNeutralResourceBankContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_lowNeutralMandatoryContent.resourceBanks, name);
        }
        private void BtnAddLowNeutralUtilityStructureContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbLowNeutralUtilityStructureContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_lowNeutralMandatoryContent.utilityStructures, name);
        }
        private void BtnAddLowNeutralHeroImprovementContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbLowNeutralHeroImprovementContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_lowNeutralMandatoryContent.heroImprovementStructures, name);
        }

        // -- Medium Neutral add handlers --
        private void BtnAddMediumNeutralMineContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbMediumNeutralMineContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_mediumNeutralMandatoryContent.mines, name);
        }
        private void BtnAddMediumNeutralTreasureContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbMediumNeutralTreasureContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_mediumNeutralMandatoryContent.treasures, name);
        }
        private void BtnAddMediumNeutralUnitRecruitmentContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbMediumNeutralUnitRecruitmentContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_mediumNeutralMandatoryContent.unitRecruitment, name);
        }
        private void BtnAddMediumNeutralResourceBankContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbMediumNeutralResourceBankContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_mediumNeutralMandatoryContent.resourceBanks, name);
        }
        private void BtnAddMediumNeutralUtilityStructureContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbMediumNeutralUtilityStructureContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_mediumNeutralMandatoryContent.utilityStructures, name);
        }
        private void BtnAddMediumNeutralHeroImprovementContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbMediumNeutralHeroImprovementContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_mediumNeutralMandatoryContent.heroImprovementStructures, name);
        }

        // -- High Neutral add handlers --
        private void BtnAddHighNeutralMineContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbHighNeutralMineContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_highNeutralMandatoryContent.mines, name);
        }
        private void BtnAddHighNeutralTreasureContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbHighNeutralTreasureContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_highNeutralMandatoryContent.treasures, name);
        }
        private void BtnAddHighNeutralUnitRecruitmentContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbHighNeutralUnitRecruitmentContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_highNeutralMandatoryContent.unitRecruitment, name);
        }
        private void BtnAddHighNeutralResourceBankContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbHighNeutralResourceBankContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_highNeutralMandatoryContent.resourceBanks, name);
        }
        private void BtnAddHighNeutralUtilityStructureContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbHighNeutralUtilityStructureContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_highNeutralMandatoryContent.utilityStructures, name);
        }
        private void BtnAddHighNeutralHeroImprovementContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbHighNeutralHeroImprovementContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_highNeutralMandatoryContent.heroImprovementStructures, name);
        }

        // -- Hub Zone add handlers --
        private void BtnAddHubZoneMineContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbHubZoneMineContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_hubZoneMandatoryContent.mines, name);
        }
        private void BtnAddHubZoneTreasureContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbHubZoneTreasureContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_hubZoneMandatoryContent.treasures, name);
        }
        private void BtnAddHubZoneUnitRecruitmentContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbHubZoneUnitRecruitmentContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_hubZoneMandatoryContent.unitRecruitment, name);
        }
        private void BtnAddHubZoneResourceBankContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbHubZoneResourceBankContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_hubZoneMandatoryContent.resourceBanks, name);
        }
        private void BtnAddHubZoneUtilityStructureContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbHubZoneUtilityStructureContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_hubZoneMandatoryContent.utilityStructures, name);
        }
        private void BtnAddHubZoneHeroImprovementContent_Click(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            string name = (FindName("CmbHubZoneHeroImprovementContentPreset") as ComboBox)?.SelectedItem as string ?? string.Empty;
            AddZoneContentItemFromName(_hubZoneMandatoryContent.heroImprovementStructures, name);
        }

        private static ZoneContentItemUI CreateZoneContentItem(SidMapping preset, int count = 1, bool isGuarded = true, bool nearCastle = false, string roadDistance = "Any")
        {
            bool isGroup = false;
            if(preset.Sid.ToLower().Contains(IncludeListIds.Identifier))
            {
                // Mark the content item as an include list group for proper generation.
                isGroup = true;
            }
            return new ZoneContentItemUI
            {
                SidMapping = preset,
                Count = count,
                IsGuarded = isGuarded,
                NearCastle = nearCastle,
                RoadDistance = roadDistance,
                IsGroup = isGroup
            };
        }

        // -- Settings persistence -----------------------------------------------

        /// <summary>
        /// Restores a <see cref="ZoneMandatoryContent"/> from the new row-based save format.
        /// Each <see cref="ZoneContentRowSave"/> maps to exactly one UI row, preserving Count
        /// and row identity.  Falls back to <paramref name="defaultInit"/> when the list is empty.
        /// </summary>
        private void ApplyZoneContentRows(ZoneMandatoryContent target, List<ZoneContentRowSave>? rows, Action defaultInit)
        {
            target.Clear();

            if (rows is null || rows.Count == 0)
            {
                defaultInit();
                return;
            }

            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.Sid)) continue;

                SidMapping? sidMapping = GlobalContent.GetBySid(row.Sid);
                if (sidMapping is null) continue;

                var item = CreateZoneContentItem(
                    sidMapping,
                    count:        row.Count,
                    isGuarded:    row.IsGuarded,
                    nearCastle:   row.NearCastle,
                    roadDistance: row.RoadDistance);

                if (row.IsMine)
                    target.mines.Add(item);
                else if (IsContentItemGroupSid(row.Sid, ContentItemGroup.UnitRecruitment))
                    target.unitRecruitment.Add(item);
                else if (IsContentItemGroupSid(row.Sid, ContentItemGroup.ResourceBanks))
                    target.resourceBanks.Add(item);
                else if (IsContentItemGroupSid(row.Sid, ContentItemGroup.UtilityStructures))
                    target.utilityStructures.Add(item);
                else if (IsContentItemGroupSid(row.Sid, ContentItemGroup.HeroImprovementStructures))
                    target.heroImprovementStructures.Add(item);
                else if (IsContentItemGroupSid(row.Sid, ContentItemGroup.Treasures))
                    target.treasures.Add(item);
                else
                    target.utilityStructures.Add(item); // safe fallback
            }
        }

        private SettingsFile GatherSettings() => GatherSettings(IsSimpleMode);

        private SettingsFile GatherSettings(bool simple)
        {
            if (simple)
            {
                if (!_simpleDocument.IsDirty && _savedSimpleSettings?.File is { } saved) return saved;
                if (!ValidateSimpleSelections()) throw new ArgumentException(L.Get("S.Patch.SelectOptions"));
                var input = !_simpleDocument.TemplateOutdated && _lastQuickSettings is not null ? _lastQuickSettings
                    : Services.Generation.RandomTemplateBuilder.Build(BuildQuickOptions());
                return SettingsSnapshotMapper.FromGeneratorSettings(input);
            }
            var file = GatherSettingsFromUi();
            var captured = SettingsSnapshotMapper.FromGeneratorSettings(BuildSettings());
            file.GeneratorSnapshot = captured.GeneratorSnapshot;
            file.GeneratorSnapshotVersion = captured.GeneratorSnapshotVersion;
            file.Seed = captured.Seed;
            return RetainSettingsMetadata(file);
        }

        private SettingsFile GatherSettingsFromUi() => new()
        {
            GameMode = CmbGameMode.SelectedItem as string ?? "Classic",
            ProfileOptions = _advancedProfileOptions.Clone(),
            Seed = _advancedProfileOptions.TemplateSeed,
            TemplateName          = TxtTemplateName.Text.Trim(),
            MapSize               = SelectedMapSize(),
            PlayerCount           = (int)SldPlayers.Value,
            NeutralZoneCount      = (int)SldNeutral.Value,
            PlayerZoneCastles     = (int)SldPlayerCastles.Value,
            NeutralZoneCastles    = (int)SldNeutralCastles.Value,
            AdvancedMode          = _advancedZoneSettings,
            NeutralLowNoCastleCount = (int)SldNeutralLowNoCastle.Value,
            NeutralLowCastleCount = (int)SldNeutralLowCastle.Value,
            NeutralMediumNoCastleCount = (int)SldNeutralMediumNoCastle.Value,
            NeutralMediumCastleCount = (int)SldNeutralMediumCastle.Value,
            NeutralHighNoCastleCount = (int)SldNeutralHighNoCastle.Value,
            NeutralHighCastleCount = (int)SldNeutralHighCastle.Value,
            MatchPlayerCastleFactions   = ChkMatchPlayerCastleFactions.IsChecked == true,
            PlayerStartsWithCastles     = ChkPlayerStartsWithCastles.IsChecked == true,
            NeutralCastleFaction        = AdvCastleFactionToken(),
            MinNeutralZonesBetweenPlayers = (int)SldMinNeutralBetweenPlayers.Value,
            ExperimentalMapSizes  = ChkExperimentalMapSizes.IsChecked == true,
            PlayerZoneSize        = _advancedZoneSettings ? SldPlayerZoneSize.Value : 1.0,
            NeutralZoneSize       = _advancedZoneSettings ? SldNeutralZoneSize.Value : 1.0,
            HubZoneSize           = SldHubZoneSize.Value,
            HubZoneCastles        = (int)SldHubCastles.Value,
            GuardRandomization    = SldGuardRandomization.Value / 100.0,
            HeroCountMin          = (int)SldHeroMin.Value,
            HeroCountMax          = (int)SldHeroMax.Value,
            HeroCountIncrement    = (int)SldHeroIncrement.Value,
            SingleHeroMode        = ChkSingleHeroMode.IsChecked == true,
            Topology              = TopologyOptions[CmbTopology.SelectedIndex].Topology,
            Terrain               = CmbTerrain.SelectedIndex >= 0 ? TerrainOptions[CmbTerrain.SelectedIndex].Theme : TerrainTheme.FactionBased,
            MonsterAggression     = CmbMonsterAggression.SelectedIndex >= 0 ? AggressionOptions[CmbMonsterAggression.SelectedIndex].Level : MonsterAggression.Normal,
            WaterLevel            = CmbWaterLevel.SelectedIndex >= 0 ? WaterOptions[CmbWaterLevel.SelectedIndex].Level : WaterLevel.None,
            NeutralDiplomacyModifier = SldDiplomacy.Value / 100.0,
            EncounterHoles        = ChkEncounterHoles.IsChecked == true,
            TerrainRoughnessPercent = (int)SldTerrainRoughness.Value,
            LakeAmountPercent     = (int)SldLakeAmount.Value,
            RandomPortals         = ChkRandomPortals.IsChecked == true,
            MaxPortalConnections  = (int)SldMaxPortals.Value,
            SpawnRemoteFootholds  = ChkSpawnFootholds.IsChecked == true,
            GenerateRoads         = ChkGenerateRoads.IsChecked == true,
            NoDirectPlayerConn    = ChkNoDirectPlayerConn.IsChecked == true,
            ResourceDensityPercent = (int)SldResourceDensity.Value,
            StructureDensityPercent = (int)SldStructureDensity.Value,
            NeutralStackStrengthPercent = (int)SldNeutralStackStrength.Value,
            BorderGuardStrengthPercent = (int)SldBorderGuardStrength.Value,
            VictoryCondition = CmbVictory.SelectedIndex >= 0 && CmbVictory.SelectedIndex < KnownValues.VictoryConditionIds.Length
                ? KnownValues.VictoryConditionIds[CmbVictory.SelectedIndex]
                : "win_condition_1",
            FactionLawsExpPercent = (int)SldFactionLawsExp.Value,
            AstrologyExpPercent   = (int)SldAstrologyExp.Value,
            LostStartCity         = ChkLostStartCity.IsChecked == true,
            LostStartCityDay = (int)SldLostStartCityDay.Value,
            LostStartHero         = ChkLostStartHero.IsChecked == true,
            CityHold              = ChkCityHold.IsChecked == true,
            CityHoldDays = (int)SldCityHoldDays.Value,
            HeroHireBan          = ChkHeroHireBan.IsChecked == true,
            HeroLighting         = ChkHeroLighting.IsChecked == true,
            HeroLightingDay      = HeroLightingDayValue(),
            GladiatorArena               = ChkGladiatorArena.IsChecked == true,
            GladiatorArenaDaysDelayStart = (int)SldGladiatorDelay.Value,
            GladiatorArenaCountDay       = (int)SldGladiatorCountDay.Value,
            Tournament                   = ChkTournament.IsChecked == true,
            TournamentFirstTournamentDay = (int)SldTournamentFirstTournamentDay.Value,
            TournamentInterval = (int)SldTournamentInterval.Value,
            TournamentPointsToWin = (int)SldTournamentPointsToWin.Value,
            TournamentSaveArmy = ChkTournamentSaveArmy.IsChecked == true,
            BannedItems        = string.Join("\n", _bannedItems.Select(e => e.Id)),
            BannedMagics       = string.Join("\n", _bannedMagics.Select(e => e.Id)),
            BannedHeroes       = string.Join("\n", _bannedHeroes.Select(e => e.Id)),
            ValueOverridesText = TxtValueOverrides.Text,
            BonusesJson        = string.Join("\n", _bonuses.Select(b => b.ToString())),
            // New format: save UI rows verbatim so Count and row identity are preserved.
            PlayerZoneContentRows      = BuildZoneContentRows(_playerZoneMandatoryContent),
            LowNeutralContentRows      = BuildZoneContentRows(_lowNeutralMandatoryContent),
            MediumNeutralContentRows   = BuildZoneContentRows(_mediumNeutralMandatoryContent),
            HighNeutralContentRows     = BuildZoneContentRows(_highNeutralMandatoryContent),
            HubZoneContentRows         = BuildZoneContentRows(_hubZoneMandatoryContent),
        };

        private sealed record PreparedAdvancedSettings(SettingsFile Display, GeneratorSettings? Snapshot,
            Dictionary<string, JsonElement>? Metadata, GenerationProfileOptions Profile);

        private static PreparedAdvancedSettings PrepareAdvancedSettings(SettingsFile settings)
        {
            var rows = new[] { settings.PlayerZoneContentRows, settings.LowNeutralContentRows, settings.MediumNeutralContentRows,
                settings.HighNeutralContentRows, settings.HubZoneContentRows };
            if (rows.Any(group => group?.Any(row => row is null) == true))
                throw new JsonException(L.Get("S.Settings.NullContentRow"));
            var snapshot = SettingsSnapshotMapper.RestoreSnapshot(settings);
            var metadata = settings.Extra?.ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal);
            var display = snapshot is null ? settings : SettingsSnapshotMapper.FromGeneratorSettings(snapshot);
            var profile = (display.ProfileOptions ?? new()).Clone();
            profile.TemplateSeed = display.Seed ?? profile.TemplateSeed;
            return new(display, snapshot, metadata, profile);
        }

        private void ApplySettings(SettingsFile settings) => ApplySettingsWithoutTracking(PrepareAdvancedSettings(settings));

        private void ApplyPreparedSettings(PreparedAdvancedSettings prepared)
        {
            var s = prepared.Display;
            _loadedSettingsMetadata = prepared.Metadata;
            _loadedGeneratorSnapshot = null; _loadedSnapshotUiBaseline = null;
            CmbGameMode.SelectedItem = s.GameMode;
            _advancedProfileOptions = prepared.Profile;
            TxtTemplateName.Text    = s.TemplateName;
            bool hasCustomZoneSizes = Math.Abs(s.PlayerZoneSize - 1.0) > 0.0001 || Math.Abs(s.NeutralZoneSize - 1.0) > 0.0001;
            bool needsExperimentalMapSizes = s.ExperimentalMapSizes || KnownValues.IsExperimentalMapSize(s.MapSize);
            _advancedZoneSettings = s.AdvancedMode || needsExperimentalMapSizes || hasCustomZoneSizes;
            ChkExperimentalMapSizes.IsChecked = needsExperimentalMapSizes;
            RefreshMapSizeOptions(s.MapSize);
            SldPlayers.Value        = s.PlayerCount;
            SldNeutral.Value        = s.NeutralZoneCount;
            SldPlayerCastles.Value  = s.PlayerZoneCastles;
            SldNeutralCastles.Value = s.NeutralZoneCastles;

            // Legacy compatibility: if the settings were saved with Advanced mode disabled,
            // the neutral zones were all stored as a single count in NeutralZoneCount.
            // Convert them to medium-quality neutrals with castles (or without, if NeutralZoneCastles was 0).
            int legacyLowNoCastle    = s.NeutralLowNoCastleCount;
            int legacyLowCastle      = s.NeutralLowCastleCount;
            int legacyMedNoCastle    = s.NeutralMediumNoCastleCount;
            int legacyMedCastle      = s.NeutralMediumCastleCount;
            int legacyHighNoCastle   = s.NeutralHighNoCastleCount;
            int legacyHighCastle     = s.NeutralHighCastleCount;
            if (!s.AdvancedMode && s.NeutralZoneCount > 0
                && legacyLowNoCastle == 0 && legacyLowCastle == 0
                && legacyMedNoCastle == 0 && legacyMedCastle == 0
                && legacyHighNoCastle == 0 && legacyHighCastle == 0)
            {
                if (s.NeutralZoneCastles > 0)
                    legacyMedCastle = s.NeutralZoneCount;
                else
                    legacyMedNoCastle = s.NeutralZoneCount;
            }

            SldNeutralLowNoCastle.Value    = legacyLowNoCastle;
            SldNeutralLowCastle.Value      = legacyLowCastle;
            SldNeutralMediumNoCastle.Value = legacyMedNoCastle;
            SldNeutralMediumCastle.Value   = legacyMedCastle;
            SldNeutralHighNoCastle.Value   = legacyHighNoCastle;
            SldNeutralHighCastle.Value     = legacyHighCastle;
            ChkMatchPlayerCastleFactions.IsChecked = s.MatchPlayerCastleFactions;
            ChkPlayerStartsWithCastles.IsChecked   = s.PlayerStartsWithCastles;
            SldMinNeutralBetweenPlayers.Value = s.MinNeutralZonesBetweenPlayers;
            SldPlayerZoneSize.Value = Math.Clamp(s.PlayerZoneSize, 0.1, 2.0);
            SldNeutralZoneSize.Value = Math.Clamp(s.NeutralZoneSize, 0.1, 2.0);
            SldHubZoneSize.Value = Math.Clamp(s.HubZoneSize, 0.25, 3.0);
            SldHubCastles.Value = Math.Clamp(s.HubZoneCastles, 0, 4);
            SldGuardRandomization.Value = GuardRandomizationPercent(s.GuardRandomization);
            SldHeroMin.Value        = s.HeroCountMin;
            SldHeroMax.Value        = s.HeroCountMax;
            SldHeroIncrement.Value  = s.HeroCountIncrement;
            ChkSingleHeroMode.IsChecked = s.SingleHeroMode;
            ChkHeroHireBan.IsChecked = s.HeroHireBan;
            int topoIdx = Array.FindIndex(TopologyOptions, t => t.Topology == s.Topology);
            if (topoIdx >= 0) CmbTopology.SelectedIndex = topoIdx;
            int terrainIdx = Array.FindIndex(TerrainOptions, t => t.Theme == s.Terrain);
            CmbTerrain.SelectedIndex = terrainIdx >= 0 ? terrainIdx : 0;
            int aggressionIdx = Array.FindIndex(AggressionOptions, a => a.Level == s.MonsterAggression);
            CmbMonsterAggression.SelectedIndex = aggressionIdx >= 0 ? aggressionIdx : 1;
            int waterIdx = Array.FindIndex(WaterOptions, w => w.Level == s.WaterLevel);
            CmbWaterLevel.SelectedIndex = waterIdx >= 0 ? waterIdx : 0;
            SldDiplomacy.Value = Math.Clamp(s.NeutralDiplomacyModifier, -1.0, 1.0) * 100.0;
            ChkEncounterHoles.IsChecked = s.EncounterHoles;
            SldTerrainRoughness.Value = Math.Clamp(s.TerrainRoughnessPercent, 0, 200);
            SldLakeAmount.Value = Math.Clamp(s.LakeAmountPercent, 0, 200);
            ChkRandomPortals.IsChecked        = s.RandomPortals;
            SldMaxPortals.Value               = Math.Clamp(s.MaxPortalConnections, 1, 48);
            PnlMaxPortals.Visibility          = s.RandomPortals ? Visibility.Visible : Visibility.Collapsed;
            ChkSpawnFootholds.IsChecked       = s.SpawnRemoteFootholds;
            ChkGenerateRoads.IsChecked        = s.GenerateRoads;
            ChkNoDirectPlayerConn.IsChecked   = s.NoDirectPlayerConn;
            UpdateIsolateDescVisibility();
            SldResourceDensity.Value          = s.EffectiveResourceDensityPercent;
            SldStructureDensity.Value         = s.EffectiveStructureDensityPercent;
            SldNeutralStackStrength.Value     = s.NeutralStackStrengthPercent;
            SldBorderGuardStrength.Value      = s.BorderGuardStrengthPercent;
            SetAdvCastleFactionFromToken(s.NeutralCastleFaction);
            int victoryIdx = Array.IndexOf(KnownValues.VictoryConditionIds, s.VictoryCondition);
            CmbVictory.SelectedIndex = victoryIdx;
            SldFactionLawsExp.Value = Math.Clamp(s.FactionLawsExpPercent, 20, 200);
            SldAstrologyExp.Value = Math.Clamp(s.AstrologyExpPercent, 20, 200);
            ChkLostStartCity.IsChecked = s.LostStartCity;
            SldLostStartCityDay.Value = Math.Clamp(s.LostStartCityDay, 1, 30);
            ChkLostStartHero.IsChecked = s.LostStartHero || s.SingleHeroMode;
            ChkCityHold.IsChecked = s.CityHold;
            SldCityHoldDays.Value = Math.Clamp(s.CityHoldDays, 1, 30);
            ChkHeroLighting.IsChecked = s.HeroLighting;
            TxtHeroLightingDay.Text = Math.Clamp(s.HeroLightingDay, 1, 30).ToString();
            TxtHeroLightingDay.IsEnabled = s.HeroLighting;
            ChkGladiatorArena.IsChecked = s.GladiatorArena;
            SldGladiatorDelay.Value = Math.Clamp(s.GladiatorArenaDaysDelayStart, 1, 60);
            SldGladiatorCountDay.Value = Math.Clamp(s.GladiatorArenaCountDay, 1, 30);
            ChkTournament.IsChecked = s.Tournament;
            SldTournamentFirstTournamentDay.Value = Math.Clamp(s.TournamentFirstTournamentDay, 1, 60);
            SldTournamentInterval.Value = Math.Clamp(s.TournamentInterval, 1, 30);
            SldTournamentPointsToWin.Value = Math.Clamp(s.TournamentPointsToWin, 1, 10);
            ChkTournamentSaveArmy.IsChecked = s.TournamentSaveArmy;
            LoadBanList(_bannedItems,  s.BannedItems,   ItemEntryFromId);
            LoadBanList(_bannedMagics, s.BannedMagics,  MagicEntryFromId);
            LoadBanList(_bannedHeroes, s.BannedHeroes,  HeroEntryFromId);
            LoadBonusList(s.BonusesJson);
            TxtValueOverrides.Text = s.ValueOverridesText;
            ApplyZoneContentRows(_playerZoneMandatoryContent,  s.PlayerZoneContentRows,    InitializeDefaultPlayerZoneContents);
            ApplyZoneContentRows(_lowNeutralMandatoryContent,  s.LowNeutralContentRows,    InitializeDefaultLowNeutralContents);
            ApplyZoneContentRows(_mediumNeutralMandatoryContent, s.MediumNeutralContentRows, InitializeDefaultMediumNeutralContents);
            ApplyZoneContentRows(_highNeutralMandatoryContent, s.HighNeutralContentRows,   InitializeDefaultHighNeutralContents);
            ApplyZoneContentRows(_hubZoneMandatoryContent,     s.HubZoneContentRows,       InitializeDefaultHubZoneContents);
            UpdateValueLabels();
            UpdateAdvancedZoneSettingsVisibility();
            UpdatePlayerCastleFactionVisibility();
            UpdateWinConditionDetailVisibility();
            _loadedGeneratorSnapshot = prepared.Snapshot;
            if (_loadedGeneratorSnapshot is not null) _loadedSnapshotUiBaseline = BuildSettingsFromUi();
        }

        private bool SaveToPath(string path, bool simple)
        {
            try
            {
                WriteSettingsDocument(path, simple);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, L.Get("S.D.SaveSettingsErr", ex.Message), L.Get("S.D.SaveErrTitle"),
                                MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private void WriteSettingsDocument(string path, bool simple)
        {
            var settings = GatherSettings(simple);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            AtomicFile.WriteAllText(path, json);
            var document = SettingsDocumentFor(simple);
            AssociateSettingsPath(simple, path);
            document.IsDirty = false;
            if (simple)
            {
                _savedSimpleSettings = (CaptureSimpleSettings(), TxtSimpleSeed.Text, settings);
                SaveSimpleState();
            }
            else _savedAdvancedSettings = settings;
            UpdateTitle();
        }

        private MessageBoxResult RequestSettingsDecision(bool simple)
        {
            var document = SettingsDocumentFor(simple);
            if (!document.IsDirty) return MessageBoxResult.OK;
            string label = document.Path is { } path ? Path.GetFileName(path) : L.Get("S.CB.Untitled");
            string mode = L.Get(simple ? "S.Mode.Simple" : "S.Mode.Advanced");
            return MessageBox.Show(this, L.Get("S.Settings.SaveDocument", mode, label),
                L.Get("S.Settings.UnsavedTitle"), MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        }

        private bool ResolveUnsavedSettings(bool simple, bool restoreOnDiscard = false) =>
            ApplySettingsDecision(simple, RequestSettingsDecision(simple), restoreOnDiscard);

        private bool ApplySettingsDecision(bool simple, MessageBoxResult choice, bool restoreOnDiscard = false)
        {
            if (choice == MessageBoxResult.No && restoreOnDiscard) RestoreSettingsDocument(simple);
            return AcceptSettingsTransition(choice, () => SaveCurrentSettings(simple));
        }

        private static bool AcceptSettingsTransition(MessageBoxResult choice, Func<bool> save) =>
            choice is MessageBoxResult.OK or MessageBoxResult.No || (choice == MessageBoxResult.Yes && save());

        private void RestoreSettingsDocument(bool simple)
        {
            if (simple && _savedSimpleSettings is { } simpleBaseline)
            {
                ApplySimpleSettingsWithoutTracking(simpleBaseline.Options, simpleBaseline.Seed);
                SaveSimpleState();
            }
            else if (!simple && _savedAdvancedSettings is { } advancedBaseline)
                ApplySettingsWithoutTracking(PrepareAdvancedSettings(advancedBaseline));
            var document = SettingsDocumentFor(simple);
            document.IsDirty = false;
            bool hasResult = _generatedTemplate is not null && (simple ? _lastQuickSettings is not null : _generatedForAdvancedSettings);
            document.TemplateOutdated = hasResult && !MatchesRestoredSettings(simple);
            if (simple) UpdateSimpleSummary();
            UpdateOutdatedWarning();
            UpdateTitle();
        }

        private bool MatchesRestoredSettings(bool simple)
        {
            if (_generatedSettingsSnapshot is not { } generated) return false;
            try
            {
                GeneratorSettings? restored;
                if (!simple) restored = BuildSettings();
                else if (_savedSimpleSettings?.File is { } saved) restored = SettingsSnapshotMapper.RestoreSnapshot(saved);
                else if (SimpleSelectionError() is null) restored = Services.Generation.RandomTemplateBuilder.Build(BuildQuickOptions());
                else return false;

                var snapshotOptions = SettingsSnapshotMapper.SnapshotOptions;
                return JsonNode.DeepEquals(JsonSerializer.SerializeToNode(restored, snapshotOptions),
                    JsonSerializer.SerializeToNode(generated, snapshotOptions));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException or JsonException or NotSupportedException or OverflowException)
            {
                // Leave the export unavailable when the restored draft cannot produce the same input.
                return false;
            }
        }

        private SettingsFile ApplySettingsWithoutTracking(PreparedAdvancedSettings prepared)
        {
            // Prepare incoming fields before touching controls. Keep a complete copy in case a control rejects its projection.
            var rollback = PrepareAdvancedSettings(GatherSettings(simple: false));
            _applyingSettings = true;
            try
            {
                ApplyPreparedSettings(prepared);
                return GatherSettings(simple: false);
            }
            catch
            {
                ApplyPreparedSettings(rollback);
                throw;
            }
            finally { _applyingSettings = false; }
        }

        private void ReplaceSettings(SettingsFile settings, string? path, bool dirty)
        {
            ReplaceAdvancedSettings(PrepareAdvancedSettings(settings), path, dirty);
        }

        private void ReplaceAdvancedSettings(PreparedAdvancedSettings prepared, string? path, bool dirty)
        {
            _savedAdvancedSettings = ApplySettingsWithoutTracking(prepared);
            AssociateSettingsPath(simple: false, path);
            _advancedDocument.IsDirty = dirty;
            InvalidateReplacedResult(simple: false);
            SetMode(advanced: true);
        }

        private void BtnNew_Click(object sender, RoutedEventArgs e)
        {
            bool simple = IsSimpleMode;
            if (SettingsDocumentFor(simple).IsDirty)
            {
                if (!ResolveUnsavedSettings(simple)) return;
            }
            else if (MessageBox.Show(this, L.Get("S.D.ResetConfirm"), L.Get("S.D.ResetTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                return;
            }

            // Simple Mode has its own controls (the Advanced ApplySettings does not touch them),
            // so the reset must be routed to whichever view is currently shown.
            if (simple)
            {
                ResetSimpleToDefaults();
                return;
            }

            ReplaceSettings(new SettingsFile { ProfileOptions = GenerationProfileOptions.CurrentDefaults() }, path: null, dirty: false);
        }

        /// <summary>Resets the Simple-mode options to defaults (+ a fresh seed) and clears the last result,
        /// mirroring what BtnNew does for the Advanced view. Used by the header "Reset settings" in Simple mode.</summary>
        private void ResetSimpleToDefaults()
        {
            var defaults = new Services.GameData.SimpleModeState { ProfileOptions = GenerationProfileOptions.CurrentDefaults() };
            ApplySimpleSettingsWithoutTracking(defaults, unchecked((uint)NewSeed()).ToString("X8"));
            SaveSimpleState();
            _savedSimpleSettings = (CaptureSimpleSettings(), TxtSimpleSeed.Text, null);
            _simpleDocument.Path = null;
            _simpleDocument.IsDirty = false;
            InvalidateReplacedResult(simple: true);
            UpdateTitle();
        }

        private void ApplySimpleSettingsWithoutTracking(Services.GameData.SimpleModeState state, string seed)
        {
            _applyingSettings = true;
            try
            {
                ApplySimpleState(state);
                TxtSimpleSeed.Text = seed;
            }
            finally { _applyingSettings = false; }
        }

        private void BtnOpen_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title  = L.Get("S.D.OpenTitle"),
                Filter = L.Get("S.D.SettingsFilter"),
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var prepared = ReadAdvancedSettings(dlg.FileName);
                bool replacesAfterSave = _advancedDocument.IsDirty;
                if (!ResolveUnsavedSettings(simple: false)) return;
                if (replacesAfterSave && _advancedDocument.Path is { } currentPath && SameSettingsPath(currentPath, dlg.FileName))
                    prepared = ReadAdvancedSettings(dlg.FileName);
                ReplaceAdvancedSettings(prepared, dlg.FileName, dirty: false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(L.Get("S.D.OpenErr", ex.Message), L.Get("S.D.OpenErrTitle"),
                                MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static PreparedAdvancedSettings ReadAdvancedSettings(string path)
        {
            var settings = SettingsSnapshotMapper.ReadFile(File.ReadAllText(path), JsonOptions)
                ?? throw new InvalidDataException(L.Get("S.D.FileEmpty"));
            return PrepareAdvancedSettings(settings);
        }

        private static bool SameSettingsPath(string left, string right) =>
            string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

        private void AssociateSettingsPath(bool simple, string? path)
        {
            var other = SettingsDocumentFor(!simple);
            if (path is not null && other.Path is { } otherPath && SameSettingsPath(path, otherPath)) other.Path = null;
            SettingsDocumentFor(simple).Path = path;
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e) => SaveCurrentSettings(IsSimpleMode);
        private bool SaveCurrentSettings(bool simple) =>
            SettingsDocumentFor(simple).Path is { } path ? SaveToPath(path, simple) : SaveSettingsAs(simple);

        private void BtnSaveAs_Click(object sender, RoutedEventArgs e) => SaveSettingsAs(IsSimpleMode);

        private bool SaveSettingsAs(bool simple)
        {
            string name = simple ? _lastQuickSettings?.TemplateName ?? "" : TxtTemplateName.Text.Trim();
            var dlg = new SaveFileDialog
            {
                Title      = L.Get("S.D.SaveAsTitle"),
                Filter     = L.Get("S.D.SettingsFilter"),
                FileName   = name.Length > 0 ? name : L.Get("S.D.MySettings"),
                DefaultExt = ".oetgs",
            };
            return dlg.ShowDialog(this) == true && SaveToPath(dlg.FileName, simple);
        }

        // -- Generate ----------------------------------------------------------

        // The most recently generated template — used by BtnSaveGenerated_Click
        private RmgTemplate? _generatedTemplate;
        private bool _generatedForAdvancedSettings;
        private BitmapSource? _generatedPreview;
        private MapTopology  _generatedTopology;
        private bool _templateOutdated => ActiveSettingsDocument.TemplateOutdated;

        private RmgTemplate? CurrentGeneratedTemplate => !_templateOutdated &&
            (SimpleView.Visibility == Visibility.Visible ? _lastQuickSettings is not null : _generatedForAdvancedSettings)
                ? _generatedTemplate : null;

        private void SetGeneratedResult(RmgTemplate template, GeneratorSettings settings, MapTopology topology, QuickGenerateOptions? quickOptions = null)
        {
            _generatedTemplate = template;
            _generatedSettingsSnapshot = SettingsSnapshotMapper.Clone(settings);
            _generatedTopology = topology;
            _generatedForAdvancedSettings = quickOptions is null;
            _simpleDocument.TemplateOutdated = _advancedDocument.TemplateOutdated = false;
            _lastQuickSettings = quickOptions is null ? null : settings;
            _lastQuickOptions = quickOptions;
            RefreshGeneratedResult();
        }

        private void ClearGeneratedResult()
        {
            _generatedTemplate = null;
            _generatedSettingsSnapshot = null;
            _generatedForAdvancedSettings = false;
            _simpleDocument.TemplateOutdated = _advancedDocument.TemplateOutdated = false;
            _lastQuickSettings = null;
            _lastQuickOptions = null;
            RefreshGeneratedResult();
        }

        private void InvalidateReplacedResult(bool simple)
        {
            SettingsDocumentFor(simple).TemplateOutdated = false;
            if (simple && _lastQuickSettings is not null)
            {
                if (!_generatedForAdvancedSettings) ClearGeneratedResult();
                else
                {
                    _lastQuickSettings = null;
                    _lastQuickOptions = null;
                    RefreshGeneratedResult();
                }
            }
            else if (!simple && _generatedForAdvancedSettings)
            {
                if (_lastQuickSettings is null) ClearGeneratedResult();
                else
                {
                    _generatedForAdvancedSettings = false;
                    RefreshGeneratedResult();
                }
            }
        }

        private void RefreshGeneratedResult()
        {
            _generatedPreview = null;
            ImgPreview.Source = ImgSimplePreview.Source = null;
            if (_lastQuickSettings is null) SimplePreviewBox.Visibility = Visibility.Collapsed;
            UpdateGeneratedPreview();
            UpdateSimpleSummary();
            UpdateBalanceReport();
            UpdateOutdatedWarning();
            BtnSaveGenerated.Visibility = _generatedTemplate is null ? Visibility.Collapsed : Visibility.Visible;
            BtnSimpleTogglePreview.IsEnabled = _lastQuickSettings is not null;
            UpdateSimplePreviewToggle();
        }

        private void UpdateGeneratedPreview()
        {
            if (_generatedTemplate is not { } template) return;
            if (AdvancedView.Visibility == Visibility.Visible)
                ImgPreview.Source = GetGeneratedPreview(template);
            else if (_lastQuickSettings is not null && SimplePreviewBox.Visibility == Visibility.Visible)
                ImgSimplePreview.Source = GetGeneratedPreview(template);
            TxtSimpleNoPreview.Visibility = _lastQuickSettings is null ? Visibility.Visible : Visibility.Collapsed;
        }

        private BitmapSource GetGeneratedPreview(RmgTemplate template) =>
            _generatedPreview ??= TemplatePreviewPngWriter.Render(template, _generatedTopology);

        private void UpdateSimpleSummary()
        {
            QuickMetrics.Visibility = Visibility.Collapsed;
            QuickReport.ScrollToTop();
            TxtSimpleSummary.Text = _lastQuickSettings is { } settings && _lastQuickOptions is { } options
                ? (_simpleDocument.TemplateOutdated ? L.Get("S.M.113") : BuildSimpleSummary(settings, options))
                : L.Get("S.Simple.NoPreview");
        }

        private void RenameGeneratedTemplate(string name)
        {
            if (_generatedTemplate is not { } template || template.Name == name) return;
            template.Name = name;
            if (_generatedSettingsSnapshot is not null) _generatedSettingsSnapshot.TemplateName = name;
            if (_lastQuickSettings is not null) _lastQuickSettings.TemplateName = name;
            _generatedPreview = null;
            ImgPreview.Source = ImgSimplePreview.Source = null;
            UpdateGeneratedPreview();
        }

        private void BtnPreview_Click(object sender, RoutedEventArgs e)
        {
            if (CmbGameMode.SelectedIndex < 0 || CmbVictory.SelectedIndex < 0)
            { MessageBox.Show(L.Get("S.Patch.SelectOptions"), Title); return; }
            if (!Validate()) return;
            var settings = BuildSettings();
            bool choseSeed = settings.ProfileOptions.TemplateSeed is null && settings.Seed is null;
            if (choseSeed)
                settings.ProfileOptions.TemplateSeed = settings.Seed = Random.Shared.Next(int.MinValue, int.MaxValue);
            MapTopology effectiveTopology;
            RmgTemplate template;
            try
            {
                template = TemplateGenerator.Generate(settings, out effectiveTopology);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or FormatException or OverflowException or JsonException)
            { MessageBox.Show(L.Get("S.Patch.OperationFailed", ex.Message), Title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            SetGeneratedResult(template, settings, effectiveTopology);
            if (choseSeed)
            {
                _advancedProfileOptions.TemplateSeed = settings.Seed;
                _advancedDocument.IsDirty = true;
                UpdateTitle();
            }
            Validate(); // refresh warnings now that template is up to date
        }

        private void BtnOpenEditor_Click(object sender, RoutedEventArgs e)
        {
            var template = CurrentGeneratedTemplate;
            if (template is null && _generatedTemplate is not null &&
                MessageBox.Show(this, L.Get("S.Settings.OpenEmptyEditor"), Title,
                    MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                return;
            var editor = new TemplateEditorWindow(template, template is null ? MapTopology.Default : _generatedTopology) { Owner = this };
            editor.Show();
        }

        private void BtnLang_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string tag }) return;
            var lang = tag == "en"
                ? Services.Localization.AppLanguage.En
                : Services.Localization.AppLanguage.Ru;
            Services.Localization.LocalizationManager.Instance.SetLanguage(lang);
            Services.GameData.AppSettings.Current.Language = tag;
            Services.GameData.AppSettings.Current.Save();
            UpdateLanguageButtons();
        }

        /// <summary>Re-applies localized text everywhere that is driven by code (combos, preset menu, hero names).</summary>
        private void OnLanguageChanged(object? sender, System.EventArgs e)
        {
            RefreshLocalizedLists();
            _refreshingLists = true;
            try { RefreshContentMenuLanguage(); } finally { _refreshingLists = false; }
            foreach (var grp in new[] { _playerZoneMandatoryContent, _lowNeutralMandatoryContent,
                                        _mediumNeutralMandatoryContent, _highNeutralMandatoryContent, _hubZoneMandatoryContent })
                foreach (var item in grp.AllItems) item.RefreshDisplayName();
            BuildPresetMenu();          // submenu group names + preset display names
            RefreshBannedHeroNames();   // ban rows re-resolve names
            if (Services.GameData.AppSettings.Current.UseGameAssets) _ = PrimeGameCatalogAsync();
            foreach (var bonus in _bonuses) bonus.RefreshLanguage();
            foreach (var entry in _bannedItems.Concat(_bannedMagics)) entry.RefreshLanguage();
            UpdateLanguageButtons();
            RefreshSimpleProfile();
            UpdateSimplePreviewToggle();   // Simple-mode preview toggle caption (code-set, re-localize here)
            UpdateSimpleSummary();
            UpdateBalanceReport();
            if (TxtWipWarning != null) TxtWipWarning.Text = L.Get("S.CB.Wip");
            if (_pendingUpdate is not null) ShowUpdateBanner(_pendingUpdate);
            BtnMaximize.ToolTip = L.Get(WindowState == WindowState.Maximized ? "S.CB.Restore" : "S.CB.Maximize");
            if (IsInitialized) { Validate(); UpdateTitle(); }  // refresh validation hints in the new language
        }

        /// <summary>Rebuilds option-combo item sources in the current language, preserving each selection.</summary>
        private void RefreshLocalizedLists()
        {
            _refreshingLists = true;
            try
            {
                void Rebind(System.Windows.Controls.ComboBox cb, System.Collections.Generic.List<string> items)
                {
                    int sel = cb.SelectedIndex;
                    cb.ItemsSource = items;
                    cb.SelectedIndex = sel >= 0 && sel < items.Count ? sel : (_patchHooksReady || items.Count == 0 ? -1 : 0);
                }

                Rebind(CmbVictory, [.. KnownValues.VictoryConditionLabels.Select((_, i) => L.Get($"S.Victory.{i}"))]);
                Rebind(CmbTopology, [.. TopologyOptions.Select(t => L.Get(t.Label))]);
                Rebind(CmbMapView, [.. TopologyOptions.Select(t => L.Get(t.Label))]);
                Rebind(CmbTerrain, [.. TerrainOptions.Select(t => L.Get(t.Label))]);
                Rebind(CmbMonsterAggression, [.. AggressionOptions.Select(a => L.Get(a.Label))]);
                Rebind(CmbWaterLevel, [.. WaterOptions.Select(w => L.Get(w.Label))]);

                // Simple Mode / Quick Generate option combos
                Rebind(CmbSimpleType,   [.. SimpleTypeKeys.Select(k => L.Get(k))]);
                Rebind(CmbSimpleScale,  [.. SimpleScaleKeys.Select(k => L.Get(k))]);
                Rebind(CmbSimpleLength, [.. SimpleLengthKeys.Select(k => L.Get(k))]);
                Rebind(CmbSimpleChaos,  [.. SimpleChaosKeys.Select(k => L.Get(k))]);
                Rebind(CmbSimpleGuards, [.. SimpleGuardsKeys.Select(k => L.Get(k))]);
                Rebind(CmbSimpleCastleFaction, [.. SimpleCastleFactionKeys.Select(k => L.Get(k))]);
                Rebind(CmbAdvCastleFaction, [.. SimpleCastleFactionKeys.Select(k => L.Get(k))]);
                // Same victory-condition set the Advanced tab exposes (the real in-game modes).
                Rebind(CmbSimpleVictory, [.. KnownValues.VictoryConditionLabels.Select((_, i) => L.Get($"S.Victory.{i}"))]);

                RefreshMapSizeOptions();   // re-format sizes (localized "(experimental)" suffix)

                int topoIdx = CmbTopology.SelectedIndex;
                if (topoIdx >= 0 && topoIdx < TopologyOptions.Length && TxtTopologyDesc != null)
                    TxtTopologyDesc.Text = L.Get(TopologyOptions[topoIdx].Description);
            }
            finally { _refreshingLists = false; }
        }

        private void UpdateLanguageButtons()
        {
            if (BtnLangRu is null || BtnLangEn is null) return;
            bool en = Services.Localization.LocalizationManager.Instance.CurrentLanguage == Services.Localization.AppLanguage.En;
            BtnLangRu.FontWeight = en ? FontWeights.Normal : FontWeights.Bold;
            BtnLangEn.FontWeight = en ? FontWeights.Bold   : FontWeights.Normal;
            BtnLangRu.Opacity    = en ? 0.55 : 1.0;
            BtnLangEn.Opacity    = en ? 1.0  : 0.55;
        }

        // ── Simple Mode / Quick Generate ──────────────────────────────────────────

        private static readonly string[] SimpleTypeKeys   = ["S.Simple.Type.Duel", "S.Simple.Type.FFA", "S.Simple.Type.Pve", "S.Simple.Type.Team", "S.Simple.Type.Lanes", "S.Simple.Type.Solo"];
        private static readonly string[] SimpleScaleKeys  = ["S.Simple.Scale.Small", "S.Simple.Scale.Medium", "S.Simple.Scale.Large", "S.Simple.Scale.Huge"];
        private static readonly string[] SimpleLengthKeys = ["S.Simple.Len.Short", "S.Simple.Len.Medium", "S.Simple.Len.Long"];
        private static readonly string[] SimpleChaosKeys  = ["S.Simple.Chaos.Tame", "S.Simple.Chaos.Normal", "S.Simple.Chaos.Wild"];
        private static readonly string[] SimpleGuardsKeys = ["S.Simple.Guards.Weak", "S.Simple.Guards.Normal", "S.Simple.Guards.Strong", "S.Simple.Guards.Fortress", "S.Simple.Guards.Impassable", "S.Simple.Guards.Extreme"];
        // Neutral-castle faction picker: index 0 = Random (engine default, "" token → byte-identical seed),
        // 1..6 pin the captured town to a specific faction. Label keys and engine tokens are index-aligned.
        private static readonly string[] SimpleCastleFactionKeys   = ["S.Simple.NCF.Random", "S.Simple.NCF.Human", "S.Simple.NCF.Undead", "S.Simple.NCF.Dungeon", "S.Simple.NCF.Nature", "S.Simple.NCF.Demon", "S.Simple.NCF.Unfrozen"];
        private static readonly string[] SimpleCastleFactionTokens = ["", "Human", "Undead", "Dungeon", "Nature", "Demon", "Unfrozen"];

        /// <summary>Advanced-tab neutral-castle faction combo → engine token ("" = Random). Reuses the Simple lists.</summary>
        private string AdvCastleFactionToken() =>
            SimpleCastleFactionTokens[Math.Clamp(CmbAdvCastleFaction.SelectedIndex, 0, SimpleCastleFactionTokens.Length - 1)];

        /// <summary>Selects the Advanced-tab faction combo entry matching an engine token (unknown/empty → Random).</summary>
        private void SetAdvCastleFactionFromToken(string? token)
        {
            if (CmbAdvCastleFaction.Items.Count == 0) return;
            int idx = System.Array.IndexOf(SimpleCastleFactionTokens, token ?? "");
            CmbAdvCastleFaction.SelectedIndex = idx >= 0 ? idx : 0;
        }

        private GeneratorSettings? _lastQuickSettings;
        private QuickGenerateOptions? _lastQuickOptions;

        /// <summary>Sets sensible defaults for the simple-mode combos + seed and applies the saved mode.</summary>
        private void InitSimpleMode()
        {
            ApplySimpleState(Services.GameData.AppSettings.Current.Simple); // restore last-used selections
            TxtSimpleSeed.Text = ((uint)NewSeed()).ToString("X8");           // always a fresh seed per launch

            UpdateSimplePreviewToggle();   // initial caption ("Show preview"); button stays disabled until a map exists

            bool advanced = string.Equals(Services.GameData.AppSettings.Current.Mode, "advanced", StringComparison.OrdinalIgnoreCase);
            SetMode(advanced, persist: false);
        }

        private void ApplySimpleState(Services.GameData.SimpleModeState st)
        {
            st.MigrateSelections();
            _simpleProfileOptions = st.ProfileOptions!.Clone();
            void SetCombo(System.Windows.Controls.ComboBox cb, int idx)
            { if (cb.Items.Count > 0) cb.SelectedIndex = idx < 0 ? -1 : Math.Clamp(idx, 0, cb.Items.Count - 1); }

            SetCombo(CmbSimpleType, st.Type);
            // Changing the type can synchronously cache the previous document's victory.
            _victoryBeforeSolo = null;
            SetCombo(CmbSimpleVictory, st.Victory);
            UpdateSimplePlayerLimits();
            SldSimplePlayers.Value = Math.Clamp(st.Players, (int)SldSimplePlayers.Minimum, (int)SldSimplePlayers.Maximum);
            SetCombo(CmbSimpleScale, st.Scale);
            SetCombo(CmbSimpleLength, st.Length);
            SetCombo(CmbSimpleChaos, st.Chaos);
            SetCombo(CmbSimpleGuards, st.Guards);
            SetCombo(CmbSimpleCastleFaction, st.CastleFaction);
            RefreshSimpleProfile();
            ChkSimpleWater.IsChecked = st.Water;
            ChkSimplePortals.IsChecked = st.Portals;
            ChkSimpleStrong.IsChecked = st.StrongNeutrals;
        }

        private Services.GameData.SimpleModeState CaptureSimpleSettings()
        {
            var current = Services.GameData.AppSettings.Current.Simple;
            var st = new Services.GameData.SimpleModeState
            {
                TypeId = current.TypeId, ScaleId = current.ScaleId, LengthId = current.LengthId, ChaosId = current.ChaosId,
                GuardsId = current.GuardsId, CastleFactionId = current.CastleFactionId, VictoryId = current.VictoryId,
                Players = (int)SldSimplePlayers.Value, Type = CmbSimpleType.SelectedIndex, Scale = CmbSimpleScale.SelectedIndex,
                Length = CmbSimpleLength.SelectedIndex, Chaos = CmbSimpleChaos.SelectedIndex, Guards = CmbSimpleGuards.SelectedIndex,
                CastleFaction = CmbSimpleCastleFaction.SelectedIndex, Victory = _victoryBeforeSolo ?? CmbSimpleVictory.SelectedIndex,
                Water = ChkSimpleWater.IsChecked == true, Portals = ChkSimplePortals.IsChecked == true,
                StrongNeutrals = ChkSimpleStrong.IsChecked == true, ProfileOptions = _simpleProfileOptions.Clone()
            };
            st.CaptureStableIds();
            return st;
        }

        private void SaveSimpleState()
        {
            Services.GameData.AppSettings.Current.Simple = CaptureSimpleSettings();
            Services.GameData.AppSettings.Current.Save();
        }

        private void SetMode(bool advanced, bool persist = true)
        {
            if (AdvancedView == null || SimpleView == null) return;
            AdvancedView.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
            SimpleView.Visibility   = advanced ? Visibility.Collapsed : Visibility.Visible;
            UpdateModeButtons(advanced);
            UpdateGeneratedPreview();
            UpdateTitle();
            if (persist)
            {
                Services.GameData.AppSettings.Current.Mode = advanced ? "advanced" : "simple";
                Services.GameData.AppSettings.Current.Save();
            }
        }

        private void UpdateModeButtons(bool advanced)
        {
            if (BtnModeSimple == null || BtnModeAdvanced == null) return;
            BtnModeSimple.FontWeight   = advanced ? FontWeights.Normal : FontWeights.Bold;
            BtnModeAdvanced.FontWeight = advanced ? FontWeights.Bold   : FontWeights.Normal;
            BtnModeSimple.Opacity      = advanced ? 0.55 : 1.0;
            BtnModeAdvanced.Opacity    = advanced ? 1.0  : 0.55;
        }

        private void BtnMode_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string tag }) return;
            bool advanced = tag == "advanced";
            if (advanced == (AdvancedView.Visibility == Visibility.Visible) ||
                !ResolveUnsavedSettings(IsSimpleMode, restoreOnDiscard: true)) return;
            SetMode(advanced);
        }

        private static int NewSeed() => new Random().Next(int.MinValue, int.MaxValue);

        private static int ParseSeed(string? text)
        {
            text = (text ?? "").Trim();
            if (uint.TryParse(text, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out uint hex))
                return unchecked((int)hex);
            if (int.TryParse(text, out int dec)) return dec;
            return NewSeed();
        }

        private void BtnSimpleRoll_Click(object sender, RoutedEventArgs e)
            => TxtSimpleSeed.Text = ((uint)NewSeed()).ToString("X8");

        private QuickGenerateOptions BuildQuickOptions(int? seed = null) => new()
        {
            ProfileOptions = _simpleProfileOptions.Clone(),
            PlayerCount    = (int)SldSimplePlayers.Value,
            GameType       = (QuickGameType)Math.Clamp(CmbSimpleType.SelectedIndex, 0, 5),
            Scale          = (QuickMapScale)Math.Clamp(CmbSimpleScale.SelectedIndex, 0, 3),
            Length         = (QuickGameLength)Math.Clamp(CmbSimpleLength.SelectedIndex, 0, 2),
            Chaos          = (QuickChaos)Math.Clamp(CmbSimpleChaos.SelectedIndex, 0, 2),
            BorderGuards   = (QuickGuardLevel)Math.Clamp(CmbSimpleGuards.SelectedIndex, 0, SimpleGuardsKeys.Length - 1),
            NeutralCastleFaction = SimpleCastleFactionTokens[Math.Clamp(CmbSimpleCastleFaction.SelectedIndex, 0, SimpleCastleFactionTokens.Length - 1)],
            Water          = ChkSimpleWater.IsChecked == true,
            Portals        = ChkSimplePortals.IsChecked == true,
            StrongNeutrals = ChkSimpleStrong.IsChecked == true,
            VictoryCondition = CmbSimpleVictory.SelectedIndex >= 0 && CmbSimpleVictory.SelectedIndex < KnownValues.VictoryConditionIds.Length
                ? KnownValues.VictoryConditionIds[CmbSimpleVictory.SelectedIndex]
                : "win_condition_1",
            Seed           = seed ?? ParseSeed(TxtSimpleSeed.Text),
        };

        private void BtnSimpleGenerate_Click(object sender, RoutedEventArgs e)
        {
            if (!ValidateSimpleSelections()) return;
            var opts = BuildQuickOptions();
            GeneratorSettings settings;
            MapTopology effectiveTopology;
            RmgTemplate template;
            try
            {
                settings = Olden_Era___Template_Editor.Services.Generation.RandomTemplateBuilder.Build(opts);
                template = TemplateGenerator.Generate(settings, out effectiveTopology);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or FormatException or OverflowException or JsonException)
            { MessageBox.Show(L.Get("S.Patch.OperationFailed", ex.Message), Title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            AcceptQuickResult(opts, settings, template, effectiveTopology);
        }

        private void AcceptQuickResult(QuickGenerateOptions opts, GeneratorSettings settings, RmgTemplate template, MapTopology effectiveTopology)
        {
            TxtSimpleSeed.Text = unchecked((uint)opts.Seed).ToString("X8");
            bool changedSeed = _simpleProfileOptions.TemplateSeed != settings.Seed;
            _simpleProfileOptions.TemplateSeed = settings.Seed;
            SetGeneratedResult(template, settings, effectiveTopology, opts);
            if (changedSeed) { _simpleDocument.IsDirty = true; UpdateTitle(); }
            SaveSimpleState();                                 // remember these selections for next launch
        }

        /// <summary>Toggles the optional template-structure preview in Simple mode. Hidden by default so the
        /// generator feels like a "real random map generator"; the player reveals the layout only if they wish.</summary>
        private void BtnSimpleTogglePreview_Click(object sender, RoutedEventArgs e)
        {
            if (SimplePreviewBox == null) return;
            bool show = SimplePreviewBox.Visibility != Visibility.Visible;
            SimplePreviewBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            UpdateGeneratedPreview();
            UpdateSimplePreviewToggle();
        }

        private void Brand_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double width = e.NewSize.Width;
            VersionContainer.Visibility = width < 268 ? Visibility.Collapsed : Visibility.Visible;
            TitleSeparator.Visibility = TxtWindowTitle.Visibility = width < 196 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void QuickResults_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSimplePreviewToggle();

        /// <summary>Syncs the Simple-mode preview toggle caption to the current preview visibility (re-localizable).</summary>
        private void UpdateSimplePreviewToggle()
        {
            if (BtnSimpleTogglePreview == null) return;
            bool shown = SimplePreviewBox != null && SimplePreviewBox.Visibility == Visibility.Visible;
            BtnSimpleTogglePreview.Content = L.Get(shown ? "S.Simple.HidePreview" : "S.Simple.ShowPreview");
            QuickReport.MaxHeight = Math.Clamp(QuickResults.ActualHeight - (shown ? 420 : 290), 60, shown ? 222 : 460);
        }

        private static readonly string[] SimpleLenLabelKeys = ["S.Simple.Len.Short", "S.Simple.Len.Medium", "S.Simple.Len.Long"];

        // ── Balance report (shared by the Simple summary + the Advanced result panel) ──

        /// <summary>Formats the balance report for <paramref name="template"/> as a "⚖ score + findings"
        /// block (warnings first, max 3 findings); null when the map has fewer than two players.</summary>
        private static string? FormatBalanceSummary(RmgTemplate? template, Services.Analysis.BalanceReport? report = null)
        {
            if (template is null) return null;
            report ??= Services.Analysis.TemplateBalanceReport.Analyze(template);
            if (!report.Applicable) return null;

            var sb = new System.Text.StringBuilder();
            sb.Append(L.Get(report.EconomyComparisonAvailable ? "S.Bal.Score" : "S.Patch.BalanceDensity", report.Score));
            if (report.Teams.Any(t => t.Players.Count > 1)) sb.Append("\n" + L.Get("S.Patch.BalanceTeams", report.TeamScore));
            if (report.Players.All(p => p.NearestOpponentHops > 0))
                sb.Append("\n" + L.Get("S.Plan.Routes", report.Players.Min(p => p.NearestOpponentHops), report.Players.Max(p => p.NearestOpponentHops)));
            foreach (var f in report.Findings
                .Where(f => f.Key != "S.Bal.Find.AreaBudgets")
                .OrderByDescending(f => f.Severity == Services.Analysis.BalanceSeverity.Warning)
                .Take(3))
                sb.Append("\n•  ").Append(L.Get(f.Key, f.Args));
            return sb.ToString();
        }

        /// <summary>Formats the "what's inside" content breakdown for <paramref name="template"/> as a
        /// compact 2-line block (zones-by-role + total treasure/resources); null when there are no zones.</summary>
        private static string? FormatContentSummary(RmgTemplate? template)
        {
            if (template is null) return null;
            var c = Services.Analysis.TemplateContentSummary.Analyze(template);
            if (c.ZoneCount == 0) return null;
            return L.Get("S.Content.Zones", c.ZoneCount, c.PlayerZones, c.NeutralZones + c.CastleZones, c.NeutralTowns, c.ConnectionCount)
                 + FormatEconomy(c);
        }

        private static string FormatEconomy(Services.Analysis.ContentSummary c)
        {
            return (c.HasAreaBudgets && c.TotalTreasure == 0 && c.TotalResources == 0 ? ""
                 : "\n" + L.Get("S.Content.Wealth", FormatBig(c.TotalTreasure), FormatBig(c.TotalResources)))
                 + (c.HasAreaBudgets ? "\n" + L.Get("S.Patch.AreaTotals", c.TotalTreasureAreaCoefficient, c.TotalResourcesAreaCoefficient) : "");
        }

        /// <summary>Compact human number: 1234→"1k", 2500000→"2.5M".</summary>
        private static string FormatBig(long v)
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            if (v >= 1_000_000) return (v / 1_000_000.0).ToString("0.#", ci) + "M";
            if (v >= 1_000) return (v / 1_000.0).ToString("0", ci) + "k";
            return v.ToString(ci);
        }

        /// <summary>Combined analysis block (content breakdown + balance report) shared by both modes.</summary>
        private static string? FormatAnalysis(RmgTemplate? template, Services.Analysis.BalanceReport? report = null)
        {
            var parts = new System.Collections.Generic.List<string>();
            string? content = FormatContentSummary(template);
            if (content != null) parts.Add(content);
            string? balance = FormatBalanceSummary(template, report);
            if (balance != null) parts.Add(balance);
            return parts.Count > 0 ? string.Join("\n\n", parts) : null;
        }

        /// <summary>Refreshes the Advanced-mode analysis line (content + balance) from the last generated template.</summary>
        private void UpdateBalanceReport()
        {
            if (TxtBalanceReport is null) return;
            string? text = FormatAnalysis(_generatedTemplate);
            TxtBalanceReport.Text = text ?? string.Empty;
            TxtBalanceReport.Visibility = text != null ? Visibility.Visible : Visibility.Collapsed;
        }

        internal static string DescribeLayout(GeneratorSettings settings, MapTopology topology)
        {
            if (settings.EffectiveAllianceLayout != AllianceLayout.ExistingTopology)
                return L.Get($"S.Patch.AllianceLayout.{settings.EffectiveAllianceLayout}");
            var topo = TopologyOptions.FirstOrDefault(t => t.Topology == topology);
            return topo.Label != null ? L.Get(topo.Label) : topology.ToString();
        }

        private string BuildSimpleSummary(GeneratorSettings s, QuickGenerateOptions opts)
        {
            string topoLabel = DescribeLayout(s, _generatedTopology);
            var teams = s.ProfileOptions.Alliances;
            var content = Services.Analysis.TemplateContentSummary.Analyze(_generatedTemplate);
            TxtQuickZones.Text = content.ZoneCount.ToString();
            TxtQuickTowns.Text = content.NeutralTowns.ToString();
            TxtQuickLinks.Text = content.ConnectionCount.ToString();
            QuickMetrics.Visibility = Visibility.Visible;
            string lengthLabel = L.Get(SimpleLenLabelKeys[EstimateLengthIndex(s.MapSize, opts.Length)]);

            // Solo / single-player maps are experimental: no RMG template has ever shipped with one spawn,
            // so lead with a clear "test it in-game" warning.
            string soloWarn = s.PlayerCount <= 1 ? L.Get("S.Solo.ExpWarn") + "\n\n" : "";

            string summary = soloWarn
                           + L.Get("S.Simple.Sum.Length", lengthLabel)
                           + "\n" + L.Get("S.Simple.Sum.Line", s.PlayerCount, s.MapSize, topoLabel);

            if (teams.Enabled)
            {
                var plan = Services.Generation.AlliancePlan.Resolve(s.PlayerCount, teams, s.Seed);
                summary += "\n" + L.Get("S.Plan.Composition", string.Join(" × ", plan.Groups.Select(group => group.Players.Count)));
            }
            if (s.MapSize > (opts.Scale switch { QuickMapScale.Small => 96, QuickMapScale.Medium => 160, QuickMapScale.Large => 240, _ => int.MaxValue }))
                summary += "\n" + L.Get("S.Plan.AutoSize");
            var extras = new System.Collections.Generic.List<string>();
            if (s.WaterLevel != WaterLevel.None) extras.Add(L.Get("S.Simple.Water"));
            if (s.RandomPortals && content.PortalCount == 0) summary += "\n" + L.Get("S.Plan.NoPortals");
            if (opts.StrongNeutrals || opts.GameType == QuickGameType.Pve) extras.Add(L.Get("S.Simple.StrongNeutrals"));
            if (extras.Count > 0) summary += "\n" + L.Get("S.Simple.SumExtras", string.Join(", ", extras));

            // Surface the border-guard strength the player asked for, with the actual rolled % as feedback.
            summary += "\n" + (opts.BorderGuards == QuickGuardLevel.Extreme
                ? L.Get("S.Simple.Sum.GuardsExact", s.ZoneCfg.BorderGuardStrengthPercent)
                : L.Get("S.Simple.Sum.Guards",
                    L.Get(SimpleGuardsKeys[(int)opts.BorderGuards]), s.ZoneCfg.BorderGuardStrengthPercent));

            // When the player pinned a faction for the capturable neutral castles, echo it back.
            if (!string.IsNullOrEmpty(s.NeutralCastleFaction))
            {
                int fi = System.Array.IndexOf(SimpleCastleFactionTokens, s.NeutralCastleFaction);
                if (fi > 0) summary += "\n" + L.Get("S.Simple.Sum.CastleFaction", L.Get(SimpleCastleFactionKeys[fi]));
            }

            // Flag maps beyond the recognized official sizes.
            if (s.MapSize > KnownValues.MaxOfficialMapSize)
                summary += "\n" + L.Get("S.Simple.ExpNote");

            summary += "\n" + L.Get("S.Plan.Content", content.PlayerZones, content.NeutralZones + content.CastleZones, content.PortalCount);
            summary += FormatEconomy(content);
            string? balance = FormatBalanceSummary(_generatedTemplate);
            if (balance != null) summary += "\n" + balance;
            return summary;
        }

        /// <summary>Maps map size + desired length to a 0/1/2 (short/medium/long) bucket for the summary.</summary>
        private static int EstimateLengthIndex(int mapSize, QuickGameLength length)
        {
            int sizeBucket = mapSize <= 96 ? 0 : (mapSize <= 160 ? 1 : 2);
            double score = sizeBucket + length switch
            {
                QuickGameLength.Short => -0.5,
                QuickGameLength.Long => 0.5,
                _ => 0.0,
            };
            return score < 0.5 ? 0 : (score < 1.5 ? 1 : 2);
        }

        private void BtnSimpleSave_Click(object sender, RoutedEventArgs e) => BtnSaveGenerated_Click(sender, e);

        private void BtnSimpleOpenAdvanced_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentGeneratedTemplate is null || _lastQuickSettings is null) return;
            if (!ResolveUnsavedSettings(simple: false)) return;
            var settings = SettingsSnapshotMapper.FromGeneratorSettings(_lastQuickSettings);
            _savedAdvancedSettings = ApplySettingsWithoutTracking(PrepareAdvancedSettings(settings));
            _advancedDocument.Path = null;
            _generatedForAdvancedSettings = true;
            _advancedDocument.IsDirty = true;
            _advancedDocument.TemplateOutdated = false;
            SetMode(advanced: true);
            UpdateOutdatedWarning();
            UpdateTitle();
        }

        /// <summary>Pushes the principal fields of a quick-generated settings object into the advanced
        /// controls so the user can tweak the random map by hand. Best-effort, not every field.</summary>
        private void SyncAdvancedFromSettings(GeneratorSettings s)
        {
            _advancedProfileOptions = s.ProfileOptions.Clone();
            _suppressTopologySync = true;
            try
            {
                TxtTemplateName.Text = s.TemplateName;
                SldPlayers.Value = s.PlayerCount;
                RefreshMapSizeOptions(s.MapSize);

                int topoIdx = Array.FindIndex(TopologyOptions, t => t.Topology == s.Topology);
                if (topoIdx >= 0) { CmbTopology.SelectedIndex = topoIdx; CmbMapView.SelectedIndex = topoIdx; }

                int vicIdx = Array.IndexOf(KnownValues.VictoryConditionIds, s.GameEndConditions.VictoryCondition);
                if (vicIdx >= 0) CmbVictory.SelectedIndex = vicIdx;

                int terrIdx = Array.FindIndex(TerrainOptions, t => t.Theme == s.Terrain);
                if (terrIdx >= 0) CmbTerrain.SelectedIndex = terrIdx;
                int watIdx = Array.FindIndex(WaterOptions, w => w.Level == s.WaterLevel);
                if (watIdx >= 0) CmbWaterLevel.SelectedIndex = watIdx;
                int aggIdx = Array.FindIndex(AggressionOptions, ag => ag.Level == s.MonsterAggression);
                if (aggIdx >= 0) CmbMonsterAggression.SelectedIndex = aggIdx;

                SldResourceDensity.Value     = s.ZoneCfg.ResourceDensityPercent;
                SldStructureDensity.Value    = s.ZoneCfg.StructureDensityPercent;
                SldNeutralStackStrength.Value = s.ZoneCfg.NeutralStackStrengthPercent;
                SldBorderGuardStrength.Value = s.ZoneCfg.BorderGuardStrengthPercent;
                SetAdvCastleFactionFromToken(s.NeutralCastleFaction);
                SldDiplomacy.Value           = s.NeutralDiplomacyModifier * 100.0;
                SldTerrainRoughness.Value    = s.TerrainRoughnessPercent;
                SldLakeAmount.Value          = s.LakeAmountPercent;

                // Advanced reads neutral zones ONLY from the per-tier sliders (the SldNeutral aggregate is
                // hidden in Advanced mode), so push every tier here — otherwise opening a quick map in
                // Advanced shows zero neutral zones (the reported Simple→Advanced transfer bug).
                var a = s.ZoneCfg.Advanced;
                SldNeutralLowNoCastle.Value    = a.NeutralLowNoCastleCount;
                SldNeutralLowCastle.Value      = a.NeutralLowCastleCount;
                SldNeutralMediumNoCastle.Value = a.NeutralMediumNoCastleCount;
                SldNeutralMediumCastle.Value   = a.NeutralMediumCastleCount;
                SldNeutralHighNoCastle.Value   = a.NeutralHighNoCastleCount;
                SldNeutralHighCastle.Value     = a.NeutralHighCastleCount;
                SldPlayerCastles.Value         = s.ZoneCfg.PlayerZoneCastles;
                SldNeutralCastles.Value        = s.ZoneCfg.NeutralZoneCastles;
                SldNeutral.Value = a.NeutralLowNoCastleCount + a.NeutralLowCastleCount
                                 + a.NeutralMediumNoCastleCount + a.NeutralMediumCastleCount
                                 + a.NeutralHighNoCastleCount + a.NeutralHighCastleCount;

                ChkRandomPortals.IsChecked    = s.RandomPortals;
                SldMaxPortals.Value           = s.MaxPortalConnections;
                ChkEncounterHoles.IsChecked   = s.EncounterHoles;
                ChkNoDirectPlayerConn.IsChecked = s.NoDirectPlayerConnections;
                UpdateIsolateDescVisibility();
                ChkSingleHeroMode.IsChecked = s.SingleHeroMode;
                SldHeroMin.Maximum = Math.Max(SldHeroMin.Maximum, s.HeroSettings.HeroCountMin);
                SldHeroMax.Maximum = Math.Max(SldHeroMax.Maximum, s.HeroSettings.HeroCountMax);
                SldHeroIncrement.Maximum = Math.Max(SldHeroIncrement.Maximum, s.HeroSettings.HeroCountIncrement);
                SldHeroMin.Value = s.HeroSettings.HeroCountMin;
                SldHeroMax.Value = s.HeroSettings.HeroCountMax;
                SldHeroIncrement.Value = s.HeroSettings.HeroCountIncrement;
                ChkHeroHireBan.IsChecked = s.HeroSettings.HeroHireBan;
                ChkLostStartCity.IsChecked = s.GameEndConditions.LostStartCity;
                SldLostStartCityDay.Value = s.GameEndConditions.LostStartCityDay;
                ChkLostStartHero.IsChecked = s.GameEndConditions.LostStartHero;
                ChkCityHold.IsChecked = s.GameEndConditions.CityHold;
                SldCityHoldDays.Value = s.GameEndConditions.CityHoldDays;
                ChkTournament.IsChecked = s.TournamentRules.Enabled;
                ChkTournamentSaveArmy.IsChecked = s.TournamentRules.SaveArmy;
                ChkGladiatorArena.IsChecked = s.GladiatorArenaRules.Enabled;
                ChkPlayerStartsWithCastles.IsChecked = s.PlayerStartsWithCastles;
                ChkGenerateRoads.IsChecked = s.GenerateRoads;
                ChkSpawnFootholds.IsChecked = s.SpawnRemoteFootholds;
            }
            finally { _suppressTopologySync = false; }

        }

        private async void BtnSimpleCopySeed_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(TxtSimpleSeed.Text.Trim()); }
            catch { return; } // clipboard can be transiently locked — ignore
            if (sender is Button btn)
            {
                object? prev = btn.Content;
                btn.Content = "✓";
                await System.Threading.Tasks.Task.Delay(900);
                btn.Content = prev;
            }
        }

        /// <summary>One-click save straight into the game's map_templates folder (no dialog).</summary>
        private async void BtnSimpleSaveToGame_Click(object sender, RoutedEventArgs e)
        {
            if (!await CanExportGeneratedTemplate() || CurrentGeneratedTemplate is not { } template) return;

            string? gameDir = FindOldenEraTemplatesPath();
            if (string.IsNullOrEmpty(gameDir) || !Directory.Exists(gameDir))
            {
                MessageBox.Show(L.Get("S.Simple.NoGameFolder"), L.Get("S.D.SavedTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                BtnSimpleSave_Click(sender, e); // fall back to the manual save dialog
                return;
            }

            // Ask the player what to call the map (this is the name the game shows in its picker).
            string suggested = template.Name.Trim();
            if (suggested.Length == 0) suggested = "AuroraQuick";
            var prompt = new NamePromptWindow(suggested) { Owner = this };
            if (prompt.ShowDialog() != true) return;
            string chosen = prompt.MapName;

            string fileName = chosen;
            foreach (char c in Path.GetInvalidFileNameChars()) fileName = fileName.Replace(c, '_');
            string path = Path.Combine(gameDir, fileName + ".rmg.json");

            if (File.Exists(path) && MessageBox.Show(this, L.Get("S.D.OverwriteTemplate", path),
                L.Get("S.D.SaveTplTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;

            try
            {
                var namedTemplate = TemplateRefactor.CreateEditingCopy(template);
                namedTemplate.Name = chosen;
                AtomicFile.WriteAllText(path, JsonSerializer.Serialize(namedTemplate, JsonOptions));
                RenameGeneratedTemplate(chosen);
                if (_generatedForAdvancedSettings) _advancedDocument.TemplateOutdated = true;
                _simpleDocument.IsDirty = true;
                UpdateOutdatedWarning();
                UpdateTitle();
                string message = L.Get("S.Simple.SavedToGame", path);
                try { TemplatePreviewPngWriter.Save(GetGeneratedPreview(template), TemplatePreviewPngWriter.GetSidecarPath(path)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
                {
                    MessageBox.Show(message + L.Get("S.D.SavedPreviewErr", ex.Message), L.Get("S.D.SavedTitle"),
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                MessageBox.Show(message, L.Get("S.D.SavedTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, L.Get("S.D.SavedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnSaveGenerated_Click(object sender, RoutedEventArgs e)
        {
            if (!await CanExportGeneratedTemplate() || CurrentGeneratedTemplate is not { } template) return;

            string? gameTemplatesPath = FindOldenEraTemplatesPath();

            string currentTemplateName = template.Name.Trim();

            var dlg = new SaveFileDialog
            {
                Title = L.Get("S.D.SaveTplTitle"),
                Filter = L.Get("S.D.TplFilter"),
                FileName = $"{(currentTemplateName.Length > 0 ? currentTemplateName : L.Get("S.M.014"))}.rmg.json",
                DefaultExt = ".rmg.json"
            };

            if (gameTemplatesPath != null)
                dlg.InitialDirectory = gameTemplatesPath;

            if (dlg.ShowDialog() != true) return;

            if (!IsInsideGameTemplatesFolder(dlg.FileName, gameTemplatesPath))
            {
                string expectedDesc = gameTemplatesPath != null
                    ? L.Get("S.D.ExpectedPath", gameTemplatesPath)
                    : L.Get("S.D.ExpectedStruct");
                var wrongFolderResult = MessageBox.Show(
                    L.Get("S.D.WrongFolderMsg", expectedDesc, Path.GetDirectoryName(dlg.FileName) ?? ""),
                    L.Get("S.D.WrongFolderTitle"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (wrongFolderResult != MessageBoxResult.Yes) return;
            }

            string chosenBaseName = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(dlg.FileName));
            if (!chosenBaseName.Equals(currentTemplateName, StringComparison.Ordinal))
            {
                var mismatchResult = MessageBox.Show(
                    L.Get("S.D.NameMismatchMsg", Path.GetFileName(dlg.FileName), currentTemplateName),
                    L.Get("S.D.NameMismatchTitle"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (mismatchResult != MessageBoxResult.Yes) return;
            }

            try
            {
                string json = JsonSerializer.Serialize(template, JsonOptions);
                AtomicFile.WriteAllText(dlg.FileName, json);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, L.Get("S.D.SaveErrTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            string previewPath = TemplatePreviewPngWriter.GetSidecarPath(dlg.FileName);
            string? previewError = null;
            if (ChkSavePreviewImage.IsChecked == true)
            {
                try
                {
                    TemplatePreviewPngWriter.Save(GetGeneratedPreview(template), previewPath);
                }
                catch (Exception ex)
                {
                    previewError = ex.Message;
                }
            }

            string savedMsg = L.Get("S.D.SavedMsg", dlg.FileName);
            if (ChkSavePreviewImage.IsChecked == true)
            {
                if (previewError == null)
                    savedMsg += L.Get("S.D.SavedPreview", previewPath);
                else
                    savedMsg += L.Get("S.D.SavedPreviewErr", previewError);
            }
            if (gameTemplatesPath == null)
                savedMsg += L.Get("S.D.SavedHint");

            MessageBox.Show(savedMsg, L.Get("S.D.SavedTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private GeneratorSettings BuildSettings()
        {
            var current = BuildSettingsFromUi();
            return _loadedGeneratorSnapshot is not null && _loadedSnapshotUiBaseline is not null
                ? GeneratorSettingsOverlay.Merge(_loadedGeneratorSnapshot, _loadedSnapshotUiBaseline, current) : current;
        }

        private GeneratorSettings BuildSettingsFromUi() => new()
        {
            ProfileOptions = _advancedProfileOptions.Clone(),
            Seed = _advancedProfileOptions.TemplateSeed,
            TemplateName = TxtTemplateName.Text.Trim(),
            GameMode = CmbGameMode.SelectedItem as string ?? "Classic",
            SingleHeroMode = ChkSingleHeroMode.IsChecked == true,
            PlayerCount = (int)SldPlayers.Value,
            HeroSettings = new HeroSettings
            {
                HeroCountMin = (int)SldHeroMin.Value,
                HeroCountMax = (int)SldHeroMax.Value,
                HeroCountIncrement = (int)SldHeroIncrement.Value,
                HeroHireBan = ChkHeroHireBan.IsChecked == true
            },
            MapSize = SelectedMapSize(),
            GameEndConditions = new GameEndConditions
            {
                VictoryCondition = CmbVictory.SelectedIndex >= 0 && CmbVictory.SelectedIndex < KnownValues.VictoryConditionIds.Length
                    ? KnownValues.VictoryConditionIds[CmbVictory.SelectedIndex]
                    : "win_condition_1",
                LostStartCity = ChkLostStartCity.IsChecked == true,
                LostStartCityDay = (int)SldLostStartCityDay.Value,
                LostStartHero = ChkLostStartHero.IsChecked == true,
                CityHold = ChkCityHold.IsChecked == true,
                CityHoldDays = (int)SldCityHoldDays.Value,
                HeroLighting = ChkHeroLighting.IsChecked == true,
                HeroLightingDay = HeroLightingDayValue(),
            },
            ZoneCfg = new ZoneConfiguration
            {
                NeutralZoneCount = (int)SldNeutral.Value,
                PlayerZoneCastles = (int)SldPlayerCastles.Value,
                NeutralZoneCastles = (int)SldNeutralCastles.Value,
                ResourceDensityPercent = (int)SldResourceDensity.Value,
                StructureDensityPercent = (int)SldStructureDensity.Value,
                NeutralStackStrengthPercent = (int)SldNeutralStackStrength.Value,
                BorderGuardStrengthPercent = (int)SldBorderGuardStrength.Value,
                HubZoneSize = SldHubZoneSize.Value,
                HubZoneCastles = (int)SldHubCastles.Value,
                Advanced = new AdvancedSettings
                {
                    Enabled = _advancedZoneSettings,
                    NeutralLowNoCastleCount = (int)SldNeutralLowNoCastle.Value,
                    NeutralLowCastleCount = (int)SldNeutralLowCastle.Value,
                    NeutralMediumNoCastleCount = (int)SldNeutralMediumNoCastle.Value,
                    NeutralMediumCastleCount = (int)SldNeutralMediumCastle.Value,
                    NeutralHighNoCastleCount = (int)SldNeutralHighNoCastle.Value,
                    NeutralHighCastleCount = (int)SldNeutralHighCastle.Value,
                    PlayerZoneSize = _advancedZoneSettings ? SldPlayerZoneSize.Value : 1.0,
                    NeutralZoneSize = _advancedZoneSettings ? SldNeutralZoneSize.Value : 1.0,
                    GuardRandomization = _advancedZoneSettings ? SldGuardRandomization.Value / 100.0 : 0.05,
                }
            },
            PlayerZoneMandatoryContent = BuildPlayerZoneMandatoryContentFromUi(),
            LowNeutralMandatoryContent = BuildZoneMandatoryContentFromUi(_lowNeutralMandatoryContent),
            MediumNeutralMandatoryContent = BuildZoneMandatoryContentFromUi(_mediumNeutralMandatoryContent),
            HighNeutralMandatoryContent = BuildZoneMandatoryContentFromUi(_highNeutralMandatoryContent),
            HubZoneMandatoryContent = BuildZoneMandatoryContentFromUi(_hubZoneMandatoryContent),
            // Neutral zones between players can be influenced by advanced zone settings, but is functionally independent.
            MinNeutralZonesBetweenPlayers = _advancedZoneSettings ? (int)SldMinNeutralBetweenPlayers.Value : 0,
            MatchPlayerCastleFactions = ChkMatchPlayerCastleFactions.IsChecked == true,
            PlayerStartsWithCastles   = ChkPlayerStartsWithCastles.IsChecked == true,
            NeutralCastleFaction      = AdvCastleFactionToken(),
            NoDirectPlayerConnections = ChkNoDirectPlayerConn.IsChecked == true,
            RandomPortals = ChkRandomPortals.IsChecked == true,
            MaxPortalConnections = (int)SldMaxPortals.Value,
            SpawnRemoteFootholds = ChkSpawnFootholds.IsChecked == true,
            GenerateRoads = ChkGenerateRoads.IsChecked == true,
            Topology = CmbTopology.SelectedIndex >= 0 ? TopologyOptions[CmbTopology.SelectedIndex].Topology : MapTopology.Default,
            Terrain = CmbTerrain.SelectedIndex >= 0 ? TerrainOptions[CmbTerrain.SelectedIndex].Theme : TerrainTheme.FactionBased,
            MonsterAggression = CmbMonsterAggression.SelectedIndex >= 0 ? AggressionOptions[CmbMonsterAggression.SelectedIndex].Level : MonsterAggression.Normal,
            WaterLevel = CmbWaterLevel.SelectedIndex >= 0 ? WaterOptions[CmbWaterLevel.SelectedIndex].Level : WaterLevel.None,
            NeutralDiplomacyModifier = SldDiplomacy.Value / 100.0,
            EncounterHoles = ChkEncounterHoles.IsChecked == true,
            TerrainRoughnessPercent = (int)SldTerrainRoughness.Value,
            LakeAmountPercent = (int)SldLakeAmount.Value,
            FactionLawsExpPercent = (int)SldFactionLawsExp.Value,
            AstrologyExpPercent = (int)SldAstrologyExp.Value,
            GladiatorArenaRules = new GladiatorArenaRules
            {
                Enabled = ChkGladiatorArena.IsChecked == true,
                DaysDelayStart = (int)SldGladiatorDelay.Value,
                CountDay = (int)SldGladiatorCountDay.Value
            },
            TournamentRules = new TournamentRules
            {
                Enabled = ChkTournament.IsChecked == true,
                FirstTournamentDay = (int)SldTournamentFirstTournamentDay.Value,
                Interval = (int)SldTournamentInterval.Value,
                PointsToWin = (int)SldTournamentPointsToWin.Value,
                SaveArmy = ChkTournamentSaveArmy.IsChecked == true
            },
            BannedItems        = string.Join("\n", _bannedItems.Select(e => e.Id)),
            BannedMagics       = string.Join("\n", _bannedMagics.Select(e => e.Id)),
            BannedHeroes       = string.Join("\n", _bannedHeroes.Select(e => e.Id)),
            ValueOverridesText = TxtValueOverrides.Text,
            Bonuses            = [.. _bonuses],
        };
        
        /* Creates list of ContentItems for the player zone mandatory content, according to the UI settings. */
        private List<ContentItem> BuildPlayerZoneMandatoryContentFromUi()
        {
            var result = new List<ContentItem>();

            foreach (var item in _playerZoneMandatoryContent.AllItems)
            {
                /* Some initial sanity checks*/
                if (item.Count <= 0) continue;
                if(item.SidMapping == null) continue;

                /* Parse the road distance from the UI setting. "Any" is handled separately. */
                var distance = item.RoadDistance switch
                {
                    "Next To" => DistancePresets.NextTo,
                    "Near" => DistancePresets.Near,
                    "Far" => DistancePresets.Far,
                    "Very Far" => DistancePresets.VeryFar,
                    _ => DistancePresets.Medium
                };

                for (int i = 0; i < item.Count; i++)
                {
                    if (item.IsGroup)
                    {
                        var groupItem = new ContentItem
                        {
                            IncludeLists = new List<string> { item.SidMapping.Sid },
                            IsGuarded = item.IsGuarded
                        };

                        if (item.RoadDistance != "Any")
                        {
                            groupItem.Rules = new List<ContentPlacementRule>
                            {
                                RulePresets.RoadDistance(distance)
                            };
                        }

                        result.Add(groupItem);
                        continue;
                    }

                    var builder = ContentItemBuilder
                        .Create(item.SidMapping.Sid)
                        .Guarded(item.IsGuarded);
                    
                    if(_playerZoneMandatoryContent.mines.Contains(item))
                        builder.Mine();
                    
                    if (item.NearCastle)
                        builder.AddRule(RulePresets.NearCastle());

                    /* Do not include road placement for "Any" distance */
                    if(item.RoadDistance != "Any")
                        builder.RoadDistance(distance);
                    
                    result.Add(builder.Build());
                }
            }

            return result;
        }

        /* Generic version of BuildPlayerZoneMandatoryContentFromUi for neutral/hub zone collections. */
        private static List<ContentItem> BuildZoneMandatoryContentFromUi(ZoneMandatoryContent content)
        {
            var result = new List<ContentItem>();

            foreach (var item in content.AllItems)
            {
                if (item.Count <= 0) continue;
                if (item.SidMapping == null) continue;

                var distance = item.RoadDistance switch
                {
                    "Next To" => DistancePresets.NextTo,
                    "Near" => DistancePresets.Near,
                    "Far" => DistancePresets.Far,
                    "Very Far" => DistancePresets.VeryFar,
                    _ => DistancePresets.Medium
                };

                for (int i = 0; i < item.Count; i++)
                {
                    if (item.IsGroup)
                    {
                        var groupItem = new ContentItem
                        {
                            IncludeLists = new List<string> { item.SidMapping.Sid },
                            IsGuarded = item.IsGuarded
                        };

                        if (item.RoadDistance != "Any")
                        {
                            groupItem.Rules = new List<ContentPlacementRule>
                            {
                                RulePresets.RoadDistance(distance)
                            };
                        }

                        result.Add(groupItem);
                        continue;
                    }

                    var builder = ContentItemBuilder
                        .Create(item.SidMapping.Sid)
                        .Guarded(item.IsGuarded);

                    if (content.mines.Contains(item))
                        builder.Mine();

                    if (item.NearCastle)
                        builder.AddRule(RulePresets.NearCastle());

                    if (item.RoadDistance != "Any")
                        builder.RoadDistance(distance);

                    result.Add(builder.Build());
                }
            }

            return result;
        }

        /// <summary>
        /// Serializes a zone's UI rows directly as <see cref="ZoneContentRowSave"/> records,
        /// preserving Count and row identity so that two separate sawmill rows remain two rows
        /// after a round-trip (unlike the legacy ContentItem expansion path).
        /// </summary>
        private static List<ZoneContentRowSave> BuildZoneContentRows(ZoneMandatoryContent content)
        {
            var rows = new List<ZoneContentRowSave>();
            foreach (var item in content.AllItems)
            {
                if (item.SidMapping == null) continue;
                rows.Add(new ZoneContentRowSave
                {
                    Sid          = item.SidMapping.Sid,
                    Count        = item.Count,
                    IsGroup      = item.IsGroup,
                    IsGuarded    = item.IsGuarded,
                    NearCastle   = item.NearCastle,
                    RoadDistance = item.RoadDistance ?? "Any",
                    IsMine       = content.mines.Contains(item),
                });
            }
            return rows;
        }

        /* Helper function for checking if a SID belongs to a content item group */
        private static bool IsContentItemGroupSid(string sid, List<SidMapping> groupItems)
            => groupItems.Any(item => string.Equals(item.Sid, sid, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Returns true when
        /// (including any sub-folders, since the game supports those).
        /// If <paramref name="gameTemplatesPath"/> was resolved, a prefix match is used.
        /// Otherwise the chosen directory is checked against the known folder-structure tail
        /// <c>HeroesOldenEra_Data\StreamingAssets\map_templates</c>.
        /// </summary>
        private static bool IsInsideGameTemplatesFolder(string filePath, string? gameTemplatesPath)
        {
            string chosenDir = Path.GetDirectoryName(filePath) ?? string.Empty;

            if (gameTemplatesPath != null)
            {
                // Normalise both paths to ensure consistent separator and casing comparison.
                string normalised = Path.GetFullPath(chosenDir);
                string expected   = Path.GetFullPath(gameTemplatesPath);
                // Accept the folder itself or any sub-folder inside it.
                return normalised.Equals(expected, StringComparison.OrdinalIgnoreCase)
                    || normalised.StartsWith(expected + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }

            // Game not found via registry/fallback paths — match on the known folder-structure tail.
            const string expectedTail = @"HeroesOldenEra_Data\StreamingAssets\map_templates";
            return chosenDir.EndsWith(expectedTail, StringComparison.OrdinalIgnoreCase)
                || chosenDir.Contains(expectedTail + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Tries to locate the Olden Era map_templates folder via the Steam registry.
        /// Returns null if the game installation cannot be found.
        /// </summary>
        private static string? FindOldenEraTemplatesPath()
            => Services.GameData.GameInstallationService.Instance.Discover()?.TemplatesPath;
        private void ChkSavePreviewImage_Click(object sender, RoutedEventArgs e)
        {
            if (ChkSavePreviewImage.IsChecked == true)
            {
                ImgPreview.Visibility = Visibility.Visible;
                lblNoPreview.Visibility = Visibility.Collapsed;

            }
            else
            {
                ImgPreview.Visibility = Visibility.Collapsed;
                lblNoPreview.Visibility = Visibility.Visible;
            }
        }

        private void PlayerZonesScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            // Walk headers from last to first; show the sticky row for the last one
            // whose top edge has scrolled above the viewport top.
            var headers = new[]
            {
                (Element: TxtHeaderHeroImprovementStructures, Sticky: StickyHeroImprovementStructures),
                (Element: TxtHeaderUtilityStructures, Sticky: StickyUtilityStructures),
                (Element: TxtHeaderResourceBanks, Sticky: StickyResourceBanks),
                (Element: TxtHeaderUnitRecruitment, Sticky: StickyUnitRecruitment),
                (Element: TxtHeaderTreasures,     Sticky: StickyTreasures),
                (Element: TxtHeaderMines,         Sticky: StickyMines),
            };

            System.Windows.Controls.DockPanel? active = null;
            foreach (var (element, sticky) in headers)
            {
                var pos = element.TranslatePoint(new System.Windows.Point(0, 0), PlayerZonesScrollViewer);
                if (pos.Y < 0)
                {
                    active = sticky;
                    break;
                }
            }

            // If nothing has scrolled out of view, hide the sticky panel entirely (no duplication).
            if (active == null)
            {
                StickyHeaderPanel.Visibility = Visibility.Collapsed;
                return;
            }

            StickyHeaderPanel.Visibility   = Visibility.Visible;
            StickyMines.Visibility         = Visibility.Collapsed;
            StickyTreasures.Visibility     = Visibility.Collapsed;
            StickyUnitRecruitment.Visibility = Visibility.Collapsed;
            StickyResourceBanks.Visibility = Visibility.Collapsed;
            StickyUtilityStructures.Visibility = Visibility.Collapsed;
            StickyHeroImprovementStructures.Visibility = Visibility.Collapsed;
            active.Visibility              = Visibility.Visible;
        }



    }
}
