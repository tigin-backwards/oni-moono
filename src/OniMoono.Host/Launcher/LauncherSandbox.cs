#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OniMoono.Host.Sandbox;

namespace OniMoono.Host.Launcher
{
    /// The Sandbox page: the level, what was refused recently and the websites and folders the
    /// player allowed (LauncherModel's sandbox part).
    internal sealed unsafe partial class LauncherWindow
    {
        string siteTyped = "";
        /// A looser level waiting on the player's yes, with what it would let run unsandboxed.
        SandboxLevel? lowerTo;
        string lowerChanges = "";

        /// The question before a looser level, over the page: what sandboxed runs changed.
        void LowerDialog()
        {
            if (lowerTo is not { } level) return;
            var name = LevelName(level);
            var text = lowerChanges.Length > 1500 ? lowerChanges[..1500] + "…" : lowerChanges;
            var yes = level == SandboxLevel.Off ? L("TURN_IT_OFF") : L("CHANGE_TO", name);
            switch (Question("lower", level == SandboxLevel.Off ? L("TURN_OFF_QUESTION") : L("CHANGE_QUESTION", name), text, yes))
            {
                case true:
                    m.ChangesSeen();
                    if (m.SetSandboxLevel(level) is { } problem) SayProblem(L("COULDNT_SAVE", problem));
                    lowerTo = null;
                    break;
                case false:
                    lowerTo = null;
                    break;
            }
        }

        /// A question over the page (the Sandbox page's lower-level question, Roll back): its
        /// heading, its text (none: no body), Cancel and the action. True when the action was
        /// pressed, false for Cancel (or `no`'s label) or Escape, null while it shows. Ids: ID-yes
        /// and ID-no.
        bool? Question(string id, string heading, string text, string yes, string? no = null)
        {
            var t = g.T;
            g.Fill(new Box(0, 0, width, height), Rgba.Hex(0x000000, t.Dark ? 0.55f : 0.35f));
            float dw = Math.Min(text.Length > 0 ? 620 : 440, width - 80);
            var (_, hh) = g.Measure(heading, Face.SemiBold, 18, dw - 48);
            var (_, th) = text.Length > 0 ? g.Measure(text, Face.Regular, 13, dw - 48) : (0f, 0f);
            float dh = text.Length > 0 ? Math.Min(height - 80, 150 + th) : Math.Min(height - 80, 22 + hh + 24 + 36 + 20);
            var d = new Box((width - dw) / 2, (height - dh) / 2, dw, dh);
            g.Frame(d, t.Border, t.Window, 12);
            ui.SelectableText("sel:" + id + "-heading", heading, d.X + 24, d.Y + 22, Face.SemiBold, 18, t.Text, d.W - 48);
            if (text.Length > 0)
            {
                // (Longer than the window has room for: it scrolls.)
                var body = new Box(d.X + 1, d.Y + 56, d.W - 2, d.H - 120);
                float scroll = ui.Scroll("question:" + id, body, th + 12);
                g.PushClip(body);
                ui.SelectableText("sel:" + id + "-changes", text, d.X + 24, d.Y + 60 - scroll, Face.Regular, 13, t.Text2, d.W - 48);
                g.PopClip();
            }
            no ??= L("CANCEL");
            float yw = ui.Width(yes, 140), nw = ui.Width(no, 90);
            if (ui.Button(id + "-yes", new Box(d.Right - 24 - yw, d.Bottom - 56, yw, 36), yes, Ui.ButtonKind.Primary)) return true;
            if (ui.Button(id + "-no", new Box(d.Right - 24 - yw - 10 - nw, d.Bottom - 56, nw, 36), no, Ui.ButtonKind.Quiet) || ui.Key(Sdl.KeyEscape) || ui.Backdrop(d, closes: false)) return false;
            return null;
        }

        string? siteProblem;

        /// The levels: the card's id (`level:NAME`), what it allows (LEVEL_…_LINE, or the sites'
        /// names). The cards show LevelName.
        static (SandboxLevel Level, string Name, string Line)[] Levels =>
        [
            (SandboxLevel.Off, "Off", L("LEVEL_OFF_LINE")),
            (SandboxLevel.Relaxed, "Relaxed", L("LEVEL_RELAXED_LINE")),
            (SandboxLevel.Standard, "Standard", "Klei, Steam, Discord, Patreon, GitHub"),
            (SandboxLevel.Strict, "Strict", "Klei, Steam"),
        ];

