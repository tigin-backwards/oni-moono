#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OniMoono.Host.Launcher
{
    /// The Mods page: the installed mods with their on/off, status and updates, filters and a
    /// search, and the selected mod's panel (preview, links, description, release notes and
    /// onimaxxing's security analysis). Update before Play holds Play while updates download.
    internal sealed unsafe partial class LauncherWindow
    {
        ModsModel? mods;
        string modFilter = "all", modSearch = "";
        string? selectedMod;
        // The side panel's pictures and the rows' thumbnails, as textures (by the mod's key).
        readonly Dictionary<string, (nint Texture, int W, int H)> modPictures = new(), modThumbs = new();
        string? modsProblem;

        ModsModel Mods => mods ??= new ModsModel(m, m.C.GameSettings);

        /// "18 of 23 on".
        string? ModsSummary() => Mods.Rows.Count == 0 ? null : L("MODS_ON", Mods.Rows.Count(r => r.On), Mods.Rows.Count);

        IEnumerable<Card> ModCards()
        {
            var broken = Mods.Rows.Where(r => r.On && r.Broken).ToList();
            if (broken.Count > 0)
                yield return new Card(broken.Count == 1 ? L("CARD_BROKEN_ONE") : L("CARD_BROKEN_MANY", broken.Count), Names(broken), "mods:attention", true);
            var failed = Mods.Rows.Where(r => r.Outdated && Mods.UpdateOf(r) is { Phase: UpdatePhase.Failed or UpdatePhase.WaitingForGame }).ToList();
            if (failed.Count > 0)
                yield return new Card(failed.Count == 1 ? L("CARD_FAILED_ONE") : L("CARD_FAILED_MANY", failed.Count), Names(failed), "mods:outdated", true);
            // (In Manual a line under the cards says so instead: ManualLine.)
            var outdated = Mods.Rows.Where(r => HasUpdate(r) && !failed.Contains(r) && (Mods.Mode != ModHolds.Mode.Manual || r.WorkshopId == 0)).ToList();
            if (outdated.Count > 0)
                yield return new Card(outdated.Count == 1 ? L("CARD_UPDATES_ONE") : L("CARD_UPDATES_MANY", outdated.Count), Names(outdated), "mods:outdated", false);
        }

        static string Names(List<ModRow> rows) => LauncherText.List(rows.Select(r => r.Name), rows.Count);

        /// Updates set to Before Play (ModHolds).
        bool UpdateBeforePlay => ModHolds.ModeOf(m.Settings) == ModHolds.Mode.BeforePlay;

        /// Play: with Updates set to Before Play and updates pending, the updates first (Play waits,
        /// with their progress); else the game.
        void PressPlay()
        {
            // The game data folder missing or its record unreadable: the game wouldn't start;
            // System's Game data folder says why and how to choose one (#210).
            if (DataPlayRefusal() is { } refused)
            {
                m.C.Log("launcher: Play refused: " + refused);
                SayProblem(refused);
                page = "group:" + GameTweaks.GameTweakNames.OptionsSystem.Key;
                ui.ResetScroll("page");
                dataScrollTo = true;
                return;
            }
            // The sandbox's level can't be read: the game wouldn't start; its page makes a new one.
            if (m.SandboxUndecided)
            {
                m.C.Log("launcher: Play refused: " + m.PolicyPath + ": " + m.PolicyProblem);
                SayProblem(L("SANDBOX_PLAY_UNREADABLE"));
                page = "sandbox";
                ui.ResetScroll("page");
                return;
            }
            // (Steam's start and the first check, when Play came before them.)
            if (Environment.GetEnvironmentVariable("ONI_LAUNCHER_STEAM") != "off") Mods.Start();
            // (While Steam starts, Updates isn't there yet: the decision waits for it too.)
            if (!UpdateBeforePlay || Mods.Ready && Mods.Updates == null) { outcome = Outcome.Play; return; }
            // The decision waits for the Workshop's answer (PlayUpdating): Play in the first
            // second doesn't skip the updates.
            waitingForCheck = true;
        }

        /// Play was pressed with Update before Play ticked, before the details check ended.
        bool waitingForCheck;
        /// The check failed when Play asked: the summary says so before the game starts.
        bool checkFailedOnPlay;

        /// The failure was shown (Retry took the keyboard's focus once).
        bool failureShown;

        /// The Play page's button area while updates run: the disabled button, the progress and
        /// Play without updating. True while it shows.
        bool PlayUpdating(float x, float y)
        {
            var t = g.T;
            float px = x + 172;
            if (waitingForCheck && mods != null)
            {
                // (A Workshop mod rolled back to a kept copy stays as it is: Update is the player's.)
                // (A paused mod is held at its copy: Resume is the player's.)
                var outdated = mods.Rows.Where(r => mods.OutOfDate(r) && r.History?.RolledBack != true).ToList();
                switch (ModUpdates.OnPlay(true, !mods.Ready || mods.Checking is { Ended: false }, mods.CheckFailed, outdated.Count))
                {
                    case ModUpdates.PlayStep.WaitForCheck:
                        PlayWaiting(x, y);
                        ui.SelectableText("sel:play-checking", L("CHECKING_FOR_UPDATES"), px, y, Face.SemiBold, 14, t.Text);
                        if (ui.Link("play-anyway", px, y + 26, L("PLAY_WITHOUT_UPDATING"), 13, t.Text2)) outcome = Outcome.Play;
                        ui.Animating = true;
                        return true;
                    case ModUpdates.PlayStep.CheckFailed:
                        waitingForCheck = false;
                        checkFailedOnPlay = true;
                        mods.PlayAfterUpdates = true;
                        break;
                    case ModUpdates.PlayStep.Update:
                        waitingForCheck = false;
                        foreach (var r in outdated) mods.Update(r);
                        mods.PlayAfterUpdates = true;
                        break;
                    default:
                        waitingForCheck = false;
                        // (Nothing to update, but new subscriptions Steam still downloads: Play waits
                        // for their adds, as for updates.)
                        if (mods.Adding) { mods.PlayAfterUpdates = true; break; }
                        outcome = Outcome.Play;
                        return false;
                }
            }
            if (mods is not { PlayAfterUpdates: true }) return false;
            if (!mods.UpdatesRunning)
            {
                // Every update ended. All done: the game. A failure (after the automatic retries
                // of a stall or a timeout): its reason, Retry and Play without updating; Play
                // stays off until the updates succeed or the player chooses.
                var failed = mods.FailedUpdates;
                if (failed.Count == 0 && !checkFailedOnPlay)
                {
                    outcome = Outcome.Play;
                    return false;
                }
                PlayWaiting(x, y);
                var line = ModUpdates.FailureLine(checkFailedOnPlay, mods.Steam is { Started: true, LoggedOn: false } ? L("STEAM_OFFLINE") : mods.Checking?.Why,
                    failed.Select(u => (u.Title, u.Failure ?? L("GAME_RUNNING"))).ToList());
                ui.CutText("sel:failure", line, 520, px, y, Face.SemiBold, 14, t.Amber);
                ui.Mark("sel:failure", AxRole.Status, label: line);
                // Enter retries (the keyboard's focus is on Retry), never plays without updating.
                if (!failureShown) { failureShown = true; ui.KeyFocus = "play-retry"; }
                float rw = ui.Width(L("RETRY"), 80, 13);
                if (ui.Button("play-retry", new Box(px, y + 24, rw, 30), L("RETRY"), size: 13))
                {
                    failureShown = false;
                    if (checkFailedOnPlay)
                    {
                        checkFailedOnPlay = false;
                        mods.PlayAfterUpdates = false;
                        mods.Check(force: true);
                        waitingForCheck = true;
                    }
                    else foreach (var r in mods.Rows.Where(r => mods.UpdateOf(r) is { Phase: UpdatePhase.Failed or UpdatePhase.WaitingForGame })) mods.Update(r);
                }
                if (ui.Link("play-anyway", px + rw + 16, y + 31, L("PLAY_WITHOUT_UPDATING"), 13, t.Text2)) outcome = Outcome.Play;
                return true;
            }
            PlayWaiting(x, y);
            var (done, all, current) = mods.UpdateProgress();
            ulong bytes = current?.Bytes ?? 0, total = current?.Total ?? 0;
            ui.SelectableText("sel:play-updating", L("UPDATING_MODS", Math.Min(done + 1, all), all), px, y, Face.SemiBold, 14, t.Text);
            if (current != null)
                ui.SelectableText("sel:play-updating-mod", total > 0 ? L("UPDATING_MOD_MB", current.Title, (bytes / 1e6).ToString("0.0", CultureInfo.InvariantCulture), (total / 1e6).ToString("0.0", CultureInfo.InvariantCulture)) : L("UPDATING_MOD_QUEUED", current.Title), px, y + 20, Face.Regular, 13, t.Muted);
            var bar = new Box(px, y + 42, 300, 4);
            g.Fill(bar, t.Border, 2);
            float share = all == 0 ? 0 : (done + (total > 0 ? (float)bytes / total : 0)) / all;
            g.Fill(bar with { W = bar.W * Math.Clamp(share, 0, 1) }, t.Text, 2);
            if (ui.Link("play-anyway", px + 316, y + 34, L("PLAY_WITHOUT_UPDATING"), 13, t.Text2)) outcome = Outcome.Play;
            ui.Animating = true;
            return true;
        }

        /// Play, off, while updates or their check run (as wide as the Play page's Play, so the
        /// text beside it stays clear of it: PlayUpdating's `px`).
        void PlayWaiting(float x, float y) =>
            ui.Button("play-waiting", new Box(x, y, PlayWidth, 48), L("PLAY"), Ui.ButtonKind.Primary, enabled: false, size: 18, face: Face.SemiBold);

        float PlayWidth => Math.Min(160, ui.Width(L("PLAY"), 150, 18, Face.SemiBold));

        void ModsPage(Box main)
        {
            var t = g.T;
            var model = Mods;
            model.Start();
            if (model.Loading || model.UpdatesRunning) ui.Animating = true;
            float panelW = Math.Min(360, main.W * 0.36f);
            // The list's column, with the other pages' left margin.
            float x = main.X + 36, y = PageTop, w = main.W - panelW - 24 - 36 - 32;
            Heading("sel:mods-heading", x, y, L("MODS"));
            // Add mod and Check for updates, right of the heading. Check for updates: the
            // Workshop's (with Steam) and GitHub's (local mods with a source). Quiet, not
            // outlined: outlines are for focus and the page's primary action (Update all).
            {
                bool github = AnyGitHub, checks = model.Workshop || github;
                string addLabel = L("ADD_MOD"), checkLabel = L("CHECK_UPDATES");
                var (aw, _) = g.Measure(addLabel, Face.Medium, 13);
                var (cw, _) = g.Measure(checkLabel, Face.Medium, 13);
                var (hw, _) = g.Measure(L("MODS"), Face.SemiBold, 28);
                float actionsW = (aw + 40) + (checks ? 8 + cw + 40 : 0);
                // Beside the heading, or under it in a narrow window.
                bool below = hw + 24 + actionsW > w;
                if (below) y += 44;
                var addBox = new Box(x + w - aw - 40, y + 2, aw + 40, 34);
                AddModButton(addBox);
                var check = new Box(addBox.X - 8 - cw - 40, y + 2, cw + 40, 34);
                if (checks)
                {
                    bool checking = model.Checking is { Ended: false } || model.GitHub.Checking;
                    if (ui.Button("check-updates", check, "", Ui.ButtonKind.Quiet, enabled: !checking))
                    {
                        bool asked = model.Workshop && model.Check();
                        asked |= model.GitHub.Check(model.Rows);
                        Say(asked ? L("CHECKING_SAID") : L("CHECKED_RECENTLY"));
                    }
                    var iconColor = checking ? t.Muted : ui.Hot == "check-updates" ? t.Text : t.Text2;
                    ui.RefreshIcon(check.X + 18, check.Y + check.H / 2, iconColor);
                    var label = checking ? L("CHECKING") : checkLabel;
                    g.Text(label, check.X + 32, check.Y + (check.H - g.LineHeight(Face.Medium, 13)) / 2, Face.Medium, 13, iconColor);
                    if (ui.Pointed("check-updates")) Tip("check-updates", github ? L("CHECK_UPDATES_TIP_GITHUB") : L("CHECK_UPDATES_TIP"));
                }
                string? why = model.Workshop && model.CheckFailed ? L("CHECK_FAILED")
                    : model.GitHub.CheckProblem is { } gp ? L("GITHUB_CHECK_FAILED", gp.Kind switch
                    {
                        GitHubProblem.RateLimited => gp.Until is { } until ? L("GITHUB_LIMIT_UNTIL", until.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)) : L("GITHUB_LIMIT"),
                        GitHubProblem.Unreachable => L("GITHUB_UNREACHABLE"),
                        _ => gp.Message,
                    }) : null;
                if (why != null)
                {
                    var (fw, _) = g.Measure(why, Face.Regular, 13);
                    float fx = below ? x : x + hw + 24;
                    if (below) y += 40;
                    ui.CutText("sel:mods-check-failed", why, Math.Max(120, below ? w - 60 : w - hw - 24 - actionsW - 60), fx, y + 12, Face.Regular, 13, t.Amber);
                    ui.Mark("sel:mods-check-failed", AxRole.Status, label: why);
                    if (model.Workshop && model.CheckFailed && ui.Link("check-retry", fx + Math.Min(fw, below ? w - 60 : fw) + 10, y + 12, L("RETRY"), 13, t.Text)) model.Check(force: true);
                }
            }
            // Updates: the mode, a segmented control (In game, Before Play, Manual), the chosen
            // one's line under it. The Workshop's only.
            if (model.Workshop)
            {
                y += 52;
                string updatesLabel = L("UPDATES");
                var (ulw, _) = g.Measure(updatesLabel, Face.Medium, 13);
                ui.SelectableText("sel:mods-updates-label", updatesLabel, x, y + (32 - g.LineHeight(Face.Medium, 13)) / 2, Face.Medium, 13, t.Text2);
                var labels = ModeLabels();
                float sw = labels.Sum(l => g.Measure(l, Face.Medium, 13).W + 22) + 6;
                int index = (int)model.Mode;
                if (ui.Segments("updates-mode", new Box(x + ulw + 14, y, sw, 32), labels, ref index)) ChangeMode((ModHolds.Mode)index);
                string line = ModeLine(model.Mode);
                ui.Mark("updates-mode", label: updatesLabel, description: line);
                y += 40;
                y += ui.SelectableText("sel:mods-updates-line", line, x, y, Face.Regular, 13, t.Muted, w).H - 26;
            }
            y += 50;
            // A filled search field with its magnifier (no outline at rest).
            var search = new Box(x, y, w, 38);
            ui.Field("mod-search", search, ref modSearch, L("SEARCH_MODS", model.Rows.Count), out _, search: true);
            y += 50;
            // The filters as quiet tabs (the chosen one underlined), counts only when there are
            // some, as badges; Update all, the page's primary action, at the right.
            int outdated = model.Rows.Count(HasUpdate), attention = model.Rows.Count(r => r.Broken || r.FilesMissing != null), paused = model.Rows.Count(model.ShowsPaused);
            bool updates = model.Workshop || AnyGitHub;
            // (Paused: outside Manual, where every mod is held; the tab chosen comes back after.)
            bool pausedTab = model.Workshop && model.Mode != ModHolds.Mode.Manual;
            string filter = modFilter == "paused" && !pausedTab ? "all" : modFilter;
            float cx = x - 8;
            ui.Group("filters", AxRole.TabList, new Box(cx, y - 1, w + 8, 32));
            foreach (var (id, label, count) in new[] { ("all", L("FILTER_ALL"), 0), ("on", L("FILTER_ON"), 0), ("outdated", L("FILTER_OUTDATED"), outdated), ("paused", L("FILTER_PAUSED"), paused), ("attention", L("FILTER_ATTENTION"), attention) })
            {
                if (id == "outdated" && !updates || id == "paused" && !pausedTab) continue;
                var (tw, th) = g.Measure(label, Face.Medium, 13);
                string badge = count > 0 ? count.ToString(CultureInfo.InvariantCulture) : "";
                float badgeW = badge.Length > 0 ? g.Measure(badge, Face.SemiBold, 11).W + 12 : 0;
                var tab = new Box(cx, y - 1, tw + 16 + (badgeW > 0 ? badgeW + 6 : 0), 32);
                if (ui.Clicked("filter:" + id, tab, group: "filters", radius: 6)) { modFilter = id; ui.ResetScroll("mods"); }
                var look = UiRules.LookFor(true, ui.Hot == "filter:" + id, ui.Held("filter:" + id));
                bool chosen = filter == id;
                ui.Mark("filter:" + id, AxRole.Tab, label: label, selected: chosen);
                if (look is UiRules.Look.Hover or UiRules.Look.Pressed) g.Fill(tab, look == UiRules.Look.Pressed ? t.Selected : t.Hover, 6);
                g.Text(label, tab.X + 8, tab.Y + (tab.H - th) / 2, chosen ? Face.SemiBold : Face.Medium, 13, chosen ? t.Text : t.Text2);
                if (badgeW > 0)
                {
                    var bb = new Box(tab.X + 8 + tw + 6, tab.Y + 8, badgeW, 16);
                    bool warnBadge = id == "attention";
                    g.Fill(bb, warnBadge ? t.Amber : t.Primary, 8);
                    var (bwid, bh) = g.Measure(badge, Face.SemiBold, 11);
                    g.Text(badge, bb.X + (bb.W - bwid) / 2, bb.Y + (bb.H - bh) / 2, Face.SemiBold, 11, warnBadge ? t.Window : t.PrimaryText);
                }
                if (chosen) g.Fill(new Box(tab.X + 8, tab.Bottom - 2, tab.W - 16, 2), t.Text, 1);
                cx += tab.W + 4;
            }
            ui.EndGroup();
            if (outdated > 0 && updates)
            {
                // Right of the tabs, or under them when they reach it.
                float uw = ui.Width(L("UPDATE_ALL"), 110);
                if (cx > x + w - uw - 8) y += 42;
                if (ui.Button("update-all", new Box(x + w - uw, y - 2, uw, 34), L("UPDATE_ALL"), Ui.ButtonKind.Primary))
                {
                    model.UpdateAll();
                    foreach (var r in model.Rows.Where(GitHubOffered).ToList()) model.GitHub.Update(r, ModsModel.GameRunning);
                }
            }
            y += 44;
            // The table: On, Mod, and what a mod's status says at its row's right end.
            ui.CutText("sel:mods-head-on", L("COLUMN_ON"), 36, x + 4, y, Face.Medium, 12, t.Muted);
            // The Mod column's header flips the name order (A–Z, Z–A), its arrow showing which.
            bool byName = model.Sort is ModsModel.ModSort.NameAscending or ModsModel.ModSort.NameDescending;
            string modHead = L("COLUMN_MOD") + (byName ? (model.Sort == ModsModel.ModSort.NameAscending ? " ↑" : " ↓") : "");
            var (mhw, mhh) = g.Measure(modHead, Face.Medium, 12);
            var modHeader = new Box(x + 40, y - 6, mhw + 8, mhh + 12);
            if (ui.Clicked("sort-name", modHeader, radius: 4))
                model.SetSort(model.Sort == ModsModel.ModSort.NameAscending ? ModsModel.ModSort.NameDescending : ModsModel.ModSort.NameAscending);
            g.Text(modHead, x + 44, y, Face.Medium, 12, ui.Hot == "sort-name" ? t.Text : t.Muted);
            // The sort control at the row's right.
            // (Its caret drawn, not a glyph: Windows' fallback fonts have no ▾.)
            string sortLabel = L("SORT", SortName(model.Sort));
            var (slw, slh) = g.Measure(sortLabel, Face.Medium, 12);
            var sortBox = new Box(x + w - slw - 30, y - 6, slw + 30, slh + 12);
            if (ui.Clicked("sort", sortBox, radius: 6))
            {
                sortOpen = !sortOpen;
                // The keyboard goes to the order in use.
                if (sortOpen) ui.Wants = "sort:" + model.Sort;
            }
            ui.Mark("sort", expanded: sortOpen);
            var sortLook = UiRules.LookFor(true, ui.Hot == "sort", ui.Held("sort"));
            if (sortLook != UiRules.Look.Normal || sortOpen) g.Fill(sortBox, sortLook == UiRules.Look.Pressed || sortOpen ? t.Selected : t.Hover, 6);
            g.Text(sortLabel, sortBox.X + 8, y, Face.Medium, 12, t.Text2);
            float caretX = sortBox.Right - 13, caretY = sortBox.Y + sortBox.H / 2;
            Span<(float, float)> caret = [(caretX - 3.5f, caretY - 1.5f), (caretX, caretY + 2), (caretX + 3.5f, caretY - 1.5f)];
            g.Stroke(caret, 1.4f, t.Text2);
            sortMenuAt = sortBox;
            // The open menu covers the rows under it: they don't take its clicks.
            if (sortOpen) ui.Popup = SortMenuBox();
            y += 22;
            g.Fill(new Box(x, y - 4, w, 1), t.Border);
            var shown = model.Rows.Where(r => filter switch { "on" => r.On, "outdated" => HasUpdate(r), "paused" => model.ShowsPaused(r), "attention" => r.Broken || r.FilesMissing != null, _ => true })
                .Where(r => modSearch.Trim().Length == 0 || SearchMatch.Rank(modSearch, r.Name, r.Author?.Name ?? "") > 0).ToList();
            if (selectedMod == null || !model.Rows.Any(r => r.Entry.Key == selectedMod)) selectedMod = shown.FirstOrDefault()?.Entry.Key;
            // The list's scrollbar inside its own column (its right edge meets the panel), the
            // rows 10 units narrower for it when the list overflows.
            var view = new Box(x - 4, y, w + 4, height - y - 8);
            const float rowH = 56;
            float listH = shown.Count * rowH + 8, rowW = listH > view.H ? w - 10 : w;
            float scroll = ui.Scroll("mods", view, listH);
            g.PushClip(view);
            ui.Group("mods-list", AxRole.List, view, L("MODS"));
            ui.Named("mods", () => shown.Select(r => ("mod:" + r.Entry.Key, r.Name)));
            float ry = y - scroll;
            // The keyboard's row keeps the focus scrolled out of view, its neighbors there for the
            // arrow keys; gone from the list (turned off under On), the one in its place takes it.
            // (Its own buttons, `pause:KEY` and `update:KEY`, as the row, `mod:KEY`.)
            string? focusKey = ui.KeyFocus?.Split(':', 2) is ["mod" or "pause" or "update", var rowKey] ? rowKey : null;
            int focusRow = focusKey == null ? -1 : shown.FindIndex(r => r.Entry.Key == focusKey);
            if (focusRow < 0 && modsFocusRow >= 0 && shown.Count > 0 && ui.KeyFocus == modsFocus)
            {
                focusRow = Math.Min(modsFocusRow, shown.Count - 1);
                ui.KeyFocus = "mod:" + shown[focusRow].Entry.Key;
            }
            (modsFocusRow, modsFocus) = (focusRow, focusRow < 0 ? null : ui.KeyFocus);
            for (int i = 0; i < shown.Count; i++)
            {
                if (ry + rowH >= view.Y && ry <= view.Bottom) ModRowView(new Box(x, ry, rowW, rowH), shown[i], i + 1, shown.Count);
                else if (focusRow >= 0 && Math.Abs(i - focusRow) <= 1)
                {
                    var (undrawn, rid) = (new Box(x, ry, rowW, rowH), "mod:" + shown[i].Entry.Key);
                    ui.Focusable(rid, undrawn, "mods", radius: 8);
                    ui.Mark(rid, AxRole.ListItem, label: shown[i].Name, pos: i + 1, size: shown.Count);
                    if (i == focusRow && ui.KeyFocus is { } own && own != rid)
                    {
                        ui.Row = ("mods", rid);
                        ui.Focusable(own, undrawn);
                        ui.Mark(own, label: shown[i].Name);
                        ui.Row = null;
                    }
                }
                ry += rowH;
            }
            ui.EndGroup();
            if (shown.Count == 0)
                ui.SelectableText("sel:mods-empty", !model.ListReady ? L("MODS_READING") : model.Problem != null ? L("MODS_UNREADABLE", model.Problem)
                    : model.Rows.Count == 0 ? L("MODS_NONE") : L("MODS_NO_MATCH"),
                    x, y + 12, Face.Regular, 14, t.Muted, w);
            g.PopClip();
            if (modsProblem != null) SayProblem(modsProblem);
            modsProblem = null;
            if (sortOpen)
            {
                ui.InPopup = true;
                SortMenu(model);
                ui.InPopup = false;
            }
            var selected = model.Rows.FirstOrDefault(r => r.Entry.Key == selectedMod);
            // Another mod: its panel from the top, drawn again at once (not at the next event).
            if (selectedMod != panelMod)
            {
                if (selectedMod != null) ui.ResetScroll("panel:" + selectedMod);
                panelMod = selectedMod;
                authorKept = null;
                ui.ClearSelection();
                ui.Animating = true;
            }
            // The side pane, a line between it and the list, to the window's edges. Add mod's
            // takes its place.
            ui.Part = "panel";
            var pane = new Box(main.Right - panelW - 24, Top, panelW + 24, height - Top);
            if (addOpen || selected != null) g.Fill(new Box(pane.X, pane.Y, 1, pane.H), t.Border);
            if (addOpen) AddPanel(pane);
            else if (selected != null) ModPanel(pane, selected);
            ui.Part = "page";
        }

        /// The mod list's row with the keyboard's focus (-1: none) and its id, as last drawn.
        int modsFocusRow = -1;
        string? modsFocus;

        bool sortOpen;
        Box sortMenuAt;

        static string SortName(ModsModel.ModSort sort) => sort switch
        {
            ModsModel.ModSort.NameDescending => L("SORT_NAME_ZA"),
            ModsModel.ModSort.Added => L("SORT_ADDED"),
            ModsModel.ModSort.Updated => L("SORT_UPDATED"),
            ModsModel.ModSort.Enabled => L("SORT_ENABLED"),
            _ => L("SORT_NAME_AZ"),
        };

        /// The sort's menu under its control: the five orders, the arrows and Enter (a group),
        /// Escape or a press elsewhere closes it.
        static readonly ModsModel.ModSort[] sorts = [ModsModel.ModSort.NameAscending, ModsModel.ModSort.NameDescending, ModsModel.ModSort.Added, ModsModel.ModSort.Updated, ModsModel.ModSort.Enabled];
        const float SortItemH = 32;
        /// As wide as its longest order (with its tick's room), at least 190.
        float SortMenuW => Math.Max(190, sorts.Max(s => g.Measure(SortName(s), Face.SemiBold, 13).W) + 44);
        Box SortMenuBox() => new(sortMenuAt.Right - SortMenuW, sortMenuAt.Bottom + 4, SortMenuW, sorts.Length * SortItemH + 8);

        void SortMenu(ModsModel model)
        {
            var t = g.T;
            float mw = SortMenuW, ih = SortItemH;
            var menu = SortMenuBox();
            g.Fill(menu.Inset(-1), t.Control.With(0.5f), 9);
            g.Fill(menu, t.Window, 8);
            ui.Group("sort-menu", AxRole.Menu, menu);
            bool chose = false;
            for (int i = 0; i < sorts.Length; i++)
            {
                var item = new Box(menu.X + 4, menu.Y + 4 + i * ih, mw - 8, ih);
                string id = "sort:" + sorts[i];
                if (ui.Clicked(id, item, group: "sortmenu", radius: 6)) { model.SetSort(sorts[i]); chose = true; }
                var look = UiRules.LookFor(true, ui.Hot == id, ui.Held(id));
                if (look != UiRules.Look.Normal) g.Fill(item, look == UiRules.Look.Pressed ? t.Selected : t.Hover, 6);
                bool current = model.Sort == sorts[i];
                ui.Mark(id, AxRole.MenuItemRadio, on: current, pos: i + 1, size: sorts.Length);
                g.Text(SortName(sorts[i]), item.X + 28, item.Y + (ih - g.LineHeight(Face.Regular, 13)) / 2, current ? Face.SemiBold : Face.Regular, 13, t.Text);
                if (current)
                {
                    Span<(float, float)> tick = [(item.X + 10, item.Y + 16), (item.X + 14, item.Y + 20), (item.X + 21, item.Y + 12)];
                    g.Stroke(tick, 1.6f, t.Text);
                }
            }
            ui.EndGroup();
            // A press outside the menu and its control closes it, as Escape does.
            bool pressedOutside = ui.Pressed && !menu.Contains(ui.MouseX, ui.MouseY) && !sortMenuAt.Contains(ui.MouseX, ui.MouseY);
            // (So does the keyboard leaving it: Tab.)
            // (Not a press on the control: its click closes the menu.)
            bool left = ui.KeyFocus != "sort" && ui.KeyFocus?.StartsWith("sort:", StringComparison.Ordinal) != true;
            if (!chose && !pressedOutside && !left && !ui.Key(Sdl.KeyEscape)) return;
            sortOpen = false;
            if (!pressedOutside && !left) ui.KeyFocus = "sort";
        }

        void ModRowView(Box b, ModRow row, int pos, int count)
        {
            var t = g.T;
            bool selected = page == "mods" && row.Entry.Key == selectedMod;
            // The row selects the mod, but where its check box and Update button are (they take
            // the press themselves).
            // (The pause button's column, at the row's end, outside Manual: the Update button left of it.)
            bool pauseColumn = PauseColumn;
            float right = b.Right - (pauseColumn ? PauseW : 0);
            bool canPause = pauseColumn && row.WorkshopId != 0 && !row.Pending;
            bool overControls = new Box(b.X, b.Y, 32, b.H).Contains(ui.MouseX, ui.MouseY) || HasButton(row) && new Box(right - 90, b.Y, 90, b.H).Contains(ui.MouseX, ui.MouseY)
                || canPause && new Box(right, b.Y, PauseW, b.H).Contains(ui.MouseX, ui.MouseY);
            // (Over its controls the row registers for the keyboard only: the press is theirs.)
            var rid = "mod:" + row.Entry.Key;
            bool click = false;
            if (overControls) click = ui.ClickedByKeys(rid, b, "mods", radius: 8);
            else click = ui.Clicked(rid, b, group: "mods", radius: 8);
            // Space on the row (the keyboard's) turns the mod on or off; Enter selects it.
            bool toggle = click && ui.ActivationKey == Sdl.KeySpace;
            if (toggle) click = false;
            // The buttons below are the row's (Ui.Row).
            ui.Row = ("mods", rid);
            // For screen readers: a list item named by the mod (its line and status describe it),
            // selected when the panel shows it, its check box and Update inside it.
            ui.Mark(rid, AxRole.ListItem, label: row.Name, selected: selected, pos: pos, size: count);
            var look = UiRules.LookFor(true, ui.Hot == rid || ui.Hot?.StartsWith("modon:" + row.Entry.Key) == true, ui.Held(rid));
            if (selected || look == UiRules.Look.Pressed) g.Fill(b, t.Selected, 8);
            else if (look == UiRules.Look.Hover) g.Fill(b, t.Hover, 8);
            bool on = row.On;
            // The check box: the pointer's (the keyboard reaches it through its row's Space).
            // (A mod not added yet, Steam still downloading it, can't be turned on: Pending.)
            bool changed = ui.Check("modon:" + row.Entry.Key, b.X + 4, b.Y + (b.H - 18) / 2, ref on, enabled: !row.Pending, focusable: false);
            ui.Mark("modon:" + row.Entry.Key, label: row.Name);
            if (toggle && !row.Pending) (on, changed) = (!on, true);
            if (changed)
                modsProblem = Mods.SetOn(row, on) is { } p ? L("COULDNT_CHANGE", p) : null;
            else if (click && page == "search") OpenMod(row);
            else if (click)
            {
                selectedMod = row.Entry.Key;
                addOpen = false;
            }
            // The thumbnail: the preview, else the initials on a tint.
            var thumb = new Box(b.X + 40, b.Y + 10, 36, 36);
            if (Picture(row, thumb: true) is { Texture: not 0 } pic)
            {
                // Cropped to its square (a wide preview's sides cut off).
                g.PushClip(thumb);
                g.Picture(pic.Texture, Cover(thumb, pic.W, pic.H));
                g.PopClip();
            }
            else
            {
                g.Fill(thumb, t.Panel, 6);
                var initials = Initials(row.Name);
                var (iw, ih) = g.Measure(initials, Face.SemiBold, 12);
                ui.Quiet(true);
                g.Text(initials, thumb.X + (36 - iw) / 2, thumb.Y + (36 - ih) / 2, Face.SemiBold, 12, t.Muted);
                ui.Quiet(false);
            }
            // The status at the right end, when there is one: the name has the rest of the row.
            // A paused mod's second line: the newer upload that waits, else the copy it keeps.
            var (status, color) = Status(row, listed: true);
            var under = StatusUnder(row);
            float end = right - (HasButton(row) ? 94 : 10), most = Math.Min(230, b.W * 0.42f);
            string shownStatus = g.Fit(status, Face.Regular, 13, most), shownUnder = under == null ? "" : g.Fit(under, Face.Regular, 12, most);
            float statusW = g.Measure(shownStatus, Face.Regular, 13).W, underW = g.Measure(shownUnder, Face.Regular, 12).W;
            float widest = Math.Max(statusW, underW), nameW = end - (widest > 0 ? widest + 16 : 0) - (b.X + 88);
            if (row.Title == row.Name) MarkWords(g.Fit(row.Name, Face.Medium, 15, nameW), b.X + 88, b.Y + 9, Face.Medium, 15, nameW);
            g.Text(g.Fit(RichText.Parse(row.Title), Face.Medium, 15, nameW), b.X + 88, b.Y + 9, Face.Medium, 15, t.Text);
            // "9.4.1 · Workshop · by Sgt_Imalas": the author's name is cut first, so the version shows.
            var meta = Meta(row);
            var (metaW, _) = g.Measure(meta, Face.Regular, 12);
            g.Text(g.Fit(meta, Face.Regular, 12, nameW), b.X + 88, b.Y + 30, Face.Regular, 12, t.Muted);
            if (row.Author is { } author && metaW < nameW)
            {
                var by = g.Fit(" · " + L("BY", author.Name), Face.Regular, 12, nameW - metaW);
                if (by.Length > 7) g.Text(by, b.X + 88 + metaW, b.Y + 30, Face.Regular, 12, t.Muted);
            }
            if (statusW > 0) g.Text(shownStatus, end - statusW, b.Y + (under != null ? 10 : 19), Face.Regular, 13, color);
            if (underW > 0) g.Text(shownUnder, end - underW, b.Y + 30, Face.Regular, 12, t.Muted);
            if (canPause) PauseButton(new Box(right + 4, b.Y + 13, 30, 30), row);
            if (GitHubOffered(row) && !row.Outdated)
            {
                var c = Mods.GitHub.ChangeOf(row);
                bool busy = c is { Active: true }, retry = c is { Phase: UpdatePhase.Failed, IsRollBack: false };
                if (ui.Button("update:" + row.Entry.Key, new Box(right - 84, b.Y + 12, 78, 32), g.Fit(busy ? L("UPDATING") : retry ? L("RETRY") : L("UPDATE"), Face.Medium, 13, 66), Ui.ButtonKind.Tonal, enabled: !busy, size: 13)) UpdateRow(row);
            }
            // (Files may be missing: the same Update, which installs the mod's files again.)
            else if (HasButton(row) && Mods.Updates != null)
            {
                var u = Mods.UpdateOf(row);
                bool busy = u is { Active: true }, retry = u is { Phase: UpdatePhase.Failed };
                // (Downloading: how far, from Steam's GetItemDownloadInfo or the direct download's progress.)
                string label = u is { Phase: UpdatePhase.Downloading, Total: > 0 } d ? L("PERCENT", Math.Min(100, 100 * d.Bytes / d.Total)) : busy ? L("UPDATING") : retry ? L("RETRY") : L("UPDATE");
                if (ui.Button("update:" + row.Entry.Key, new Box(right - 84, b.Y + 12, 78, 32), g.Fit(label, Face.Medium, 13, 66), Ui.ButtonKind.Tonal, enabled: !busy, size: 13)) Mods.Update(row);
            }
            ui.Row = null;
        }

        static string Initials(string title)
        {
            var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).ToList();
            return words.Count == 0 ? "?" : string.Concat(words.Take(2).Select(w => char.ToUpperInvariant(w[0])));
        }

        static string Meta(ModRow row)
        {
            var parts = new List<string>();
            if (row.Version != null) parts.Add(row.Version);
            parts.Add(row.Entry.Platform switch { ModsFile.Steam => L("FROM_WORKSHOP"), ModsFile.Dev => L("FROM_DEV"), _ => L("FROM_LOCAL") });
            if (row.Source != null) parts.Add(L("FROM_GITHUB_META"));
            return string.Join(" · ", parts);
        }

        /// A mod's status and its color: a problem (amber), an update (neutral), or when the
        /// Workshop last updated it (gray). `listed`: in the list, which shows that last one only
        /// while it is sorted by it.
        (string, Rgba) Status(ModRow row, bool listed = false)
        {
            var t = g.T;
            // Problems first: flagged, broken, removed, an update running or failed, one waiting.
            if (row.Review is { Flagged: true }) return (L("STATUS_FLAGGED"), t.Amber);
            if (row.Broken) return (L("STATUS_BROKEN"), t.Amber);
            if (row.Gone) return (L("STATUS_GONE"), t.Amber);
            // A subscription the launcher doesn't add (Update before Play off, or its add gave
            // up): Steam's download, else nothing (the game adds it at its start).
            if (row.Pending && Mods.UpdateOf(row) is null or { New: true, Phase: UpdatePhase.Failed })
                return Mods.SteamDownload(row) is { } dl ? (dl.Total > 0 ? L("STATUS_DOWNLOADING_PERCENT", Math.Min(100, 100 * dl.Done / dl.Total)) : L("STATUS_DOWNLOADING"), t.Text) : ("", t.Muted);
            switch (Mods.UpdateOf(row))
            {
                // (A new subscription added, or not: the game adds it at its start.)
                case { New: true, Phase: UpdatePhase.Updated or UpdatePhase.Failed }: break;
                case { Phase: UpdatePhase.Queued }: return (L("STATUS_QUEUED"), t.Text);
                case { Phase: UpdatePhase.Downloading } u: return (u.Total > 0 ? L("STATUS_DOWNLOADING_PERCENT", Math.Min(100, 100 * u.Bytes / u.Total)) : L("STATUS_DOWNLOADING"), t.Text);
                case { Phase: UpdatePhase.Installing }: return (L("STATUS_INSTALLING"), t.Text);
                case { Phase: UpdatePhase.WaitingForGame }: return (L("STATUS_WAITING_FOR_GAME"), t.Amber);
                case { Phase: UpdatePhase.Updated } when row.FilesMissing == null: return (L("STATUS_UPDATED"), t.Muted);
                case { Phase: UpdatePhase.Failed } u: return (L("STATUS_UPDATE_FAILED", u.Failure ?? ""), t.Amber);
            }
            // Steam's install or the game's copy lacks files (WorkshopFiles): Update installs them again.
            if (row.FilesMissing != null) return (L("STATUS_FILES_MISSING"), t.Amber);
            switch (Mods.GitHub.ChangeOf(row))
            {
                case { Phase: UpdatePhase.Queued or UpdatePhase.Installing }: return (L("STATUS_INSTALLING"), t.Text);
                case { Phase: UpdatePhase.Downloading } c: return (c.Total > 0 ? L("STATUS_DOWNLOADING_PERCENT", Math.Min(100, 100 * c.Bytes / c.Total)) : L("STATUS_DOWNLOADING"), t.Text);
                case { Phase: UpdatePhase.Updated, IsRollBack: true }: return (L("STATUS_ROLLED_BACK"), t.Muted);
                case { Phase: UpdatePhase.Updated }: return (L("STATUS_UPDATED"), t.Muted);
                case { Phase: UpdatePhase.Failed, IsRollBack: true } c: return (L("COULDNT_ROLL_BACK", c.Failure ?? ""), t.Amber);
                case { Phase: UpdatePhase.Failed } c: return (L("STATUS_UPDATE_FAILED", c.Failure ?? ""), t.Amber);
            }
            if (Mods.ShowsPaused(row)) return (L("STATUS_PAUSED"), t.Text2);
            if (HasUpdate(row)) return (L("STATUS_UPDATE_AVAILABLE"), t.Text);
            if (row.Source != null && Mods.GitHub.StateOf(row) is { Kind: RemoteKind.Lost }) return (L("STATUS_LOST"), t.Amber);
            // (Its line under the name says it is local.)
            if (row.Local || listed && Mods.Sort != ModsModel.ModSort.Updated) return ("", t.Muted);
            // Healthy: when the Workshop last updated it (empty while the details load): "today",
            // "yesterday", "3 days ago" up to 30 days, then the date.
            return (row.Details is { Updated: > 0 } d ? L("STATUS_UPDATED_WHEN", LauncherText.DaysAgo(DateTimeOffset.FromUnixTimeSeconds(d.Updated).UtcDateTime)) : "", t.Muted);
        }

        /// A mod's preview as a texture once it is decoded (ModsModel.Picture): its thumbnail for
        /// its row, the picture for the side panel.
        (nint Texture, int W, int H)? Picture(ModRow row, bool thumb)
        {
            var textures = thumb ? modThumbs : modPictures;
            if (textures.TryGetValue(row.Entry.Key, out var have)) return have;
            if (Mods.Picture(row) is not { } picture) return null;
            var pixels = thumb ? picture.Thumb : picture.Full;
            var made = (g.Texture(pixels), pixels.W, pixels.H);
            textures[row.Entry.Key] = made;
            return made;
        }

        /// A picture's box that covers `b`, cropped by the clip (centered).
        static Box Cover(Box b, int w, int h)
        {
            if (w <= 0 || h <= 0) return b;
            float scale = Math.Max(b.W / w, b.H / h);
            return new Box(b.X + (b.W - w * scale) / 2, b.Y + (b.H - h * scale) / 2, w * scale, h * scale);
        }

        /// The side pane's text from its edges.
        const float PanePad = 24;

        void ModPanel(Box p, ModRow row)
        {
            var t = g.T;
            float x = p.X + PanePad, w = p.W - 2 * PanePad, first = PageTop - p.Y;
            var view = p with { X = p.X + 1, W = p.W - 1 };
            // The content's height as last drawn for this mod (the first frame: the view's).
            float scroll = ui.Scroll("panel:" + row.Entry.Key, view, panelHeights.GetValueOrDefault(row.Entry.Key, view.H));
            g.PushClip(view);
            float y = p.Y + first - scroll, top = y;
            var picBox = new Box(x, y, w, w * 9 / 16);
            var preview = Picture(row, thumb: false);
            // (A local mod has no picture to wait for: no empty box.)
            bool pictured = preview is { Texture: not 0 } || Mods.PictureLoading(row) || !row.Local && Mods.Workshop;
            if (pictured) g.Fill(picBox, t.Panel, 8);
            if (preview is { Texture: not 0 } pic)
            {
                g.PushClip(picBox);
                g.Picture(pic.Texture, Cover(picBox, pic.W, pic.H));
                g.PopClip();
            }
            else if (Mods.PictureLoading(row))
            {
                // This mod's preview on its way (never the last mod's).
                var (lw, lh) = g.Measure(L("LOADING"), Face.Regular, 13);
                ui.SelectableText("sel:mods-picture-loading", L("LOADING"), picBox.X + (picBox.W - lw) / 2, picBox.Y + (picBox.H - lh) / 2, Face.Regular, 13, t.Muted);
                ui.Animating = true;
            }
            else if (pictured)
            {
                // No preview: the row's initials, larger.
                var initials = Initials(row.Name);
                var (iw, ih) = g.Measure(initials, Face.SemiBold, 34);
                ui.Quiet(true);
                g.Text(initials, picBox.X + (picBox.W - iw) / 2, picBox.Y + (picBox.H - ih) / 2, Face.SemiBold, 34, t.Muted);
                ui.Quiet(false);
            }
            if (pictured) y += picBox.H + 16;
            // The panel's text can be selected and copied (not the controls' labels).
            y += ui.SelectableText("sel:title", row.Details?.Title is { Length: > 0 } wt ? wt : row.Title, x, y, Face.SemiBold, 18, t.Text, w, rich: true).H + 2;
            // The author, a link to their Workshop page.
            if (row.Author is { } author)
            {
                // "by NAME" (BY's words around the name: the name is the link).
                var by = L("BY", "\u0001").Split('\u0001');
                var (byW, byH) = g.Measure(by[0], Face.Regular, 13);
                g.Text(by[0], x, y, Face.Regular, 13, t.Muted);
                var name = g.Fit(author.Name, Face.Regular, 13, w - byW - (by.Length > 1 ? g.Measure(by[1], Face.Regular, 13).W : 0));
                PageLink("author", x + byW, y, name, author.Page);
                if (by.Length > 1 && by[1].Length > 0) g.Text(by[1], x + byW + g.Measure(name, Face.Regular, 13).W, y, Face.Regular, 13, t.Muted);
                y += byH + 2;
            }
            // Its name still to come: the line is kept for it, so nothing under it moves.
            else if (Mods.AuthorComing(row) || authorKept == row.Entry.Key)
            {
                authorKept = row.Entry.Key;
                y += g.LineHeight(Face.Regular, 13) + 2;
            }
            y += ui.SelectableText("sel:meta", Meta(row) + (row.WorkshopId != 0 ? $" · {row.WorkshopId}" : ""), x, y, Face.Regular, 13, t.Muted, w).H + 12;
            // The rest once the mod's settings are read (some tens of ms, the first time): with a
            // Settings button the buttons take another place.
            if (!FormsKnown(row)) { g.PopClip(); return; }
            y = PanelButtons(row, x, y, w);
            // A Workshop mod's updates: its status, Update now, Pause or Resume updates.
            if (row.WorkshopId != 0 && Mods.Workshop && !row.Pending) y = UpdatesSection(row, x, y, w);
            // A local mod's GitHub version, and the copies kept (for Roll back).
            if (row.Source != null) y = VersionSection(row, x, y, w);
            if (row.Entry.Platform != ModsFile.Dev && (row.Source != null || row.History is { Kept.Count: > 0 })) y = VersionsSection(row, x, y, w);
            var description = Description(row);
            // The description on its way: say so (not its mod.yaml text, replaced a moment later).
            if (Mods.DescriptionLoading(row))
            {
                y += ui.SelectableText("sel:mods-description-loading", L("LOADING_DESCRIPTION"), x, y, Face.Regular, 13, t.Muted, w).H + 18;
                ui.Animating = true;
            }
            if (description.Blocks.Count > 0) y += Formatted("sel:description", description, x, y, w) + 20;
            // Release notes: the Workshop's newest change notes; for an update, what's available.
            // A mod without the Workshop (local, or Steam not answering) has none to show.
            if (row.WorkshopId != 0 && Mods.Workshop) y = ReleaseNotes(row, x, y, w);
            y = Analysis(row, x, y, w);
            // From the pane's top (`first` above `top`) to 24 under the last line: the same at any
            // scroll position, so the scrollbar keeps its size while scrolling.
            panelHeights[row.Entry.Key] = first + y - top + 24;
            g.PopClip();
        }

        /// The mod's buttons: Settings (for a mod whose settings the launcher can show,
        /// LauncherModSettings), Open folder and Workshop page. In one line where all three fit;
        /// in a narrow panel they fill its width, two to a line with Settings on its own when
        /// there are three, or each on its own when a label is too long for half a line.
        /// The y under them.
        float PanelButtons(ModRow row, float x, float y, float w)
        {
            const float gap = 8, line = 40;
            var forms = FormsOf(row);
            float settings = ui.Width(L("MOD_SETTINGS"), 88, 13), folder = ui.Width(L("OPEN_FOLDER"), 112, 13), page = ui.Width(L("WORKSHOP_PAGE"), 128, 13);
            var buttons = new List<(string Id, string Label, float Width, Action Press)>(3);
            if (forms is { Count: > 0 }) buttons.Add(("mod-settings", L("MOD_SETTINGS"), settings, () => OpenModSettings(row, forms)));
            if (row.Folder != null)
                buttons.Add(("open-folder", L("OPEN_FOLDER"), folder, () => Sdl.Open(new Uri(row.Folder.EndsWith(System.IO.Path.DirectorySeparatorChar) ? row.Folder : row.Folder + System.IO.Path.DirectorySeparatorChar).AbsoluteUri)));
            if (row.WorkshopId != 0 && Mods.Workshop)
                buttons.Add(("workshop-page", L("WORKSHOP_PAGE"), page, () => Sdl.Open($"https://steamcommunity.com/sharedfiles/filedetails/?id={row.WorkshopId}")));
            if (buttons.Count == 0) return y + 8;
            bool wide = settings + folder + page + 2 * gap <= w;
            float half = (w - gap) / 2;
            bool pairs = Math.Max(settings, Math.Max(folder, page)) <= half;
            float bx = x;
            for (int i = 0; i < buttons.Count; i++)
            {
                var (id, label, width, press) = buttons[i];
                bool alone = !pairs || (buttons.Count == 3 && i == 0) || buttons.Count == 1;
                float bw = wide || buttons.Count == 1 ? Math.Min(width, w) : alone ? w : half;
                if (bx > x && bx + bw > x + w + 0.5f) { bx = x; y += line; }
                if (ui.Button(id, new Box(bx, y, bw, 32), label, Ui.ButtonKind.Tonal, size: 13)) press();
                bx += bw + gap;
            }
            return y + 46;
        }

        float ReleaseNotes(ModRow row, float x, float y, float w)
        {
            var t = g.T;
            ui.SelectableText("sel:mods-notes-heading", L("RELEASE_NOTES"), x, y, Face.SemiBold, 15, t.Text);
            var (state, notes, why) = Mods.Notes(row);
            if (state == NotesState.Loading) ui.Animating = true;
            string when = row.Local ? "" : row.Outdated && row.Review?.Version is { } avail && avail != row.Version
                ? (row.Version != null ? L("AVAILABLE_HAVE", avail, row.Version) : L("AVAILABLE", avail))
                : notes is { Count: > 0 } ? LauncherText.DaysAgo(notes[0].When) : "";
            if (when.Length > 0)
            {
                var (ww, _) = g.Measure(when, Face.Regular, 12);
                ui.CutText("sel:mods-notes-when", when, w - 110, Math.Max(x + 110, x + w - ww), y + 2, Face.Regular, 12, t.Muted);
            }
            y += 26;
            if (state == NotesState.Failed)
            {
                // Not "no notes": the page couldn't be read (rate-limited, offline). Retry asks again.
                string failed = L("NOTES_FAILED");
                var (fw, fh) = g.Measure(failed, Face.Regular, 13);
                ui.SelectableText("sel:mods-notes-failed", failed, x, y, Face.Regular, 13, t.Text2);
                if (ui.Link("notes-retry", x + fw + 8, y, L("RETRY"), 13, t.Text)) Mods.RetryNotes(row);
                if (ui.Pointed("notes-retry") && why != null) Tip("notes-retry", why);
                y += fh + 6;
                PageLink("all-notes", x, y, L("ALL_NOTES"), $"https://steamcommunity.com/sharedfiles/filedetails/changelog/{row.WorkshopId}");
                return y + 34;
            }
            if (!row.Local && notes is { Count: > 0 } && Marked(notes[0].Text, 600) is { Blocks.Count: > 0 } note)
                y += Formatted("sel:notes", note, x, y, w) + 10;
            else
            {
                string body = row.Local ? L("NOTES_LOCAL") : notes == null ? L("LOADING") : notes.Count == 0 ? L("NOTES_NONE") : L("NOTES_EMPTY");
                y += ui.SelectableText("sel:notes", body, x, y, Face.Regular, 13, t.Text2, w).H + 6;
            }
            PageLink("all-notes", x, y, L("ALL_NOTES"), $"https://steamcommunity.com/sharedfiles/filedetails/changelog/{row.WorkshopId}");
            return y + 34;
        }

        /// Security analysis: onimaxxing's review of a Workshop mod. Local mods aren't analyzed.
        float Analysis(ModRow row, float x, float y, float w)
        {
            var t = g.T;
            // A GitHub mod: not reviewed.
            if (row.Source != null && row.Review == null) return GitHubAnalysis(row, x, y, w) + 20;
            ui.SelectableText("sel:mods-analysis-heading", L("SECURITY"), x, y, Face.SemiBold, 15, t.Text);
            var (verdict, color) = Verdict(row);
            var (vw, _) = g.Measure(verdict, Face.Medium, 12);
            ui.SelectableText("sel:mods-analysis-verdict", verdict, x + w - vw, y + 2, Face.Medium, 12, color);
            y += 28;
            if (row.Review is { } review)
            {
                foreach (var (id, k, v) in Findings(review))
                {
                    var kh = ui.SelectableText("sel:mods-analysis-key:" + id, k, x, y, Face.Regular, 13, t.Muted, 112).H;
                    y += Math.Max(Math.Max(ui.SelectableText("sel:analysis:" + id, v, x + 120, y, Face.Regular, 13, t.Text2, w - 120).H, kh), 18) + 6;
                }
                y += 4;
                PageLink("analysis", x, y, L("FULL_ANALYSIS"), Onimaxxing.Page(row.Entry.Id));
                return y + 30;
            }
            // (Its answer on its way: the verdict says so, and nothing is known yet.)
            if (Mods.Loading && !row.Local) return y + 30;
            string line = Mods.Reviews == false ? L("ONIMAXXING_UNREACHABLE") : row.Local ? L("NO_REVIEW_LOCAL") : L("NOT_ANALYZED");
            ui.SelectableText("sel:mods-analysis-none", line, x, y, Face.Regular, 13, t.Muted, w);
            return y + 30;
        }

        readonly Dictionary<string, float> panelHeights = new();
        /// The mod the panel showed last frame.
        string? panelMod;
        /// The mod whose panel keeps a line for its author's name.
        string? authorKept;

        /// The mod's description, as formatted text cut to 700 characters.
        MarkedText Description(ModRow row) =>
            Mods.DescriptionLoading(row) ? NoText : Marked(row.Details?.Description is { Length: > 0 } d ? d : ModFolder.Description(row.Folder) ?? "", 700);

        static readonly MarkedText NoText = MarkedText.FromBBCode("", rich: true);

        // Formatted texts by their source: a frame draws the same ones each time.
        readonly Dictionary<(string, int), MarkedText> marked = new();

        MarkedText Marked(string source, int length)
        {
            if (marked.TryGetValue((source, length), out var have)) return have;
            if (marked.Count >= 200) marked.Clear();
            return marked[(source, length)] = MarkedText.FromBBCode(source, rich: true).Cut(length);
        }

        /// Formatted text in the mod panel; a link's address shows under the pointer. Its height.
        float Formatted(string id, MarkedText text, float x, float y, float w, float size = 13)
        {
            float h = ui.Formatted(id, text, x, y, size, g.T.Text2, w, Sdl.Open, out var link);
            if (link is { } l) Tip(l.Id, l.Address);
            return h;
        }

        (string, Rgba) Verdict(ModRow row)
        {
            var t = g.T;
            if (row.Review is not { } r) return (Mods.Loading ? L("LOADING") : row.Local ? L("VERDICT_NOT_REVIEWED") : Mods.Reviews == true ? L("VERDICT_NOT_YET") : L("VERDICT_UNAVAILABLE"), t.Muted);
            if (r.Malware) return (L("VERDICT_MALWARE"), t.Amber);
            if (r.Flagged) return (L("FILTER_ATTENTION"), t.Amber);
            if (!r.Reviewed) return (L("VERDICT_NOT_YET"), t.Muted);
            return (L("VERDICT_FINE"), t.Green);
        }

        /// The review's findings: how far the mod reaches, and each flag raised (an id for the
        /// text's widget, the name, the value).
        static IEnumerable<(string, string, string)> Findings(ModReview r)
        {
            yield return ("reach", L("FINDING_REACH"), Reach(r.Level, r.Possible));
            if (r.Malware) yield return ("malware", L("VERDICT_MALWARE"), L("FINDING_FOUND"));
            if (r.Credentials) yield return ("login", L("FINDING_LOGIN"), L("FINDING_LOGIN_VALUE"));
            if (r.ChatWebhook) yield return ("webhook", L("FINDING_WEBHOOK"), L("FINDING_WEBHOOK_VALUE"));
            if (r.Obfuscated) yield return ("code", L("FINDING_CODE"), L("FINDING_CODE_VALUE"));
            if (r.Broken) yield return ("update", L("FINDING_UPDATE"), L("FINDING_UPDATE_VALUE"));
            else if (r.NotLoading) yield return ("build", L("FINDING_BUILD"), L("FINDING_BUILD_VALUE"));
            if (r.Version != null) yield return ("reviewed", L("FINDING_REVIEWED"), r.Version);
        }

        /// The review's level as onimaxxing.com words it (ModReview.LevelText), translated.
        static string Reach(int level, bool possible) => L(level switch
        {
            0 => "REACH_NO_CODE",
            1 => "REACH_HARMONY",
            2 => "REACH_MONOMOD",
            3 => "REACH_NATIVE_CALLS",
            4 => "REACH_NATIVE_BINARIES",
            _ => possible ? "REACH_MAY_MODIFY" : "REACH_MODIFIES",
        });

        void DisposeMods()
        {
            foreach (var (tex, _, _) in modPictures.Values.Concat(modThumbs.Values)) g.Destroy(tex);
            mods?.Dispose();
        }
    }
}
