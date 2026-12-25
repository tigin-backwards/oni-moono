#nullable enable
using System;
using System.Linq;

namespace OniMoono.Host.Launcher
{
    /// The Mods page's Updates (docs/LAUNCHER.md, "Paused mods and Manual"): the mode (In game,
    /// Before Play, Manual), a Workshop mod's pause, the question before leaving Manual with
    /// uploads waiting, and the Play page's line in Manual.
    internal sealed unsafe partial class LauncherWindow
    {
        /// The rows' pause column: with the Workshop, outside Manual.
        bool PauseColumn => Mods.Workshop && Mods.Mode != ModHolds.Mode.Manual;
        const float PauseW = 38;

        static string[] ModeLabels() => [L("MODE_IN_GAME"), L("MODE_BEFORE_PLAY"), L("MODE_MANUAL")];

        static string ModeLine(ModHolds.Mode mode) => mode switch
        {
            ModHolds.Mode.BeforePlay => L("MODE_BEFORE_PLAY_LINE"),
            ModHolds.Mode.Manual => L("MODE_MANUAL_LINE"),
            _ => L("MODE_IN_GAME_LINE"),
        };

        /// Leaving Manual for this mode waits on the player's yes: how many mods have newer uploads.
        (ModHolds.Mode To, int Count)? leaveManual;

        /// The mods with a newer upload that would update once Manual is left (a paused one stays held).
        int WaitingOutsideManual() => Mods.Rows.Count(r => r.Outdated && r.WorkshopId != 0 && !Mods.Paused.Contains(r.WorkshopId));

        void ChangeMode(ModHolds.Mode next)
        {
            if (Mods.Mode == ModHolds.Mode.Manual && next != ModHolds.Mode.Manual && WaitingOutsideManual() is var n and > 0)
            {
                leaveManual = (next, n);
                return;
            }
            SetMode(next);
        }

        void SetMode(ModHolds.Mode next)
        {
            // Before Play is the launcher's mod updating: the game's start-up sync of its Workshop
            // mods (WorkshopSync) runs at once.
            if (SettingsEditMods(s => ModHolds.SetMode(s, next), next == ModHolds.Mode.BeforePlay ? "Updates set to Before Play" : null) is { } problem)
                SayProblem(L("COULDNT_SAVE", problem));
        }

        /// The question before leaving Manual with newer uploads waiting (exact words: "Switching
        /// to in-game updating: N mods have newer uploads and will update the next time the game
        /// opens. This is not reversible.", Stay in Manual, Switch).
        void LeaveManualDialog()
        {
            if (leaveManual is not { } leave) return;
            string question = leave.To == ModHolds.Mode.BeforePlay
                ? leave.Count == 1 ? L("LEAVE_MANUAL_BEFORE_PLAY_ONE") : L("LEAVE_MANUAL_BEFORE_PLAY_MANY", leave.Count)
                : leave.Count == 1 ? L("LEAVE_MANUAL_IN_GAME_ONE") : L("LEAVE_MANUAL_IN_GAME_MANY", leave.Count);
            switch (Question("leave-manual", question, "", L("SWITCH"), L("STAY_MANUAL")))
            {
                case true:
                    leaveManual = null;
                    SetMode(leave.To);
                    break;
                case false:
                    leaveManual = null;
                    break;
            }
        }

