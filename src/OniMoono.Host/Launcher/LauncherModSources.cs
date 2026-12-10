#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using OniMoono.Host.Sandbox;

namespace OniMoono.Host.Launcher
{
    /// The Mods page's local mods from GitHub and their versions (docs/LAUNCHER.md, "GitHub mods",
    /// "Kept versions and roll back", "Adding a mod"): the panel's Version and Versions sections,
    /// Roll back's question, and Add mod's panel in the side panel's place.
    internal sealed unsafe partial class LauncherWindow
    {
        bool addOpen;
        string addLink = "", addSearch = "";
        /// The manifest entry or release zip picked in the Add panel's list.
        string? addPicked;
        /// A path the file picker gave (from its thread), taken in by the next frame.
        volatile string? pickedPath;
        /// Roll back's question: the mod and the kept copy.
        (ModRow Row, KeptVersion Kept)? rollBack;
        readonly Dictionary<string, Task<(bool Same, string Why)>> addCompare = new();

        /// A GitHub update the player can install (the check found a newer version).
        bool GitHubOffered(ModRow row) => row.Source != null && Mods.GitHub.StateOf(row) is { Offered: true } s && s.Version != row.Version;

        /// The row has an update: the Workshop's, or GitHub's.
        bool HasUpdate(ModRow row) => row.Outdated || GitHubOffered(row);

        /// Update on a row (and Update all): the Workshop's path, or GitHub's.
        void UpdateRow(ModRow row)
        {
            if (row.WorkshopId != 0) Mods.Update(row);
            else Mods.GitHub.Update(row, ModsModel.GameRunning);
        }

        /// Check for updates and Update before Play's row: shown with Steam, or with a local mod
        /// that has a GitHub source.
        bool AnyGitHub => Mods.Rows.Any(r => r.Source != null);

        /// A plus (+) centered at (x, y), drawn as RefreshIcon is.
        void PlusIcon(float x, float y, Rgba c)
        {
            Span<(float, float)> across = [(x - 6, y), (x + 6, y)];
            Span<(float, float)> down = [(x, y - 6), (x, y + 6)];
            g.Stroke(across, 1.6f, c);
            g.Stroke(down, 1.6f, c);
        }

        /// A mod's zip or folder dropped on the window: Add mod's panel opens it.
        void Dropped(string path)
        {
            page = "mods";
            addOpen = true;
            addPicked = null;
            Mods.Add.OpenFile(path);
        }

        /// Choose zip or folder: the system's picker (a zip, or a folder's mod.yaml).
        void ChooseFile()
        {
            if (!Sdl.PickModFile(window, L("PICKER_FILTER"), path => { if (path != null) { pickedPath = path; Wake(); } })) Say(L("NO_PICKER"));
        }

        /// The header's Add mod: Quiet, a plus before its label, as Check for updates.
        void AddModButton(Box b)
        {
            var t = g.T;
            if (ui.Button("add-mod", b, "", Ui.ButtonKind.Quiet))
            {
                addOpen = !addOpen;
                if (addOpen) addPicked = null;
            }
            ui.Mark("add-mod", label: L("ADD_MOD"), expanded: addOpen);
            var c = ui.Hot == "add-mod" || addOpen ? t.Text : t.Text2;
            PlusIcon(b.X + 18, b.Y + b.H / 2, c);
            g.Text(L("ADD_MOD"), b.X + 32, b.Y + (b.H - g.LineHeight(Face.Medium, 13)) / 2, Face.Medium, 13, c);
        }

        // ----- The panel's sections -----

        /// A label at the left, its value at the right (the Version and Add sections' lines).
        float Pair(string id, string key, string value, float x, float y, float w, Rgba color)
        {
            var t = g.T;
            var (kw, kh) = ui.SelectableText("sel:" + id + "-key", key, x, y, Face.Regular, 13, t.Muted);
            var fit = g.Fit(value, Face.Regular, 13, Math.Max(40, w - kw - 12));
            var (vw, _) = g.Measure(fit, Face.Regular, 13);
            ui.SelectableText("sel:" + id, fit, x + w - vw, y, Face.Regular, 13, color);
            return Math.Max(kh, 18) + 6;
        }

