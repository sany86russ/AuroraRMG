using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Olden_Era___Template_Editor.Models;
using OldenEraTemplateEditor.Models;
using OldenEraTemplateEditor.Services.ContentManagement;

namespace Olden_Era___Template_Editor.Services.Generation
{
    /// <summary>
    /// The engine of Simple Mode / Quick Generate. Turns a handful of player-facing
    /// <see cref="QuickGenerateOptions"/> (plus a deterministic <see cref="QuickGenerateOptions.Seed"/>)
    /// into a complete <see cref="GeneratorSettings"/> by randomising every advanced knob within
    /// safe, curated ranges keyed to the player's choices — so each seed yields a genuinely
    /// different locally validated configuration, not one of a fixed set of presets.
    /// <para>
    /// The mapping is fully deterministic: the same options + seed always produce the same
    /// <see cref="GeneratorSettings"/>. The seed also drives <see cref="TemplateGenerator"/>'s own
    /// placement RNG; this does not reproduce the game's later map-generation randomness.
    /// </para>
    /// </summary>
    public static class RandomTemplateBuilder
    {
        private static readonly TerrainTheme[] SingleBiomes =
        [
            TerrainTheme.Grass, TerrainTheme.Snow, TerrainTheme.Lava, TerrainTheme.Sand,
            TerrainTheme.Dirt, TerrainTheme.Deathland, TerrainTheme.Autumn
        ];

