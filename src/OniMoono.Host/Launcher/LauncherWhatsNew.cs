#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace OniMoono.Host.Launcher
{
    /// What's new: the release notes, newest first, from the Workshop item's notes file when
    /// Steam brings Moono, else GitHub's releases list (UpdateCheck's, cached).
    internal sealed unsafe partial class LauncherWindow
    {
        Task<List<MoonoRelease>> LoadNotes()
        {
            var workshop = Install.VersionedStart.UpdatesFrom;
            var forced = Environment.GetEnvironmentVariable("ONI_UPDATE_NOTES");
            var file = forced is { Length: > 0 } ? forced : workshop != null ? Path.Combine(workshop, Updated.NotesFile) : null;
            if (Updated.ReadNotes(file, m.C.Log) is { Count: > 0 } local) return Task.FromResult(local);
            return Task.Run(() => UpdateCheck.ForNotes(m.C.PersistentDataPath)).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) return t.Result;
                var e = t.Exception?.GetBaseException();
                m.C.Log($"launcher: release notes not read: {e?.GetType().Name}: {e?.Message}");
                return new List<MoonoRelease>();
            });
        }

        /// One release's notes as lines: headings ("New", "Fixes") and list items.
        internal static List<(bool Heading, string Text)> NoteLines(string body)
        {
            var lines = new List<(bool, string)>();
            foreach (var raw in body.Replace("\r", "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("<!--", StringComparison.Ordinal)) continue;
                // The build's provenance closes a release's notes: not news.
                if (line.StartsWith("Built by GitHub Actions", StringComparison.Ordinal)) break;
                if (line.StartsWith('#')) lines.Add((true, line.TrimStart('#').Trim()));
                else if (line.Length > 4 && line.StartsWith("**", StringComparison.Ordinal) && line.EndsWith("**", StringComparison.Ordinal) && !line[2..^2].Contains("**"))
                    lines.Add((true, line[2..^2].Trim()));
                else if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal)) lines.Add((false, Plain(line[2..])));
                else if (lines.Count > 0 && !lines[^1].Item1 && raw.StartsWith("  ", StringComparison.Ordinal)) lines[^1] = (false, lines[^1].Item2 + " " + Plain(line));
                else lines.Add((false, Plain(line)));
            }
            return lines;
        }

        /// Markdown's emphasis, code and links as plain text.
        static string Plain(string text)
        {
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\[([^\]]+)\]\([^)]+\)", "$1");
            return text.Replace("**", "").Replace("`", "");
        }

        void WhatsNewDialog()
        {
            var t = g.T;
            g.Fill(new Box(0, 0, width, height), Rgba.Hex(0x000000, t.Dark ? 0.55f : 0.35f));
            float dw = Math.Min(660, width - 80), dh = Math.Min(560, height - 80);
            var d = new Box((width - dw) / 2 + SidebarWidth / 2 - 40, (height - dh) / 2, dw, dh);
            if (d.X < 40) d = d with { X = 40 };
            g.Frame(d, t.Border, t.Window, 12);
            float x = d.X + 24, y = d.Y + 22;
            ui.SelectableText("sel:whatsnew-heading", L("WHATS_NEW"), x, y, Face.SemiBold, 20, t.Text);
            var all = L("ALL_RELEASES");
            var (aw, _) = g.Measure(all, Face.Regular, 13);
            if (ui.Link("all-releases", d.Right - 24 - aw, y + 5, all, 13)) Sdl.Open("https://github.com/tigin-backwards/oni-moono/releases");
            y += 44;
            var footer = d.Bottom - 64;
            var view = new Box(d.X + 1, y, d.W - 2, footer - y);
            float wrap = d.W - 48 - 18;
            List<MoonoRelease>? releases = notes is { IsCompleted: true } ? notes.Result : null;
            if (releases == null) { ui.SelectableText("sel:whatsnew-loading", L("LOADING_NOTES"), x, y, Face.Regular, 14, t.Muted); ui.Animating = true; }
            else if (releases.Count == 0) ui.SelectableText("sel:whatsnew-failed", L("NOTES_UNAVAILABLE"), x, y, Face.Regular, 14, t.Muted);
            else
            {
                var shown = releases.Where(r => !r.Prerelease || GameVersionCheck.ThisIsBeta).Take(30).ToList();
                float content = 0;
                foreach (var r in shown) content += ReleaseHeight(r, wrap) + 20;
                float scroll = ui.Scroll("notes", view, content);
                g.PushClip(view);
                float ry = y - scroll;
                foreach (var r in shown)
                {
                    float h = ReleaseHeight(r, wrap);
                    if (ry + h > view.Y - 40 && ry < view.Bottom + 40) DrawRelease(r, x, ry, wrap);
                    ry += h + 20;
                }
                g.PopClip();
            }
            g.Fill(new Box(d.X + 1, footer, d.W - 2, 1), t.Border);
            if (Install.VersionedStart.GitHub != null && ui.Button("other-versions", new Box(x, footer + 14, ui.Width(L("OTHER_VERSIONS"), 150), 36), L("OTHER_VERSIONS")))
                OtherVersions();
            float closeW = ui.Width(L("CLOSE"), 90);
            if (ui.Button("close-notes", new Box(d.Right - 24 - closeW, footer + 14, closeW, 36), L("CLOSE"), Ui.ButtonKind.Quiet) || ui.Key(Sdl.KeyEscape)) whatsNew = false;
        }

        /// Other versions… on a GitHub install: the versions page on GitHub for now.
        void OtherVersions() => Sdl.Open("https://github.com/tigin-backwards/oni-moono/releases");

        string When(MoonoRelease r)
        {
            var parts = new List<string>();
            if (DateTime.TryParse(r.Published, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at))
            {
                var days = (DateTime.UtcNow.Date - at.Date).Days;
                parts.Add(days <= 0 ? LauncherText.Capital(L("TODAY")) : days == 1 ? LauncherText.Capital(L("YESTERDAY")) : LauncherText.Date(at));
            }
            if (m.Tag != null && r.Tag == m.Tag) parts.Add(L("INSTALLED"));
            return string.Join(" · ", parts);
        }

        float ReleaseHeight(MoonoRelease r, float wrap)
        {
            float h = 28;
            foreach (var (heading, text) in NoteLines(r.Body))
                h += heading ? 26 : g.Measure(text, Face.Regular, 14, wrap - 16).H + 6;
            return h;
        }

        void DrawRelease(MoonoRelease r, float x, float y, float wrap)
        {
            var t = g.T;
            var title = UpdateCheck.Version(r.Tag) ?? r.Title;
            var (tw, th) = ui.SelectableText("sel:whatsnew-title:" + r.Tag, title, x, y, Face.SemiBold, 16, t.Text);
            ui.SelectableText("sel:whatsnew-when:" + r.Tag, When(r), x + tw + 10, y + 2, Face.Regular, 13, t.Muted);
            y += 28;
            int line = 0;
            foreach (var (heading, text) in NoteLines(r.Body))
            {
                line++;
                if (heading) { ui.SelectableText($"sel:release:{r.Tag}:{line}", text, x, y + 6, Face.SemiBold, 12, t.Muted); y += 26; continue; }
                g.Text("•", x + 2, y, Face.Regular, 14, t.Muted);
                y += ui.SelectableText($"sel:release:{r.Tag}:{line}", text, x + 16, y, Face.Regular, 14, t.Text2, wrap - 16).H + 6;
            }
        }
    }
}