        /// What a refusal was, for a row: a website by its host, else what the mod tried.
        static string Tried(Refusal r) => r.Kind switch
        {
            "network" => Host(r.Target),
            "browser" => L("TRIED_OPENING", Host(r.Target)),
            "process" => L("TRIED_PROGRAM"),
            "file" => L("TRIED_FILE"),
            "folder" => L("TRIED_FOLDER"),
            "registry" => L("TRIED_REGISTRY"),
            "com" => L("TRIED_SERVICE"),
            "steam" => L("TRIED_STEAM"),
            "socket" => L("TRIED_SOCKET"),
            _ => L("TRIED_OTHER", r.Target),
        } + (r.Count > 1 ? " · " + L("TIMES", r.Count) : "");

        static string Host(string target) => Uri.TryCreate(target.Contains("://", StringComparison.Ordinal) ? target : "https://" + target, UriKind.Absolute, out var u) ? u.Host : target;

        IEnumerable<Card> SandboxCards()
        {
            if (m.SandboxLevel == SandboxLevel.Off) yield break;
            var sites = m.RecentRefusals.Where(r => r.Kind is "network" && !m.Allows(r)).ToList();
            if (sites.Count == 0) yield break;
            int hosts = sites.Select(r => Host(r.Target)).Distinct().Count();
            var who = sites.Select(r => r.Who).Distinct().ToList();
            yield return new Card(hosts == 1 ? L("CARD_SITES_ONE") : L("CARD_SITES_MANY", hosts), LauncherText.List(who, who.Count), "sandbox", false);
        }

        void SandboxPage(Box main)
        {
            var t = g.T;
            float x = main.X + 36, y = PageTop, w = Math.Min(860, main.W - 72);
            Heading("sel:sandbox-heading", x, y, L("SANDBOX"));
            y += 44;
            y += ui.SelectableText("sel:sandbox-intro", L("SANDBOX_INTRO"), x, y, Face.Regular, 14, t.Muted, w).H + 18;
            if (m.PolicyProblem != null)
            {
                y += ui.SelectableText("sel:sandbox-policy-problem", L("POLICY_PROBLEM"), x, y, Face.Regular, 14, t.Amber, w).H + 8;
                y += ui.SelectableText("sel:policy-path", m.PolicyPath, x, y, Face.Mono, 12, t.Muted, w).H + 18;
            }
            // The levels, as four cards.
            float cw = (w - 30) / 4;
            // One height for the four: the tallest line, wrapped, under each name.
            var levels = Levels;
            float cardH = 54 + levels.Max(l => g.Measure(l.Line, Face.Regular, 13, cw - 28).H);
            ui.Group("levels", AxRole.RadioGroup, new Box(x, y, w, cardH));
            for (int i = 0; i < levels.Length; i++)
            {
                var (level, name, line) = levels[i];
                var b = new Box(x + i * (cw + 10), y, cw, cardH);
                bool chosen = m.PolicyProblem == null && m.SandboxLevel == level;
                if (ui.Clicked("level:" + name, b, group: "levels", radius: 8) && !chosen)
                {
                    // A looser level after sandboxed runs changed mods: the list first.
                    var changes = m.LooserChanges(level);
                    if (changes.Length > 0) (lowerTo, lowerChanges) = (level, changes);
                    else if (m.SetSandboxLevel(level) is { } problem) SayProblem(L("COULDNT_SAVE", problem));
                }
                ui.Mark("level:" + name, AxRole.RadioButton, on: chosen, pos: i + 1, size: levels.Length);
                var look = UiRules.LookFor(true, ui.Hot == "level:" + name, ui.Held("level:" + name));
                if (chosen) g.Frame(b, t.Text, t.Selected, 8, 1.5f);
                else g.Frame(b, look == UiRules.Look.Normal ? t.Border : t.Control, look switch { UiRules.Look.Hover => t.Hover, UiRules.Look.Pressed => t.Selected, _ => t.Panel }, 8);
                g.Text(g.Fit(LevelName(level), Face.SemiBold, 16, b.W - 28), b.X + 14, b.Y + 14, Face.SemiBold, 16, t.Text);
                g.Text(line, b.X + 14, b.Y + 40, Face.Regular, 13, t.Muted, b.W - 28);
            }
            ui.EndGroup();
            y += cardH + 28;
            if (m.PolicyProblem != null) return;
            float col = (w - 24) / 2;
            RefusedColumn(new Box(x, y, col, height - y - 24));
            AllowedColumn(new Box(x + col + 24, y, col, height - y - 24));
        }

