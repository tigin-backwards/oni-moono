#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace OniMoono.Host.Launcher
{
    /// A mod's settings (docs/LAUNCHER.md, "Mod settings"): the mod panel's Settings button, shown
    /// for a mod whose PLib form the launcher can read (ModSettings), and its dialog. Changes are
    /// written when Save is pressed.
    internal sealed unsafe partial class LauncherWindow
    {
        /// Every mod's forms, by its key: read in the background, all of them once the Mods page shows
        /// a list (about a second for 120 mods), so that a mod's panel has its Settings button from its
        /// first frame. Read again with the list, the language and the game's build; the forms from
        /// before (`oldForms`) show until then.
        Dictionary<string, Lazy<List<ModForm>>> modForms = [], oldForms = [];
        (List<ModRow>? Rows, string Code, long Build) formsOf;

        /// The dialog's state: the mod, its files, each option's value as read and as set here (no
        /// entry: not known), and what is typed in the number fields.
        sealed class SettingsEditing
        {
            public required ModRow Row;
            public required List<ModForm> Forms;
            public readonly Dictionary<ModOption, object?> Read = new(), Now = new();
            public readonly Dictionary<ModOption, string> Typed = new();
            public string Search = "";
            public float Height;
            /// The choice whose menu is open, its button's box and the menu's own first frames.
            public ModOption? Open;
            public Box At;
            public bool Opening;
            public string? FocusBack;

            public bool Changed(ModOption o) => Now.TryGetValue(o, out var now) && !(Read.TryGetValue(o, out var read) && Equals(read, now));
        }

        SettingsEditing? modSettings;

        string ModsFolder => Path.Combine(Mods.GameSettings, "mods");

        /// Whether the game has a DLC's content (as ModsFile.ActiveDlc tells Spaced Out).
        bool HasDlc(string id) => id == "EXPANSION1_ID" ? Mods.Dlc == id
            : Directory.Exists(Path.Combine(m.C.DataDir, "StreamingAssets", "dlc", id.Replace("_ID", "", StringComparison.Ordinal).ToLowerInvariant()));

        /// The mod's forms once they are read; none for a mod without PLib settings.
        List<ModForm> FormsOf(ModRow row)
        {
            var now = (Mods.Rows, LauncherText.Code, (long)(m.GameBuild ?? uint.MaxValue));
            if (formsOf != now) ReadForms(now);
            if (!modForms.TryGetValue(row.Entry.Key, out var forms)) return [];
            if (forms.IsValueCreated) return forms.Value;
            // This one before the others (a Lazy is read once, whoever asks first).
            if (formsAsked != forms) { formsAsked = forms; Task.Run(() => forms.Value); }
            ui.Animating = true;
            return oldForms.TryGetValue(row.Entry.Key, out var old) && old.IsValueCreated ? old.Value : [];
        }

        /// Whether it is known if the mod has a Settings button (its forms read, or those from before).
        bool FormsKnown(ModRow row)
        {
            FormsOf(row);
            return !modForms.TryGetValue(row.Entry.Key, out var forms) || forms.IsValueCreated || oldForms.TryGetValue(row.Entry.Key, out var old) && old.IsValueCreated;
        }

        Lazy<List<ModForm>>? formsAsked;

        void ReadForms((List<ModRow> Rows, string Code, long Build) now)
        {
            foreach (var (key, forms) in modForms)
                if (forms.IsValueCreated) oldForms[key] = forms;
            formsOf = now;
            var (mods, managed, log) = (ModsFolder, Path.Combine(m.C.DataDir, "Managed"), m.C.Log);
            var dlc = new[] { "EXPANSION1_ID", "DLC2_ID", "DLC3_ID", "DLC4_ID", "DLC5_ID" }.Where(HasDlc).ToHashSet(StringComparer.Ordinal);
            modForms = [];
            foreach (var row in now.Rows)
            {
                if (row.Folder is not { } folder || row.Pending) continue;
                var name = row.Name;
                modForms[row.Entry.Key] = new(() =>
                {
                    LauncherTrace.Slow();
                    try
                    {
                        // The version of the mod the game loads.
                        var dir = Install.ArchiveChoice.MostSuitable(folder, now.Build, dlc)?.Dir ?? folder;
                        return Directory.Exists(dir) ? ModSettingsReader.Read(dir, mods, managed, now.Code, dlc.Contains) : [];
                    }
                    catch (Exception e)
                    {
                        // (A DLL that Cecil can't read: the mod has no Settings here.)
                        log($"launcher: {name}: its settings couldn't be read: {e.GetType().Name}: {e.Message}");
                        return [];
                    }
                });
            }
            var mine = modForms;
            Task.Run(() =>
            {
                foreach (var forms in mine.Values)
                {
                    if (modForms != mine) return;  // (read again meanwhile: the new ones count)
                    _ = forms.Value;
                }
            });
        }

        void OpenModSettings(ModRow row, List<ModForm> forms)
        {
            var editing = new SettingsEditing { Row = row, Forms = forms };
            foreach (var form in forms)
            {
                if (ModSettingsFile.Read(form.File, ModsFolder, out var problem) is not { } file)
                {
                    m.C.Log($"launcher: {row.Name}: {form.File}: {problem}");
                    Say(L("SETTINGS_UNREADABLE", problem ?? ""));
                    return;
                }
                foreach (var o in form.Options)
                    if (file.Get(o) is (true, var value)) editing.Read[o] = editing.Now[o] = value;
            }
            ui.ResetScroll("mod-settings");
            modSettings = editing;
        }

        /// Writes what was changed, each form its file; the dialog stays open when one can't be.
        void SaveModSettings(SettingsEditing s)
        {
            if (ModsModel.GameRunning()) { Say(L("SETTINGS_GAME_RUNNING")); return; }
            foreach (var form in s.Forms)
            {
                var changes = form.Options.Where(s.Changed).Select(o => (o, s.Now[o])).ToList();
                if (changes.Count == 0) continue;
                if (ModSettingsFile.Save(form, ModsFolder, changes) is { } problem)
                {
                    m.C.Log($"launcher: {s.Row.Name}: could not write {form.File}: {problem}");
                    Say(L("COULDNT_SAVE", problem));
                    return;
                }
                foreach (var (o, value) in changes) s.Read[o] = value;
                m.C.Log($"launcher: {s.Row.Name}: saved {form.File}: {string.Join(", ", changes.Select(c => c.o.Id))}");
            }
            modSettings = null;
            Say(L("SETTINGS_SAVED"));
        }

        const float SettingsControlW = 264;

        void ModSettingsDialog()
        {
            if (modSettings is not { } s) return;
            var t = g.T;
            // (Escape leaves a field or closes a menu first.)
            bool escape = ui.Key(Sdl.KeyEscape) && !ui.Editing && s.Open == null;
            g.Fill(new Box(0, 0, width, height), Rgba.Hex(0x000000, t.Dark ? 0.55f : 0.35f));
            float dw = Math.Min(820, width - 80), dh = Math.Min(720, height - 64);
            var d = new Box(Math.Max(40, (width - dw) / 2 + SidebarWidth / 2 - 40), (height - dh) / 2, dw, dh);
            if (d.Right > width - 24) d = d with { X = width - 24 - dw };
            g.Frame(d, t.Border, t.Window, 12);
            float x = d.X + 24, w = d.W - 48, y = d.Y + 22;
            int count = s.Forms.Sum(f => f.Options.Count);
            bool search = count > 12;
            float searchW = search ? 220 : 0;
            ui.SelectableText("sel:mod-settings-heading", g.Fit(L("MOD_SETTINGS_TITLE", s.Row.Name), Face.SemiBold, 20, w - searchW - 16), x, y, Face.SemiBold, 20, t.Text);
            if (search && ui.Field("ms:search", new Box(d.Right - 24 - searchW, y - 4, searchW, 34), ref s.Search, L("SEARCH_SETTINGS"), out _, size: 13, search: true)) ui.ResetScroll("mod-settings");
            y += 46;
            g.Fill(new Box(d.X + 1, y, d.W - 2, 1), t.Border);
            float footer = d.Bottom - 64;
            var view = new Box(d.X + 1, y + 1, d.W - 2, footer - y - 1);
            // The open menu covers the rows under it: they don't take its clicks.
            if (s.Open != null) ui.Popup = ChoiceMenuBox(s, view);
            float scroll = ui.Scroll("mod-settings", view, s.Height);
            g.PushClip(view);
            float top = view.Y + 6 - scroll, ry = top;
            string? section = null;
            var find = s.Search.Trim();
            bool any = false;
            foreach (var form in s.Forms)
            {
                foreach (var o in form.Options)
                {
                    // (A number that can't be saved stays in sight.)
                    if (find.Length > 0 && !(s.Typed.TryGetValue(o, out var typed) && Parsed(o, typed, out _) != null) && !RichText.Strip(o.Title).Contains(find, StringComparison.CurrentCultureIgnoreCase) && !o.Tooltip.Contains(find, StringComparison.CurrentCultureIgnoreCase)
                        && !RichText.Strip(o.Category).Contains(find, StringComparison.CurrentCultureIgnoreCase)) continue;
                    if (o.Category != section)
                    {
                        section = o.Category;
                        if (section.Length > 0)
                        {
                            ry += any ? 18 : 10;
                            ry += ui.SelectableText($"sel:ms-category:{section}", section, x, ry, Face.SemiBold, 15, t.Text, w, rich: true).H + 4;
                        }
                    }
                    any = true;
                    ry += SettingRow(s, o, x, ry, w - 8, view);
                }
            }
            if (!any) ry += ui.SelectableText("sel:ms-none", L("SETTINGS_NO_MATCH"), x, ry + 12, Face.Regular, 14, t.Muted).H + 24;
            else if (find.Length == 0 && s.Forms.Any(f => f.InGameOnly > 0 || f.MoreInGame))
                ry += ui.SelectableText("sel:ms-in-game", L("SETTINGS_MORE_IN_GAME"), x, ry + 14, Face.Regular, 13, t.Muted, w).H + 28;
            s.Height = ry - top + 14;
            g.PopClip();
            g.Fill(new Box(d.X + 1, footer, d.W - 2, 1), t.Border);
            // Reset at the left; Cancel and Save, the primary, at the right.
            float by = footer + 14;
            var all = s.Forms.SelectMany(f => f.Options).ToList();
            bool off = all.Any(o => o.DefaultKnown && !(s.Now.TryGetValue(o, out var now) && Equals(now, o.Default)));
            if (ui.Button("ms:reset", new Box(x, by, ui.Width(L("RESET_TO_DEFAULTS"), 130), 36), L("RESET_TO_DEFAULTS"), Ui.ButtonKind.Quiet, enabled: off))
                foreach (var o in all.Where(o => o.DefaultKnown))
                {
                    s.Now[o] = o.Default;
                    s.Typed.Remove(o);
                }
            bool valid = s.Typed.All(p => Parsed(p.Key, p.Value, out _) == null), changed = all.Any(s.Changed);
            float sw = ui.Width(L("SAVE"), 96), cw = ui.Width(L("CANCEL"), 90);
            var save = new Box(d.Right - 24 - sw, by, sw, 36);
            bool pressed = ui.Button("ms:save", save, L("SAVE"), Ui.ButtonKind.Primary, enabled: changed && valid);
            bool cancel = ui.Button("ms:cancel", new Box(save.X - 10 - cw, by, cw, 36), L("CANCEL"), Ui.ButtonKind.Quiet) || escape;
            if (s.Open != null)
            {
                ui.InPopup = true;
                ChoiceMenu(s, view);
                ui.InPopup = false;
            }
            if (s.FocusBack is { } back) { ui.FocusTo(back); s.FocusBack = null; }
            if (pressed) SaveModSettings(s);
            else if (cancel) modSettings = null;
        }

        /// One option: its title and what it does at the left, its control at the right; its height.
        float SettingRow(SettingsEditing s, ModOption o, float x, float y, float w, Box view)
        {
            var t = g.T;
            string id = "ms:" + o.Id;
            bool known = s.Now.TryGetValue(o, out var value);
            float controlW = o.Kind == ModOptionKind.Switch && known ? 36 : SettingsControlW, textW = w - SettingsControlW - 24;
            var title = RichText.Parse(o.Title);
            float titleH = g.Measure(title.Plain, Face.Medium, 14, textW).H;
            var tip = o.Tooltip.Length > 0 ? RichText.Parse(o.Tooltip.ReplaceLineEndings("\n").Trim()) : null;
            float tipH = tip != null ? g.Measure(tip.Plain, Face.Regular, 13, textW).H + 3 : 0;
            string? wrong = s.Typed.TryGetValue(o, out var typed) ? Parsed(o, typed, out _) : null;
            float h = Math.Max(12 + titleH + tipH + 12, wrong != null ? 70 : 54);
            float right = x + w;
            // Far from the view: a stop for the keyboard only, which brings it into the view.
            if (y > view.Bottom + 200 || y + h < view.Y - 200)
            {
                ui.Focusable(o.Kind switch { ModOptionKind.Choice when Segmented(o) => $"{id}/0", ModOptionKind.Switch when !known => $"{id}/0", _ => id }, new Box(right - controlW, y + 11, controlW, 32),
                    field: o.Kind is ModOptionKind.Integer or ModOptionKind.Number or ModOptionKind.Text);
                return h;
            }
            g.Fill(new Box(x, y + h - 1, w, 1), t.Border);
            ui.SelectableText("sel:ms-title:" + o.Id, title, x, y + 12, Face.Medium, 14, t.Text, textW);
            if (tip != null) ui.SelectableText("sel:ms-tip:" + o.Id, tip, x, y + 12 + titleH + 3, Face.Regular, 13, t.Muted, textW);
            float cy = y + 11;
            switch (o.Kind)
            {
                case ModOptionKind.Switch when known:
                {
                    bool on = value is true;
                    if (ui.Switch(id, right - 36, cy + 4, ref on)) s.Now[o] = on;
                    break;
                }
                case ModOptionKind.Switch:
                {
                    int at = -1;
                    string[] labels = [L("OFF"), L("ON")];
                    float sw = labels.Sum(l => g.Measure(l, Face.Medium, 13).W + 22) + 6;
                    if (ui.Segments(id, new Box(right - sw, cy, sw, 32), labels, ref at)) s.Now[o] = at == 1;
                    SetByMod(right - sw, cy);
                    break;
                }
                case ModOptionKind.Choice when Segmented(o):
                {
                    var labels = o.Choices.Select(c => RichText.Strip(c.Text)).ToArray();
                    int at = known ? o.Choices.FindIndex(c => c.Value == value as long?) : -1;
                    float sw = labels.Sum(l => g.Measure(l, Face.Medium, 13).W + 22) + 6;
                    if (ui.Segments(id, new Box(right - sw, cy, sw, 32), labels, ref at)) s.Now[o] = o.Choices[at].Value;
                    if (!known) SetByMod(right - sw, cy);
                    break;
                }
                case ModOptionKind.Choice: ChoiceButton(s, o, id, new Box(right - SettingsControlW, cy, SettingsControlW, 32), known ? value as long? : null); break;
                case ModOptionKind.Text:
                {
                    var text = known ? value as string ?? "" : "";
                    if (ui.Field(id, new Box(right - SettingsControlW, cy, SettingsControlW, 32), ref text, known ? "" : L("SET_BY_MOD"), out _, size: 13)) s.Now[o] = text;
                    break;
                }
                default: NumberControl(s, o, id, right, cy, known ? value as double? : null, wrong); break;
            }
            ui.Mark(id, label: title.Plain, description: wrong ?? tip?.Plain);
            return h;
        }

        /// "Mod default" at the left of buttons with none chosen: the mod works that default out as it runs.
        void SetByMod(float right, float y)
        {
            var text = L("SET_BY_MOD");
            g.Text(text, right - 10 - g.Measure(text, Face.Regular, 13).W, y + (32 - g.LineHeight(Face.Regular, 13)) / 2, Face.Regular, 13, g.T.Muted);
        }

        /// Few and short enough for buttons side by side; else a menu.
        bool Segmented(ModOption o) => o.Choices.Count is > 1 and <= 4 && o.Choices.Sum(c => g.Measure(RichText.Strip(c.Text), Face.Medium, 13).W + 22) + 6 <= SettingsControlW;

        /// A number: a field, and a slider beside it for one with a range.
        void NumberControl(SettingsEditing s, ModOption o, string id, float right, float y, double? value, string? wrong)
        {
            var t = g.T;
            const float fieldW = 92;
            var field = new Box(right - fieldW, y, fieldW, 32);
            if (o is { Min: { } min, Max: { } max })
            {
                double at = Math.Clamp(((value ?? min) - min) / (max - min), 0, 1);
                if (ui.Slider(id + "#slider", new Box(right - SettingsControlW, y, SettingsControlW - fieldW - 14, 32), ref at))
                {
                    s.Now[o] = Snapped(o, min + at * (max - min));
                    s.Typed.Remove(o);
                }
            }
            var text = s.Typed.TryGetValue(o, out var typed) ? typed : value is { } n ? Written(n) : "";
            if (ui.Field(id, field, ref text, value == null && !o.Nullable ? L("SET_BY_MOD") : "", out _, size: 13))
            {
                s.Typed[o] = text;
                if (text.Trim().Length == 0 && !o.Nullable && !s.Read.ContainsKey(o)) { s.Typed.Remove(o); s.Now.Remove(o); }
                else if (Parsed(o, text, out var parsed) == null) s.Now[o] = parsed;
            }
            // (What was typed is written as the number once the field is left.)
            else if (ui.Focus != id && wrong == null) s.Typed.Remove(o);
            if (wrong == null) return;
            var (ww, _) = g.Measure(wrong, Face.Regular, 12);
            ui.SelectableText("sel:ms-wrong:" + o.Id, wrong, right - ww, y + 37, Face.Regular, 12, t.Amber);
        }

        /// A number as typed: null and its value, or what is wrong with it.
        static string? Parsed(ModOption o, string text, out object? value)
        {
            value = null;
            text = text.Trim();
            if (text.Length == 0 && o.Nullable) return null;
            // (A decimal comma, as many keyboards' number pads type it.)
            if (!text.Contains('.')) text = text.Replace(',', '.');
            if (!double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) || Math.Abs(n) > float.MaxValue
                || o.Kind == ModOptionKind.Integer && (n != Math.Floor(n) || n is < int.MinValue or > int.MaxValue)) return o.Kind == ModOptionKind.Integer ? L("NOT_WHOLE_NUMBER") : L("NOT_A_NUMBER");
            if (n < o.Min || n > o.Max) return L("NUMBER_RANGE", Written(o.Min!.Value), Written(o.Max!.Value));
            value = n;
            return null;
        }

        static string Written(double n) => n.ToString("0.######", CultureInfo.InvariantCulture);

        /// A slider's value: whole for a whole number, else rounded to about a hundredth of the range.
        static double Snapped(ModOption o, double n)
        {
            double step = o.Kind == ModOptionKind.Integer ? 1 : Math.Pow(10, Math.Floor(Math.Log10((o.Max!.Value - o.Min!.Value) / 100)));
            return Math.Clamp(Math.Round(Math.Round(n / step) * step, 6), o.Min!.Value, o.Max!.Value);
        }

        void ChoiceButton(SettingsEditing s, ModOption o, string id, Box b, long? value)
        {
            var t = g.T;
            bool open = s.Open == o;
            if (ui.Clicked(id, b))
            {
                (s.Open, s.Opening) = open ? (null, false) : (o, true);
                ui.ResetScroll("ms-menu");
            }
            if (open) s.At = b;
            else if (s.Open == o) s.At = b;
            var look = UiRules.LookFor(true, ui.Hot == id, ui.Held(id));
            g.Frame(b, look == UiRules.Look.Normal && !open ? t.Control : t.Text2, look == UiRules.Look.Pressed || open ? t.Selected : look == UiRules.Look.Hover ? t.Hover : t.Field, 7);
            var chosen = o.Choices.FirstOrDefault(c => c.Value == value).Text;
            var text = g.Fit(chosen != null ? RichText.Strip(chosen) : L("SET_BY_MOD"), Face.Regular, 13, b.W - 40);
            ui.Quiet(true);
            g.Text(text, b.X + 10, b.Y + (b.H - g.LineHeight(Face.Regular, 13)) / 2, Face.Regular, 13, chosen != null ? t.Text : t.Muted);
            ui.Quiet(false);
            float cx = b.Right - 16, cy = b.Y + b.H / 2;
            Span<(float, float)> caret = [(cx - 4, cy - 2), (cx, cy + 2), (cx + 4, cy - 2)];
            g.Stroke(caret, 1.4f, t.Text2);
            ui.Mark(id, expanded: open);
        }

        const float ChoiceItemH = 32;

        /// Under the choice's button, or over it where there is more room.
        Box ChoiceMenuBox(SettingsEditing s, Box view)
        {
            float under = view.Bottom - s.At.Bottom - 8, over = s.At.Y - view.Y - 8, full = s.Open!.Choices.Count * ChoiceItemH + 8;
            bool up = under < Math.Min(full, 200) && over > under;
            float h = Math.Min(full, Math.Clamp(up ? over : under, 80, 330));
            return new Box(s.At.X, up ? s.At.Y - 4 - h : s.At.Bottom + 4, s.At.W, h);
        }

        void ChoiceMenu(SettingsEditing s, Box view)
        {
            var t = g.T;
            var o = s.Open!;
            var menu = ChoiceMenuBox(s, view);
            string id = "ms:" + o.Id;
            long? value = s.Now.TryGetValue(o, out var now) ? now as long? : null;
            g.Fill(menu.Inset(-1), t.Control.With(0.5f), 9);
            g.Fill(menu, t.Window, 8);
            var inner = menu.Inset(0, 4);
            float content = o.Choices.Count * ChoiceItemH, scroll = ui.Scroll("ms-menu", inner, content);
            float itemW = menu.W - 8 - (content > inner.H ? 10 : 0);
            g.PushClip(inner);
            ui.Group("ms-menu", AxRole.Menu, menu, RichText.Strip(o.Title));
            bool close = false;
            for (int i = 0; i < o.Choices.Count; i++)
            {
                var item = new Box(menu.X + 4, inner.Y + i * ChoiceItemH - scroll, itemW, ChoiceItemH);
                string itemId = $"{id}#{i}";
                if (ui.Clicked(itemId, item, group: "ms-menu", radius: 6))
                {
                    s.Now[o] = o.Choices[i].Value;
                    close = true;
                }
                bool current = o.Choices[i].Value == value;
                ui.Mark(itemId, AxRole.MenuItemRadio, label: RichText.Strip(o.Choices[i].Text), on: current, pos: i + 1, size: o.Choices.Count);
                if (item.Bottom < inner.Y || item.Y > inner.Bottom) continue;
                var look = UiRules.LookFor(true, ui.Hot == itemId, ui.Held(itemId));
                if (look != UiRules.Look.Normal || current) g.Fill(item, look == UiRules.Look.Pressed || current ? t.Selected : t.Hover, 6);
                ui.Quiet(true);
                g.Text(g.Fit(RichText.Strip(o.Choices[i].Text), Face.Regular, 13, itemW - 20), item.X + 8, item.Y + (ChoiceItemH - g.LineHeight(Face.Regular, 13)) / 2, current ? Face.SemiBold : Face.Regular, 13, t.Text);
                ui.Quiet(false);
            }
            ui.EndGroup();
            g.PopClip();
            // As it opens, the keyboard's focus on the current choice (its item drawn the frame
            // before), which also brings it into the menu's view.
            if (s.Opening)
            {
                var first = $"{id}#{Math.Max(0, o.Choices.FindIndex(c => c.Value == value))}";
                bool keyboard = ui.KeyboardUsed;
                ui.FocusTo(first);
                ui.KeyboardUsed = keyboard;
                if (ui.KeyFocus == first) s.Opening = false;
                ui.Animating = true;
            }
            // A choice, a press or the wheel outside it, or Escape closes it.
            bool outside = !menu.Contains(ui.MouseX, ui.MouseY) && !s.At.Contains(ui.MouseX, ui.MouseY) && (ui.Pressed || ui.Wheel != 0);
            if (!close && !outside && !ui.Key(Sdl.KeyEscape)) return;
            s.Open = null;
            if (!outside) s.FocusBack = id;
        }
    }
}
