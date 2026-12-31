#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ModSettingsSample.PLib;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// A mod's PLib settings in the launcher (docs/LAUNCHER.md, "Mod settings"): the form read from
    /// a DLL (this one, with PLib's names declared below) and the settings file.
    public sealed class ModSettingsTests : IDisposable
    {
        readonly string mods = Directory.CreateTempSubdirectory("mod-settings-").FullName;
        readonly string folder;

        public ModSettingsTests()
        {
            folder = Path.Combine(mods, "Local", "sample");
            Directory.CreateDirectory(folder);
            var dll = typeof(ModSettingsTests).Assembly.Location;
            File.Copy(dll, Path.Combine(folder, Path.GetFileName(dll)));
        }

        public void Dispose() => Directory.Delete(mods, true);

        ModForm Form(Func<string, bool>? hasDlc = null) => Assert.Single(ModSettingsReader.Read(folder, mods, folder, "", hasDlc ?? (_ => true)));
        static ModOption Option(ModForm form, string id) => form.Options.Single(o => o.Id == id);

        string Write(ModForm form, string json)
        {
            File.WriteAllText(form.File, json);
            return form.File;
        }

        [Fact]
        public void AFormHasTheClassesOptions()
        {
            var form = Form();
            Assert.Equal(Path.Combine(folder, "Sample.json"), form.File);
            Assert.True(form.Indented);
            Assert.Equal(["On", "Count", "Color", "Inner/Deep", "Computed", "Loop/X", "Plain"], form.Options.Select(o => o.Id));
            var count = Option(form, "Count");
            Assert.Equal((ModOptionKind.Integer, 1d, 9d), (count.Kind, count.Min!.Value, count.Max!.Value));
            Assert.Equal(["Red", "Deep blue"], Option(form, "Color").Choices.Select(c => c.Text));
        }

        [Fact]
        public void TextsComeFromTheModsStringsWithItsNamesFilledIn()
        {
            var form = Form();
            Assert.Equal("Use the Auto-Sweeper", Option(form, "On").Title);
            Assert.Equal("A {Hotkey} nobody knows", Option(form, "On").Tooltip);
            Assert.Equal("How many", Option(form, "Count").Title);
            // A key without a text, and a blank title: the property's name.
            Assert.Equal("Computed", Option(form, "Computed").Title);
            Assert.Equal("Deep", Option(form, "Inner/Deep").Title);
        }

        [Theory]
        [InlineData("ModSettingsSample.STRINGS.ON", "ModSettingsSample.STRINGS.ON_TIP")]
        [InlineData("STRINGS.ON", "STRINGS.ON_TIP")]
        public void ATranslationIsFoundUnderAnyOfItsFieldsKeys(string on, string tip)
        {
            Directory.CreateDirectory(Path.Combine(folder, "translations"));
            File.WriteAllText(Path.Combine(folder, "translations", "zh.po"), $"msgid \"\"\nmsgstr \"\"\n\nmsgctxt \"{on}\"\nmsgid \"Use\"\nmsgstr \"使用\"\n\nmsgctxt \"{tip}\"\nmsgid \"Tip\"\nmsgstr \"提示\"\n");
            var form = Assert.Single(ModSettingsReader.Read(folder, mods, folder, "zh", _ => true));
            Assert.Equal(("使用", "提示"), (Option(form, "On").Title, Option(form, "On").Tooltip));
            Assert.Equal(("使用", "提示"), (Option(form, "Plain").Title, Option(form, "Plain").Tooltip));
        }

        [Fact]
        public void DefaultsAreTheConstructorsAndAComputedOneIsUnknown()
        {
            var form = Form();
            Assert.Equal((true, (object?)true), (Option(form, "On").DefaultKnown, Option(form, "On").Default));
            Assert.Equal(4d, Convert.ToDouble(Option(form, "Count").Default));
            Assert.Equal(2.5, Convert.ToDouble(Option(form, "Inner/Deep").Default));
            Assert.False(Option(form, "Computed").DefaultKnown);
        }

        [Fact]
        public void ALimitIsTheNumberAsItIsWritten()
        {
            var deep = Option(Form(), "Inner/Deep");
            Assert.Equal((0.1, 10d), (deep.Min!.Value, deep.Max!.Value));
        }

        [Theory]
        [InlineData("""{"Inner":{"Deep":1,"Deep":2}}""")]
        [InlineData("""{"On":"\ud800"}""")]
        [InlineData("""{"\ud800":1}""")]
        [InlineData("""{"Other":[{"A":1,"A":2}]}""")]
        public void AFileWithABrokenOrRepeatedNameIsUnreadable(string json)
        {
            var form = Form();
            Write(form, json);
            Assert.Null(ModSettingsFile.Read(form.File, mods, out var problem));
            Assert.NotNull(problem);
        }

        [Fact]
        public void SavingPutsInOnlyTheChanges()
        {
            var form = Form();
            Write(form, """{ "Other": [1, 2], "count": 3, "Color": "Red", "Inner": { "Keep": "x" } }""");
            Assert.Null(ModSettingsFile.Save(form, mods, [(Option(form, "Count"), 5d), (Option(form, "Color"), 7L), (Option(form, "Inner/Deep"), 0.1)]));
            Assert.Equal("""{"Other":[1,2],"count":5,"Color":"Blue","Inner":{"Keep":"x","Deep":0.1}}""", string.Concat(File.ReadAllText(form.File).Where(c => !char.IsWhiteSpace(c))));
            Assert.Equal([Path.GetFileName(form.File)], Directory.GetFiles(folder, "*.*").Select(Path.GetFileName).Where(f => !f!.EndsWith(".dll", StringComparison.Ordinal)));
        }

        [Fact]
        public void AMissingFileIsMadeAndAnEnumGoesInAsANumber()
        {
            var form = Form();
            Assert.Null(ModSettingsFile.Save(form, mods, [(Option(form, "Color"), 7L)]));
            var file = ModSettingsFile.Read(form.File, mods, out _)!;
            Assert.Equal((true, (object?)7L), file.Get(Option(form, "Color")));
            Assert.Contains("7", File.ReadAllText(form.File), StringComparison.Ordinal);
            // What the file lacks is the mod's default.
            Assert.Equal((true, (object?)true), file.Get(Option(form, "On")));
        }

        [Fact]
        public void ABrokenFileIsLeftAlone()
        {
            var form = Form();
            var path = Write(form, "{ \"Count\": ");
            Assert.NotNull(ModSettingsFile.Save(form, mods, [(Option(form, "Count"), 5d)]));
            Assert.Equal("{ \"Count\": ", File.ReadAllText(path));
        }

        [Fact]
        public void AFileOutsideTheModsFolderIsRefused()
        {
            Assert.NotNull(ModSettingsFile.Refusal(Path.Combine(folder, "..", "..", "..", "a.json"), mods));
            Assert.NotNull(ModSettingsFile.Refusal(Path.Combine(mods, "mods.json"), mods));
            Assert.Null(ModSettingsFile.Refusal(Path.Combine(mods, "config", "A", "config.json"), mods));
        }

        [Fact]
        public void ALinkIsRefused()
        {
            if (OperatingSystem.IsWindows()) return; // (Making a link takes a right the tests may lack.)
            var form = Form();
            var outside = Directory.CreateTempSubdirectory("mod-settings-outside-").FullName;
            try
            {
                var target = Path.Combine(outside, "a.json");
                File.WriteAllText(target, "{}");
                File.CreateSymbolicLink(form.File, target);
                Assert.NotNull(ModSettingsFile.Save(form, mods, [(Option(form, "Count"), 5d)]));
                Directory.CreateSymbolicLink(Path.Combine(mods, "config"), outside);
                Assert.NotNull(ModSettingsFile.Refusal(Path.Combine(mods, "config", "a.json"), mods));
                Assert.Equal("{}", File.ReadAllText(target));
            }
            finally { Directory.Delete(outside, true); }
        }
    }
}