        /// The folder each folder or file refusal needs (it asks the disk: once a refusal).
        readonly Dictionary<Refusal, string?> refusalFolders = new();

        void RefusedColumn(Box b)
        {
            var t = g.T;
            ui.SelectableText("sel:sandbox-refused-heading", L("REFUSED_RECENTLY"), b.X, b.Y, Face.SemiBold, 16, t.Text);
            float y = b.Y + 34;
            var list = m.RecentRefusals;
            if (list.Count == 0)
            {
                ui.SelectableText("sel:sandbox-refused-empty", m.SandboxLevel == SandboxLevel.Off ? L("SANDBOX_DISABLED") : L("NOTHING_LAST_WEEK"), b.X, y, Face.Regular, 14, t.Muted, b.W);
                return;
            }
            var view = new Box(b.X, y, b.W + 12, b.Bottom - y);
            float scroll = ui.Scroll("refused", view, list.Count * 60);
            g.PushClip(view);
            float ry = y - scroll;
            for (int i = 0; i < list.Count; i++, ry += 60)
            {
                var r = list[i];
                var row = new Box(b.X, ry, b.W, 52);
                g.Frame(row, t.Border, t.Panel, 8);
                bool website = r.Kind is "network" or "browser";
                // A folder or file: the folder it needs, shared to read.
                string? folder = null;
                if (!website && !refusalFolders.TryGetValue(r, out folder)) refusalFolders[r] = folder = LauncherModel.FolderOf(r);
                bool allowable = website || folder != null;
                bool allowed = website ? m.Allows(r) : folder != null && m.Shares(folder);
                float allowW = ui.Width(L("ALLOW"), 72), textW = row.W - 28 - (allowable ? allowW + 18 : 0);
                ui.CutText("sel:sandbox-refused-who:" + i, RichText.Parse(r.Who), textW, row.X + 14, row.Y + 8, Face.Medium, 14, t.Text);
                ui.CutText("sel:sandbox-refused-what:" + i, Tried(r), textW, row.X + 14, row.Y + 28, Face.Regular, 13, t.Muted);
                if (!allowable) continue;
                if (allowed) ui.SelectableText("sel:sandbox-refused-allowed:" + i, L("ALLOWED"), row.Right - 14 - g.Measure(L("ALLOWED"), Face.Regular, 13).W, row.Y + 18, Face.Regular, 13, t.Muted);
                else
                {
                    bool allow = ui.Button("allow:" + i, new Box(row.Right - 12 - allowW, row.Y + 11, allowW, 30), L("ALLOW"));
                    // What it allows: the row says only "a file" or "a folder".
                    var what = folder ?? Host(r.Target);
                    ui.Mark("allow:" + i, description: what);
                    if (ui.Pointed("allow:" + i)) Tip("allow:" + i, what);
                    if (allow && (folder != null ? m.AllowFolder(folder) : m.Allow(Host(r.Target), open: r.Kind == "browser")) is { } problem)
                        SayProblem(L("COULDNT_SAVE", problem));
                }
            }
            g.PopClip();
        }

        float allowedHeight;

        /// The allowed websites, then the allowed folders, scrolled together.
        void AllowedColumn(Box b)
        {
            var view = new Box(b.X, b.Y, b.W + 12, b.Bottom - b.Y);
            float scroll = ui.Scroll("allowed", view, allowedHeight);
            g.PushClip(view);
            float y = b.Y - scroll;
            y = AllowedSites(b with { Y = y }) + 24;
            y = AllowedFolders(b with { Y = y });
            g.PopClip();
            float height = y + scroll - b.Y;
            // Its height changed (a row added or removed): drawn again with the new one.
            if (Math.Abs(height - allowedHeight) > 0.5f) (allowedHeight, ui.Animating) = (height, true);
        }