        /// <summary>Builds a full <see cref="GeneratorSettings"/> from the simple options.</summary>
        public static GeneratorSettings Build(QuickGenerateOptions opts)
        {
            ArgumentNullException.ThrowIfNull(opts);
            var rng = new Random(opts.Seed);

            bool solo = opts.GameType == QuickGameType.Solo;
            int playerCount = opts.GameType == QuickGameType.Team && (opts.ProfileOptions.UsesVersionedRules || opts.ProfileOptions.Alliances.Enabled)
                ? Math.Clamp(opts.PlayerCount, 2, 8) : NormalisePlayerCount(opts.GameType, opts.PlayerCount);
            // Solo forces the "capture & hold a neutral city" goal — the only RMG win condition that reads as
            // an RPG objective ("take this city and you win"). Everything else stays as the player picked.
            string victory = solo ? "win_condition_5" : ResolveVictory(opts.VictoryCondition);
            bool tournament = victory == "win_condition_6";
            if (tournament && opts.ProfileOptions.Alliances.Enabled && (playerCount != 2
                || AlliancePlan.Resolve(playerCount, opts.ProfileOptions.Alliances, opts.Seed).Groups.Any(g => g.Players.Count != 1)))
                throw new ArgumentException("Tournament needs two opposing individual players. Select another victory condition for the requested teams.");
            if (tournament) playerCount = 2; // Legacy tournament = two isolated 1v1 clusters.

            int mapSize = PickMapSize(opts.Scale, opts.Length, playerCount, rng, opts.ProfileOptions.UsesVersionedRules);
            if (opts.ProfileOptions.UsesRoutePlanning && !tournament && opts.GameType == QuickGameType.Lanes)
                mapSize = Math.Max(mapSize, MinSizeForZones(playerCount * 3 + 1));
            // Lanes and Solo ARE topology choices, so they bypass the random topology pool (no rng draw for
            // them). Every other type keeps its exact historical draw → existing seeds stay byte-identical.
            MapTopology topology = opts.GameType switch
            {
                QuickGameType.Lanes => MapTopology.Lanes,
                QuickGameType.Solo  => MapTopology.Balanced, // concentric rings → the hold-city target sits central
                _ => PickTopology(opts.GameType, opts.Chaos, rng),
            };

            var settings = new GeneratorSettings
            {
                ProfileOptions = opts.ProfileOptions.Clone(),
                TemplateName = ResolveName(opts, tournament),
                GameMode = "Classic",
                SingleHeroMode = false,
                PlayerCount = playerCount,
                MapSize = mapSize,
                Topology = topology,
                Seed = opts.Seed, // so TemplateGenerator reproduces the same map for this seed

                HeroSettings = BuildHeroSettings(rng),
                GenerateRoads = true,
                MatchSpawnTerrainToFaction = true,            // each player's home terrain matches their faction
                PlayerZoneMandatoryContent = DefaultPlayerMines(), // guarantee starter mines, not just resource piles
                SpawnRemoteFootholds = true,
                NoDirectPlayerConnections = opts.GameType == QuickGameType.Duel,
                RandomPortals = opts.Portals,
                MaxPortalConnections = opts.Portals ? rng.Next(8, 33) : 32,
                Terrain = PickTerrain(opts.Chaos, rng),
                MonsterAggression = PickAggression(opts, rng),
                NeutralDiplomacyModifier = PickDiplomacy(opts, rng),
                WaterLevel = opts.Water ? PickWater(opts.Chaos, rng) : WaterLevel.None,
                EncounterHoles = opts.Chaos == QuickChaos.Wild && rng.NextDouble() < 0.3,
                TerrainRoughnessPercent = PickPercent(80, 140, opts.Chaos, rng),
                LakeAmountPercent = opts.Water ? PickPercent(100, 200, opts.Chaos, rng) : PickPercent(60, 120, opts.Chaos, rng),
                FactionLawsExpPercent = 100,
                AstrologyExpPercent = 100,
                GameEndConditions = new GameEndConditions { VictoryCondition = victory, CityHoldDays = solo ? 1 : 6 },
                TournamentRules = new TournamentRules { Enabled = tournament },
                NeutralCastleFaction = ResolveNeutralCastleFaction(opts.NeutralCastleFaction),
            };

            ConfigureZones(settings, opts, playerCount, mapSize, victory, rng);

            // NOTE: seed landmarks LAST so these rng draws come after every structural decision — that
            // keeps a given seed's map structure byte-for-byte unchanged vs. before this feature; only
            // the guaranteed landmark content is added on top.
            SeedSignatureLandmarks(settings, rng);
            if (opts.GameType == QuickGameType.Team)
            {
                if (tournament) throw new ArgumentException("Team games cannot use the verified two-player individual tournament profile.");
                settings.ProfileOptions.Alliances.Enabled = true;
            }
            if (opts.ProfileOptions.UsesVersionedRules) settings.HeroSettings.HeroCountMax = Math.Min(10, settings.HeroSettings.HeroCountMax);
            settings.ProfileOptions.TemplateSeed = opts.Seed;
            if (settings.ProfileOptions.UsesRoutePlanning)
            {
                var prepared = GenerationProfileApplier.Prepare(settings, out var plan);
                int zones = RoutePlan.TeamZoneCount(prepared, plan,
                    playerCount + prepared.ZoneCfg.NeutralZoneCount + RoutePlan.HubCount(prepared));
                settings.MapSize = Math.Max(mapSize, MinSizeForZones(zones));
            }
            return settings;
        }

        // ── Curated landmarks (Phase 2: make a quick map feel "designed", not just budget-filled) ────

        // Signature high-end encounters. Per the real templates + ZoneContentManager tier notes, ONLY
        // high zones carry these. All are uncapped in contentCountLimits, so forcing one never conflicts
        // with a limit. Shapes mirror the game's own mandatory items (bare sid, engine-guarded internally).
        private static readonly string[] HighLandmarks =
            ["dragon_utopia", "research_laboratory", "unstable_ruins", "eternal_dragon"];

        // Mid-tier signature anchor (confirmed as mandatory content in the real corpus).
        private static readonly string[] MediumLandmarks =
            ["orb_observatory"];

