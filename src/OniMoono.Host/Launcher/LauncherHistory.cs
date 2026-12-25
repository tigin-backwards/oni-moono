#nullable enable

namespace OniMoono.Host.Launcher
{
    /// Back and Forward (docs/LAUNCHER.md, "Back and forward"): the mouse's side buttons, Alt with
    /// the arrows (Cmd+[ and Cmd+] on macOS) and a keyboard's own keys.
    internal sealed unsafe partial class LauncherWindow
    {
        readonly PageHistory history = new();
        /// Asked for since the last frame: -1 back, 1 forward.
        int historyStep;

        /// The key's step in the history, or 0. (Alt with the arrows in a text field is the field's.)
        int HistoryKey(uint key, ushort mod)
        {
            if (key is Sdl.KeyBack or Sdl.KeyForward) return key == Sdl.KeyBack ? -1 : 1;
            bool shift = (mod & Sdl.ModShift) != 0, ctrl = (mod & Sdl.ModCtrl) != 0, alt = (mod & Sdl.ModAlt) != 0, gui = (mod & Sdl.ModGui) != 0;
            if (System.OperatingSystem.IsMacOS())
                return gui && !shift && !ctrl && !alt ? key switch { Sdl.KeyLeftBracket => -1, Sdl.KeyRightBracket => 1, _ => 0 } : 0;
            return alt && !shift && !ctrl && !gui && !ui.Editing ? key switch { Sdl.KeyLeft => -1, Sdl.KeyRight => 1, _ => 0 } : 0;
        }

        /// The frame's start: the step asked for. Back closes an open menu or dialog first, but
        /// for one with work in it (a mod's settings, a download, a move): that stays.
        void StepHistory()
        {
            int step = historyStep;
            historyStep = 0;
            if (step == 0) return;
            if (ui.MenuOpen || sortOpen)
            {
                ui.CloseMenu();
                sortOpen = false;
                return;
            }
            if (OpenDialog() is { } dialog)
            {
                if (step > 0) return;
                switch (dialog)
                {
                    case "load": loadPicker = false; loadSearch = ""; loadOpen.Clear(); ui.ResetScroll("load"); break;
                    case "whats-new": whatsNew = false; break;
                    case "roll-back": rollBack = null; break;
                    case "delete-kept": deleteKept = null; break;
                    case "leave-manual" or "lower": ui.Keys.Add((Sdl.KeyEscape, 0)); break;
                    case "versions" when !VersionJobRunning: ui.Keys.Add((Sdl.KeyEscape, 0)); break;
                }
                return;
            }
            if (history.Go(step) is { } to) Show(to);
        }

        void Show(PageHistory.Visit to)
        {
            (page, search) = (to.Page, to.Query);
            if (page == "mods") (addOpen, selectedMod, modFilter) = (to.Add, to.Mod, to.Filter);
            ui.SetScroll("page", to.Scroll);
        }

        void KeepHistory() => history.Shows(new(page, page == "mods" && addOpen, selectedMod, modFilter, ui.ScrollOf("page"), page == "search" ? search : ""));
    }
}