        /// The allowed websites from b.Y; where they end.
        float AllowedSites(Box b)
        {
            var t = g.T;
            ui.SelectableText("sel:sandbox-allowed-heading", L("ALLOWED_URLS"), b.X, b.Y, Face.SemiBold, 16, t.Text);
            float y = b.Y + 34;
            float addW = ui.Width(L("ADD"), 72);
            var field = new Box(b.X, y, b.W - addW - 10, 36);
            bool add = ui.Button("add-site", new Box(b.Right - addW, y, addW, 36), L("ADD"));
            if (ui.Field("site", field, ref siteTyped, L("SITE_PLACEHOLDER"), out bool submitted)) siteProblem = null;
            if (add || submitted)
            {
                siteProblem = m.Allow(siteTyped);
                if (siteProblem == null) siteTyped = "";
            }
            y += 44;
            if (siteProblem != null) y += ui.SelectableText("sel:sandbox-site-problem", siteProblem, b.X, y, Face.Regular, 13, t.Amber, b.W).H + 8;
            var sites = m.Allowed.ToList();
            if (sites.Count == 0) return y + 4 + ui.SelectableText("sel:sandbox-allowed-empty", L("NONE_YET"), b.X, y + 4, Face.Regular, 14, t.Muted).H;
            foreach (var site in sites)
            {
                var row = new Box(b.X, y, b.W, 40);
                g.Fill(new Box(row.X, row.Bottom - 1, row.W, 1), t.Border);
                float removeW = ui.Width(L("REMOVE"), 80, 13);
                ui.CutText("sel:site:" + site, site, row.W - removeW - 20, row.X, row.Y + 11, Face.Regular, 14, t.Text2);
                if (ui.Button("remove:" + site, new Box(row.Right - removeW, row.Y + 5, removeW, 30), L("REMOVE"), Ui.ButtonKind.Quiet, size: 13) && m.Remove(site) is { } problem)
                    SayProblem(L("COULDNT_SAVE", problem));
                y += 42;
            }
            return y;
        }

        string folderTyped = "";
        string? folderProblem;
        /// The folder picker's answer, from its callback (any thread): the folder, or why it
        /// couldn't open ("" when canceled).
        static string? picked, pickProblem;
        static readonly object pickLock = new();
        static bool picking;
        /// The program check of the folders shared to write (LauncherModel.FirstProgramIn), by path.
        readonly Dictionary<string, Task<string?>> programChecks = new();

        /// The allowed folders from b.Y: each with its access (Read, Read and write) and Remove;
        /// Add adds the typed path, or opens the folder picker when none is typed. Where they end.
        float AllowedFolders(Box b)
        {
            var t = g.T;
            TakePicked();
            ui.SelectableText("sel:sandbox-folders-heading", L("ALLOWED_FOLDERS"), b.X, b.Y, Face.SemiBold, 16, t.Text);
            float y = b.Y + 34;
            float addW = ui.Width(L("ADD"), 72);
            var field = new Box(b.X, y, b.W - addW - 10, 36);
            bool add = ui.Button("add-folder", new Box(b.Right - addW, y, addW, 36), L("ADD"));
            if (ui.Field("folder", field, ref folderTyped, L("FOLDER_PLACEHOLDER"), out bool submitted)) folderProblem = null;
            if (add || submitted)
            {
                if (folderTyped.Trim().Length == 0) folderProblem = add ? Pick() : null;
                else
                {
                    folderProblem = m.AllowFolder(folderTyped);
                    if (folderProblem == null) folderTyped = "";
                }
            }
            y += 44;
            if (folderProblem != null) y += ui.SelectableText("sel:sandbox-folder-problem", folderProblem, b.X, y, Face.Regular, 13, t.Amber, b.W).H + 8;
            // A broad folder typed: said before it is added, as on its row after.
            else if (TypedWarning() is { } hint) y += ui.SelectableText("sel:sandbox-folder-typed-warning", hint, b.X, y, Face.Regular, 13, t.Amber, b.W).H + 8;
            var folders = m.Policy.Folders.ToList();
            if (folders.Count == 0) return y + 4 + ui.SelectableText("sel:sandbox-folders-empty", L("NONE_YET"), b.X, y + 4, Face.Regular, 14, t.Muted).H;
            string[] access = [L("READ"), L("READ_WRITE")];
            float removeW = ui.Width(L("REMOVE"), 80, 13);
            float segW = Math.Min(b.W - removeW - 10, access.Sum(a => g.Measure(a, Face.Medium, 13).W + 22) + 6);
            foreach (var folder in folders)
            {
                ui.CutText("sel:folder:" + folder.Path, FitEnd(folder.Path, b.W), folder.Path, b.X, y + 8, Face.Regular, 14, t.Text2);
                y += 32;
                int index = folder.Write ? 1 : 0;
                if (ui.Segments("access:" + folder.Path, new Box(b.X, y, segW, 30), access, ref index))
                {
                    // Checked again for programs each time it is shared to write.
                    programChecks.Remove(folder.Path);
                    if (m.SetFolderAccess(folder.Path, index == 1) is { } problem) SayProblem(L("COULDNT_SAVE", problem));
                }
                ui.Mark("access:" + folder.Path, label: folder.Path);
                if (ui.Button("remove-folder:" + folder.Path, new Box(b.Right - removeW, y, removeW, 30), L("REMOVE"), Ui.ButtonKind.Quiet, size: 13) && m.RemoveFolder(folder.Path) is { } removeProblem)
                    SayProblem(L("COULDNT_SAVE", removeProblem));
                y += 36;
                if (!FolderExists(folder.Path))
                    y += ui.SelectableText("sel:folder-missing:" + folder.Path, L("FOLDER_MISSING"), b.X, y, Face.Regular, 13, t.Amber, b.W).H + 6;
                if (Warning(folder.Path) is { } warning)
                    y += ui.SelectableText("sel:folder-warning:" + folder.Path, warning, b.X, y, Face.Regular, 13, t.Amber, b.W).H + 6;
                // Read and write on a folder that holds a program: the sandbox shares it to read.
                if (index == 1 && ProgramIn(folder.Path) != null)
                    y += ui.SelectableText("sel:folder-program:" + folder.Path, L("HOLDS_PROGRAM"), b.X, y, Face.Regular, 13, t.Amber, b.W).H + 6;
                y += 4;
                g.Fill(new Box(b.X, y - 1, b.W, 1), t.Border);
                y += 2;
            }
            return y;
        }