        /// <summary>
        /// Adds one guaranteed signature landmark to the medium- and high-tier neutral mandatory-content
        /// lists. The generator only consumes a tier's list when a zone of that tier exists, so this is
        /// purely additive and safe on any map. Deterministic: same seed → same landmark.
        /// </summary>
        private static void SeedSignatureLandmarks(GeneratorSettings settings, Random rng)
        {
            settings.HighNeutralMandatoryContent.Add(Landmark(HighLandmarks[rng.Next(HighLandmarks.Length)]));
            settings.MediumNeutralMandatoryContent.Add(Landmark(MediumLandmarks[rng.Next(MediumLandmarks.Length)]));
        }

        /// <summary>A minimal, real-shaped mandatory landmark: bare sid, not RMG-guarded (it guards itself),
        /// no name (nothing references it) and no placement rules (placed anywhere in the zone).</summary>
        private static ContentItem Landmark(string sid) =>
            ContentItemBuilder.Create(sid).Guarded(false).Build();

        /// <summary>Standard guarded starter mines (Wood, Ore, Gold) anchored in every player's spawn zone,
        /// so a quick map has a real, ownable economy — not just one-shot resource piles that only reward
        /// the first visiting hero. Mirrors the Advanced default (`Presets.DefaultPlayerMines`) — the proven,
        /// in-range shape.</summary>
        private static List<ContentItem> DefaultPlayerMines() =>
        [
            ContentItemBuilder.Create(ContentIds.MineWood.Sid).WithName("name_mine_wood").Mine().Guarded().Build(),
            ContentItemBuilder.Create(ContentIds.MineOre.Sid).WithName("name_mine_ore").Mine().Guarded().Build(),
            ContentItemBuilder.Create(ContentIds.MineGold.Sid).WithName("name_mine_gold").Mine().Guarded().Build(),
        ];

        // ── Players / size / topology ─────────────────────────────────────────────

        private static int NormalisePlayerCount(QuickGameType type, int requested)
        {
            if (type == QuickGameType.Solo) return 1; // experimental single-player: exactly one spawn, no AI
            int pc = Math.Clamp(requested, 2, 8);
            return type switch
            {
                QuickGameType.Duel => 2,
                QuickGameType.Team => Math.Max(2, pc - (pc % 2)), // nearest even ≥ 2
                _ => pc,
            };
        }

        private static int PickMapSize(QuickMapScale scale, QuickGameLength length, int playerCount, Random rng, bool currentProfile = false)
        {
            int[] band = scale switch
            {
                QuickMapScale.Small => [64, 80, 96],
                QuickMapScale.Large => [176, 192, 208, 240],
                // Experimental large maps (above the official 240 cap). Biased to the 300–400
                // sweet spot players ask for; the game engine handles these even though no
                // official template ships at this size.
                QuickMapScale.Huge => currentProfile ? [256] : [256, 288, 320, 352, 384, 400],
                _ => [112, 128, 144, 160],
            };
            // Game length biases the pick within the band: short → smaller end, long → larger end.
            int idx = length switch
            {
                QuickGameLength.Short => rng.Next(0, Math.Max(1, band.Length / 2)),
                QuickGameLength.Long => rng.Next((band.Length + 1) / 2, band.Length),
                _ => rng.Next(0, band.Length),
            };
            int size = band[Math.Clamp(idx, 0, band.Length - 1)];

            // Don't let the player zones alone overcrowd a small map (the editor warns below
            // 1024 map-area per zone). Bump to the smallest official size that fits the players
            // plus at least one neutral zone — so e.g. 8 players never land on 64×64.
            return Math.Max(size, MinSizeForZones(playerCount + 1));
        }

        /// <summary>Smallest official map size giving ≥ 1024 area per zone for <paramref name="zones"/> zones.</summary>
        private static int MinSizeForZones(int zones)
        {
            foreach (int s in KnownValues.MapSizes) // ascending
                if ((long)s * s / Math.Max(1, zones) >= 1024) return s;
            return KnownValues.MapSizes[^1];
        }