        float SectionHeading(string id, string text, float x, float y)
        {
            ui.SelectableText(id, text, x, y, Face.SemiBold, 15, g.T.Text);
            return 26;
        }

        static string? When(string iso) =>
            DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? LauncherText.Date(at.ToLocalTime()) : null;

        /// Version: what is installed, what GitHub has, and Update to X (the panel's main action,
        /// as wide as its label); while it runs, its progress; a failure says why, with the
        /// release page and its link.
        float VersionSection(ModRow row, float x, float y, float w)
        {
            var t = g.T;
            var gh = Mods.GitHub;
            y += SectionHeading("sel:mods-version-heading", L("VERSION"), x, y);
            y += Pair("mods-version-installed", L("VERSION_INSTALLED"), row.Version ?? "?", x, y, w, t.Text);
            var state = gh.StateOf(row);
            bool offered = GitHubOffered(row);
            string remote = state == null || state.Kind == RemoteKind.NoMatch ? L("NOT_CHECKED") : state.Kind == RemoteKind.Lost ? L("STATUS_LOST") : state.Version;
            y += Pair("mods-version-github", L("ON_GITHUB"), remote, x, y, w, offered ? t.Amber : t.Text2);
            var change = gh.ChangeOf(row);
            if (change is { Active: true, IsRollBack: false })
            {
                var line = change.Phase == UpdatePhase.Downloading && change.Total > 0 ? L("STATUS_DOWNLOADING_PERCENT", Math.Min(100, 100 * change.Bytes / change.Total)) : L("STATUS_INSTALLING");
                y += ui.SelectableText("sel:mods-version-progress", line, x, y + 4, Face.Regular, 13, t.Text).H + 14;
                ui.Animating = true;
                return y + 8;
            }
            if (change is { Phase: UpdatePhase.Failed } failed)
            {
                y += 4 + ui.SelectableText("sel:mods-version-failed", failed.IsRollBack ? L("COULDNT_ROLL_BACK", failed.Failure ?? "") : L("STATUS_UPDATE_FAILED", failed.Failure ?? ""), x, y + 4, Face.Regular, 13, t.Amber, w).H + 6;
                if (failed.GitHub != null && state != null) y = PageLinks("mods-version", state.Page, state.Asset?.Url, x, y);
            }
            if (state is { Kind: RemoteKind.NeedsNewerGame })
                y += ui.SelectableText("sel:mods-version-too-new", L("TOO_NEW", state.MinBuild, m.GameBuild?.ToString(CultureInfo.InvariantCulture) ?? "?"), x, y + 2, Face.Regular, 13, t.Muted, w).H + 8;
            else if (state is { Kind: RemoteKind.VersionOnly } && state.Version != row.Version)
                y += ui.SelectableText("sel:mods-version-only", L("VERSION_ONLY_LINE"), x, y + 2, Face.Regular, 13, t.Muted, w).H + 8;
            else if (state is { Kind: RemoteKind.Lost })
            {
                y += ui.SelectableText("sel:mods-version-lost", L("VERSION_LOST"), x, y + 2, Face.Regular, 13, t.Muted, w).H + 6;
                y = PageLinks("mods-version", state.Page, null, x, y);
            }
            if (offered && change is not { Active: true })
            {
                var label = L("UPDATE_TO", state!.Version);
                float bw = Math.Min(w, ui.Width(label, 0, 13, Face.SemiBold));
                if (ui.Button("update-to", new Box(x, y + 4, bw, 32), label, Ui.ButtonKind.Primary, size: 13, face: Face.SemiBold)) gh.Update(row, ModsModel.GameRunning);
                y += 4 + 32 + 8;
            }
            return y + 14;
        }

        /// Release page and Copy download link, when GitHub (or its download host) failed, as the
        /// Moono updater offers them: the file can then be fetched by hand or through a mirror.
        float PageLinks(string id, string page, string? download, float x, float y)
        {
            float lx = x;
            if (page.Length > 0)
            {
                if (ui.Link(id + "-page", lx, y, L("RELEASE_PAGE"), 13)) Sdl.Open(page);
                lx += g.Measure(L("RELEASE_PAGE"), Face.Regular, 13).W + 16;
            }
            if (download != null && ui.Link(id + "-copy", lx, y, L("COPY_LINK"), 13))
            {
                Sdl.SetClipboard(download);
                Say(L("LINK_COPIED"));
            }
            return y + 28;
        }