#pragma warning disable CA1050, CA1812, CA1822, CA2211
namespace ModSettingsSample.PLib
{
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
    public sealed class OptionAttribute(string title, string? tooltip = null, string? category = null) : Attribute
    {
        public string Title => title;
        public string? Tooltip => tooltip;
        public string? Category => category;
    }

    [AttributeUsage(AttributeTargets.Property)]
    public sealed class LimitAttribute(double min, double max) : Attribute
    {
        public double Minimum => min;
        public double Maximum => max;
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class ConfigFileAttribute(string FileName = "config.json", bool IndentOutput = false, bool SharedConfigLocation = false) : Attribute
    {
        public string ConfigFileName => FileName;
        public bool Indent => IndentOutput;
        public bool Shared => SharedConfigLocation;
    }

    public sealed class POptions
    {
        public void RegisterOptions(object mod, Type options) => _ = (mod, options);
    }

    public sealed class LocString(string text)
    {
        public string Text => text;
        public static implicit operator LocString(string text) => new(text);
    }
}

namespace ModSettingsSample
{
    using PLib;

    public static class UI
    {
        public static string FormatAsLink(string text, string id) => $"<link=\"{id}\">{text}</link>";
    }

    public static class STRINGS
    {
        public static LocString ARM = UI.FormatAsLink("Auto-Sweeper", "SOLIDTRANSFERARM");
        public static LocString ON = "Use " + UI.FormatAsLink("the", "THE") + " {ARM}";
        public static LocString ON_TIP = "A {Hotkey} nobody knows";
    }

    public enum Colors
    {
        Red = 0,
        [Option("Deep blue")] Blue = 7,
    }

    public sealed class Inner
    {
        [Option(" "), Limit(0.1f, 10)] public float Deep { get; set; } = 2.5f;
    }

    /// Two classes that hold each other: read once.
    public sealed class Loop
    {
        [Option("X")] public bool X { get; set; }
        [Option("Back")] public LoopBack Back { get; set; } = new();
    }

    public sealed class LoopBack
    {
        [Option("Loop")] public Loop? Loop { get; set; }
    }

    [ConfigFile("Sample.json", true)]
    public class SettingsBase
    {
    }

    /// The same settings for another language, registered in place of Settings.
    public sealed class OtherSettings : SettingsBase
    {
        [Option("Other")] public bool On { get; set; }
    }

    public sealed class Settings : SettingsBase
    {
        [Option("ModSettingsSample.STRINGS.ON", "ModSettingsSample.STRINGS.ON_TIP")] public bool On { get; set; } = true;
        [Option("Sample.Texts.Count_Title"), Limit(1, 9)] public int Count { get; set; } = 4;
        [Option("Color")] public Colors Color { get; set; }
        [Option("Inner")] public Inner Inner { get; set; } = new();
        [Option("Sample.Texts.Nowhere")] public int Computed { get; set; } = Environment.ProcessorCount;
        [Option("Loop")] public Loop Loop { get; set; } = new();
        [Option("STRINGS.ON", "STRINGS.ON_TIP")] public bool Plain { get; set; }
    }

    public static class Load
    {
        static void Add(string key, string text) => _ = (key, text);

        public static void OnLoad(Dictionary<string, LocString> names)
        {
            if (names.Count > 5) new POptions().RegisterOptions(names, typeof(OtherSettings));
            else new POptions().RegisterOptions(names, typeof(Settings));
            Add("Sample.Texts.Count_Title", "How many");
            names.Add("{ARM}", STRINGS.ARM);
        }
    }
}
