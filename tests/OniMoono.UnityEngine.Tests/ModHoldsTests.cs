using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using OniMoono.Host;
using OniMoono.Host.Launcher;
using Steamworks;
using Xunit;

namespace OniMoono.Tests
{
    /// The launcher's Updates and paused mods (src/OniMoono.Host/ModHolds.cs and the Steamworks.NET
    /// port's MoonoModHolds, compiled in here): the settings file and its migration from Update
    /// before Play, the mode and pause rules, which mods are held, and the hold the game and its
    /// mods meet in Steamworks (a query's result rewritten, downloads refused, other items as Steam
    /// answers).
    [Collection("MoonoModHolds")]
    public class ModHoldsTests
    {
        // ----- The settings file -----

        [Fact]
        public void UpdateBeforePlayTrueMigratesToBeforePlay()
        {
            Assert.Equal(ModHolds.Mode.BeforePlay, ModHolds.ModeOf(PlayerSettings.Parse("""{ "updateModsBeforePlay": true }""")));
            Assert.Equal(ModHolds.Mode.InGame, ModHolds.ModeOf(PlayerSettings.Parse("""{ "updateModsBeforePlay": false }""")));
            Assert.Equal(ModHolds.Mode.InGame, ModHolds.ModeOf(PlayerSettings.Parse("{}")));
            // The new key wins over the old one.
            Assert.Equal(ModHolds.Mode.Manual, ModHolds.ModeOf(PlayerSettings.Parse("""{ "updateModsBeforePlay": true, "modUpdates": "manual" }""")));
            Assert.Equal(ModHolds.Mode.InGame, ModHolds.ModeOf(PlayerSettings.Parse("""{ "updateModsBeforePlay": true, "modUpdates": "in-game" }""")));
            Assert.Throws<FormatException>(() => PlayerSettings.Parse("""{ "modUpdates": "sometimes" }"""));
        }

        [Fact]
        public void TheModeAndPausesRoundTripAndAnOlderMoonoReadsBeforePlay()
        {
            var s = new PlayerSettings();
            ModHolds.SetMode(s, ModHolds.Mode.BeforePlay);
            s.PausedMods.Add(2_000_000_002);
            s.PausedMods.Add(1_000_000_001);
            var json = JsonNode.Parse(s.ToJson()).AsObject();
            Assert.Equal("before-play", (string)json["modUpdates"]);
            // (An older Moono reads Update before Play.)
            Assert.True((bool)json["updateModsBeforePlay"]);
            Assert.Equal(["1000000001", "2000000002"], json["pausedMods"].AsArray().Select(n => (string)n));
            var back = PlayerSettings.Parse(s.ToJson());
            Assert.Equal(ModHolds.Mode.BeforePlay, ModHolds.ModeOf(back));
            Assert.Equal([1_000_000_001UL, 2_000_000_002UL], back.PausedMods);

            // In game writes neither key; Manual no Update before Play.
            ModHolds.SetMode(s, ModHolds.Mode.InGame);
            json = JsonNode.Parse(s.ToJson()).AsObject();
            Assert.False(json.ContainsKey("modUpdates"));
            Assert.False(json.ContainsKey("updateModsBeforePlay"));
            ModHolds.SetMode(s, ModHolds.Mode.Manual);
            json = JsonNode.Parse(s.ToJson()).AsObject();
            Assert.Equal("manual", (string)json["modUpdates"]);
            Assert.False(json.ContainsKey("updateModsBeforePlay"));
        }

        /// The Tweaks screen's write (PlayerSettings.Apply) keeps the mode and the pauses.
        [Fact]
        public void ATweakChangeKeepsTheModeAndThePauses()
        {
            var file = PlayerSettings.Parse("""{ "modUpdates": "manual", "pausedMods": ["42", 7] }""");
            var next = EffectiveOptions.Apply(file, [], new Dictionary<string, bool>(), null, null);
            Assert.Equal(ModHolds.Mode.Manual, ModHolds.ModeOf(next));
            Assert.Equal([7UL, 42UL], next.PausedMods);
        }

        // ----- The rules -----

        static readonly HashSet<ulong> Paused = [5];

