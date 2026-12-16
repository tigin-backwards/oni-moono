#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace OniMoono.Host.Launcher
{
    /// Versions (docs/LAUNCHER.md, "Versions"): the game's versions dialog in the launcher, for an
    /// install the updater serves (a GitHub install, or a release's player that makes one:
    /// GitHubUpdate.Available). Its rows and every request are the updater's (GitHubUpdate.Versions,
    /// GitHubUpdate.Send, Install.UpdaterService), as in the game, so the rules are the same: Use
    /// this version downloads when needed and pins (the newest for the game unpins), Back to latest
    /// unpins, Update unpins and updates. The job's progress and failure show in the dialog; the
    /// version a finished job switched to is the one Play starts (Program.RunLauncher), with no
    /// restart. Reachable when a version crashes before the game's menu, where the game's dialog
    /// isn't.
    internal sealed unsafe partial class LauncherWindow
    {
        bool versionsOpen;
        string[][] versionRows = [];
        string? versionChosen;
        /// The last job's status (GitHubUpdate.Status's row) while one ran or after it ended, and
        /// its request; null before any.
        string[]? versionJob;
        (string Op, string? Version) versionAsked;
        long versionPolled;
        string? versionsFocus;

        /// Whether Versions shows: an install the updater serves.
        static bool VersionsAvailable => GitHubUpdate.Available;

        bool VersionJobRunning => versionJob is { } s && s[0] == "running";

        void OpenVersions()
        {
            versionsOpen = true;
            whatsNew = false;
            ReadVersions();
            versionChosen = versionRows.FirstOrDefault(r => r[2].Split(',').Contains("playing"))?[0] ?? versionRows.FirstOrDefault()?[0];
            // Opened by the keyboard: its focus goes to the chosen row once it is drawn.
            versionsFocus = versionChosen != null && ui.KeyboardUsed ? "version:" + versionChosen : null;
            m.C.Log($"launcher: Versions opened ({versionRows.Length} versions)");
        }

        void ReadVersions() => versionRows = GitHubUpdate.Versions(UpdateCheck.Listed, m.C.Log);

        void AskVersions(string op, string? version)
        {
            versionAsked = (op, version);
            versionJob = GitHubUpdate.Send(op, version, m.C.Log);
            versionPolled = Environment.TickCount64;
            m.C.Log($"launcher: Versions: {op}{(version != null ? " " + version : "")}: {versionJob[0]}");
        }

        /// The job's status, 4 times a second while it runs; the rows again once it ends.
        void PollVersions()
        {
            if (!VersionJobRunning) return;
            ui.Animating = true;
            if (Environment.TickCount64 - versionPolled < 250) return;
            versionPolled = Environment.TickCount64;
            versionJob = GitHubUpdate.Status(m.C.Log);
            if (versionJob[0] == "running") return;
            m.C.Log(versionJob[0] == "done" ? $"launcher: Versions: {versionAsked.Op} done; Play starts Moono {versionJob[6]}"
                : $"launcher: Versions: {versionAsked.Op} failed ({versionJob[4]}): {versionJob[5]}");
            ReadVersions();
        }

        /// Play or Quit with a job still running: it is canceled, and the version playing stays.
        void EndVersions()
        {
            if (!VersionJobRunning) return;
            GitHubUpdate.Send("update-cancel", null, m.C.Log);
            m.C.Log("launcher: Versions: the job canceled as the launcher ends");
        }

        void VersionsDialog()
        {
            var t = g.T;
            PollVersions();
            // (FocusTo needs the row drawn last frame: tried until it holds.)
            if (versionsFocus != null)
            {
                if (ui.KeyFocus == versionsFocus) versionsFocus = null;
                else ui.FocusTo(versionsFocus);
            }
            g.Fill(new Box(0, 0, width, height), Rgba.Hex(0x000000, t.Dark ? 0.55f : 0.35f));
            float dw = Math.Min(780, width - 80), dh = Math.Min(600, height - 80);
            var d = new Box((width - dw) / 2 + SidebarWidth / 2 - 40, (height - dh) / 2, dw, dh);
            if (d.X < 40) d = d with { X = 40 };
            g.Frame(d, t.Border, t.Window, 12);
            float x = d.X + 24, y = d.Y + 22;
            ui.SelectableText("sel:versions-heading", L("VERSIONS_TITLE"), x, y, Face.SemiBold, 20, t.Text);
            y += 44;
            bool running = VersionJobRunning;
            // The job's line, its bar or its failure, above the footer.
            var footer = d.Bottom - 64;
            float statusH = versionJob == null || versionJob[0] == "failed" && versionJob[4] == "Canceled" ? 0 : running ? 58 : 50;
            var listView = new Box(d.X + 1, y, 280, footer - y - statusH - 8);
            if (versionRows.Length <= 1) ui.SelectableText("sel:versions-none", VersionsText.NoVersions(), x, y, Face.Regular, 14, t.Muted, d.W - 48);
            else VersionList(listView, x);
            // The chosen version's notes, right of the list.
            var notesView = new Box(d.X + 300, y, d.W - 301, listView.H);
            if (versionRows.Length > 1 && versionRows.FirstOrDefault(r => r[0] == versionChosen) is { } chosenRow) VersionNotes(chosenRow, notesView);
            if (statusH > 0) VersionStatus(new Box(x, footer - statusH, d.W - 48, statusH));
            g.Fill(new Box(d.X + 1, footer, d.W - 2, 1), t.Border);
            // Update and Back to latest at the left; Close (Cancel while a job runs) and Use this
            // version, the primary, at the right.
            float bx = x, by = footer + 14;
            var switchTo = versionJob is { } j && j[0] == "done" ? j[6] : null;
            if (UpdateCheck.Done && UpdateCheck.Result != null)
            {
                float uw = ui.Width(L("UPDATE"), 90);
                if (ui.Button("versions-update", new Box(bx, by, uw, 36), L("UPDATE"), Ui.ButtonKind.Tonal, enabled: !running)) AskVersions("update", null);
                bx += uw + 10;
            }
            float lw = ui.Width(L("BACK_TO_LATEST"), 120);
            if (ui.Button("versions-latest", new Box(bx, by, lw, 36), L("BACK_TO_LATEST"), enabled: !running && versionRows.Length > 0)) AskVersions("use-version", "latest");
            var chosen = versionRows.FirstOrDefault(r => r[0] == versionChosen);
            float useW = ui.Width(L("USE_VERSION"), 140);
            var useBox = new Box(d.Right - 24 - useW, by, useW, 36);
            if (ui.Button("versions-use", useBox, L("USE_VERSION"), Ui.ButtonKind.Primary, enabled: !running && chosen != null && VersionsText.CanUse(chosen, switchTo)))
                AskVersions("use-version", chosen![0]);
            if (running)
            {
                float cw = ui.Width(L("CANCEL"), 90);
                if (ui.Button("versions-cancel", new Box(useBox.X - 10 - cw, by, cw, 36), L("CANCEL"), Ui.ButtonKind.Quiet) || ui.Key(Sdl.KeyEscape))
                    versionJob = GitHubUpdate.Send("update-cancel", null, m.C.Log);
            }
            else
            {
                float cw = ui.Width(L("CLOSE"), 90);
                if (ui.Button("versions-close", new Box(useBox.X - 10 - cw, by, cw, 36), L("CLOSE"), Ui.ButtonKind.Quiet) || ui.Key(Sdl.KeyEscape))
                {
                    versionsOpen = false;
                    versionsFocus = null;
                    ui.ResetScroll("versions");
                }
            }
        }

        const float VersionRowH = 52;

        /// The rows, newest first: the version and its tags. A row for another game update is
        /// grayed and can't be used. Up and Down move along them (one arrow-key group), Enter or a
        /// click chooses one.
        void VersionList(Box view, float x)
        {
            var t = g.T;
            float content = versionRows.Length * VersionRowH;
            float scroll = ui.Scroll("versions", view, content);
            float rw = content > view.H ? view.W - 34 : view.W - 24;
            g.PushClip(view);
            ui.Group("versions-list", AxRole.List, view, L("VERSIONS_TITLE"));
            float ry = view.Y - scroll;
            int pos = 0;
            foreach (var row in versionRows)
            {
                pos++;
                var b = new Box(x, ry, rw, VersionRowH - 6);
                ry += VersionRowH;
                var id = "version:" + row[0];
                bool click = ui.Clicked(id, b, group: "versions", radius: 8);
                bool selected = row[0] == versionChosen;
                bool usable = row[5] == "1";
                ui.Mark(id, AxRole.ListItem, label: VersionsText.Label(row), selected: selected, pos: pos, size: versionRows.Length, disabled: !usable);
                var look = UiRules.LookFor(true, ui.Hot == id, ui.Held(id));
                if (selected || look == UiRules.Look.Pressed) g.Fill(b, t.Selected, 8);
                else if (look == UiRules.Look.Hover) g.Fill(b, t.Hover, 8);
                if (click && versionChosen != row[0])
                {
                    versionChosen = row[0];
                    ui.ResetScroll("version-notes");
                }
                ui.Quiet(true);
                g.Text(row[0], b.X + 12, b.Y + 6, Face.SemiBold, 15, usable ? t.Text : t.Muted);
                var tags = string.Join(" · ", VersionsText.Tags(row));
                if (tags.Length > 0) g.Text(g.Fit(tags, Face.Regular, 12, b.W - 24), b.X + 12, b.Y + 26, Face.Regular, 12, usable ? t.Green : t.Muted);
                ui.Quiet(false);
            }
            ui.EndGroup();
            g.PopClip();
        }

        /// The chosen version's release notes, from the releases list the update check read.
        void VersionNotes(string[] row, Box view)
        {
            var t = g.T;
            var release = UpdateCheck.Listed?.FirstOrDefault(r => UpdateCheck.Version(r.Tag) == row[0]);
            float x = view.X + 16, wrap = view.W - 32 - 18;
            // A version older than the game data folder setting: how to use it, above its notes.
            if (VersionsText.DataFolderBlocked(row))
            {
                float h = ui.SelectableText("sel:version-data-folder", VersionsText.DataFolderWhy(), x, view.Y, Face.SemiBold, 14, t.Amber, wrap).H + 14;
                view = view with { Y = view.Y + h, H = view.H - h };
            }
            if (release == null)
            {
                ui.SelectableText("sel:version-no-notes", L("NOTES_UNAVAILABLE"), x, view.Y, Face.Regular, 14, t.Muted, wrap);
                return;
            }
            float scroll = ui.Scroll("version-notes", view, ReleaseHeight(release, wrap) + 8);
            g.PushClip(view);
            DrawRelease(release, x, view.Y - scroll, wrap);
            g.PopClip();
        }

        /// The job: its version and step over a bar while it runs; once done, the version Play
        /// starts; failed, the reason, its details and Retry where it can help.
        void VersionStatus(Box b)
        {
            var t = g.T;
            var s = versionJob!;
            if (s[0] == "running")
            {
                ui.SelectableText("sel:versions-progress-heading", VersionsText.Heading(s), b.X, b.Y, Face.SemiBold, 14, t.Text);
                var (line, share) = VersionsText.Progress(s);
                var bar = new Box(b.X, b.Y + 26, b.W, 6);
                g.Fill(bar, t.Control, 3);
                if (share is { } f) g.Fill(bar with { W = Math.Max(6, bar.W * ui.Animate("versions-bar", f, 200)) }, t.Primary, 3);
                else
                {
                    // Not known yet: a short segment sweeps across.
                    float at = Environment.TickCount64 % 1400 / 1400f;
                    g.PushClip(bar);
                    g.Fill(bar with { X = bar.X - bar.W * 0.3f + at * bar.W * 1.3f, W = bar.W * 0.3f }, t.Primary, 3);
                    g.PopClip();
                }
                ui.Mark("versions-bar", AxRole.ProgressIndicator, label: line.Length > 0 ? line : VersionsText.Heading(s), box: bar);
                if (line.Length > 0) ui.SelectableText("sel:versions-progress", line, b.X, b.Y + 38, Face.Regular, 13, t.Muted);
                return;
            }
            if (s[0] == "done")
            {
                ui.SelectableText("sel:versions-ready", L("VERSION_READY", s[6]), b.X, b.Y + 4, Face.SemiBold, 14, t.Green, b.W);
                return;
            }
            var (reason, again) = VersionsText.Failure(s[4]);
            ui.SelectableText("sel:versions-failed", reason, b.X, b.Y, Face.SemiBold, 14, t.Amber, b.W - 100);
            if (s[5].Length > 0) ui.SelectableText("sel:versions-details", g.Fit(VersionsText.Details(s[5]), Face.Regular, 12, b.W - 100), b.X, b.Y + 24, Face.Regular, 12, t.Muted);
            if (again)
            {
                float rw = ui.Width(L("RETRY"), 80);
                if (ui.Button("versions-retry", new Box(b.Right - rw, b.Y, rw, 32), L("RETRY"))) AskVersions(versionAsked.Op, versionAsked.Version);
            }
        }
    }
}
