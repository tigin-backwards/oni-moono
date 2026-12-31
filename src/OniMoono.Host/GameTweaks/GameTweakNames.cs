#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace OniMoono.Host.GameTweaks
{
    /// A row's measured gain, as a player would put it ("autosave freeze ~12 s → ~5 s on a large
    /// colony"), with where it comes from so it can be refreshed: the colony, the platform and
    /// when it was measured, and the document holding the measurement. `Key`: its translation
    /// key's last part (STRINGS.MOONO.TWEAKS.GAINS.KEY, TweakStrings).
    internal sealed record TweakGain(string Key, string Effect, string Colony, string Platform, string Measured, string Source);

    /// A section of the Moono Tweaks screen. `Key`: its translation key's last part
    /// (STRINGS.MOONO.TWEAKS.GROUPS.KEY, TweakStrings). `Gain`: one shared by all of its rows
    /// (the save tweaks are measured together). `ChangesGameplay`: its tweaks change what the game
    /// does (left out of `exact`, off by default but where OnByDefault; the heading in the warning
    /// color, with a note under it).
    internal sealed record TweakGroup(string Key, string Title, TweakGain? Gain = null, bool ChangesGameplay = false);

    /// One row of the Moono Tweaks screen and of docs/TWEAKS.md: `Title` in sentence case,
    /// `Effect` one short line on what a player gets from it, `Detail` (optional) how it does it,
    /// for the row's tooltip and the docs. `IsTweak` is false for the player's options (the
    /// splash, frame stats, log paths and the GPU), which are rows but not `--game-tweak` names.
    /// `Choices`: a row with more values than on and off (the GPU's), in the order its button
    /// steps through them; null for a toggle. `CatalogChoices`: when the row offers fewer on
    /// some OS (the renderer's Direct3D 11, Windows only), every choice, so the translation
    /// catalog is the same on every OS. `ChangesBehaviour`: a tweak outside the groups
    /// that change gameplay (Changes gameplay, Bug fixes) that still changes what the game does a little (off by default, left out
    /// of `exact`). `OnByDefault`: a tweak that changes what the game does (left out of `exact`)
    /// but is on by default all the same (the player's choice: path-probe-repair,
    /// fix-load-screen-clicks, fix-sound-piles, fix-timelapse-snapshots, fix-table-scroll, fix-crash-blame,
    /// partitioner-slot-quarantine).
    /// `CostsSpeed`: a tweak that spends frame time on something other than speed (left out of
    /// `performance` and `all`, which players use for the highest frame rate).
    /// `WindowsOnly`: a player's option the screen shows on Windows only (Auto HDR); its strings
    /// are in the catalog on every OS. `OnlyOn`: the systems ("windows", "macos", "linux") whose
    /// screen shows the row, in place of WindowsOnly (the sandbox). `Requires`: the row (a toggle)
    /// this one does nothing without (the smooth camera's margin, the smooth camera): while that
    /// row shows off, or can't be changed on, this one shows grayed out with "Needs" and that
    /// row's title, its value kept (TweakRowState.NeedsRow); hidden where that row is.
    /// `RequiresChoice`: where the required row has choices (garbage collection, for the GC
    /// thread pinning), the one this row needs: grayed out while that row shows another.
    /// `Range`: a row whose value is a typed number, from its first to its last (the FPS limit); 0,
    /// an empty field, is none of it.
    [RunsRarely("at start-up, and when the tweaks are shown")]
    internal sealed record TweakInfo(string Id, TweakGroup Group, string Title, string Effect, string Detail = "", TweakGain? Gain = null, bool IsTweak = true,
        string[]? Choices = null, bool ChangesBehaviour = false, bool OnByDefault = false, string[]? CatalogChoices = null, bool WindowsOnly = false, bool CostsSpeed = false,
        string[]? OnlyOn = null, string? Requires = null, string? RequiresChoice = null, (int Min, int Max)? Range = null)
    {
        /// The game's files can take the row away (TweakChecks): a tweak, or the smooth camera,
        /// and Mod Safe Mode, options whose patches are checked as a tweak's are. Unavailable, it shows grayed out.
        public bool CheckedOnGame => IsTweak || Id is GameTweakNames.AsyncCameraRow or GameTweakNames.ModSafeModeRow;

        /// The screen shows the row on this system (and the row it requires).
        public bool ShownHere => (OnlyOn != null ? OnlyOn.Any(OperatingSystem.IsOSPlatform) : !WindowsOnly || OperatingSystem.IsWindows())
            && (Requires == null || GameTweakNames.Rows.First(r => r.Id == Requires).ShownHere);

        /// The launch option that sets this row (shown in its tooltip); "" for none (update checks, Mod Safe Mode, the title bar).
        public string LaunchOption => Id switch
        {
            GameTweakNames.UpdateCheckRow or GameTweakNames.ModSafeModeRow or GameTweakNames.DarkTitleBarRow => "",
            GameTweakNames.SplashRow => "--splash moo",
            GameTweakNames.FrameStatsRow => "--frame-stats",
            GameTweakNames.LogPathsRow => "--log-paths hidden",
            GameTweakNames.GpuRow => "--gpu " + string.Join("|", Choices!),
            GameTweakNames.MaxFrameRateRow => "--max-frame-rate N",
            GameTweakNames.BackgroundMaxFrameRateRow => "--background-max-frame-rate N",
            GameTweakNames.BackgroundDrawLessRow => "--background-draw-less on|off",
            GameTweakNames.RendererRow => "--renderer " + string.Join("|", Choices!),
            GameTweakNames.AsyncCameraRow => "--smooth-camera on|off",
            GameTweakNames.SmoothCameraMarginRow => "--smooth-camera-margin " + string.Join("|", Choices!),
            GameTweakNames.DxgiRow => "--dxgi on|off",
            GameTweakNames.StallRepeatsRow => "--stall-repeats on|off",
            GameTweakNames.GcRow => "--gc " + string.Join("|", Choices!),
            GameTweakNames.GcPinningRow => "--gc-pinning " + string.Join("|", Choices!),
            GameTweakNames.LargePagesRow => "--large-pages on|off",
            GameTweakNames.AutoHdrRow => "--auto-hdr " + string.Join("|", Choices!),
            GameTweakNames.SandboxRow => "--sandbox " + string.Join("|", Choices!),
            GameTweakNames.LauncherRow => "--launcher on|off",
            _ => "--game-tweak " + Id,
        };
    }

    /// Every row of the Moono Tweaks screen, with its group, title, one-liner and gain: the one
    /// source for the screen (MoonoTweaksMenu), for option parsing (All, ChangingBehaviour) and
    /// for docs/TWEAKS.md's list (generated from this; GameTweakCatalogTests fails when they
    /// disagree, `ONI_UPDATE_DOCS=1` rewrites it). Plain .NET with no game types: options are read
    /// before the game's assemblies (Harmony among them) can be resolved, and the tests compile it in.
    [RunsRarely("at start-up")]
    internal static class GameTweakNames
    {
        public const string SplashRow = "splash", FrameStatsRow = "frame-stats", LogPathsRow = "log-paths", GpuRow = "gpu", MaxFrameRateRow = "max-frame-rate", BackgroundMaxFrameRateRow = "background-max-frame-rate", BackgroundDrawLessRow = "background-draw-less", RendererRow = "renderer", DxgiRow = "dxgi", StallRepeatsRow = "stall-repeats", AsyncCameraRow = "smooth-camera", SmoothCameraMarginRow = "smooth-camera-margin",
            UpdateCheckRow = "update-check", ModSafeModeRow = "mod-safe-mode", GcRow = "gc", GcPinningRow = "gc-pinning", LargePagesRow = "large-pages", AutoHdrRow = "auto-hdr", DarkTitleBarRow = "dark-title-bar", SandboxRow = "sandbox", LauncherRow = "launcher";
        public const string FastSaveCompression = "fast-save-compression", BackgroundSave = "background-save", NoSaveGc = "no-save-gc", PostLoadGc = "post-load-gc",
            FastSerialization = "fast-serialization", FastParticleCollision = "fast-particle-collision", CompactNavLinks = "compact-nav-links",
            PagedPathGrids = "paged-path-grids", FetchByCell = "fetch-by-cell", InstantReachability = "instant-reachability", SoundPiles = "fix-sound-piles", TimelapseSnapshots = "fix-timelapse-snapshots", TableScroll = "fix-table-scroll", SlotQuarantine = "partitioner-slot-quarantine", OldColonyMemory = "fix-old-colony-memory", DestroyedItemMemory = "fix-destroyed-item-memory", BaggedCritterCrash = "fix-bagged-critter-crash", SweepyDockCrash = "fix-sweepy-dock-crash", SavedTwiceCrash = "fix-saved-twice-crash", DuplicantAtlases = "fix-duplicant-atlases", LazyTableRefresh = "lazy-table-refresh",
            ExactWorldgen = "exact-worldgen", FastPipeRebuilds = "fast-pipe-rebuilds", SharedDuplicates = "shared-duplicates", CompactReports = "compact-report-history", CompactReportEntries = "compact-report-entries",
            SimStepPace = "sim-step-pace", PausedSim = "paused-sim", LowFpsTiming = "low-fps-timing", FmodStealFix = "fmod-steal-fix",
            LoadingAnimation = "loading-animation", CrashBlame = "fix-crash-blame", KeepModsAfterCrash = "keep-mods-after-crash";

        // The gains shown in the screen's tooltips. Measured on Linux under WSL2, where the game's
        // code ran about half as fast as on Windows (docs/PERFORMANCE.md, "How it's measured"); a
        // Windows remeasure is pending: update Effect, Platform and Measured together (and
        // PERFORMANCE.md).
        static readonly TweakGain SaveGain = new("SAVE", "autosave freeze ~12 s → ~5 s on a large colony",
            "a late-game Spaced Out colony with every DLC (cycle 17,000+)", "Linux under WSL2", "by 2026-10-20", "docs/PERFORMANCE.md#the-tweaks (save tweaks: 11.7 → 4.8 s)");
        static readonly TweakGain JobsGain = new("JOBS", "+11% frame rate on a large colony",
            "a late-game Spaced Out colony with every DLC (cycle 17,000+)", "Linux under WSL2", "by 2026-10-20", "docs/PERFORMANCE.md#the-tweaks (fast-jobs)");
        static readonly TweakGain ConveyorGain = new("CONVEYOR", "no hitch on rail edits (was 0.05–0.5 s)",
            "a late-game Spaced Out colony with every DLC (cycle 17,000+)", "Linux under WSL2", "2026-10-25", "docs/PERFORMANCE.md#the-tweaks (a rebuild 50–510 → 2–14 ms)");

        static readonly TweakGain LoadScreenGain = new("LOAD_SCREEN", "Load screen with 4,637 saves opens in ~0.6 s (was ~1.4 s)",
            "U60, 4,637 saves", "Linux under WSL2", "2026-11-03", "docs/research/load-screen-many-saves.md#results-2026-11-03 (opening 1,285-1,457 → 542-720 ms)");

        static readonly TweakGain PostLoadGain = new("POST_LOAD", "no ~0.3 s freeze a minute after loading a large colony; loading ~0.2 s longer",
            "a late-game Spaced Out colony with every DLC (cycle 17,000+)", "Windows", "2026-11-07", "docs/research/gc-pauses.md (a 283–344 ms pause in 6 of 6 loads → none over 68 ms in 6 of 6)");

        static readonly TweakGain FetchGain = new("FETCH", "fetch updates ~8× shorter on a colony with big piles (3.1–3.4 → 0.4 ms each)",
            "a late-game Spaced Out colony with 33,600 fetchable items", "Windows", "2026-11-08", "docs/PERFORMANCE.md#the-tweaks (fetch-by-cell)");

        static readonly TweakGain SharedGain = new("SHARED", "~0.3 GB less memory on a late-game colony",
            "a late-game Spaced Out colony with every DLC (cycle 17,000+)", "Linux under WSL2", "2026-11-09", "docs/research/heap-reduction-designs.md#41-built-2026-11-09-shared-duplicates (reachable heap 6,441 → 6,158 MiB)");

        static readonly TweakGain ReportsGain = new("REPORTS", "~0.9 GB less memory on a late-game colony; loading ~1 s faster",
            "a late-game Spaced Out colony with every DLC (cycle 17,000+)", "Linux under WSL2", "2026-11-10", "docs/research/heap-reduction-designs.md#42-built-2026-11-10-compact-report-history (reachable heap 6,136 → 5,289 MiB; load 15.0 → 13.8 s)");

        static readonly TweakGain PipesGain = new("PIPES", "each pipe network rebuild ~25 ms shorter on a colony with 27,000 pipes (~57 → ~32 ms)",
            "a late-game base-game colony with 27,000 pipes", "Linux under WSL2", "2026-11-10", "docs/PERFORMANCE.md#the-tweaks (fast-pipe-rebuilds)");

        static readonly TweakGain CrowdingGain = new("CROWDING", "the hitch after a tile change beside 5,000 critters ~1 s → ~0.05 s",
            "a late-game Spaced Out colony with 5,000 critters in one open area", "Linux under WSL2", "2026-12-13", "docs/PERFORMANCE.md#the-tweaks (fast-crowding-checks)");

        static readonly TweakGain ClosestGain = new("CLOSEST", "a Bionic Duplicant's power bank search ~1.1 → ~0.35 ms, ~0.36 ms a frame with 12 Bionic Duplicants",
            "a late-game Spaced Out colony with 2,300 power banks", "Windows", "2026-12-16", "docs/research/bionic-sensors-and-sweepers.md");

        static readonly TweakGain ErrandsGain = new("ERRANDS", "a building's Errands tab with 150 errands ~28 → ~2 ms a frame",
            "a mid-game Spaced Out colony with 50 Duplicants", "Windows", "2026-12-17", "docs/PERFORMANCE.md#the-tweaks (fast-errands-tab)");

        static readonly TweakGain CullGain = new("CULL", "a frame ~10.3 → ~9.8 ms, with about 460 of 690 animation draws a frame skipped",
            "a late-game Spaced Out colony with every DLC (cycle 17,000+)", "Windows", "2026-12-17", "docs/research/off-screen-visuals.md");

        static readonly TweakGain ArmsGain = new("ARMS", "the auto-sweepers' update once a game second ~14 → ~9 ms",
            "a very late colony with 324 auto-sweepers beside large piles", "Windows", "2026-12-16", "docs/research/bionic-sensors-and-sweepers.md");

        static readonly TweakGain EntriesGain = new("ENTRIES", "4.2 M fewer objects and 7.9 M fewer references for a full memory cleanup to trace on a late-game colony; its pause an estimated ~12% shorter (from a cost model, not timed)",
            "a late-game Spaced Out colony with every DLC (cycle 17,000+)", "Linux under WSL2", "2026-11-17", "docs/research/live-managed-heap.md#designs (reachable objects 29.60 → 25.36 M, references 85.96 → 78.08 M, small-object heap 2,982 → 2,632 MB)");

        static readonly TweakGain PaceGain = new("PACE", "112 → 220 fps at normal speed on a large modded colony",
            "a large modded Spaced Out colony", "Windows", "2026-11-12", "docs/tweaks/sim-step-pace.md (alternating segments, frame time p99 34 → 12 ms)");

        /// The player's options (IsTweak false), in two sections above the tweaks'.
        public static readonly TweakGroup OptionsGraphics = new("OPTIONS_GRAPHICS", "Graphics");
        public static readonly TweakGroup OptionsSystem = new("OPTIONS_SYSTEM", "System");
        public static readonly TweakGroup General = new("GENERAL", "General");
        public static readonly TweakGroup Saving = new("SAVING", "Saving", SaveGain);
        public static readonly TweakGroup Simulation = new("SIMULATION", "Simulation");
        public static readonly TweakGroup Graphics = new("GRAPHICS", "Graphics & overlays");
        /// The tweaks that change what the game does for speed: their group, in the warning color.
        public static readonly TweakGroup ChangesGameplay = new("CHANGES_GAMEPLAY", "Changes gameplay", ChangesGameplay: true);
        /// The tweaks that fix bugs in Klei's game: they change what the original does too, so
        /// they are left out of `exact` as Changes gameplay's are; last, in the warning color.
        public static readonly TweakGroup BugFixes = new("BUG_FIXES", "Bug fixes", ChangesGameplay: true);

        public static readonly TweakGroup[] Groups = [OptionsGraphics, OptionsSystem, General, Saving, Simulation, Graphics, ChangesGameplay, BugFixes];

        /// The sections of the player's options (above the tweaks' sections on the screen).
        public static bool IsOptions(TweakGroup group) => group == OptionsGraphics || group == OptionsSystem;

        /// The rows in the screen's order (by group, then as listed).
        public static readonly TweakInfo[] Rows =
        [
            new(RendererRow, OptionsGraphics, "Renderer", "Which graphics API the game uses. Needs a restart.",
                "Auto uses Vulkan, then Direct3D 11 (Windows only), then OpenGL, whichever starts first. Integrated graphics try Direct3D 11 first. Visuals should look the same. AMD graphics cards and older graphics drivers may crash or show glitches with Vulkan or OpenGL.", IsTweak: false, Choices: OniMoono.Desktop.Renderers.TweakChoices(OperatingSystem.IsWindows()), CatalogChoices: OniMoono.Desktop.Renderers.TweakChoices(windows: true)),
            new(GpuRow, OptionsGraphics, "Graphics card", "Integrated or discrete graphics, on PCs that have both. Needs a restart.",
                "Default picks the faster GPU on Windows, as in the original. On Windows with OpenGL, Windows' Graphics settings win over this.", IsTweak: false, Choices: [OniMoono.Host.GpuChoice.Default, OniMoono.Host.GpuChoice.Discrete, OniMoono.Host.GpuChoice.Integrated]),
            // (Not "Maximum frame rate": the title font draws a lowercase f as a capital.)
            new(MaxFrameRateRow, OptionsGraphics, "FPS limit", "The most frames a second the game draws. Leave empty for no limit.",
                "Less heat, fan noise and battery use. With G-Sync or FreeSync, try a few FPS below your monitor's refresh rate. Works with v-sync. Needs a restart.",
                IsTweak: false, Range: (EffectiveOptions.MinFrameRateLimit, EffectiveOptions.MaxFrameRateLimit)),
            new(BackgroundMaxFrameRateRow, OptionsGraphics, "FPS limit in the background", "The most frames a second while you use another window. Leave empty for no limit.",
                "Saves CPU and graphics card work while the colony keeps running. Loading isn't slowed down. Needs a restart.",
                IsTweak: false, Range: (EffectiveOptions.MinBackgroundFrameRateLimit, EffectiveOptions.MaxFrameRateLimit)),
            new(BackgroundDrawLessRow, OptionsGraphics, "Draw less in the background", "While you use another window, only about 1 frame a second is drawn. The colony runs as usual.",
                "Saves graphics card work. The game looks choppy until you switch back to it, also on a second monitor and in recordings. Needs a restart.", IsTweak: false),
            new(DxgiRow, OptionsGraphics, "Present through Direct3D on Windows", "Shows frames through Direct3D, as the original game does. Needs a restart.",
                "Lets Windows features and overlays made for Direct3D games, such as Auto HDR, work as with the original. No effect on Linux.", IsTweak: false),
            new(AsyncCameraRow, OptionsGraphics, "Smooth camera", "Experimental. The camera moves apart from the game's frame rate, so it consistently feels smooth.",
                "Uses more video memory. Uses Vulkan on Linux and Windows. On Windows, enable Direct3D presentation. Needs a restart. FPS counters such as Steam's show the display's rate, not the game's.", IsTweak: false, OnlyOn: ["linux", "windows", "osx"]),
            new(SmoothCameraMarginRow, OptionsGraphics, "Smooth camera margin", "How far past the screen's edge to draw, so fast pans stay sharp.",
                "Normal draws 1.2 times the screen and adds about 1 ms per game frame; Wide draws 1.4 times and a bit more. With Normal, fast pans may show blurry edges; Off blurs them most. Needs a restart.",
                IsTweak: false, Choices: ["off", "normal", "wide"], OnlyOn: ["linux", "windows"], Requires: AsyncCameraRow),
            new(AutoHdrRow, OptionsGraphics, "Auto HDR", "Lets Windows' Auto HDR brighten the game on an HDR display. Needs a restart.",
                "Windows (default) follows the Auto HDR switch in Windows' display settings.", IsTweak: false, Choices: [OniMoono.Host.AutoHdr.Follow, OniMoono.Host.AutoHdr.On, OniMoono.Host.AutoHdr.Off], WindowsOnly: true),
            new(DarkTitleBarRow, OptionsGraphics, "Dark title bar", "The game window's title bar matches the game's dark colors.",
                "Windows only, when the game is in a window. Off: Windows' own title bar, as in the original.", IsTweak: false, WindowsOnly: true),
            new(LauncherRow, OptionsSystem, "Use the Moono launcher", "A window before the game for mods, updates and the sandbox.",
                "Play in it starts the game. The sandbox needs it.", IsTweak: false),
            new(SandboxRow, OptionsSystem, "Run in a sandbox ({0})", "Stops mods from downloading and running programs or reading your files outside the game's folders.",
                "Relaxed lets mods reach any website. Standard lets them reach the game's sites, common mod sites and those in the sandbox's policy file. Strict leaves out the mod sites.",
                IsTweak: false, Choices: OniMoono.Host.Sandbox.SandboxLevels.Names, OnlyOn: OniMoono.Host.Sandbox.SandboxEngine.Systems),
            new(SplashRow, OptionsSystem, "Gassy Moo loading splash", "Gassy Moos rain over the window while the game starts.", IsTweak: false),
            // (Not "Check for updates": the title font draws a lowercase f as a capital.)
            new(UpdateCheckRow, OptionsSystem, "Update check", "The main menu says when a newer Moono is out.",
                "For installs from GitHub. Checks GitHub at most every 6 hours for updates. Steam Workshop installs are updated by Steam.", IsTweak: false),
            new(ModSafeModeRow, OptionsSystem, "Mod Safe Mode", "After a crash while loading mods, the next start loads none but translations.",
                "Off: your mods always load, even after such a crash.", IsTweak: false),
            new(FrameStatsRow, OptionsSystem, "Frame stats in the log", "Writes frame timings to Player.log, for reporting slowness. Adds performance overhead.",
                IsTweak: false),
            new(LogPathsRow, OptionsSystem, "Hide personal paths in the log", "Player.log hides your user name, folders and account IDs.",
                "Mods still see the full text.", IsTweak: false),
            new(StallRepeatsRow, OptionsSystem, "No screen blinking when saving or loading", "G-Sync and FreeSync monitors don't flicker while the game saves or loads.",
                "Windows only.", IsTweak: false),
            new(GcRow, OptionsSystem, "Garbage collection", "How the game frees memory. Needs a restart.",
                "Fast (default) has rare, short pauses but uses more memory. Low memory uses about 0.8 GB less on a large colony but pauses more often and loads slower.", IsTweak: false, Choices: [OniMoono.Host.GcMode.Fast, OniMoono.Host.GcMode.LowMemory]),
            new(GcPinningRow, OptionsSystem, "Pin garbage collection threads", "Keeps each garbage collection thread on one processor. Needs a restart.",
                "Auto (default) pins them, except on CPUs with performance and efficiency cores. Pinned is a little faster, but the game can freeze while another program keeps a processor busy. Only with Fast garbage collection.",
                IsTweak: false, Choices: [OniMoono.Host.GcMode.PinAuto, OniMoono.Host.GcMode.PinOn, OniMoono.Host.GcMode.PinOff], OnlyOn: ["linux", "windows"],
                Requires: GcRow, RequiresChoice: OniMoono.Host.GcMode.Fast),
            new(LargePagesRow, OptionsSystem, "Large memory pages", "May raise the frame rate on large colonies. Needs a restart.",
                "Experimental. After a colony loads, its memory is moved to 2 MB pages in the background. Small hitches are possible while that runs. Needs Linux 6.1 or newer.",
                IsTweak: false, OnlyOn: ["linux"]),

            new("fast-load-screen", General, "Faster Load screen", "The Load screen opens faster with many saves.", "", LoadScreenGain),
            new(LoadingAnimation, General, "Moving loading screen", "The loading screen keeps moving while a colony loads.",
                "Also plays animated loading art from mods such as Loading Pip. Loading takes as long as before."),
            new(FmodStealFix, General, "Sound crash guard", "Fixes a sound bug that can crash the game when many sounds play at once.", "Sound is unchanged."),
            new(ExactWorldgen, General, "Worldgen as in the original", "A seed makes the same map as in the original game.",
                "Off: borders between biomes can come out slightly different on new maps. Existing saves aren't affected."),
            new(KeepModsAfterCrash, General, "Keep mods on when the game crashes", "The game doesn't turn mods off by itself after a crash.",
                "The crash window still marks the mods to blame, and you can turn them off there. A mod that fails to load stays on too.", ChangesBehaviour: true),

            new(FastSerialization, Saving, "Faster save writing", "Autosaves take less time."),
            new("fast-save-type-checks", Saving, "Faster save checks", "Autosaves take less time."),
            new(FastSaveCompression, Saving, "Faster save compression", "Saving and loading take seconds less.",
                "Save files are about 14% larger and still open in the original game."),
            new(BackgroundSave, Saving, "Background saving", "The game keeps running while it saves.", "Quitting waits for the save to finish."),
            new(NoSaveGc, Saving, "No pause when saving", "Skips the memory cleanup pause the game takes after each save."),
            new(PostLoadGc, Saving, "Memory cleanup during loading", "Frees memory during the loading screen instead of a minute into play, avoiding a hitch.",
                "Loading takes a fraction of a second longer. Only with Fast garbage collection.", PostLoadGain),

            new("fast-jobs", Simulation, "Faster worker threads", "Less time lost waking idle threads every frame.", "", JobsGain),
            new("fast-sublimation", Simulation, "Faster sublimation", "Items that can't sublimate, such as polluted dirt under full gas, are skipped."),
            new(FastParticleCollision, Simulation, "Faster radbolt collisions", "Less work checking radbolt collisions."),
            new("fast-offset-tables", Simulation, "Faster pickup checks", "Pickup spots are rechecked only when something nearby changes."),
            new("fast-partitioner-cleanup", Simulation, "Faster spatial index cleanup", "Less work in the game's once-a-second cleanup of removed objects."),
            new("fast-partitioner-events", Simulation, "Faster item moves", "Less work when items move or get stored."),
            new("fast-conduit-sorts", Simulation, "Faster pipe and rail updates", "Less work sorting pipe and rail buildings each second."),
            new("fast-conveyor-paths", Simulation, "Faster conveyor rebuilds", "Building or removing conveyor rails doesn't stall the game.", "", ConveyorGain),
            new(FastPipeRebuilds, Simulation, "Faster pipe network rebuilds", "Building or removing pipes doesn't stall the game.", "", PipesGain),
            new("fast-crowding-checks", Simulation, "Faster critter crowding checks", "Building or digging where many critters roam doesn't stall the game.",
                "When a tile or building changes an area, each critter in it counts the area's critters again and remakes the area's room, so a herd of thousands took a long pause. Each count now goes on from the last one and the rooms take less work, with the same result.", CrowdingGain),
            new("fast-food-search", Simulation, "Faster critter meal searches", "Hungry critters look only at the items they can eat.",
                "In the original, each one goes through everything around it, other critters included. That adds up where thousands live close together."),
            new("fast-closest-items", Simulation, "Faster Bionic supply searches", "Less work for Bionic Duplicants finding power banks and other supplies.", "", ClosestGain),
            new(PausedSim, Simulation, "Faster paused game", "A paused game does much less work, most of all on large maps.",
                "The simulation is asked for news only when something changed. Digging, building and tools still show at once. Off while a mod changes this."),
            new("fast-arm-batches", Simulation, "Faster auto-sweeper updates", "Auto-sweepers' checks spread evenly over the CPU's cores.", "", ArmsGain),
            new(CompactNavLinks, Simulation, "Compact navigation links", "Pathfinding data uses much less memory."),
            new("fast-smi-lookups", Simulation, "Faster state machine lookups", "Less work finding an object's state machines."),
            new("fast-save-roots", Simulation, "Faster conveyor item moves", "Items moving between rails and buildings take less work."),
            new(PagedPathGrids, Simulation, "Paged path grids", "Each Duplicant's pathfinding data uses memory only where they can walk."),
            new(SharedDuplicates, Simulation, "Share identical data", "Repeated names and other identical data are stored once, using less memory.",
                "", SharedGain),
            new(CompactReports, Simulation, "Compact report history", "Past days' reports use much less memory.", "", ReportsGain),
            new(CompactReportEntries, Simulation, "Compact report entries", "Past days' report entries use less memory and shorten memory cleanups.",
                "Off while a mod reads past days' reports.", EntriesGain),
            new(FetchByCell, Simulation, "Fetch checks by pile", "Duplicants check each pile of identical items once when looking for things to fetch.",
                "From a pile of equal items, a Duplicant may take a different one than in the original. Off while a mod changes how Duplicants choose what to fetch.", FetchGain, ChangesBehaviour: true),
            new("direct-rail-bridges", Simulation, "Direct conveyor bridge moves", "Items crossing conveyor bridges take much less work, which helps colonies with lots of rails.",
                "What the rails carry is unchanged. The Conveyor overlay may draw two overlapping items in the other order. Off while a mod changes how rails store items.", ChangesBehaviour: true, OnByDefault: true),

            new(LazyTableRefresh, Graphics, "Update only the table rows in sight", "Tables such as Vitals and Priorities don't stutter with many Duplicants.",
                "Rows out of sight update as they scroll into view. Off while a mod changes how tables update.", ChangesBehaviour: true, OnByDefault: true),
            new("fast-table-rows", Graphics, "Tables open sooner", "Consumables, Vitals and Priorities open much faster with many Duplicants."),
            new("fast-errands-tab", Graphics, "Smoother errands tab", "A building's Errands tab doesn't slow the game when it has many errands.", "", ErrandsGain),

            new("fast-anim-events", Graphics, "Faster animation events", "Less work checking animations' sound and effect cues."),
            new("fast-anim-frames", Graphics, "Quicker animation loops", "Less work finding each looping animation's current frame."),
            new("fast-anim-cleanup", Graphics, "Faster animation cleanup", "Less work clearing removed animations."),
            new("fast-anim-batches", Graphics, "Parallel animation uploads", "Animation data for the graphics card is prepared on several threads."),
            new("cull-anim-batches", Graphics, "Skip unseen animations", "Animations out of view aren't drawn.", "", CullGain),
            new("fast-symbol-overrides", Graphics, "Fewer animation uploads", "Swapped animation parts are re-sent to the graphics card only when they change."),
            new("trim-anim-lists", Graphics, "Trimmed animation lists", "Animation data uses about 65 MB less memory."),
            new("fast-overlay-removals", Graphics, "Smoother decor overlay", "The Decor overlay doesn't stutter when items are stored or used up."),
            new("fast-conveyor-steps", Graphics, "Faster conveyor item drawing", "Less work drawing items as they move along conveyor rails."),

            new("path-probe-repair", ChangesGameplay, "Incremental path probes", "Duplicants' path checks use less CPU.",
                "Where two routes cost the same, a Duplicant may take the other one. Uses about 0.9 MB per Duplicant. Off with Fast Track's Cache Paths.", OnByDefault: true),
            new(InstantReachability, ChangesGameplay, "Instant reachability checks", "Duplicants notice a newly opened or blocked path at once, using less CPU.",
                "Up to 1 s sooner than in the original.", OnByDefault: true),
            new("off-screen-conveyors", ChangesGameplay, "Lazy unseen conveyor items", "Items riding rails off screen move a tile at a time instead of smoothly.",
                "What the rails carry and how items heat or cool on the way are unchanged."),
            new(SimStepPace, ChangesGameplay, "Simulation not tied to FPS", "Above 60 fps, frames don't wait for the simulation.",
                "Digging, building and other changes show up about 0.3 s later, as below 60 fps in the original. Off while another mod changes this.", PaceGain),
            // One row for every fix of this kind (OniMoono.GameTweaks.LowFpsTiming): a new one is a part of it, not a row.
            new(LowFpsTiming, ChangesGameplay, "Accurate timing at low FPS", "At low frame rates or high speeds, timers and automation keep pace with the simulation.",
                "Covers automation signals, heat damage and work that waits on an animation. Each part turns off if a mod changes it."),
            new("brain-rate", ChangesGameplay, "Cap critter and Duplicant brain updates", "Above 30 fps, critters and Duplicants decide what to do no more often than at 30 fps.",
                "Critters may act at slightly different moments than in the original."),
            new("more-critter-turns", ChangesGameplay, "More responsive critters", "Every critter gets a chance to act at least once every 15 game seconds, even with thousands of them.",
                "Ranches may produce more than in the original. Uses more CPU the more critters there are, so the largest colonies may still wait longer.", CostsSpeed: true),
            new("critter-needs-first", BugFixes, "Hungry critters get the next turn", "In big colonies at low frame rates, Slicksters and Pufts keep excreting and Beetas still attack.",
                "Other critters wait slightly longer for their turn."),
            new("off-world-fallers", BugFixes, "Land items lost below a world", "Items that fall out of a world, such as from a rocket's chute, land instead of falling forever."),
            new("fix-load-screen-clicks", BugFixes, "Open a colony once on the Load screen", "After Load more, clicking a colony doesn't load its saves several times over.",
                OnByDefault: true),
            new(SoundPiles, BugFixes, "Cap repeated sounds in one tile", "Hundreds of critters in one tile don't freeze the game with their sounds.",
                "A big pile of critters sounds quieter.", OnByDefault: true),
            new(TimelapseSnapshots, BugFixes, "Correct daily colony snapshots", "Daily colony snapshots don't get stripes, squeezed lights or stray effects.",
                OnByDefault: true),
            new(TableScroll, BugFixes, "Keep table columns where they were scrolled", "Scrolled table columns don't jump back to the start every second.",
                OnByDefault: true),
            new(SlotQuarantine, BugFixes, "No mixed-up errands when debris drops", "Lots of falling debris doesn't make Duplicants mix up items and errands, or crash the game.",
                OnByDefault: true),
            new(OldColonyMemory, BugFixes, "Release the last colony on load", "Loading a save no longer keeps the colony before it in memory.",
                OnByDefault: true),
            new(DestroyedItemMemory, BugFixes, "Release what is gone", "Items that were used up and critters that died no longer stay in memory.",
                OnByDefault: true),
            new(BaggedCritterCrash, BugFixes, "No crash with bagged critters", "A critter that was wrangled or carried when you saved no longer crashes the game later.",
                OnByDefault: true),
            new(SweepyDockCrash, BugFixes, "No crash with items in a Sweepy's dock", "Duplicants no longer take a Sweepy's items off conveyor rails. That could crash the game later.",
                OnByDefault: true),
            new(SavedTwiceCrash, BugFixes, "No crash with items saved twice", "An item that ended up in the save twice no longer crashes the game when one copy is used up.",
                OnByDefault: true),
            new(DuplicantAtlases, BugFixes, "Duplicants without red boxes", "Duplicants wearing many outfit, hat or mod parts are drawn whole, not with red boxes.",
                OnByDefault: true),
            new(CrashBlame, BugFixes, "Blame the mods that caused a crash", "After a crash, the game turns off only the mods that caused it.",
                "Mods that may have caused it are marked in orange and stay on. In the original, mods that had nothing to do with the crash were often turned off.",
                OnByDefault: true),
        ];

        /// The tweaks in src/OniMoono.GameTweaks (named here: options are read before that assembly is loaded).
        public static readonly string[] Typed = ["off-screen-conveyors", "fast-save-type-checks", "fast-anim-cleanup", "fast-sublimation", "fast-anim-events", "fast-symbol-overrides", "fast-jobs", "fast-offset-tables", InstantReachability, "off-world-fallers", "fast-partitioner-cleanup", "fast-partitioner-events", "fast-conduit-sorts", "fast-anim-batches", "fast-conveyor-paths", "brain-rate", "more-critter-turns", "critter-needs-first", PausedSim, SimStepPace, LowFpsTiming, "path-probe-repair", "fast-load-screen", "fix-load-screen-clicks", "fast-smi-lookups", "fast-save-roots", "trim-anim-lists", SoundPiles, TimelapseSnapshots, TableScroll, SlotQuarantine, FetchByCell, SharedDuplicates, LazyTableRefresh, "fast-table-rows", CompactReports, CompactReportEntries, FastPipeRebuilds, "fast-overlay-removals", "direct-rail-bridges", OldColonyMemory, DestroyedItemMemory, BaggedCritterCrash, SweepyDockCrash, SavedTwiceCrash, DuplicantAtlases, "fast-anim-frames", "fast-conveyor-steps", "fast-crowding-checks", "fast-food-search", "fast-closest-items", "fast-arm-batches", "fast-errands-tab", "cull-anim-batches", CrashBlame, KeepModsAfterCrash];

        /// Guarded patches of the game that are no Moono Tweaks row and always install, checked as
        /// every tweak is: skip-own-workshop-item (OniMoono.GameTweaks.OwnWorkshopItem),
        /// wait-timelapse-writes (OniMoono.GameTweaks.TimelapseWrites), the sim-data-check
        /// diagnostic (OniMoono.GameTweaks.SimDataCheck, #91), defer-failed-load-shutdown
        /// (OniMoono.GameTweaks.FailedLoadShutdown, #150), failed-load-dialog
        /// (OniMoono.GameTweaks.FailedLoadDialog, #150), no-repeat-scene-gc
        /// (OniMoono.GameTweaks.SceneChangeGc, #192), pump-during-loads
        /// (OniMoono.GameTweaks.LoadPump) and sound-fallback (OniMoono.GameTweaks.SoundFallback, #219).
        public static readonly string[] AlwaysOn = ["skip-own-workshop-item", "wait-timelapse-writes", "sim-data-check", "defer-failed-load-shutdown", "failed-load-dialog", "no-repeat-scene-gc", LoadPump, SoundFallback];

        /// sound-fallback (OniMoono.GameTweaks.SoundFallback): the game starts without sound when
        /// FMOD can't open the sound device (#219).
        public const string SoundFallback = "sound-fallback";

        /// pump-during-loads (OniMoono.GameTweaks.LoadPump): the window's messages while the
        /// game's serializer reads a save.
        public const string LoadPump = "pump-during-loads";

        /// Guarded patches of the game that are no row and install only with a setting:
        /// verified-mod-updates (OniMoono.GameTweaks.VerifiedModUpdates) with the launcher on and
        /// Updates set to Before Play (UpdateGate).
        public const string VerifiedModUpdates = "verified-mod-updates";
        /// load-save-at-start (OniMoono.GameTweaks.LoadSaveAtStart): with `--load-save PATH`.
        public const string LoadSaveAtStart = "load-save-at-start";
        /// game-data-folder (OniMoono.GameTweaks.GameDataFolder): while the launcher's Game data
        /// folder isn't the game's default (Launch.DataFolder).
        public const string GameDataFolder = "game-data-folder";
        /// mod-safe-mode (OniMoono.GameTweaks.NoModSafeMode): while the row of that name is off.
        public static readonly string[] Gated = [VerifiedModUpdates, LoadSaveAtStart, GameDataFolder, ModSafeModeRow];

        /// verified-mod-updates' gate: the launcher on (it checks and updates the Workshop mods
        /// before each start) and its Updates set to Before Play (ModHolds).
        public static bool UpdateGate(bool launcherOn, bool beforePlay) => launcherOn && beforePlay;

        /// Every `--game-tweak` name, in the screen's order.
        public static readonly string[] All = Rows.Where(r => r.IsTweak).Select(r => r.Id).ToArray();

        /// The main menu's Moono Tweaks entry and screen (OniMoono.GameTweaks.MoonoTweaksMenu's
        /// `Name`): checked and installed as a tweak is (TweakInstall), but not one: no row, no
        /// `--game-tweak` name. Off, the game and the tweaks run without it.
        public const string Menu = "moono-tweaks-menu";
        public const string AsyncCamera = "smooth-camera";

        /// What TweakInstall checks against the game: every tweak, the menu and AlwaysOn.
        public static readonly string[] Checked = [.. All, Menu, AsyncCamera, .. AlwaysOn, .. Gated];

        /// The tweaks that change what the game does (each documented in its class); `exact` turns
        /// on every tweak but these.
        public static readonly string[] ChangingBehaviour = Rows.Where(r => r.IsTweak && (r.Group.ChangesGameplay || r.ChangesBehaviour)).Select(r => r.Id).ToArray();

        /// The tweaks off by default: those that change what the game does, but those on by
        /// default all the same (OnByDefault).
        public static readonly string[] OffByDefault = Rows.Where(r => r.IsTweak && (r.Group.ChangesGameplay || r.ChangesBehaviour) && !r.OnByDefault).Select(r => r.Id).ToArray();

        /// The tweaks that cost speed: on only by name or on the screen, never by `performance` or `all`.
        public static readonly string[] CostingSpeed = Rows.Where(r => r.IsTweak && r.CostsSpeed).Select(r => r.Id).ToArray();

        /// Tweaks this build no longer has, and the tweak that took each one's place (null: none, the
        /// game fixes it now). A launch option naming one names its replacement instead, or is
        /// ignored, with a line on stderr (Options); a settings file's entry is ignored and kept, as
        /// any unknown tweak's (PlayerSettings). fix-endless-sounds: U60 762107's sound sheets loop
        /// both rows. fix-disease-overlay-crash: U60 762230's CellChangeMonitor drops a destroyed
        /// object's entry itself. slow-reachability (checked every 4 s instead of every second):
        /// instant-reachability checks only what changed, sooner and for less. fmod-stale-handles
        /// (every call on a destroyed FMOD instance skipped) gave way to fix-released-sounds,
        /// which cleared the handles where the game kept them, and that one left with U60 764961,
        /// whose AmbienceManager.Layer.Stop and LoopingSoundManager.StopAllSounds clear them.
        /// fmod-quarantine (FMOD allocating from a heap of Moono's that held freed blocks back and
        /// checked them) guarded against the writes in freed memory those stale handles caused,
        /// which 764961 no longer makes; it caught no real write in 188 logged test runs and cost
        /// about 90 MB on a large colony. fix-dig-marker-memory (the copy a dig marker's material
        /// left at each recheck destroyed) left with U60 766861, whose Diggable.SetDisplayMaterial
        /// sets the shared material only when it changes and destroys the copy it replaces.
        /// no-mod-safe-mode is the Mod Safe Mode row turned off (PlayerSettings reads its entry so).
        public static readonly (string Old, string? New)[] Retired = [("fix-endless-sounds", null), ("fix-disease-overlay-crash", null), ("slow-reachability", InstantReachability), ("fmod-stale-handles", null), ("fix-released-sounds", null), ("fmod-quarantine", null), ("fix-dig-marker-memory", null), ("no-mod-safe-mode", null)];

        /// Whether a `--game-tweak` value names a retired tweak, with the value naming its
        /// replacement (with its `-` when the name has one), or null when none took its place.
        public static bool IsRetired(string name, out string? replacement)
        {
            bool minus = name.StartsWith('-');
            var bare = minus ? name.Substring(1) : name;
            foreach (var (old, successor) in Retired)
                if (old == bare)
                {
                    replacement = successor == null ? null : minus ? "-" + successor : successor;
                    return true;
                }
            replacement = null;
            return false;
        }

        /// A `--game-tweak` value: a tweak's name, `-NAME` (left out of a set, for measuring one
        /// against the rest), `performance` (all but CostingSpeed), `all` (its older name, kept
        /// for launch options that have it), `exact` (all but ChangingBehaviour) or `none`
        /// (no tweak unless one is named, whatever the settings file says: test runs).
        public static bool IsKnown(string name) => name is "performance" or "all" or "exact" or "none" || Array.IndexOf(All, name.StartsWith('-') ? name.Substring(1) : name) >= 0;

        /// A row's gain as its tooltip shows it (the screen styles it), with the gain it comes
        /// from: the row's own, capitalized, or its group's ("Saving together: ..."); null for none.
        public static (TweakGain Gain, string Text)? GainText(TweakInfo row) =>
            row.Gain != null ? (row.Gain, char.ToUpperInvariant(row.Gain.Effect[0]) + row.Gain.Effect[1..])
            : row.Group.Gain != null ? (row.Group.Gain, $"{row.Group.Title} together: {row.Group.Gain.Effect}")
            : null;

        /// docs/TWEAKS.md's list of rows, between its `<!-- tweaks:begin -->` and
        /// `<!-- tweaks:end -->` markers. A row whose id `hasNotes` names links its title to its
        /// design notes, docs/tweaks/ID.md.
        public static string Markdown(Func<string, bool>? hasNotes = null)
        {
            var md = new System.Text.StringBuilder();
            md.Append("<!-- tweaks:begin: generated from src/OniMoono.Host/GameTweaks/GameTweakNames.cs; ONI_UPDATE_DOCS=1 with the unit tests rewrites it -->\n");
            foreach (var group in Groups)
            {
                var rows = Rows.Where(r => r.Group == group && r.IsTweak).ToArray();
                if (rows.Length == 0) continue;
                string defaults = !group.ChangesGameplay ? "on by default" : rows.Any(r => r.OnByDefault) ? "off by default but where marked" : "off by default";
                md.Append($"\n### {group.Title} ({defaults})\n\n");
                // The group's gain is that of the rows without one of their own.
                var own = rows.Where(r => r.Gain != null).Select(r => $"`{r.Id}`").ToArray();
                if (group.Gain != null)
                    md.Append(own.Length == 0 ? $"All {rows.Length} together" : $"All but {string.Join(", ", own)} together").Append($": {Gain(group.Gain)}.\n\n");
                foreach (var r in rows)
                {
                    var title = r.Id == SandboxRow ? r.Title.Replace("{0}", string.Join(", ", OniMoono.Host.Sandbox.SandboxEngine.All.Select(e => e.Offered ? $"{e.Name} on {e.System}" : $"{e.Name} on {e.System}, in testing, not offered yet")), StringComparison.Ordinal) : r.Title;
                    md.Append(hasNotes?.Invoke(r.Id) == true ? $"- **[{title}](tweaks/{r.Id}.md)**" : $"- **{title}**").Append($" (`{r.Id}`): {r.Effect}");
                    if (r.Detail.Length > 0) md.Append(' ').Append(r.Detail);
                    if (r.Gain != null) md.Append($" *Measured: {Gain(r.Gain)}.*");
                    if (r.ChangesBehaviour && !group.ChangesGameplay && !r.OnByDefault) md.Append(" *Off by default.*");
                    if (r.OnByDefault) md.Append(r.ChangesBehaviour && !group.ChangesGameplay ? " *On by default; left out of `exact`.*" : " *On by default.*");
                    md.Append('\n');
                }
            }
            md.Append("<!-- tweaks:end -->");
            return md.ToString();
        }

        static string Gain(TweakGain g) => $"{g.Effect}; {g.Colony}, {g.Platform}, {g.Measured}";
    }
}