        /// Versions: the installed copy, then the kept ones (newest first), each with Roll back.
        float VersionsSection(ModRow row, float x, float y, float w)
        {
            var t = g.T;
            y += SectionHeading("sel:mods-versions-heading", L("VERSIONS"), x, y);
            var history = row.History;
            var current = new Box(x - 8, y, w + 16, 44);
            g.Fill(current, t.Hover, 6);
            ui.SelectableText("sel:mods-versions-current", g.Fit(row.Version ?? history?.Version ?? "?", Face.Medium, 14, w), x, y + 5, Face.Medium, 14, t.Text);
            var installed = history != null && When(history.Installed) is { } d ? L("INSTALLED_ON", d) : L("VERSION_INSTALLED");
            ui.SelectableText("sel:mods-versions-current-when", installed, x, y + 24, Face.Regular, 12, t.Muted);
            y += 48;
            var change = Mods.GitHub.ChangeOf(row);
            bool busy = change is { Active: true } || Mods.UpdateOf(row) is { Active: true };
            int i = 0;
            foreach (var kept in history?.Kept ?? [])
            {
                var label = L("ROLL_BACK");
                float bw = ui.Width(label, 0, 13);
                string version = kept.Version.Length > 0 ? kept.Version : kept.Sha256[..8];
                ui.SelectableText("sel:mods-versions-kept:" + i, g.Fit(version, Face.Medium, 14, w - bw - 12), x, y + 5, Face.Medium, 14, t.Text);
                ui.SelectableText("sel:mods-versions-kept-when:" + i, When(kept.Installed) is { } kd ? L("INSTALLED_ON", kd) : "", x, y + 24, Face.Regular, 12, t.Muted);
                var id = "roll-back:" + i;
                if (ui.Button(id, new Box(x + w - bw, y + 6, bw, 32), label, Ui.ButtonKind.Tonal, enabled: !busy, size: 13)) rollBack = (row, kept);
                ui.Mark(id, label: L("ROLL_BACK_TO", version));
                y += 48;
                i++;
            }
            if (change is { IsRollBack: true, Active: true }) { ui.SelectableText("sel:mods-versions-progress", L("STATUS_INSTALLING"), x, y, Face.Regular, 13, t.Text); y += 24; ui.Animating = true; }
            else if (change is { IsRollBack: true, Phase: UpdatePhase.Failed } f) y += ui.SelectableText("sel:mods-versions-failed", L("COULDNT_ROLL_BACK", f.Failure ?? ""), x, y, Face.Regular, 13, t.Amber, w).H + 8;
            return y + 14;
        }

        /// Roll back's question (exact words: "Roll back to 1.5.2?", Cancel, Roll back), as the
        /// Sandbox page's question is drawn.
        void RollBackDialog()
        {
            if (rollBack is not { } rb) return;
            var version = rb.Kept.Version.Length > 0 ? rb.Kept.Version : rb.Kept.Sha256[..8];
            switch (Question("roll-back", L("ROLL_BACK_QUESTION", version), "", L("ROLL_BACK")))
            {
                case true:
                    rollBack = null;
                    // A Workshop copy must have the upload's kinds of content (Steam's copy of it,
                    // else the installed one when it isn't rolled back already).
                    var upload = rb.Row.WorkshopId == 0 ? null : rb.Row.Item?.Folder ?? (rb.Row.History?.RolledBack == true ? null : rb.Row.Folder);
                    Mods.GitHub.RollBack(rb.Row, rb.Kept, upload, ModsModel.GameRunning);
                    break;
                case false:
                    rollBack = null;
                    break;
            }
        }

