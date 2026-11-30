using System.IO;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Text.RegularExpressions;
using OniMoono.GameTweaks;
using OniMoono.Host.GameTweaks;
using Xunit;

namespace OniMoono.Tests
{
    /// failed-load-dialog's list (src/OniMoono.GameTweaks/FailedLoadList.cs, compiled in here):
    /// the missing prefabs read from SaveManager.Load's warnings, and the dialog's text.
    public class FailedLoadListTests
    {
        static string Source([CallerFilePath] string here = "") =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "OniMoono.GameTweaks", "FailedLoadDialog.cs"));

        const string Intro = "It uses things from mods that aren't enabled:", Unnamed = "It may use things from mods that aren't enabled.", More = "and {0} more";

        [Theory]
        [InlineData("[13:31:43.281] [2] [WARNING] Could not find prefab 'InsulationCompositionTile'", "InsulationCompositionTile")]
        [InlineData("Could not find prefab 'PAirlockDoorInsulated'", "PAirlockDoorInsulated")]
        [InlineData("Could not find prefab ''", null)]
        [InlineData("[WARNING] null HydroponicFarmCompletePrimary element has no element.", null)]
        [InlineData("Could not find prefab 'Unclosed", null)]
        [InlineData(null, null)]
        public void ReadsThePrefabFromTheWarning(string message, string expected) => Assert.Equal(expected, FailedLoadList.PrefabOf(message));

        [Fact]
        public void NoNamesSaysItMayUseMods() => Assert.Equal(Unnamed, FailedLoadList.Body([], Intro, Unnamed, More));

        /// The intro stays centered; the list under it is left-aligned.
        [Fact]
        public void ListsEachNameOnItsLineLeftAligned() =>
            Assert.Equal(Intro + "\n<align=left>•\u00A0WoodenMeshTile\n•\u00A0WoodenGasTile</align>",
                FailedLoadList.Body(["WoodenMeshTile", "WoodenGasTile"], Intro, Unnamed, More));

        /// An ID over Longest keeps its start and end around an ellipsis, at Longest characters.
        [Theory]
        [InlineData("CustomSandStoneTile", "CustomSandStoneTile")]
        [InlineData("SuperInsulatedConveyorRailBridgeJunctionExtended", "SuperInsulatedConv…eJunctionExtended")]
        [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789")]
        public void ShortensTheMiddleOfALongID(string id, string expected)
        {
            Assert.Equal(expected, FailedLoadList.Shorten(id));
            Assert.True(FailedLoadList.Shorten(id).Length <= FailedLoadList.Longest);
        }

        [Fact]
        public void NineNamesAreAllShown()
        {
            var ids = Enumerable.Range(1, FailedLoadList.Shown + 1).Select(i => "P" + i).ToArray();
            var lines = FailedLoadList.Lines(ids, More);
            Assert.Equal(ids.Length, lines.Count);
            Assert.Equal("•\u00A0P9", lines[^1]);
        }

        /// "and N more" is the block's last line, aligned with the list.
        [Fact]
        public void MoreThanNineAreCut()
        {
            var ids = Enumerable.Range(1, 20).Select(i => "P" + i).ToArray();
            var lines = FailedLoadList.Lines(ids, More);
            Assert.Equal(FailedLoadList.Shown + 1, lines.Count);
            Assert.Equal("•\u00A0P8", lines[^2]);
            Assert.Equal("and 12 more", lines[^1]);
            Assert.EndsWith("\n•\u00A0P8\nand 12 more</align>", FailedLoadList.Body(ids, Intro, Unnamed, More));
        }

        /// The dialog's English fallback (the Moono Tweaks menu off, so no strings installed) is
        /// the catalog's English.
        [Fact]
        public void FallbackIsTheCatalogsEnglish()
        {
            var source = File.ReadAllText(Source());
            var asked = Regex.Matches(source, @"Ui\(""([A-Z_]+)"", ""((?:[^""\\]|\\.)*)""\)").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToArray();
            Assert.Equal(4, asked.Length);
            foreach (var (name, english) in asked)
                Assert.Equal(TweakStrings.Ui.Single(u => u.Name == name).English, english);
        }
    }
}