        [Fact]
        public void PausesHoldOutsideManualAndManualHoldsEveryMod()
        {
            // Held: the paused mod in In game and Before Play; every Workshop mod in Manual.
            Assert.True(ModHolds.Held(ModHolds.Mode.InGame, Paused, 5));
            Assert.False(ModHolds.Held(ModHolds.Mode.InGame, Paused, 6));
            Assert.True(ModHolds.Held(ModHolds.Mode.BeforePlay, Paused, 5));
            Assert.True(ModHolds.Held(ModHolds.Mode.Manual, Paused, 6));
            Assert.False(ModHolds.Held(ModHolds.Mode.Manual, Paused, 0));
            // Shown as paused outside Manual only: the pause comes back after Manual.
            Assert.True(ModHolds.ShowsPaused(ModHolds.Mode.InGame, Paused, 5));
            Assert.False(ModHolds.ShowsPaused(ModHolds.Mode.Manual, Paused, 5));
            // Out of date: a newer upload, but a paused mod's (outside Manual).
            Assert.False(ModHolds.OutOfDate(ModHolds.Mode.InGame, Paused, 5, newerUpload: true));
            Assert.True(ModHolds.OutOfDate(ModHolds.Mode.InGame, Paused, 6, newerUpload: true));
            Assert.True(ModHolds.OutOfDate(ModHolds.Mode.Manual, Paused, 5, newerUpload: true));
            Assert.False(ModHolds.OutOfDate(ModHolds.Mode.Manual, Paused, 6, newerUpload: false));
            // The launcher updates by itself in Before Play only, never a held mod.
            Assert.True(ModHolds.UpdatesBeforePlay(ModHolds.Mode.BeforePlay, Paused, 6));
            Assert.False(ModHolds.UpdatesBeforePlay(ModHolds.Mode.BeforePlay, Paused, 5));
            Assert.False(ModHolds.UpdatesBeforePlay(ModHolds.Mode.InGame, Paused, 6));
            Assert.False(ModHolds.UpdatesBeforePlay(ModHolds.Mode.Manual, Paused, 6));
        }