        private static MapTopology PickTopology(QuickGameType type, QuickChaos chaos, Random rng)
        {
            var pool = type switch
            {
                QuickGameType.Duel => new List<MapTopology> { MapTopology.Default, MapTopology.Chain, MapTopology.HubAndSpoke, MapTopology.Balanced },
                QuickGameType.Pve => new List<MapTopology> { MapTopology.HubAndSpoke, MapTopology.Balanced, MapTopology.Default },
                QuickGameType.Team => new List<MapTopology> { MapTopology.Balanced, MapTopology.SharedWeb, MapTopology.Default },
                _ => new List<MapTopology> { MapTopology.Default, MapTopology.Balanced, MapTopology.HubAndSpoke },
            };
            if (chaos == QuickChaos.Wild)
                pool.Add(MapTopology.Random);
            return pool[rng.Next(pool.Count)];
        }

        // ── Environment ───────────────────────────────────────────────────────────

        private static TerrainTheme PickTerrain(QuickChaos chaos, Random rng)
        {
            double r = rng.NextDouble();
            return chaos switch
            {
                QuickChaos.Tame => r < 0.8 ? TerrainTheme.FactionBased : RandomBiome(rng),
                QuickChaos.Wild => r < 0.4 ? TerrainTheme.Random : (r < 0.8 ? RandomBiome(rng) : TerrainTheme.FactionBased),
                _ => r < 0.6 ? TerrainTheme.FactionBased : (r < 0.9 ? RandomBiome(rng) : TerrainTheme.Random),
            };
        }

        private static TerrainTheme RandomBiome(Random rng) => SingleBiomes[rng.Next(SingleBiomes.Length)];

        private static MonsterAggression PickAggression(QuickGenerateOptions opts, Random rng)
        {
            if (opts.StrongNeutrals || opts.GameType == QuickGameType.Pve)
                return rng.NextDouble() < 0.75 ? MonsterAggression.Aggressive : MonsterAggression.Normal;
            return opts.Chaos switch
            {
                QuickChaos.Tame => rng.NextDouble() < 0.5 ? MonsterAggression.Passive : MonsterAggression.Normal,
                QuickChaos.Wild => (MonsterAggression)rng.Next(0, 3),
                _ => MonsterAggression.Normal,
            };
        }

        private static double PickDiplomacy(QuickGenerateOptions opts, Random rng)
        {
            // Engine default is -0.5 (lower = neutrals less willing to join the player).
            double v = opts.StrongNeutrals || opts.GameType == QuickGameType.Pve
                ? -0.5 - rng.NextDouble() * 0.25   // -0.75 .. -0.5
                : -0.5 + rng.NextDouble() * 0.25;  // -0.5 .. -0.25
            return Math.Round(v, 2);
        }

        private static WaterLevel PickWater(QuickChaos chaos, Random rng)
        {
            // Wild biases toward wider water; otherwise even across the three non-None levels.
            if (chaos == QuickChaos.Wild)
                return rng.NextDouble() < 0.5 ? WaterLevel.Large : WaterLevel.Medium;
            return (WaterLevel)rng.Next(1, 4); // Small / Medium / Large
        }

        // ── Heroes / victory ────────────────────────────────────────────────────────

        private static HeroSettings BuildHeroSettings(Random rng)
        {
            int min = rng.Next(2, 5);            // 2..4
            int max = Math.Clamp(min + rng.Next(3, 8), min, 12); // min+3 .. min+7, capped 12
            return new HeroSettings { HeroCountMin = min, HeroCountMax = max, HeroCountIncrement = 1, HeroHireBan = false };
        }

        /// <summary>Validates the requested win condition against the known set; falls back to classic.</summary>
        private static string ResolveVictory(string? id) =>
            Array.IndexOf(KnownValues.VictoryConditionIds, id) >= 0 ? id! : "win_condition_1";

        /// <summary>
        /// Validates a requested neutral-castle faction token. Empty / "Random" / anything not in the
        /// engine's faction list resolves to "" (the engine picks a random faction — historical behaviour,
        /// so an unset value keeps a seed byte-identical). A real faction token is passed through verbatim.
        /// </summary>
        private static string ResolveNeutralCastleFaction(string? token)
        {
            if (string.IsNullOrWhiteSpace(token) || token.Equals("Random", StringComparison.OrdinalIgnoreCase))
                return "";
            foreach (var f in KnownValues.FromListFactionArgs)
                if (f != "Random" && f.Equals(token, StringComparison.OrdinalIgnoreCase))
                    return f;
            return "";
        }

