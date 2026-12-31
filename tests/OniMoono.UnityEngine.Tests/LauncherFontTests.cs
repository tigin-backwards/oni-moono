#nullable enable
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using OniMoono.Host.Launcher;
using Xunit;

namespace OniMoono.Tests
{
    /// The order of the system's fonts the launcher takes other scripts from (FallbackFont.Groups):
    /// the first font that has a character draws it.
    public class LauncherFontTests
    {
        static string[] Names(OSPlatform system, string language) =>
            FallbackFont.Groups(system, "", language).Select(g => Path.GetFileName(g[^1].Path)).ToArray();

        /// Arial Unicode has every script, so it comes after the languages' fonts (#244).
        [Theory]
        [InlineData("zh", "Hiragino Sans GB.ttc")]
        [InlineData("ja", "ヒラギノ角ゴシック W3.ttc")]
        [InlineData("ko", "AppleSDGothicNeo.ttc")]
        public void MacUsesTheLanguagesFont(string language, string font)
        {
            var names = Names(OSPlatform.OSX, language);
            Assert.Equal("Arial.ttf", names[0]);
            Assert.Equal(font, names[1]);
            Assert.Equal("Arial Unicode.ttf", names[^1]);
            Assert.Equal(5, names.Distinct().Count());
        }

        [Theory]
        [InlineData("zh", "simsun.ttc")]
        [InlineData("ja", "msgothic.ttc")]
        [InlineData("ko", "malgun.ttf")]
        [InlineData("de", "simsun.ttc")]
        public void WindowsUsesTheLanguagesFont(string language, string font)
        {
            var names = Names(OSPlatform.Windows, language);
            Assert.Equal("segoeui.ttf", names[0]);
            Assert.Equal(font, names[1]);
            Assert.Equal(4, names.Distinct().Count());
        }

        /// Noto Sans CJK is one collection: Japanese, Korean, Simplified Chinese, ...
        [Theory]
        [InlineData("ja", 0)]
        [InlineData("ko", 1)]
        [InlineData("zh", 2)]
        [InlineData("de", 0)]
        public void LinuxUsesTheLanguagesFace(string language, int face)
        {
            var cjk = FallbackFont.Groups(OSPlatform.Linux, "", language)[1];
            Assert.All(cjk, f => Assert.Equal(f.Path.Contains("Noto") ? face : 0, f.Face));
        }
    }
}