        static ModsFile List(params (string Id, int Platform, int Status, long Version)[] mods)
        {
            var array = new JsonArray();
            foreach (var (id, platform, status, version) in mods)
                array.Add(new JsonObject
                {
                    ["label"] = new JsonObject { ["distribution_platform"] = platform, ["id"] = id, ["title"] = "<b>Mod</b> " + id, ["version"] = version },
                    ["status"] = status,
                    ["enabledForDlc"] = new JsonArray(),
                });
            var path = Path.Combine(Path.GetTempPath(), "modholds-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(path, new JsonObject { ["version"] = 1, ["mods"] = array }.ToJsonString());
            try { return ModsFile.Read(path, out _); }
            finally { File.Delete(path); }
        }

        [Fact]
        public void HeldModsAreInstalledWorkshopEntriesButMoonosOwnItem()
        {
            var list = List(("5", ModsFile.Steam, 1, 1_700_000_000), ("6", ModsFile.Steam, 1, 1_700_000_500), ("7", ModsFile.Steam, 3, 1_700_000_000),
                ("8", ModsFile.Steam, 1, 0), ("local", ModsFile.Local, 1, 12345), ("9", ModsFile.Steam, 1, 1_700_000_900));
            bool Moono(string folder) => Path.GetFileName(folder) == "9";
            var paused = ModHolds.Compute(ModHolds.Mode.InGame, Paused, list, "/game", Moono);
            var hold = Assert.Single(paused);
            Assert.Equal((5UL, "Mod 5", 1_700_000_000u, Path.Combine("/game", "mods", "Steam", "5")), (hold.Id, hold.Name, hold.Version, hold.Folder));
            // Manual: every installed Workshop mod with an upload time; not one the game reinstalls
            // (status 3), nor one without a version, a local mod, or Moono's own item.
            var manual = ModHolds.Compute(ModHolds.Mode.Manual, Paused, list, "/game", Moono);
            Assert.Equal([5UL, 6UL], manual.Select(h => h.Id));
            Assert.Contains("2 Workshop mods held", ModHolds.Line(ModHolds.Mode.Manual, Paused, manual));
            Assert.Equal("mods: updates In game, 1 paused: Mod 5 (Workshop 5) kept 2023-11-14 22:13 UTC", ModHolds.Line(ModHolds.Mode.InGame, Paused, paused));
            Assert.Empty(ModHolds.Compute(ModHolds.Mode.BeforePlay, new HashSet<ulong>(), list, "/game", Moono));
        }

        // ----- The hold in Steamworks.NET -----

        [Fact]
        public void AHeldItemsQueryResultGivesItsCopyAndOthersAreUntouched()
        {
            var lines = new List<string>();
            MoonoModHolds.Log = lines.Add;
            MoonoModHolds.Set(new Dictionary<ulong, MoonoModHolds.Hold> { [5] = new(1_700_000_000, "/nowhere/5", "Mod 5") });
            try
            {
                // A held item's newer upload: the held copy's time, once logged.
                uint updated = 1_700_100_000;
                MoonoModHolds.OnQueryResult(5, 555, ref updated);
                Assert.Equal(1_700_000_000u, updated);
                updated = 1_700_100_000;
                MoonoModHolds.OnQueryResult(5, 555, ref updated);
                Assert.Equal("mods: Mod 5 (Workshop 5) held: kept 2023-11-14 22:13 UTC, newest upload 2023-11-16 02:00 UTC", Assert.Single(lines));
                // Another item: as Steam answered.
                uint other = 1_700_100_000;
                MoonoModHolds.OnQueryResult(6, 666, ref other);
                Assert.Equal(1_700_100_000u, other);

                // State: a held item never needs an update; another keeps its flags.
                Assert.Equal(1u | 4u, MoonoModHolds.OnItemState(5, 1 | 4 | 8));
                Assert.Equal(1u | 4u | 8u, MoonoModHolds.OnItemState(6, 1 | 4 | 8));

                // Install info: the held copy's time (its folder only while it exists).
                string folder = "/steam/5.bin";
                uint stamp = 1_700_100_000;
                MoonoModHolds.OnInstallInfo(5, ref folder, ref stamp);
                Assert.Equal((1_700_000_000u, "/steam/5.bin"), (stamp, folder));
                folder = "/steam/6.bin";
                stamp = 1_700_100_000;
                MoonoModHolds.OnInstallInfo(6, ref folder, ref stamp);
                Assert.Equal((1_700_100_000u, "/steam/6.bin"), (stamp, folder));
            }
            finally { MoonoModHolds.Set(new Dictionary<ulong, MoonoModHolds.Hold>()); MoonoModHolds.Log = _ => { }; }
        }

        [Fact]
        public void AHeldItemsDownloadsAreRefused()
        {
            var game = Path.Combine(Path.GetTempPath(), "modholds-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(game);
            MoonoModHolds.Set(new Dictionary<ulong, MoonoModHolds.Hold> { [5] = new(1_700_000_000, game, "Mod 5") });
            try
            {
                Assert.True(MoonoModHolds.RefuseItem(5));
                Assert.False(MoonoModHolds.RefuseItem(6));
                // A file is refused once a query named it as the held item's upload.
                Assert.False(MoonoModHolds.RefuseFile(555));
                uint updated = 1_700_000_000;
                MoonoModHolds.OnQueryResult(5, 555, ref updated);
                MoonoModHolds.OnQueryResult(6, 666, ref updated);
                Assert.True(MoonoModHolds.RefuseFile(555));
                Assert.False(MoonoModHolds.RefuseFile(666));
                Assert.False(MoonoModHolds.RefuseFile(0));
                // The game's copy as the install's folder while it is there (the game then scans
                // its kinds of content, not the newer upload's).
                string folder = "/steam/5.bin";
                uint stamp = 0;
                MoonoModHolds.OnInstallInfo(5, ref folder, ref stamp);
                Assert.Equal(game, folder);
                // No holds: nothing is refused.
                MoonoModHolds.Set(new Dictionary<ulong, MoonoModHolds.Hold>());
                Assert.False(MoonoModHolds.RefuseItem(5));
                Assert.False(MoonoModHolds.RefuseFile(555));
            }
            finally { MoonoModHolds.Set(new Dictionary<ulong, MoonoModHolds.Hold>()); Directory.Delete(game, true); }
        }
    }
}