        // ── Zones / neutrals / density ──────────────────────────────────────────────

        private static void ConfigureZones(GeneratorSettings settings, QuickGenerateOptions opts, int playerCount, int mapSize, string victory, Random rng)
        {
            bool dense = opts.StrongNeutrals || opts.GameType == QuickGameType.Pve;

            var cfg = settings.ZoneCfg;
            cfg.PlayerZoneCastles = 1;
            cfg.NeutralZoneCastles = rng.Next(1, 3); // 1..2
            cfg.ResourceDensityPercent = PickPercent(LengthBase(opts.Length, 80, 100, 120), LengthBase(opts.Length, 110, 130, 170), opts.Chaos, rng);
            cfg.StructureDensityPercent = PickPercent(LengthBase(opts.Length, 80, 95, 110), LengthBase(opts.Length, 110, 125, 160), opts.Chaos, rng);
            cfg.NeutralStackStrengthPercent = dense ? PickPercent(130, 220, opts.Chaos, rng) : PickPercent(80, 130, opts.Chaos, rng);
            cfg.BorderGuardStrengthPercent = PickBorderGuardStrength(opts.BorderGuards, opts.Chaos, rng);

            // How many neutral zones can the map hold? Two hard limits quick maps respect:
            //   - at most (32 - players) zones: a deliberate quick-map cap kept at 32 even though the
            //     generator itself now names up to 48 — raising it would change every existing seed;
            //   - each zone needs ≥ 1024 map area, else the UI flags the template as overcrowded.
            int areaCap = (mapSize * mapSize) / 1024 - playerCount;
            int maxNeutrals = Math.Max(0, Math.Min(32 - playerCount, areaCap));

            double lengthFactor = opts.Length switch
            {
                QuickGameLength.Short => 0.8,
                QuickGameLength.Long => 1.8,
                _ => 1.3,
            };
            int target = (int)Math.Round(playerCount * lengthFactor);
            if (opts.GameType == QuickGameType.Duel) target += 1; // duels still want a contested middle
            // Lanes want depth: ~2 tiered zones per player's corridor plus the one shared arena, so a
            // lane reads bronze→silver→gold rather than collapsing to a single mid zone (clamped by maxNeutrals).
            if (opts.GameType == QuickGameType.Lanes) target = Math.Max(target, playerCount * 2 + 1);
            // Solo has a single player, so the default (players × factor ≈ 1) leaves almost nothing to explore.
            // Give the lone hero a real world to roam: several tiered neutral zones (clamped by area below).
            if (opts.GameType == QuickGameType.Solo) target = Math.Max(target, 6);

            // Some win conditions need a minimum number of neutral zones:
            //   City Hold (_5)   → a neutral hold city;   Tournament (_6) → neutrals to split per cluster.
            int floor = opts.GameType == QuickGameType.Duel ? 1 : 0;
            if (victory == "win_condition_5") floor = Math.Max(floor, 1);
            if (victory == "win_condition_6") floor = Math.Max(floor, 2);

            target += rng.Next(-1, 2); // ±1 jitter
            int neutrals = Math.Clamp(target, Math.Min(floor, maxNeutrals), maxNeutrals);
            // Give every player two corridor zones before the shared arena. Jitter would give a
            // single player a shorter or longer route on a map selected specifically for even lanes.
            bool lanes = opts.ProfileOptions.UsesRoutePlanning && opts.GameType == QuickGameType.Lanes && victory != "win_condition_6";
            if (lanes) neutrals = playerCount * 2 + 1;
            if (lanes && opts.ProfileOptions.Symmetry == MapSymmetry.EqualStarts)
            {
                // Rounding a global castle fraction gives some corridors two towns and others
                // none. Repeat a low approach and a medium castle at the same depth in each lane.
                cfg.Advanced.NeutralLowNoCastleCount = playerCount;
                cfg.Advanced.NeutralMediumCastleCount = playerCount;
                cfg.NeutralZoneCastles = opts.Length == QuickGameLength.Long ? cfg.NeutralZoneCastles : 1;
                if (victory == "win_condition_5" || opts.Length == QuickGameLength.Long)
                    cfg.Advanced.NeutralHighCastleCount = 1;
                else cfg.Advanced.NeutralHighNoCastleCount = 1;
            }
            else if (victory == "win_condition_6" && opts.ProfileOptions.UsesRoutePlanning)
            {
                // Generate a single side, then give both isolated players the same tier and town counts.
                int perSide = Math.Max(1, neutrals / 2);
                DistributeNeutrals(cfg.Advanced, perSide, dense, opts.Length, true);
                var half = cfg.Advanced;
                half.NeutralLowNoCastleCount *= 2; half.NeutralLowCastleCount *= 2;
                half.NeutralMediumNoCastleCount *= 2; half.NeutralMediumCastleCount *= 2;
                half.NeutralHighNoCastleCount *= 2; half.NeutralHighCastleCount *= 2;
                neutrals = perSide * 2;
            }
            else DistributeNeutrals(cfg.Advanced, neutrals, dense, opts.Length, opts.ProfileOptions.UsesRoutePlanning);

            // City Hold needs the hold city to be an actual castle zone — guarantee one.
            if (victory == "win_condition_5" && neutrals > 0)
            {
                var adv = cfg.Advanced;
                int castles = adv.NeutralLowCastleCount + adv.NeutralMediumCastleCount + adv.NeutralHighCastleCount;
                if (castles == 0)
                {
                    if (adv.NeutralMediumNoCastleCount > 0) { adv.NeutralMediumNoCastleCount--; adv.NeutralMediumCastleCount++; }
                    else if (adv.NeutralHighNoCastleCount > 0) { adv.NeutralHighNoCastleCount--; adv.NeutralHighCastleCount++; }
                    else if (adv.NeutralLowNoCastleCount > 0) { adv.NeutralLowNoCastleCount--; adv.NeutralLowCastleCount++; }
                }
            }

            cfg.Advanced.Enabled = neutrals > 0;
            cfg.NeutralZoneCount = neutrals; // kept in sync for the simple-mode summary / UI
        }