        /// A GitHub mod's security analysis: not reviewed (onimaxxing reviews Workshop uploads);
        /// the files compared with a Workshop mod's of the same static ID stay as a bonus.
        float GitHubAnalysis(ModRow row, float x, float y, float w)
        {
            var t = g.T;
            ui.SelectableText("sel:mods-analysis-heading", L("SECURITY"), x, y, Face.SemiBold, 15, t.Text);
            var verdict = L("VERDICT_NOT_REVIEWED");
            var (vw, _) = g.Measure(verdict, Face.Medium, 12);
            ui.SelectableText("sel:mods-analysis-verdict", verdict, x + w - vw, y + 2, Face.Medium, 12, t.Muted);
            y += 28;
            y += ui.SelectableText("sel:mods-analysis-github", L("GITHUB_NOT_REVIEWED"), x, y, Face.Regular, 13, t.Muted, w).H + 10;
            return y;
        }

        // ----- Add mod's panel -----

        void AddPanel(Box p)
        {
            var t = g.T;
            var add = Mods.Add;
            if (pickedPath is { } picked)
            {
                pickedPath = null;
                addPicked = null;
                add.OpenFile(picked);
            }
            if (add.Busy) ui.Animating = true;
            g.Frame(p, t.Border, t.Panel, 10);
            float x = p.X + 18, w = p.W - 36;
            var view = new Box(p.X + 1, p.Y + 1, p.W - 2, p.H - 2);
            float scroll = ui.Scroll("panel:add", view, panelHeights.GetValueOrDefault("add", view.H));
            g.PushClip(view);
            float y = p.Y + 18 - scroll, top = y;
            bool fromGitHub = add.Found != null || add.Opened?.Repo != null;
            var title = fromGitHub ? L("ADD_GITHUB_TITLE") : L("ADD_LOCAL_TITLE");
            var close = L("CLOSE");
            var (cw, _) = g.Measure(close, Face.Regular, 13);
            if (ui.Link("add-close", x + w - cw, y + 3, close, 13))
            {
                addOpen = false;
                add.Reset();
            }
            y += ui.SelectableText("sel:add-title", title, x, y, Face.SemiBold, 18, t.Text, w - cw - 16).H;
            y += 14;
            // From a file.
            if (!fromGitHub)
            {
                y += SectionHeading("sel:add-file-heading", L("FROM_FILE"), x, y);
                y += ui.SelectableText("sel:add-file-text", L("FROM_FILE_TEXT"), x, y, Face.Regular, 13, t.Text2, w).H + 10;
                float bw = Math.Min(w, ui.Width(L("CHOOSE_FILE"), 0, 13));
                if (ui.Button("add-choose", new Box(x, y, bw, 32), L("CHOOSE_FILE"), Ui.ButtonKind.Tonal, enabled: !add.Busy, size: 13)) ChooseFile();
                y += 32 + 22;
            }
            // From GitHub: the link, Find mods.
            y += SectionHeading("sel:add-github-heading", L("FROM_GITHUB"), x, y);
            if (!fromGitHub) y += ui.SelectableText("sel:add-link-label", L("RELEASE_LINK"), x, y, Face.Regular, 13, t.Text2).H + 6;
            float fw = ui.Width(L("FIND_MODS"), 0, 13);
            ui.Field("add-link", new Box(x, y, w - fw - 8, 32), ref addLink, L("RELEASE_LINK_PLACEHOLDER"), out bool submitted, size: 13);
            ui.Mark("add-link", label: L("RELEASE_LINK"));
            if (ui.Button("add-find", new Box(x + w - fw, y, fw, 32), L("FIND_MODS"), Ui.ButtonKind.Tonal, enabled: !add.Busy && addLink.Trim().Length > 0, size: 13) || submitted && !add.Busy)
            {
                addPicked = null;
                addSearch = "";
                ui.ResetScroll("panel:add");
                add.Find(addLink);
            }
            y += 32 + 12;
            if (add.Finding != null) y += ui.SelectableText("sel:add-finding", L("FINDING_MODS"), x, y, Face.Regular, 13, t.Muted).H + 12;
            if (add.Found is { } found) y = AddList(found, x, y, w);
            if (add.Opening != null) y += ui.SelectableText("sel:add-opening", L("OPENING"), x, y, Face.Regular, 13, t.Muted).H + 12;
            if (add.Problem is { Length: > 0 } problem)
            {
                y += ui.SelectableText("sel:add-problem", problem, x, y, Face.Regular, 13, t.Amber, w).H + 6;
                if (add.GitHubProblem != null && add.Found?.Repo is { } repo) y = PageLinks("add", repo.Page, null, x, y);
                y += 6;
            }
            if (add.Opened is { } opened) y = AddDetails(opened, x, y, w);
            if (add.Installed is { Count: > 0 } done)
                y += ui.SelectableText("sel:add-installed", L("INSTALLED_INTO", string.Join(", ", done.Select(f => "mods/Local/" + f))), x, y, Face.Regular, 13, t.Green, w).H + 14;
            // Trust, and the sandbox's settings when it is off.
            g.Fill(new Box(x, y, w, 1), t.Border);
            y += 12;
            bool sandboxed = m.SandboxLevel != SandboxLevel.Off;
            y += ui.SelectableText("sel:add-trust", sandboxed ? L("TRUST") : L("TRUST") + " " + L("TRUST_SANDBOX"), x, y, Face.Regular, 13, t.Text2, w).H + 6;
            if (!sandboxed && ui.Link("add-sandbox", x, y, L("SANDBOX_SETTINGS"), 13)) { page = "sandbox"; ui.ResetScroll("page"); }
            y += 28;
            panelHeights["add"] = y - top + 36;
            g.PopClip();
        }