        readonly Dictionary<(string, int), string> fitEnds = new();

        /// A path cut at its start to fit `width` ("…/games/saves"): its end tells folders apart.
        string FitEnd(string path, float width)
        {
            var key = (path, (int)width);
            if (fitEnds.TryGetValue(key, out var fit)) return fit;
            if (g.Measure(path, Face.Regular, 14).W <= width) return fitEnds[key] = path;
            int lo = 0, hi = path.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (g.Measure("…" + path[^mid..], Face.Regular, 14).W <= width) lo = mid;
                else hi = mid - 1;
            }
            return fitEnds[key] = "…" + path[^lo..];
        }

        readonly Dictionary<string, string?> warnings = new();
        (string Typed, string? Warning) typedWarning = ("", null);

        string? Warning(string path)
        {
            if (!warnings.TryGetValue(path, out var w)) warnings[path] = w = LauncherModel.BreadthWarning(path);
            return w;
        }

        /// The typed folder's warning, when it is a full path (checked as typed: no disk).
        string? TypedWarning()
        {
            if (typedWarning.Typed != folderTyped)
            {
                var path = SandboxData.FolderEntry(folderTyped, OperatingSystem.IsWindows(), _ => true, out _);
                typedWarning = (folderTyped, path != null ? LauncherModel.BreadthWarning(path) : null);
            }
            return typedWarning.Warning;
        }

        /// Whether an allowed folder exists, asked again every 2 s at most.
        readonly Dictionary<string, (bool Exists, long At)> folderExists = new();

        bool FolderExists(string path)
        {
            long now = Environment.TickCount64;
            if (!folderExists.TryGetValue(path, out var e) || now - e.At > 2000) folderExists[path] = e = (System.IO.Directory.Exists(path), now);
            return e.Exists;
        }

        /// The program a folder shared to write holds (null: none, or not checked yet: the check
        /// runs off this thread and draws the page again when it ends).
        string? ProgramIn(string path)
        {
            if (!programChecks.TryGetValue(path, out var check))
                programChecks[path] = check = Task.Run(() => LauncherModel.FirstProgramIn(path)).ContinueWith(c => { Wake(); return c.Result; }, TaskScheduler.Default);
            return check.IsCompletedSuccessfully ? check.Result : null;
        }

        /// Opens the system's folder picker (its answer comes to TakePicked); why it can't, or null.
        string? Pick()
        {
            lock (pickLock)
            {
                if (picking) return null;
                picking = true;
            }
            bool shown = Sdl.PickFolder(window, (folder, problem) =>
            {
                lock (pickLock) (picked, pickProblem, picking) = (folder, problem, false);
                Wake();
            });
            if (shown) return null;
            lock (pickLock) picking = false;
            return L("NO_FOLDER_PICKER", "SDL has no folder picker");
        }

        /// The picker's answer: the folder added (to read), or why the picker couldn't open.
        void TakePicked()
        {
            string? folder, problem;
            lock (pickLock)
            {
                (folder, problem) = (picked, pickProblem);
                (picked, pickProblem) = (null, null);
            }
            if (problem != null) folderProblem = L("NO_FOLDER_PICKER", problem);
            else if (folder != null) folderProblem = m.AllowFolder(folder);
        }
    }
}