        /// <summary>Splits <paramref name="total"/> neutral zones across the six low/medium/high × castle tiers.</summary>
        private static void DistributeNeutrals(AdvancedSettings adv, int total, bool dense, QuickGameLength length, bool planned)
        {
            adv.NeutralLowNoCastleCount = adv.NeutralLowCastleCount = 0;
            adv.NeutralMediumNoCastleCount = adv.NeutralMediumCastleCount = 0;
            adv.NeutralHighNoCastleCount = adv.NeutralHighCastleCount = 0;
            if (total <= 0) return;

            // Quality weights: normal maps lean low/medium; dense (strong-neutral / PvE) maps lean medium/high.
            (double low, double med, double high) w = dense ? (0.2, 0.4, 0.4) : (0.4, 0.4, 0.2);
            int lowN = (int)Math.Round(total * w.low);
            int medN = (int)Math.Round(total * w.med);
            int highN = total - lowN - medN; // remainder keeps the sum exact
            if (highN < 0) { medN += highN; highN = 0; }

            // Longer games + dense maps place more castle zones; weight ~0.3 (0.45 for long).
            double castleFraction = length == QuickGameLength.Long ? 0.45 : 0.3;
            int CastleSplit(int n) => Math.Clamp((int)Math.Round(n * castleFraction), 0, n);

            int lowC = CastleSplit(lowN), medC = CastleSplit(medN), highC = CastleSplit(highN);
            if (planned)
            {
                // Allocate an exact rounded total. Independent per-tier rounding can turn a
                // three-zone map into a map with no castles or overfill a four-zone map.
                int[] counts = [lowN, medN, highN];
                int[] castles = counts.Select(n => (int)Math.Floor(n * castleFraction)).ToArray();
                int remainder = CastleSplit(total) - castles.Sum();
                foreach (int i in new[] { 1, 2, 0 }.OrderByDescending(i => counts[i] * castleFraction - castles[i]).Take(remainder).ToArray())
                    castles[i]++;
                (lowC, medC, highC) = (castles[0], castles[1], castles[2]);
            }
            adv.NeutralLowNoCastleCount = lowN - lowC; adv.NeutralLowCastleCount = lowC;
            adv.NeutralMediumNoCastleCount = medN - medC; adv.NeutralMediumCastleCount = medC;
            adv.NeutralHighNoCastleCount = highN - highC; adv.NeutralHighCastleCount = highC;
        }