        /// What a link holds: a manifest's mods (with a search), or its releases' zips; a click
        /// opens one.
        float AddList(FoundOnGitHub found, float x, float y, float w)
        {
            var t = g.T;
            var add = Mods.Add;
            if (found.Manifest is { } entries)
            {
                y += ui.SelectableText("sel:add-list-heading", L("MODS_BY", found.Repo.Owner, entries.Count), x, y, Face.Regular, 12, t.Muted, w).H + 8;
                ui.Field("add-search", new Box(x, y, w, 32), ref addSearch, L("SEARCH_MODS", entries.Count), out _, size: 13, search: true);
                y += 40;
                var shown = entries.Where(e => addSearch.Trim().Length == 0 || e.Name.Contains(addSearch.Trim(), StringComparison.CurrentCultureIgnoreCase)
                    || e.StaticId.Contains(addSearch.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                return ListRows(shown.Select(e => ("entry:" + e.StaticId, e.Name, e.Version, (Action)(() => add.OpenEntry(e)))).ToList(), x, y, w);
            }
            y += ui.SelectableText("sel:add-list-heading", L("ZIPS_IN", found.Zips.Count, found.Repo.Full), x, y, Face.Regular, 12, t.Muted, w).H + 8;
            return ListRows(found.Zips.Select(z => ("zip:" + z.Release.Tag + "/" + z.Asset.Name, z.Asset.Name, z.Release.Tag, (Action)(() => add.OpenZip(z.Release, z.Asset)))).ToList(), x, y, w);
        }

        /// The Add panel's list: one group, its rows list items (the arrows move, Enter opens).
        float ListRows(List<(string Id, string Name, string Right, Action Open)> rows, float x, float y, float w)
        {
            var t = g.T;
            const float rh = 30;
            var box = new Box(x - 8, y, w + 16, Math.Max(rh, rows.Count * rh));
            ui.Group("add-list", AxRole.List, box, L("FROM_GITHUB"));
            for (int i = 0; i < rows.Count; i++)
            {
                var (id, name, right, open) = rows[i];
                var b = new Box(x - 8, y, w + 16, rh);
                var wid = "add-item:" + id;
                bool picked = addPicked == id;
                if (ui.Clicked(wid, b, group: "add-list", radius: 6) && !Mods.Add.Busy) { addPicked = id; open(); }
                ui.Mark(wid, AxRole.ListItem, label: name + ", " + right, selected: picked, pos: i + 1, size: rows.Count);
                var look = UiRules.LookFor(true, ui.Hot == wid, ui.Held(wid));
                if (picked || look == UiRules.Look.Pressed) g.Fill(b, t.Selected, 6);
                else if (look == UiRules.Look.Hover) g.Fill(b, t.Hover, 6);
                var (rw, _) = g.Measure(right, Face.Regular, 13);
                float lh = g.LineHeight(Face.Regular, 13);
                g.Text(g.Fit(name, Face.Regular, 13, w - Math.Min(rw, w / 2) - 12), x, y + (rh - lh) / 2, Face.Regular, 13, t.Text);
                g.Text(g.Fit(right, Face.Regular, 13, w / 2), x + w - Math.Min(rw, w / 2), y + (rh - lh) / 2, Face.Regular, 13, t.Muted);
                y += rh;
            }
            ui.EndGroup();
            return y + 14;
        }

        /// The opened zip's mod (a bundle's: each with a check box): version, the game build it
        /// needs, where it installs, its security analysis, a same-ID warning; then Install.
        float AddDetails(OpenedMods opened, float x, float y, float w)
        {
            var t = g.T;
            var add = Mods.Add;
            bool bundle = opened.Mods.Count > 1;
            bool blocked = false;
            int i = 0;
            foreach (var mod in opened.Mods)
            {
                var id = "add-mod:" + i++;
                if (bundle)
                {
                    bool on = add.Picked.Contains(mod.Root);
                    if (ui.Check(id, x, y, ref on, g.Fit(mod.Title, Face.Regular, 14, w - 30), size: 14))
                        if (on) add.Picked.Add(mod.Root); else add.Picked.Remove(mod.Root);
                    y += 28;
                }
                else y += ui.SelectableText("sel:" + id + "-title", mod.Title, x, y, Face.SemiBold, 15, t.Text, w).H + 8;
                if (bundle && !add.Picked.Contains(mod.Root)) continue;
                y += Pair(id + "-version", L("VERSION"), mod.Version ?? "?", x, y, w, t.Text);
                if (mod.MinBuild > 0) y += Pair(id + "-build", L("NEEDS_GAME_BUILD"), L("OR_LATER", mod.MinBuild), x, y, w, m.GameBuild is { } b && mod.MinBuild > b ? t.Amber : t.Text);
                y += Pair(id + "-folder", L("INSTALLS_TO"), "mods/Local/" + mod.InstallFolder, x, y, w, t.Text);
                y = AddAnalysis(id, opened, mod, x, y, w);
                if (m.GameBuild is { } build && mod.MinBuild > build)
                {
                    blocked = true;
                    y += ui.SelectableText("sel:" + id + "-too-new", L("TOO_NEW", mod.MinBuild, build), x, y, Face.Regular, 13, t.Amber, w).H + 8;
                }
                // Another installed mod with its static ID: the game loads both (it never compares
                // static IDs), so this one goes in off.
                var twin = Mods.Rows.FirstOrDefault(r => r.Entry.Platform != ModsFile.Dev && !(r.Entry.Platform == ModsFile.Local && r.Entry.Id == mod.InstallFolder)
                    && (r.WorkshopId != 0 ? r.Entry.StaticId : GitHubMods.StaticIdOf(r)) == mod.GameStaticId);
                if (twin != null) y += ui.SelectableText("sel:" + id + "-twin", L("DUPLICATE_ID", twin.Title), x, y, Face.Regular, 13, t.Amber, w).H + 8;
                y += 6;
            }
            var picked = opened.Mods.Where(md => !bundle || add.Picked.Contains(md.Root)).ToList();
            if (add.Installing != null)
            {
                y += ui.SelectableText("sel:add-installing", L("STATUS_INSTALLING"), x, y, Face.Regular, 13, t.Text).H + 14;
                return y;
            }
            var label = L("INSTALL");
            float bw = Math.Min(w, ui.Width(label, 0, 13, Face.SemiBold));
            if (ui.Button("add-install", new Box(x, y, bw, 32), label, Ui.ButtonKind.Primary, enabled: picked.Count > 0 && !blocked && !add.Busy, size: 13, face: Face.SemiBold))
                add.Install(picked, ModsModel.GameRunning);
            return y + 32 + 18;
        }

        /// The Add panel's security analysis: GitHub uploads aren't reviewed; a file whose static
        /// ID is a Workshop mod's can be compared with onimaxxing's review of it (Compare files).
        float AddAnalysis(string id, OpenedMods opened, FoundMod mod, float x, float y, float w)
        {
            var t = g.T;
            if (opened.Repo != null || Mods.WorkshopReview(mod.GameStaticId) is not { } candidate || Mods.Reviews == false)
            {
                y += Pair(id + "-security", L("SECURITY"), L("VERDICT_NOT_REVIEWED"), x, y, w, t.Text2);
                if (opened.Repo != null) y += ui.SelectableText("sel:" + id + "-github", L("GITHUB_NOT_REVIEWED"), x, y, Face.Regular, 12, t.Muted, w).H + 8;
                return y;
            }
            var folder = Mods.Add.StagedFolder(mod)!;
            addCompare.TryGetValue(folder, out var comparison);
            string verdict = comparison is { IsCompletedSuccessfully: true, Result.Same: true } ? L("VERDICT_FINE") : L("VERDICT_NOT_REVIEWED");
            y += Pair(id + "-security", L("SECURITY"), comparison is { IsCompleted: false } ? L("COMPARING") : verdict, x, y, w, t.Text2);
            if (comparison == null)
            {
                y += ui.SelectableText("sel:" + id + "-same-id", L("SAME_ID", candidate.Title), x, y, Face.Regular, 13, t.Text2, w).H + 8;
                if (ui.Button(id + "-compare", new Box(x, y, ui.Width(L("COMPARE"), 0, 13), 32), L("COMPARE"), Ui.ButtonKind.Tonal, size: 13))
                    addCompare[folder] = AddMods.Compare(candidate.Id, folder, L("COMPARE_UNREACHABLE"));
                return y + 40;
            }
            if (!comparison.IsCompleted) { ui.Animating = true; return y; }
            var line = comparison.Result.Same ? L("SAME_FILES", candidate.Title) : L("NOT_REVIEWED_WHY", comparison.Result.Why);
            y += ui.SelectableText("sel:" + id + "-compared", line, x, y, Face.Regular, 13, t.Text2, w).H + 6;
            if (ui.Link(id + "-onimaxxing", x, y, comparison.Result.Same ? L("FULL_ANALYSIS") : L("ON_ONIMAXXING", candidate.Title), 13)) Sdl.Open(Onimaxxing.Page(candidate.Id));
            return y + 28;
        }

        // ----- System: Download through -----

        string? mirrorTyped;

        /// The System page's Download through row: a mirror's prefix for GitHub downloads,
        /// written to settings.json as it is typed. Its height.
        float MirrorRow(float x, float y, float w)
        {
            var t = g.T;
            mirrorTyped ??= m.Settings.GitHubMirror ?? "";
            float fieldW = Math.Min(300, w * 0.45f), textW = Math.Max(200, w - fieldW - 40);
            float top = y;
            y += 14;
            var (_, th) = ui.SelectableText("sel:mirror-title", L("DOWNLOAD_THROUGH"), x, y, Face.Medium, 15, t.Text, textW);
            y += th + 2;
            y += ui.SelectableText("sel:mirror-line", L("DOWNLOAD_THROUGH_LINE"), x, y, Face.Regular, 13, t.Muted, textW).H + 2;
            var typed = mirrorTyped;
            if (ui.Field("mirror", new Box(x + w - fieldW, top + 14, fieldW, 32), ref typed, L("DOWNLOAD_THROUGH_PLACEHOLDER"), out _, size: 13))
            {
                mirrorTyped = typed;
                var next = SettingsEdit.Apply(m.Settings, GameTweaks.GameTweakNames.Rows, [], [], EffectiveOptions.DefaultSandbox, sandboxFromCommandLine: true);
                next.GitHubMirror = typed.Trim().Length > 0 ? typed.Trim() : null;
                try
                {
                    next.Write(m.C.SettingsPath);
                    m.Settings = next;
                }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { Say(L("COULDNT_SAVE", e.Message)); }
            }
            ui.Mark("mirror", label: L("DOWNLOAD_THROUGH"));
            if (mirrorTyped.Trim().Length > 0 && GitHubLinks.MirrorPrefix(mirrorTyped) == null)
                y += ui.SelectableText("sel:mirror-bad", L("NOT_AN_ADDRESS"), x, y, Face.Regular, 12, t.Amber, textW).H + 2;
            y = Math.Max(y + 14, top + 64);
            g.Fill(new Box(x, y - 1, w, 1), t.Border);
            return y - top;
        }
    }
}