        /// The settings file with the Mods page's change made, written; `sync`: the launcher's
        /// sync runs after it (Before Play), with that reason. Null when written, else why not.
        string? SettingsEditMods(Action<PlayerSettings> change, string? sync)
        {
            var next = SettingsEdit.Apply(m.Settings, GameTweaks.GameTweakNames.Rows, [], [], EffectiveOptions.DefaultSandbox, sandboxFromCommandLine: true);
            change(next);
            try { next.Write(m.C.SettingsPath); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { return e.Message; }
            m.Settings = next;
            m.C.Log($"launcher: updates {ModHolds.ModeOf(next)}, {next.PausedMods.Count} paused");
            if (sync != null) Mods.Sync(sync);
            return null;
        }

        void TogglePause(ModRow row)
        {
            bool pause = !Mods.Paused.Contains(row.WorkshopId);
            var id = row.WorkshopId;
            var problem = SettingsEditMods(s => { if (pause) s.PausedMods.Add(id); else s.PausedMods.Remove(id); }, pause ? null : "updates resumed");
            if (problem != null) SayProblem(L("COULDNT_SAVE", problem));
            else Say(pause ? L("PAUSED_SAID", row.Name) : L("RESUMED_SAID", row.Name));
        }

        /// A Workshop row's pause button (outside Manual): pause bars, or the resume arrow while
        /// paused, with a tooltip; a screen reader hears "Pause updates for NAME".
        void PauseButton(Box b, ModRow row)
        {
            var t = g.T;
            string id = "pause:" + row.Entry.Key;
            bool paused = Mods.ShowsPaused(row);
            if (ui.Clicked(id, b, radius: 6)) TogglePause(row);
            ui.Mark(id, AxRole.Button, label: paused ? L("RESUME_FOR", row.Name) : L("PAUSE_FOR", row.Name));
            var look = UiRules.LookFor(true, ui.Hot == id, ui.Held(id));
            // Paused: filled, as a chosen tab's surface; else only the hover's.
            if (look == UiRules.Look.Pressed) g.Fill(b, t.Selected, 6);
            else if (look == UiRules.Look.Hover || paused) g.Fill(b, paused && look == UiRules.Look.Hover ? t.Selected : t.Hover, 6);
            var c = paused || look != UiRules.Look.Normal ? t.Text : t.Muted;
            float cx = b.X + b.W / 2, cy = b.Y + b.H / 2;
            if (paused)
            {
                // ▶ (resume): a filled triangle, stroked edge to edge.
                for (float i = 0; i <= 9; i += 0.75f)
                {
                    float h = 6 * (1 - i / 10);
                    Span<(float, float)> line = [(cx - 4 + i, cy - h), (cx - 4 + i, cy + h)];
                    g.Stroke(line, 1.2f, c);
                }
            }
            else
            {
                // ❚❚ (pause).
                g.Fill(new Box(cx - 5, cy - 6, 3.5f, 12), c, 1);
                g.Fill(new Box(cx + 1.5f, cy - 6, 3.5f, 12), c, 1);
            }
            if (ui.Pointed(id)) Tip(id, paused ? L("RESUME_UPDATES") : L("PAUSE_UPDATES"));
        }

        /// A paused row's second line: the newer upload that waits, else the copy it keeps.
        string? StatusUnder(ModRow row)
        {
            if (!Mods.ShowsPaused(row)) return null;
            if (row.Outdated && row.Details is { Updated: > 0 } d) return L("PAUSED_NEWER", When(d.Updated));
            return row.Entry.Version is > 0 and <= uint.MaxValue ? L("PAUSED_KEPT", When((uint)row.Entry.Version)) : null;
        }

        static string When(uint unix) => LauncherText.Date(DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime);

        /// The panel's Updates: the status (and a paused mod's second line), then Update now and
        /// Pause updates for a mod with a newer upload, Resume updates for a paused one, Pause
        /// updates for a current one; in Manual only Update now.
        float UpdatesSection(ModRow row, float x, float y, float w)
        {
            var t = g.T;
            ui.SelectableText("sel:mods-updates-heading", L("UPDATES"), x, y, Face.SemiBold, 15, t.Text);
            y += 26;
            var (status, color) = Status(row);
            if (status.Length > 0) y += ui.SelectableText("sel:mods-updates-status", status, x, y, Face.Regular, 13, color, w).H + 2;
            if (StatusUnder(row) is { } under) y += ui.SelectableText("sel:mods-updates-under", under, x, y, Face.Regular, 13, t.Muted, w).H + 2;
            y += 8;
            bool manual = Mods.Mode == ModHolds.Mode.Manual, paused = Mods.ShowsPaused(row);
            float bx = x;
            bool any = false;
            if (!paused && Mods.OutOfDate(row) && Mods.Updates != null)
            {
                bool busy = Mods.UpdateOf(row) is { Active: true };
                float uw = ui.Width(L("UPDATE_NOW"), 110, 13);
                if (ui.Button("panel-update", new Box(bx, y, uw, 32), L("UPDATE_NOW"), Ui.ButtonKind.Primary, enabled: !busy, size: 13)) Mods.Update(row);
                bx += uw + 8;
                any = true;
            }
            if (!manual)
            {
                string label = paused ? L("RESUME_UPDATES") : L("PAUSE_UPDATES");
                float pw = ui.Width(label, 120, 13);
                if (bx + pw > x + w && bx > x) { bx = x; y += 40; }
                if (ui.Button("panel-pause", new Box(bx, y, pw, 32), label, Ui.ButtonKind.Tonal, size: 13)) TogglePause(row);
                any = true;
            }
            return y + (any ? 46 : 8);
        }

        /// The Play page in Manual: "N of your mods have newer uploads." and Review updates (Mods,
        /// on the Out of date tab). A note only: Play never waits on it.
        float ManualLine(float x, float y)
        {
            if (mods == null || !Mods.Workshop || Mods.Mode != ModHolds.Mode.Manual) return y;
            int n = Mods.Rows.Count(r => r.WorkshopId != 0 && Mods.OutOfDate(r));
            if (n == 0) return y;
            var t = g.T;
            var line = n == 1 ? L("MANUAL_WAITING_ONE") : L("MANUAL_WAITING_MANY", n);
            var (lw, lh) = ui.SelectableText("sel:play-manual", line, x, y, Face.Regular, 14, t.Text2);
            if (ui.Link("review-updates", x + lw + 10, y + 1, L("REVIEW_UPDATES"), 13, t.Text))
            {
                page = "mods";
                modFilter = "outdated";
            }
            return y + lh + 16;
        }
    }
}