        // ── Helpers ─────────────────────────────────────────────────────────────────

        /// <summary>
        /// Border-guard strength band for the player's chosen gate level — the strength of the monster
        /// guards on zone borders. <see cref="QuickGuardLevel.Normal"/> keeps the historical 80–140% band
        /// at the same single rng draw, so a given seed's map stays byte-identical to before this control
        /// existed; the other levels shift the band so the player can dial the border "fence" up or down.
        /// Exactly one rng draw in every branch (the seed contract relies on that).
        /// </summary>
        private static int PickBorderGuardStrength(QuickGuardLevel level, QuickChaos chaos, Random rng) => level switch
        {
            QuickGuardLevel.Weak       => PickPercent(45, 80, chaos, rng),    // soft gates — early rushes get through
            QuickGuardLevel.Strong     => PickPercent(150, 220, chaos, rng),  // tough gates
            QuickGuardLevel.Fortress   => PickPercent(230, 300, chaos, rng),  // a real wall — keeps rushers out for weeks
            QuickGuardLevel.Impassable => PickPercent(300, 500, chaos, rng),  // an impassable wall — a high-difficulty AI grinds its own land for weeks
            QuickGuardLevel.Extreme    => rng.Next(800, 801),                 // exactly 800%, still consumes one draw to preserve the rest of the map
            _                          => PickPercent(80, 140, chaos, rng),   // Normal — unchanged historical band
        };

        /// <summary>Picks a percentage in [min,max]; <see cref="QuickChaos.Wild"/> widens the band by 20%.</summary>
        private static int PickPercent(int min, int max, QuickChaos chaos, Random rng)
        {
            if (chaos == QuickChaos.Wild)
            {
                int pad = (max - min) / 5;
                min = Math.Max(20, min - pad);
                max += pad;
            }
            else if (chaos == QuickChaos.Tame)
            {
                int squeeze = (max - min) / 4;
                min += squeeze;
                max -= squeeze;
            }
            if (max <= min) return min;
            return rng.Next(min, max + 1);
        }

        private static int LengthBase(QuickGameLength length, int shortV, int medV, int longV) =>
            length switch { QuickGameLength.Short => shortV, QuickGameLength.Long => longV, _ => medV };

        private static string ResolveName(QuickGenerateOptions opts, bool tournament)
        {
            if (!string.IsNullOrWhiteSpace(opts.TemplateName))
                return opts.TemplateName!.Trim();
            string type = opts.GameType switch
            {
                _ when tournament && opts.ProfileOptions.UsesRoutePlanning => "Tournament",
                QuickGameType.Lanes when opts.ProfileOptions.UsesRoutePlanning => "Lanes",
                QuickGameType.Solo when opts.ProfileOptions.UsesRoutePlanning => "Solo",
                QuickGameType.Duel => "Duel",
                QuickGameType.Pve => "PvE",
                QuickGameType.Team => "Team",
                _ => "FFA",
            };
            // Latin name keyed to the seed so it's recognisable and shareable.
            return $"Quick {type} {opts.Seed.ToString("X8", CultureInfo.InvariantCulture)}";
        }
    }
}
