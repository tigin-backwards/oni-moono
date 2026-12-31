#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace OniMoono.Host.Launcher
{
    /// The system's fonts for the scripts Gabarito lacks (Cyrillic, Vietnamese's letters, and
    /// Chinese, Japanese and Korean for the translations and mod names), the first found of
    /// each group: the system's own UI fonts, as the game ships no font files SDL_ttf could
    /// read (its CJK fonts are TextMeshPro atlases). A group's fonts are used in this order, so
    /// the first one has no CJK, and the CJK font of the launcher's language (LauncherText.Code)
    /// comes next: its shared Han characters take that language's shapes (Japanese kanji from
    /// a Japanese font, not a Chinese one). Face: the font's place in a collection.
    static class FallbackFont
    {
        internal static (string Path, int Face)[][] Groups(OSPlatform system, string fonts, string language)
        {
            static (string, int)[] Of(int face, params string[] paths) => paths.Select(p => (p, face)).ToArray();
            (string, int)[] Win(params string[] names) => names.Select(n => (Path.Combine(fonts, n), 0)).ToArray();
            if (system == OSPlatform.Linux)
                return [Of(0, "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/TTF/DejaVuSans.ttf", "/usr/share/fonts/dejavu/DejaVuSans.ttf", "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf"),
                    // Each covers the three. Noto Sans CJK's faces are Japanese, Korean, Simplified Chinese, ...
                    [.. Of(language switch { "ko" => 1, "zh" => 2, _ => 0 },
                        "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc", "/usr/share/fonts/noto-cjk/NotoSansCJK-Regular.ttc", "/usr/share/fonts/google-noto-cjk/NotoSansCJK-Regular.ttc",
                        "/usr/share/fonts/google-noto-sans-cjk-vf-fonts/NotoSansCJK-VF.ttc"),
                     .. Of(0, "/usr/share/fonts/truetype/wqy/wqy-microhei.ttc", "/usr/share/fonts/wenquanyi/wqy-microhei/wqy-microhei.ttc",
                        "/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc", "/usr/share/fonts/wenquanyi/wqy-zenhei/wqy-zenhei.ttc")]];
            // Latin and Cyrillic, zh, ja, ko, and what is left.
            List<(string, int)[]> groups = system == OSPlatform.Windows
                ? [Win("segoeui.ttf"), Win("msyh.ttc", "simsun.ttc"), Win("YuGothM.ttc", "msgothic.ttc"), Win("malgun.ttf")]
                : [Of(0, "/System/Library/Fonts/Supplemental/Arial.ttf"), Of(0, "/System/Library/Fonts/PingFang.ttc", "/System/Library/Fonts/Hiragino Sans GB.ttc"),
                   Of(0, "/System/Library/Fonts/ヒラギノ角ゴシック W3.ttc"), Of(0, "/System/Library/Fonts/AppleSDGothicNeo.ttc"), Of(0, "/System/Library/Fonts/Supplemental/Arial Unicode.ttf")];
            int first = language switch { "ja" => 2, "ko" => 3, _ => 1 };
            var own = groups[first];
            groups.RemoveAt(first);
            groups.Insert(1, own);
            return groups.ToArray();
        }
    }
}
