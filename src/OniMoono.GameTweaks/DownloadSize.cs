using System;
using System.Globalization;

namespace OniMoono.GameTweaks
{
    /// The GitHub updater's progress as the game's dialog shows it (GitHubDialogs): sizes in KB,
    /// MB and GB (powers of 1,000), and the bar's share. Plain .NET, so the unit tests read it.
    internal static class DownloadSize
    {
        /// `bytes` in the unit that reads best: whole KB below 1 MB, one decimal of MB below 1 GB,
        /// two of GB above. `kb`, `mb` and `gb` are the translated formats ("{0} MB").
        public static string Format(long bytes, string kb, string mb, string gb, IFormatProvider culture)
        {
            bytes = Math.Max(0, bytes);
            if (bytes < 999_500) return string.Format(culture, kb, Math.Round(bytes / 1e3).ToString("0", culture));
            if (bytes < 999_950_000) return string.Format(culture, mb, (bytes / 1e6).ToString("0.0", culture));
            return string.Format(culture, gb, (bytes / 1e9).ToString("0.00", culture));
        }

        /// The bar's share of `total`, clamped to 0..1; null when the size isn't known yet (an
        /// indeterminate bar).
        public static float? Fraction(long done, long total) =>
            total <= 0 ? null : (float)Math.Clamp((double)done / total, 0, 1);
    }
}
