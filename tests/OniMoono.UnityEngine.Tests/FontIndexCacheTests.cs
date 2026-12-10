using System;
using System.IO;
using System.Linq;
using OniMoono.Engine.Text;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// The installed fonts' face names kept between launches (SystemFonts.Faces), so a start-up
    /// opens only new or changed font files (crashes#2: opening every installed font file on the
    /// main thread kept the window from answering).
    public sealed class FontIndexCacheTests : IDisposable
    {
        readonly string folder = Path.Combine(Path.GetTempPath(), "oni-moono-font-index-" + Guid.NewGuid().ToString("N"));
        string File_ => Path.Combine(folder, "oni-moono", "system-fonts.json");

        public void Dispose()
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        static readonly (string, string, bool, bool, bool)[] Collection =
        [
            ("Microsoft YaHei", "Regular", false, false, true),
            // A face FreeType could not open: no names.
            (null, null, false, false, false),
            ("微软雅黑 UI", "Bold Italic", true, true, true),
        ];

        static readonly (string, string, bool, bool, bool)[] Emoji = [("Noto Color Emoji", "Regular", false, false, false)];

        [Fact]
        public void KeepsNamesWhileTheFileIsUnchanged()
        {
            var a = new FontIndexCache.Stamp(19704352, 638_000_000_000_000_000);
            var b = new FontIndexCache.Stamp(10_000_000, 638_100_000_000_000_000);
            var cache = FontIndexCache.Load(File_, "2.14.3");
            Assert.Equal(0, cache.Count);
            cache.Put("C:/Windows/Fonts/msyh.ttc", a, Collection);
            cache.Put("/usr/share/fonts/NotoColorEmoji.ttf", b, Emoji);
            cache.Save(File_);

            var again = FontIndexCache.Load(File_, "2.14.3");
            Assert.True(again.TryGet("C:/Windows/Fonts/msyh.ttc", a, out var names));
            Assert.Equal(Collection, names);
            Assert.True(again.TryGet("/usr/share/fonts/NotoColorEmoji.ttf", b, out names));
            Assert.Equal(Emoji, names);
            // Another size or time of change: read again.
            Assert.False(again.TryGet("C:/Windows/Fonts/msyh.ttc", a with { Length = a.Length + 1 }, out _));
            Assert.False(again.TryGet("C:/Windows/Fonts/msyh.ttc", a with { WriteTicks = a.WriteTicks + 1 }, out _));
            Assert.False(again.TryGet("C:/Windows/Fonts/simhei.ttf", a, out _));
            // Names read by another FreeType are not used.
            Assert.Equal(0, FontIndexCache.Load(File_, "2.14.4").Count);
        }

        [Fact]
        public void DropsRemovedFontsAndSurvivesABrokenFile()
        {
            var stamp = new FontIndexCache.Stamp(1, 2);
            var cache = FontIndexCache.Load(File_, "2.14.3");
            cache.Put("/fonts/a.ttf", stamp, Emoji);
            cache.Put("/fonts/b.ttf", stamp, Emoji);
            cache.Keep(["/fonts/b.ttf"]);
            cache.Save(File_);
            var again = FontIndexCache.Load(File_, "2.14.3");
            Assert.Equal(1, again.Count);
            Assert.True(again.TryGet("/fonts/b.ttf", stamp, out _));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(File_)!, "*.tmp"));

            File.WriteAllText(File_, "{\"format\": 1, \"freetype\": \"2.14.3\", \"files\": [{\"path\": ");
            Assert.Equal(0, FontIndexCache.Load(File_, "2.14.3").Count);
            File.WriteAllText(File_, "[]");
            Assert.Equal(0, FontIndexCache.Load(File_, "2.14.3").Count);
        }

        [Fact]
        public void NamesFromAFreeTypeOfTheCallersOwn()
        {
            var dejavu = Font.GetPathsToOSFonts().FirstOrDefault(p => Path.GetFileName(p) == "DejaVuSans.ttf");
            if (dejavu == null) Assert.Skip("DejaVu Sans is not installed.");
            Assert.Equal(0, FT.FT_Init_FreeType(out var library));
            try
            {
                var names = FontFace.ReadFaceNames(dejavu, library);
                Assert.Equal([("DejaVu Sans", "Book", false, false, true)], names);
            }
            finally
            {
                FT.FT_Done_FreeType(library);
            }
        }
    }
}
