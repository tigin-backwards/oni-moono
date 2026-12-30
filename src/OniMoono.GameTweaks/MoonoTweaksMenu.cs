using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using OniMoono.Tweaks;
using STRINGS;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace OniMoono.GameTweaks
{
    /// The main menu's "Moono Tweaks" button, directly below Mods (above Options when there is no
    /// Mods button), and the screen it opens: the player's options (OniMoono.Host.MoonoTweaksMenu
    /// gives the rows, from the one catalog GameTweakNames.Rows), in sections, each with an on/off
    /// toggle (or, for a row with choices, a button that steps through them), saved to the player's settings file and applied by the game's own restart
    /// (App.Restart, through the player's Restarter).
    ///
    /// Everything on it is the game's: the button is made as MainMenu makes its own, and the
    /// screen is an instance of the Mods screen's prefab (its window, list, rows, toggles and
    /// buttons) whose ModsScreen behavior is swapped for MoonoTweaksScreen before it wakes.
    ///
    /// Its text is in the game's language: each string has a key (STRINGS.MOONO.TWEAKS....,
    /// OniMoono.Host.GameTweaks.TweakStrings), and Localize reads the player's
    /// translations/CODE.po for the game's locale with the game's reader, as a mod reads its
    /// translations, falling back to English string by string, and puts the result in the game's
    /// string table (Strings).
    ///
    /// Checked against the game as a tweak is (OniMoono.Host.GameTweaks.TweakInstall, ARCHITECTURE
    /// "How game tweaks install"): the members below and every game reference of its code, before
    /// it patches anything, and its install all or nothing. The game UI it takes by name at run
    /// time (the Mods screen's row references) is checked when the first main menu is made, before
    /// the button is (Problem). Either way, off the menu has no entry, one log line says why, and
    /// the game and the tweaks run as without it.
    [GameMember(GameUse.Postfix, "System.Void MainMenu::OnPrefabInit()")]
    [GameMember(GameUse.Uses, "KButton MainMenu::buttonPrefab")]
    [GameMember(GameUse.Uses, "UnityEngine.GameObject MainMenu::buttonParent")]
    [GameMember(GameUse.Uses, "ColorStyleSetting MainMenu::normalButtonStyle")]
    [GameMember(GameUse.Uses, "KButton ModsScreen::closeButtonTitle")]
    [GameMember(GameUse.Uses, "KButton ModsScreen::closeButton")]
    [GameMember(GameUse.Uses, "KButton ModsScreen::toggleAllButton")]
    [GameMember(GameUse.Uses, "KButton ModsScreen::workshopButton")]
    [GameMember(GameUse.Uses, "UnityEngine.GameObject ModsScreen::entryPrefab")]
    [GameMember(GameUse.Uses, "UnityEngine.Transform ModsScreen::entryParent")]
    [GameMember(GameUse.Uses, "LocText ModsScreen::windowTitle")]
    // The search box is left out without them (MoonoTweaksScreen.SearchBox).
    [GameMember(GameUse.Uses, "KInputTextField KleiInventoryScreen::searchField", Optional = true)]
    [GameMember(GameUse.Uses, "KButton KleiInventoryScreen::clearSearchButton", Optional = true)]
    public static class MoonoTweaksMenu
    {
        /// Set by the test hooks (ONI_TWEAK_TEST_MENU_MISSING): the menu's parts taken as missing.
        internal static string[] TestMissing = new string[0];

        /// What the host checks and installs this as (OniMoono.Host.GameTweaks.GameTweakNames.Menu).
        public const string Name = "moono-tweaks-menu";

        /// The rows' text in the game's language (Localize), and the launch options (`Notes`).
        internal static string[] Ids, Groups, Titles, Effects, Details, Gains, Notes;
        internal static bool[] ChangesGameplay, BugFixes, Locked;
        /// The rows whose tweak this game version can't run (also Locked: not changeable, not saved).
        internal static bool[] Unavailable;
        /// Why a row is locked beside the launch options (OniMoono.Host.TweakRowState.LockedBy):
        /// "launcher", "needs-launcher", "sandbox", "renderer" or "".
        internal static string[] LockedBy;
        /// Each row's required row (OniMoono.Host.GameTweaks.TweakInfo.Requires) as its index, -1
        /// for none: while that row shows off, this one is grayed out and not changeable, its
        /// value kept (MoonoTweaksScreen.NeedsOther).
        internal static int[] Requires;
        /// The value of its required row each row needs (OniMoono.Host.TweakRowState.RequiredValue):
        /// -1 for a toggle's on, else the index of a choice (Fast garbage collection).
        internal static int[] RequiredValues;
        /// The player's options (not tweaks): their sections come first, above TWEAKS.
        internal static bool[] Options;
        /// Each row's value: 0 or 1 for a toggle, else the index in its Choices.
        internal static int[] Running, Defaults, Saved;
        internal static string[][] Choices;
        /// A row with a typed number: its lowest and highest; null for the others. 0 is none (an empty field).
        internal static int[][] Ranges;
        internal static string SettingsPath;
        internal static Func<string[], int[], string> Save;
        /// The header's version label ("Moono 2026.11.19.01", or a build's short commit; null for
        /// none), from the host (OniMoono.Host.UpdateCheck.VersionLabel).
        internal static string Version;

        /// Set by the host (RestartOnce.OneTimeEpicLogin, #181): a restart only quits, as the
        /// game was started with Epic's one-time login, so the apply button says Close to apply
        /// and the GitHub update's ready dialog doesn't say the game restarts (GITHUB_READY).
        public static bool RestartCloses;
        /// The rows' text as keys ("" for none); every key, its English and its text in the
        /// game's language (Localize).
        static string[] groupKeys, titleKeys, effectKeys, detailKeys, gainKeys;
        static string[][] choiceKeys;
        static string[] stringKeys, english, text;
        static Dictionary<string, int> keyIndex;
        static Func<Dictionary<string, string>, string[]> resolve;
        static string translationsDir, loaded;
        const string UiPrefix = "STRINGS.MOONO.TWEAKS.UI.";

        /// One entry per row, in order: its section (`groups`), title and one-line effect, and
        /// its tooltip's parts: how it works (`details`), its measured gain ("" for none) and the
        /// lines after it (where it was measured, the launch option). `choices`: a row's values
        /// when it has more than on and off (null for a toggle). `running`: each option as this
        /// run has it (0 or 1 for a toggle, else the index in its choices); `defaults`: as Reset
        /// to defaults sets it; `locked`: set by the command line (shown, not changeable, labeled
        /// LAUNCH OPTION); `unavailable`: locked too, as the tweak can't run on this game version
        /// (grayed out, labeled NOT AVAILABLE). `requires`: each row's required row (Requires),
        /// `requiredValues` the value of it each needs (RequiredValues).
        /// `save(ids, values)` writes the changeable rows to
        /// the settings file, returning why it could not or null. The text (`groups` to `gains`,
        /// `choices`) is given as keys ("" for none) into `keys`, whose English is `englishTexts`;
        /// `resolveTexts` gives every key's text from a .po's strings (key to text, English where
        /// it has none), read from the folder `translations`. `version`: the header's version label
        /// (null for none).
        public static void Install(Harmony harmony, string[] ids, string[] groups, string[] titles, string[] effects,
            string[] details, string[] gains, string[] notes, bool[] changesGameplay, bool[] bugFixes, string[][] choices, int[][] ranges, int[] running, int[] defaults, bool[] locked,
            bool[] unavailable, string[] lockedBy, int[] requires, int[] requiredValues, bool[] options, string settingsPath, Func<string[], int[], string> save,
            string[] keys, string[] englishTexts, Func<Dictionary<string, string>, string[]> resolveTexts, string translations, string version)
        {
            Version = version;
            Ids = ids;
            groupKeys = groups;
            titleKeys = titles;
            effectKeys = effects;
            detailKeys = details;
            gainKeys = gains;
            Notes = notes;
            ChangesGameplay = changesGameplay;
            BugFixes = bugFixes;
            choiceKeys = choices;
            Ranges = ranges;
            stringKeys = keys;
            english = englishTexts;
            keyIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < keys.Length; i++) keyIndex[keys[i]] = i;
            resolve = resolveTexts;
            translationsDir = translations;
            Localize();
            Running = running;
            Defaults = defaults;
            Saved = (int[])running.Clone();
            Locked = locked;
            Unavailable = unavailable;
            LockedBy = lockedBy;
            Requires = requires;
            RequiredValues = requiredValues;
            Options = options;
            SettingsPath = settingsPath;
            Save = save;
            harmony.Patch(AccessTools.Method(typeof(MainMenu), "OnPrefabInit"), postfix: new HarmonyMethod(typeof(MoonoTweaksMenu), nameof(AddButton)));
        }

        /// The translation for the game's language: translations/CODE.po for its locale's code
        /// (Localization.GetLocale().Code: "zh" for the game's Simplified Chinese, zh_klei, and
        /// for any translation mod whose language contains "zh"; a mod's code for a language
        /// the game does not know), else for the code's language part ("pt" for "pt_BR"); null
        /// in English (no locale) or when there is none.
        static string TranslationFile()
        {
            string code;
            try
            {
                code = Localization.GetLocale()?.Code;
            }
            catch (Exception)
            {
                return null;
            }
            if (string.IsNullOrEmpty(code)) return null;
            int cut = code.IndexOfAny(new[] { '_', '-' });
            foreach (var name in cut > 0 ? new[] { code, code.Substring(0, cut) } : new[] { code })
            {
                var path = System.IO.Path.Combine(translationsDir, name + ".po");
                if (System.IO.File.Exists(path)) return path;
            }
            return null;
        }

        /// Every string in the game's language, into the game's string table and the rows' text:
        /// at install, and again when the menu and the screen open (the language is loaded after
        /// the player installs its tweaks). A string the .po lacks, leaves empty or whose
        /// placeholders differ stays English.
        internal static void Localize()
        {
            var path = TranslationFile();
            var next = english;
            if (path != null)
            {
                try
                {
                    next = resolve(Localization.LoadStringsFile(path, false));
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[Moono] Moono Tweaks: {path} could not be read, English instead: {e.Message}");
                }
            }
            if (path != loaded)
            {
                loaded = path;
                if (path != null) Debug.Log($"[Moono] Moono Tweaks: strings from {path}");
            }
            if (next != text)
            {
                text = next;
                for (int i = 0; i < stringKeys.Length; i++) Strings.Add(stringKeys[i], text[i]);
            }
            string[] Texts(string[] keys) => Array.ConvertAll(keys, Text);
            Groups = Texts(groupKeys);
            Titles = Texts(titleKeys);
            Effects = Texts(effectKeys);
            Details = Texts(detailKeys);
            Gains = Texts(gainKeys);
            Choices = Array.ConvertAll(choiceKeys, c => c == null ? null : Texts(c));
        }

        /// A row's section by its key's last part (SIMULATION).
        internal static string GroupKeyName(int i) => groupKeys[i].Substring(groupKeys[i].LastIndexOf('.') + 1);

        /// A key's text in the game's language ("" for no key).
        internal static string Text(string key) =>
            string.IsNullOrEmpty(key) ? "" : keyIndex.TryGetValue(key, out int i) ? text[i] : key;

        /// One of the screen's own labels (STRINGS.MOONO.TWEAKS.UI.NAME) in the game's language.
        internal static string Ui(string name) => Text(UiPrefix + name);

        /// The Mods screen's row references the screen takes, with their types (Entry, Row,
        /// Heading, ChoiceRow, NoMatches, FooterNote).
        static readonly (string Name, Type Type)[] rowReferences =
        {
            ("BG", typeof(KImage)), ("Title", typeof(LocText)), ("Description", typeof(ToolTip)),
            ("EnabledToggle", typeof(MultiToggle)), ("Version", typeof(LocText)), ("ManageButton", typeof(KButton)),
        };

        /// The first main menu's verdict (Problem): null before it, "" when the menu can be made.
        static string problem;

        /// Whether the game's UI has every part the button and the screen take by name: the main
        /// menu's button prefab, parent and style, and the Mods screen's prefab with its parts and
        /// its rows' references (each of its type). Why not, or null. Checked once, when the first
        /// main menu is made, so that a game update that renamed one leaves the menu out rather
        /// than failing while it is built or opened. TestMissing (the test hooks'
        /// `ONI_TWEAK_TEST_MENU_MISSING=NAME,…`) takes those parts as missing.
        [NameLookupReviewed("The menu's parts, declared and checked here at run time")]
        internal static string Problem(MainMenu menu)
        {
            var missing = TestMissing;
            T Part<T>(Traverse owner, string name) where T : class => Array.IndexOf(missing, name) >= 0 ? null : owner.Field(name).GetValue<T>();
            var parts = Traverse.Create(menu);
            var prefab = Part<KButton>(parts, "buttonPrefab");
            if (prefab == null) return "the main menu has no button prefab (MainMenu.buttonPrefab)";
            if (prefab.GetComponent<KImage>() == null || prefab.GetComponentInChildren<LocText>(true) == null) return "the main menu's button prefab has no KImage or LocText";
            if (Part<GameObject>(parts, "buttonParent") == null) return "the main menu has no button parent (MainMenu.buttonParent)";
            if (Part<ColorStyleSetting>(parts, "normalButtonStyle") == null) return "the main menu has no button style (MainMenu.normalButtonStyle)";
            var mods = ScreenPrefabs.Instance != null && ScreenPrefabs.Instance.modsMenu != null ? ScreenPrefabs.Instance.modsMenu.GetComponent<ModsScreen>() : null;
            if (mods == null) return "the game has no Mods screen prefab (ScreenPrefabs.modsMenu)";
            var screen = Traverse.Create(mods);
            foreach (var name in new[] { "closeButtonTitle", "closeButton", "toggleAllButton", "workshopButton" })
            {
                var button = Part<KButton>(screen, name);
                if (button == null) return $"the Mods screen has no {name} (ModsScreen.{name})";
                if (name is "toggleAllButton" or "workshopButton" && button.GetComponentInChildren<LocText>(true) == null) return $"the Mods screen's {name} has no label";
            }
            var close = Part<KButton>(screen, "closeButton");
            if (close.transform.parent == null) return "the Mods screen's close button has no footer";
            var title = Part<LocText>(screen, "windowTitle");
            if (title == null) return "the Mods screen has no title (ModsScreen.windowTitle)";
            if (title.transform.parent == null || title.transform.parent.parent == null) return "the Mods screen's title is not in its panel";
            if (Part<Transform>(screen, "entryParent") == null) return "the Mods screen has no list (ModsScreen.entryParent)";
            var entry = Part<GameObject>(screen, "entryPrefab");
            var references = entry != null ? entry.GetComponent<HierarchyReferences>() : null;
            if (references == null) return "the Mods screen has no row prefab (ModsScreen.entryPrefab)";
            foreach (var (name, type) in rowReferences)
            {
                Component found = null;
                if (Array.IndexOf(missing, name) < 0 && references.references != null)
                    foreach (var reference in references.references)
                        if (reference.Name == name) found = reference.behaviour;
                if (found == null) return $"the Mods screen's rows have no {name}";
                if (!type.IsInstanceOfType(found)) return $"the Mods screen's rows' {name} is a {found.GetType().Name}, not a {type.Name}";
            }
            var manage = (KButton)Array.Find(references.references, r => r.Name == "ManageButton").behaviour;
            if (manage.GetComponentInChildren<LocText>(true) == null) return "the Mods screen's rows' ManageButton has no label";
            return null;
        }

        /// After MainMenu.OnPrefabInit has made its buttons: one more, as its MakeButton makes them
        /// (the menu's button prefab, normal style, 14 pt).
        static void AddButton(MainMenu __instance)
        {
            if (problem == null)
            {
                try
                {
                    problem = Problem(__instance) ?? "";
                }
                catch (Exception e)
                {
                    problem = $"the game's UI could not be read: {e.GetType().Name}: {e.Message}";
                }
                if (problem.Length > 0) Debug.LogWarning("[Moono] Moono Tweaks menu: off, " + problem);
            }
            if (problem.Length > 0) return;
            try
            {
                Localize();
                // Every mod has made its patches by now (KMod loads them before the first menu).
                ModOverlaps.Refresh();
                var menu = Traverse.Create(__instance);
                var prefab = menu.Field("buttonPrefab").GetValue<KButton>();
                var parent = menu.Field("buttonParent").GetValue<GameObject>();
                var style = menu.Field("normalButtonStyle").GetValue<ColorStyleSetting>();
                var button = Util.KInstantiateUI<KButton>(prefab.gameObject, parent, force_active: true);
                button.name = "MoonoTweaksButton";
                button.onClick += () => Open(__instance);
                var image = button.GetComponent<KImage>();
                image.colorStyleSetting = style;
                image.ApplyColorStyleSetting();
                var label = button.GetComponentInChildren<LocText>();
                label.text = Ui("TITLE");
                label.fontSize = 14;
                int index = -1;
                foreach (Transform child in parent.transform)
                {
                    var text = child == button.transform ? null : child.GetComponentInChildren<LocText>()?.text;
                    if (text == (string)UI.FRONTEND.MODS.TITLE) index = child.GetSiblingIndex() + 1;
                    else if (index < 0 && text == (string)UI.FRONTEND.MAINMENU.OPTIONS) index = child.GetSiblingIndex();
                }
                if (index >= 0) button.transform.SetSiblingIndex(index);
                RectTransform overlaps = null;
                try
                {
                    overlaps = OverlapBadge.Attach(__instance, button, prefab, style, () => Open(__instance));
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[Moono] the overlap badge could not be added: " + e);
                }
                UpdateBadge.Attach(__instance, button, prefab, style, overlaps);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Moono] the Moono Tweaks button could not be added: " + e);
            }
        }

        static void Open(MainMenu menu)
        {
            // The Mods screen's prefab, instantiated inactive so that ModsScreen never wakes.
            var prefab = ScreenPrefabs.Instance.modsMenu.gameObject;
            bool active = prefab.activeSelf;
            prefab.SetActive(false);
            GameObject go;
            try
            {
                go = UnityEngine.Object.Instantiate(prefab, menu.transform.parent, worldPositionStays: false);
            }
            finally
            {
                prefab.SetActive(active);
            }
            go.name = "MoonoTweaksScreen";
            var mods = go.GetComponent<ModsScreen>();
            var screen = go.AddComponent<MoonoTweaksScreen>();
            screen.TakeOver(mods);
            UnityEngine.Object.DestroyImmediate(mods);
            go.SetActive(true);
        }
    }

    /// The Moono Tweaks screen, on the Mods screen's prefab (MoonoTweaksMenu.Open), in two panes:
    /// a sidebar of sections (the player's options, then the tweaks' groups under TWEAKS) under
    /// a search box, and the chosen section's rows (title, one-line effect, measured gain, toggle;
    /// how it works in the tooltip) under its heading, with Turn all off or Reset section. While
    /// the search box has text, the sidebar counts each section's matches and the pane lists the
    /// matches of every section under their headings. The footer says when changes apply beside
    /// Reset to defaults, Restart to apply and Close.
    public class MoonoTweaksScreen : KModalScreen
    {
        static string Title => MoonoTweaksMenu.Ui("TITLE");
        /// The warning color of the gameplay-changing section's heading (amber), and of a
        /// high-grade mod overlap's icon and lines.
        internal const string Warning = "FFB040";
        /// The color of a low-grade overlap's icon, and of a tweak's that steps aside: the body
        /// text's light gray.
        const string Neutral = "C8CBD3";
        /// The sidebar's background (a shade under the panel's), its separator's, the counts'
        /// gray and the "changed" mark's pink (a light one, seen on the rows and on the chosen
        /// section's button).
        const string SidebarColor = "272A3A", SeparatorColor = "444A66", CountColor = "9A9DB0", ChangedColor = "E88BB5";
        const float RowIconSize = 20f;
        /// Row padding (above and below, and beside) and the spacing between rows: a little
        /// tighter than the Mods screen's 10 px, so that about nine rows fit. The list's own
        /// margin beside the rows, and the scroll bar's width at its right.
        const int RowPadding = 8, RowInset = 16, RowSpacing = 6, ListMargin = 10, ScrollBarWidth = 15;
        /// The window's size (the Mods screen's is 700 × 580) and the sidebar's width.
        const float PanelWidth = 1040f, PanelHeight = 660f, SidebarWidth = 250f;

        /// The section shown when the screen opens: the last one chosen in this run.
        static int lastSection;

        KButton closeTitle, close, apply, reset;
        GameObject entryPrefab;
        Transform entryParent;
        LocText windowTitle;
        int[] shown;
        MultiToggle[] toggles;
        /// The choice rows' buttons (null for a toggle row).
        KButton[] choiceButtons;
        /// Each row's "changed" mark, and its tooltip.
        GameObject[] changedMarks;
        ToolTip[] tips;
        /// The parts of the rows that gray out while their required row is off (null for the
        /// others; Gray).
        RowLook[] looks;

        sealed class RowLook
        {
            public KImage Bg;
            public LocText Title, Label;
            public CanvasGroup Effect, Control;
            public GameObject Toggle, Button;
            /// Whether the row is grayed now (null before the first Gray).
            public bool? Grayed;
        }
        /// The search box (null when the game has none to copy), each row and the text a search
        /// looks in (Searchable), each section's heading in the list with its rows (first, end),
        /// the line shown when nothing matches and the list's scroll view.
        KInputTextField search;
        /// The number rows' fields (null for the other rows).
        KInputTextField[] numbers;
        GameObject[] rows;
        string[] searchable;
        readonly List<(GameObject Heading, int First, int End)> sections = new List<(GameObject, int, int)>();
        GameObject noMatches;
        KScrollRect scroll;
        /// The sidebar's buttons and counts (one per section), the pane's heading, its note line
        /// and its section button.
        KButton[] sectionButtons;
        LocText[] sectionCounts;
        LocText paneTitle, paneNote;
        KButton sectionAction;
        ColorStyleSetting sidebarStyle, selectedStyle;
        /// The section shown (when the search box is empty).
        int section;
        string query = "";

        /// The section shown, by its heading's name in the list (for the end-to-end driver), or
        /// null while a search shows every section's matches.
        public string ShownSection => query.Trim().Length > 0 || sections.Count == 0 ? null : sections[section].Heading.name;

        /// The Mods screen's serialized state: its KScreen settings and its parts.
        [NameLookupReviewed("Every field of KModalScreen and its bases, copied whatever they are")]
        internal void TakeOver(ModsScreen mods)
        {
            for (var type = typeof(KModalScreen); type != null && type != typeof(MonoBehaviour); type = type.BaseType)
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    field.SetValue(this, field.GetValue(mods));
            var parts = Traverse.Create(mods);
            closeTitle = parts.Field("closeButtonTitle").GetValue<KButton>();
            close = parts.Field("closeButton").GetValue<KButton>();
            apply = parts.Field("toggleAllButton").GetValue<KButton>();
            reset = parts.Field("workshopButton").GetValue<KButton>();
            entryPrefab = parts.Field("entryPrefab").GetValue<GameObject>();
            entryParent = parts.Field("entryParent").GetValue<Transform>();
            windowTitle = parts.Field("windowTitle").GetValue<LocText>();
        }

        protected override void OnActivate()
        {
            base.OnActivate();
            MoonoTweaksMenu.Localize();
            windowTitle.text = Title;
            windowTitle.ApplySettings();
            closeTitle.onClick += Close;
            close.onClick += Close;
            // The sidebar's and the section button's look, from the footer's buttons before
            // they are changed: Reset's gray for the section button, Close's pink for the chosen
            // section, and the sidebar's own color for the others.
            selectedStyle = close.GetComponent<KImage>().colorStyleSetting;
            sidebarStyle = SidebarStyle(reset.GetComponent<KImage>().colorStyleSetting);
            var buttonSource = Instantiate(reset.gameObject);
            buttonSource.SetActive(false);
            apply.GetComponentInChildren<LocText>().text = MoonoTweaksMenu.Ui(MoonoTweaksMenu.RestartCloses ? "CLOSE_TO_APPLY" : "RESTART_TO_APPLY");
            var applyRect = apply.GetComponent<RectTransform>();
            applyRect.sizeDelta = new Vector2(152f, applyRect.sizeDelta.y);
            apply.onClick += Apply;
            // The Mods screen's Workshop button, as Reset to defaults (wider for its label).
            reset.GetComponentInChildren<LocText>().text = MoonoTweaksMenu.Ui("RESET_TO_DEFAULTS");
            var resetRect = reset.GetComponent<RectTransform>();
            resetRect.sizeDelta = new Vector2(166f, resetRect.sizeDelta.y);
            reset.onClick += ResetToDefaults;
            reset.gameObject.SetActive(true);
            // A GitHub install: VERSIONS…, its versions dialog (GitHubDialogs), left of Reset.
            if (GitHubDialogs.Installed)
            {
                var versions = Util.KInstantiateUI<KButton>(reset.gameObject, reset.transform.parent.gameObject, force_active: true);
                versions.name = "MoonoVersionsButton";
                versions.transform.SetSiblingIndex(reset.transform.GetSiblingIndex());
                versions.ClearOnClick();
                versions.GetComponentInChildren<LocText>().text = MoonoTweaksMenu.Ui("GITHUB_VERSIONS_BUTTON");
                versions.GetComponent<RectTransform>().sizeDelta = new Vector2(120f, resetRect.sizeDelta.y);
                versions.onClick += () => GitHubDialogs.ShowVersions(transform.parent.gameObject);
            }
            FooterNote(MoonoTweaksMenu.Ui("CHANGES_APPLY_ON_RESTART"));
            if (!string.IsNullOrEmpty(MoonoTweaksMenu.Version)) VersionLabel(MoonoTweaksMenu.Version);
            var list = entryParent.GetComponent<VerticalLayoutGroup>();
            if (list != null)
            {
                list.spacing = RowSpacing;
                list.padding = new RectOffset(ListMargin, ListMargin + ScrollBarWidth, RowSpacing, RowSpacing);
                list.childControlWidth = list.childForceExpandWidth = true;
            }
            // The Mods screen's list is as wide as its window (700 px): here as wide as the pane.
            if (entryParent is RectTransform content)
            {
                content.anchorMin = new Vector2(0f, content.anchorMin.y);
                content.anchorMax = new Vector2(1f, content.anchorMax.y);
                content.offsetMin = new Vector2(0f, content.offsetMin.y);
                content.offsetMax = new Vector2(0f, content.offsetMax.y);
            }
            // Choices saved earlier in this run (closed with "Later") show as chosen.
            shown = (int[])MoonoTweaksMenu.Saved.Clone();
            toggles = new MultiToggle[shown.Length];
            numbers = new KInputTextField[shown.Length];
            choiceButtons = new KButton[shown.Length];
            changedMarks = new GameObject[shown.Length];
            tips = new ToolTip[shown.Length];
            looks = new RowLook[shown.Length];
            rows = new GameObject[shown.Length];
            searchable = new string[shown.Length];
            string group = null;
            for (int i = 0; i < MoonoTweaksMenu.Ids.Length; i++)
            {
                if (MoonoTweaksMenu.Groups[i] != group)
                {
                    group = MoonoTweaksMenu.Groups[i];
                    sections.Add((Heading(group, MoonoTweaksMenu.ChangesGameplay[i], MoonoTweaksMenu.BugFixes[i]), i, i));
                }
                rows[i] = Row(i);
                searchable[i] = Searchable(i);
                var last = sections[sections.Count - 1];
                sections[sections.Count - 1] = (last.Heading, last.First, i + 1);
            }
            noMatches = NoMatches();
            scroll = entryParent.GetComponentInParent<KScrollRect>();
            section = Mathf.Clamp(lastSection, 0, sections.Count - 1);
            Panes(buttonSource);
            Destroy(buttonSource);
            Show();
        }

        /// A color style for the sidebar's buttons: the sidebar's color, a lighter one under the
        /// pointer, the footer button's for a press.
        static ColorStyleSetting SidebarStyle(ColorStyleSetting like)
        {
            var style = ScriptableObject.CreateInstance<ColorStyleSetting>();
            var color = Util.ColorFromHex(SidebarColor);
            style.inactiveColor = color;
            style.disabledColor = color;
            style.hoverColor = Util.ColorFromHex("3A3F56");
            style.disabledhoverColor = color;
            style.activeColor = like != null ? like.activeColor : style.hoverColor;
            style.disabledActiveColor = color;
            return style;
        }

        /// The window as two panes: the Mods screen's panel made wider, its list moved into the
        /// right pane under the section's heading, and the sidebar at its left.
        void Panes(GameObject buttonSource)
        {
            var panel = windowTitle.transform.parent.parent;
            if (panel is RectTransform panelRect) panelRect.sizeDelta = new Vector2(PanelWidth, PanelHeight);
            var listView = entryParent;
            while (listView.parent != null && listView.parent != panel) listView = listView.parent;
            var body = new GameObject("Body", typeof(RectTransform));
            body.transform.SetParent(panel, worldPositionStays: false);
            body.transform.SetSiblingIndex(listView.GetSiblingIndex());
            var bodyLayout = body.AddComponent<HorizontalLayoutGroup>();
            bodyLayout.childControlWidth = bodyLayout.childControlHeight = true;
            bodyLayout.childForceExpandWidth = false;
            bodyLayout.childForceExpandHeight = true;
            var bodySize = body.AddComponent<LayoutElement>();
            bodySize.flexibleHeight = 1f;
            bodySize.flexibleWidth = 1f;

            // The sidebar: the search box, then a button per section.
            var sidebar = new GameObject("Sidebar", typeof(RectTransform));
            sidebar.transform.SetParent(body.transform, worldPositionStays: false);
            sidebar.AddComponent<Image>().color = Util.ColorFromHex(SidebarColor);
            var column = sidebar.AddComponent<VerticalLayoutGroup>();
            column.padding = new RectOffset(0, 0, 10, 10);
            column.spacing = 2f;
            column.childControlWidth = column.childControlHeight = true;
            column.childForceExpandWidth = true;
            column.childForceExpandHeight = false;
            var sidebarSize = sidebar.AddComponent<LayoutElement>();
            sidebarSize.minWidth = sidebarSize.preferredWidth = SidebarWidth;
            sidebarSize.flexibleWidth = 0f;
            SearchBox(sidebar.transform);
            sectionButtons = new KButton[sections.Count];
            sectionCounts = new LocText[sections.Count];
            bool tweaksLabeled = false;
            for (int s = 0; s < sections.Count; s++)
            {
                bool options = MoonoTweaksMenu.Options[sections[s].First];
                if (!options && !tweaksLabeled)
                {
                    tweaksLabeled = true;
                    if (s > 0)
                    {
                        Separator(sidebar.transform);
                        SidebarLabel(sidebar.transform, MoonoTweaksMenu.Ui("SIDEBAR_TWEAKS"));
                    }
                }
                SectionButton(sidebar.transform, buttonSource, s);
            }

            // The right pane: the section's heading and button, then the list.
            var pane = new GameObject("Pane", typeof(RectTransform));
            pane.transform.SetParent(body.transform, worldPositionStays: false);
            var paneColumn = pane.AddComponent<VerticalLayoutGroup>();
            paneColumn.padding = new RectOffset(0, 0, 8, 0);
            paneColumn.spacing = 2f;
            paneColumn.childControlWidth = paneColumn.childControlHeight = true;
            paneColumn.childForceExpandWidth = true;
            paneColumn.childForceExpandHeight = false;
            var paneSize = pane.AddComponent<LayoutElement>();
            paneSize.flexibleWidth = 1f;
            paneSize.flexibleHeight = 1f;
            PaneHeading(pane.transform, buttonSource);
            listView.SetParent(pane.transform, worldPositionStays: false);
            var listSize = listView.GetComponent<LayoutElement>();
            if (listSize == null) listSize = listView.gameObject.AddComponent<LayoutElement>();
            listSize.flexibleHeight = 1f;
            listSize.flexibleWidth = 1f;
        }

        /// A button in the sidebar: the section's name at the left, its count (rows, or matches
        /// while searching) at the right.
        void SectionButton(Transform sidebar, GameObject source, int s)
        {
            var button = Util.KInstantiateUI<KButton>(source, sidebar.gameObject, force_active: true);
            var (heading, first, _) = sections[s];
            // Named by the section's key (Section SIMULATION), whatever the language.
            button.name = "Section " + MoonoTweaksMenu.GroupKeyName(first);
            button.ClearOnClick();
            int index = s;
            button.onClick += () => ChooseSection(index);
            var image = button.GetComponent<KImage>();
            image.colorStyleSetting = sidebarStyle;
            image.ApplyColorStyleSetting();
            var size = button.GetComponent<LayoutElement>();
            if (size == null) size = button.gameObject.AddComponent<LayoutElement>();
            size.minWidth = size.preferredWidth = -1f;
            size.flexibleWidth = 1f;
            size.minHeight = size.preferredHeight = 34f;
            var label = button.GetComponentInChildren<LocText>();
            label.text = MoonoTweaksMenu.Groups[first].ToUpperInvariant();
            label.fontSize = 16;
            label.alignment = TMPro.TextAlignmentOptions.MidlineLeft;
            label.margin = new Vector4(16f, 0f, 44f, 0f);
            label.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
            label.overflowMode = TMPro.TextOverflowModes.Ellipsis;
            var count = Instantiate(label.gameObject, label.transform.parent, worldPositionStays: false).GetComponent<LocText>();
            count.name = "Count";
            count.alignment = TMPro.TextAlignmentOptions.MidlineRight;
            count.margin = new Vector4(0f, 0f, 14f, 0f);
            count.fontSize = 13;
            count.raycastTarget = false;
            sectionButtons[s] = button;
            sectionCounts[s] = count;
        }

        void Separator(Transform sidebar)
        {
            var line = new GameObject("Separator", typeof(RectTransform));
            line.transform.SetParent(sidebar, worldPositionStays: false);
            line.AddComponent<Image>().color = Util.ColorFromHex(SeparatorColor);
            var size = line.AddComponent<LayoutElement>();
            size.minHeight = size.preferredHeight = 1f;
            // Inset as the buttons' text, with room above and below.
            var holder = new GameObject("SeparatorRow", typeof(RectTransform));
            holder.transform.SetParent(sidebar, worldPositionStays: false);
            holder.transform.SetSiblingIndex(line.transform.GetSiblingIndex());
            var row = holder.AddComponent<HorizontalLayoutGroup>();
            row.padding = new RectOffset(16, 16, 8, 8);
            row.childControlWidth = row.childControlHeight = true;
            row.childForceExpandWidth = true;
            // (A forced expansion would make the row flexible, and the sidebar's room its.)
            row.childForceExpandHeight = false;
            var rowSize = holder.AddComponent<LayoutElement>();
            rowSize.minHeight = rowSize.preferredHeight = 17f;
            rowSize.flexibleHeight = 0f;
            line.transform.SetParent(holder.transform, worldPositionStays: false);
        }

        /// A small gray label in the sidebar (TWEAKS), in the body font.
        void SidebarLabel(Transform sidebar, string text)
        {
            var source = entryPrefab.GetComponent<HierarchyReferences>().GetReference<LocText>("Version");
            var copy = Instantiate(source.gameObject, sidebar, worldPositionStays: false);
            copy.name = "TweaksLabel";
            copy.SetActive(true);
            var tip = copy.GetComponent<ToolTip>();
            if (tip != null) Destroy(tip);
            var label = copy.GetComponent<LocText>();
            label.text = text;
            label.fontSize = 11;
            label.color = Util.ColorFromHex(CountColor);
            label.alignment = TMPro.TextAlignmentOptions.MidlineLeft;
            label.margin = new Vector4(16f, 0f, 0f, 2f);
            label.raycastTarget = false;
            var size = copy.GetComponent<LayoutElement>();
            if (size == null) size = copy.AddComponent<LayoutElement>();
            size.flexibleWidth = 1f;
            size.minHeight = size.preferredHeight = 18f;
        }

        /// The pane's heading: the section's name as Klei heads its screens' sections (capitals,
        /// 22 pt), its note line for the gameplay-changing sections, and at the right the
        /// section's button (Turn all off or Reset section) in the footer's gray.
        void PaneHeading(Transform pane, GameObject buttonSource)
        {
            var entry = Util.KInstantiateUI<HierarchyReferences>(entryPrefab, pane.gameObject);
            entry.name = "PaneHeading";
            var drag = entry.GetComponent<DragMe>();
            if (drag != null) Destroy(drag);
            entry.transform.Find("DragReorderIndicator")?.gameObject.SetActive(false);
            entry.GetReference<KButton>("ManageButton").gameObject.SetActive(false);
            entry.GetReference<KImage>("BG").gameObject.SetActive(false);
            var band = entry.GetComponent<Image>();
            if (band != null) band.enabled = false;
            var highlight = entry.GetComponent<MultiToggle>();
            if (highlight != null) highlight.enabled = false;
            entry.GetReference<MultiToggle>("EnabledToggle").gameObject.SetActive(false);
            entry.GetReference<LocText>("Version").gameObject.SetActive(false);
            var layout = entry.GetComponent<HorizontalLayoutGroup>();
            if (layout != null) layout.padding = new RectOffset(ListMargin + RowInset, ListMargin + ScrollBarWidth, 4, 6);
            paneTitle = entry.GetReference<LocText>("Title");
            paneTitle.fontSize = 22;
            paneTitle.color = Color.white;
            paneNote = BodyLine(paneTitle, "");
            sectionAction = Util.KInstantiateUI<KButton>(buttonSource, paneTitle.transform.parent.parent.gameObject, force_active: true);
            sectionAction.name = "SectionButton";
            sectionAction.ClearOnClick();
            sectionAction.onClick += SectionAction;
            var size = sectionAction.GetComponent<LayoutElement>();
            if (size == null) size = sectionAction.gameObject.AddComponent<LayoutElement>();
            size.minWidth = size.preferredWidth = 150f;
            size.flexibleWidth = 0f;
            size.minHeight = size.preferredHeight = 32f;
            var rect = sectionAction.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(150f, 32f);
            entry.gameObject.SetActive(true);
        }

        static readonly System.Text.RegularExpressions.Regex colorTags = new("<[^<>]*>");

        /// What a search looks in: the row's title, its one-liner, its tooltip (without its
        /// color tags) and choices, in the game's language, and its name (its `--game-tweak` name
        /// is in the tooltip's launch option line), lowercased as the game's searches lowercase
        /// (StringSearchableListUtil).
        static string Searchable(int i)
        {
            var parts = new List<string> { MoonoTweaksMenu.Ids[i], MoonoTweaksMenu.Titles[i], MoonoTweaksMenu.Effects[i],
                colorTags.Replace(Tooltip(i), "") };
            if (MoonoTweaksMenu.Choices[i] != null) parts.AddRange(MoonoTweaksMenu.Choices[i]);
            return string.Join("\n", parts).ToLowerInvariant();
        }

        /// Whether a row's text matches a search as the game's searches match a list
        /// (StringSearchableListUtil.DoAnyTagsMatchFilter): it contains the whole query, or every
        /// word of it; an empty query matches every row.
        static bool Matches(string text, string query)
        {
            query = query.Trim().ToLowerInvariant();
            if (query.Length == 0 || text.Contains(query)) return true;
            foreach (var word in query.Split(' '))
                if (word.Length > 0 && !text.Contains(word)) return false;
            return true;
        }

        void Filter(string text)
        {
            query = text ?? "";
            Show();
        }

        /// A section from the sidebar: shown, and the search box emptied.
        void ChooseSection(int s)
        {
            section = lastSection = s;
            if (search != null && search.text.Length > 0) search.text = ""; // Filter shows it
            else Show();
        }

        /// The list as the search box and the sidebar have it. Empty search: the chosen section's
        /// rows under the pane's heading. Otherwise: the rows the search matches in every section,
        /// under the headings of the sections that keep one (a line saying so when none does), and
        /// each section's count of matches in the sidebar. The list goes back to its top.
        void Show()
        {
            bool searching = query.Trim().Length > 0;
            bool any = false;
            for (int s = 0; s < sections.Count; s++)
            {
                var (heading, first, end) = sections[s];
                int matches = 0;
                for (int i = first; i < end; i++)
                {
                    bool show = searching ? Matches(searchable[i], query) : s == section;
                    if (rows[i].activeSelf != show) rows[i].SetActive(show);
                    if (show) matches++;
                }
                any |= matches > 0;
                bool headed = searching && matches > 0;
                if (heading.activeSelf != headed) heading.SetActive(headed);
                var image = sectionButtons[s].GetComponent<KImage>();
                var style = !searching && s == section ? selectedStyle : sidebarStyle;
                if (image.colorStyleSetting != style)
                {
                    image.colorStyleSetting = style;
                    image.ApplyColorStyleSetting();
                }
            }
            bool none = searching && !any;
            if (noMatches.activeSelf != none) noMatches.SetActive(none);
            if (scroll != null) scroll.verticalNormalizedPosition = 1f;
            Refresh();
        }

        /// The line in the list when the search matches nothing (hidden until then).
        GameObject NoMatches()
        {
            var entry = Entry("NoMatches");
            entry.GetReference<KImage>("BG").gameObject.SetActive(false);
            var band = entry.GetComponent<Image>();
            if (band != null) band.enabled = false;
            var highlight = entry.GetComponent<MultiToggle>();
            if (highlight != null) highlight.enabled = false;
            var title = entry.GetReference<LocText>("Title");
            var style = BodyStyle();
            if (style != null)
            {
                title.textStyleSetting = style;
                title.ApplySettings();
                title.GetComponent<SetTextStyleSetting>()?.SetStyle(style);
            }
            else title.fontSize = 12;
            title.text = MoonoTweaksMenu.Ui("NO_MATCHES");
            entry.GetReference<MultiToggle>("EnabledToggle").gameObject.SetActive(false);
            entry.GetReference<LocText>("Version").gameObject.SetActive(false);
            entry.gameObject.SetActive(false);
            return entry.gameObject;
        }

        /// The Supply Closet's search field, to copy, and its clear button; null, with a log line,
        /// when the game has none.
        static KInputTextField SearchSource(out KButton clear)
        {
            KInputTextField field = null;
            clear = null;
            try
            {
                var inventory = ScreenPrefabs.Instance.LockerNavigator.GetComponent<LockerNavigator>().kleiInventoryScreen.GetComponent<KleiInventoryScreen>();
                var parts = Traverse.Create(inventory);
                field = parts.Field("searchField").GetValue<KInputTextField>();
                clear = parts.Field("clearSearchButton").GetValue<KButton>();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Moono] Moono Tweaks: no text field to copy, the Supply Closet's could not be found: " + e.Message);
                return null;
            }
            if (field == null)
            {
                Debug.LogWarning("[Moono] Moono Tweaks: no text field to copy, the Supply Closet has none");
                return null;
            }
            return field;
        }

        /// A copied field without the events of the one it was copied from, and empty.
        static void ClearEvents(KInputTextField field)
        {
            field.onValueChanged = new TMP_InputField.OnChangeEvent();
            field.onEndEdit = new TMP_InputField.SubmitEvent();
            field.onSubmit = new TMP_InputField.SubmitEvent();
            field.OnValueChangesPaused = null;
            field.text = "";
        }

        /// The search box at the sidebar's top: a copy of the Supply Closet's (KleiInventoryScreen's
        /// search field, in the locker prefab the main menu opens, without its clear button),
        /// with the game's "Search" placeholder. While it has the keyboard the screen is editing, as
        /// the game's search fields make their screens (KScreen.isEditing): its keys type
        /// and reach no hotkey. Left out, with a log line, when the game has no such field.
        void SearchBox(Transform sidebar)
        {
            var field = SearchSource(out var clear);
            if (field == null) return;
            // The field with its clear button when they share a parent (the closet's search bar).
            var source = clear != null && clear.transform.parent == field.transform.parent ? field.transform.parent.gameObject : field.gameObject;
            var bar = new GameObject("SearchBar", typeof(RectTransform));
            bar.transform.SetParent(sidebar, worldPositionStays: false);
            var row = bar.AddComponent<HorizontalLayoutGroup>();
            row.padding = new RectOffset(12, 12, 2, 10);
            row.childControlWidth = row.childControlHeight = true;
            row.childForceExpandWidth = true;
            row.childForceExpandHeight = false;
            var size = bar.AddComponent<LayoutElement>();
            size.flexibleHeight = 0f;
            var copy = Instantiate(source, bar.transform, worldPositionStays: false);
            copy.name = "Search";
            copy.SetActive(true);
            var copyLayout = copy.GetComponent<LayoutElement>();
            if (copyLayout == null) copyLayout = copy.AddComponent<LayoutElement>();
            copyLayout.flexibleWidth = 1f;
            copyLayout.minWidth = 0f;
            copyLayout.preferredWidth = -1f;
            copyLayout.minHeight = Mathf.Max(copyLayout.minHeight, 28f);
            copyLayout.preferredHeight = Mathf.Max(copyLayout.preferredHeight, 28f);
            search = copy.GetComponentInChildren<KInputTextField>(true);
            // The closet's events stay with the closet.
            ClearEvents(search);
            if (search.placeholder != null && search.placeholder.GetComponent<TextMeshProUGUI>() is { } placeholder)
                placeholder.text = UI.UISIDESCREENS.TREEFILTERABLESIDESCREEN.SEARCH_PLACEHOLDER;
            search.onValueChanged.AddListener(Filter);
            search.onFocus = (System.Action)Delegate.Combine(search.onFocus, (System.Action)(() => isEditing = true));
            search.onEndEdit.AddListener(_ => isEditing = false);
            // No clear button: a section's button empties the field, and so does Backspace.
            if (clear != null && source != field.gameObject)
                foreach (var button in copy.GetComponentsInChildren<KButton>(true))
                    if (button.name == clear.name) button.gameObject.SetActive(false);
        }

        HierarchyReferences Entry(string name)
        {
            var entry = Util.KInstantiateUI<HierarchyReferences>(entryPrefab, entryParent.gameObject);
            entry.name = name;
            // The rows keep their order: no dragging.
            var drag = entry.GetComponent<DragMe>();
            if (drag != null) Destroy(drag);
            entry.transform.Find("DragReorderIndicator")?.gameObject.SetActive(false);
            entry.GetReference<KButton>("ManageButton").gameObject.SetActive(false);
            var bg = entry.GetReference<KImage>("BG");
            bg.defaultState = KImage.ColorSelector.Inactive;
            bg.ColorState = KImage.ColorSelector.Inactive;
            var layout = entry.GetComponent<HorizontalLayoutGroup>();
            if (layout != null) layout.padding = new RectOffset(RowInset, RowInset, RowPadding, RowPadding);
            return entry;
        }

        /// A section's heading in the list (shown while searching), as Klei heads the sections of
        /// its own screens (Game options, the destination screen): its name in capitals,
        /// GRAYSTROKE at 18 pt (style_titleTextLarge's size), regular and white, on the list's
        /// background with no row panel or band. The gameplay-changing sections' (Changes
        /// gameplay, Bug fixes) are amber.
        GameObject Heading(string group, bool changesGameplay, bool bugFixes)
        {
            var entry = Entry("Heading " + group);
            entry.GetReference<KImage>("BG").gameObject.SetActive(false);
            var band = entry.GetComponent<Image>();
            if (band != null) band.enabled = false;
            // Not a row: no hover highlight (the row's own MultiToggle).
            var highlight = entry.GetComponent<MultiToggle>();
            if (highlight != null) highlight.enabled = false;
            var layout = entry.GetComponent<HorizontalLayoutGroup>();
            if (layout != null) layout.padding = new RectOffset(RowInset, layout.padding.right, 12, 2);
            var title = entry.GetReference<LocText>("Title");
            title.text = group.ToUpperInvariant();
            title.fontSize = 18;
            title.color = changesGameplay ? Util.ColorFromHex(Warning) : Color.white;
            entry.GetReference<MultiToggle>("EnabledToggle").gameObject.SetActive(false);
            entry.GetReference<LocText>("Version").gameObject.SetActive(false);
            entry.gameObject.SetActive(false);
            return entry.gameObject;
        }

        /// A row's tooltip, styled as the game's effect tooltips: why it is locked when the
        /// launcher sets it, how it works, then its measured gain in the game's positive color,
        /// then where that was measured and the launch option (if it has one).
        static string Tooltip(int i, bool needsOther = false, bool changed = false)
        {
            var text = MoonoTweaksMenu.Details[i];
            // A tweak this game version can't run says so first.
            if (needsOther)
                text = NeedsTip(i) + (text.Length > 0 ? "\n\n" + text : "");
            else if (MoonoTweaksMenu.Unavailable[i])
                text = $"<color=#{Warning}>{MoonoTweaksMenu.Ui("NOT_AVAILABLE_TIP")}</color>" + (text.Length > 0 ? "\n\n" + text : "");
            else if (LockedTip(i) is { } locked)
                text = locked + (text.Length > 0 ? "\n\n" + text : "");
            if (MoonoTweaksMenu.Gains[i].Length > 0)
                text += (text.Length > 0 ? "\n\n" : "") + $"<color={Constants.POSITIVE_COLOR_STR}>{MoonoTweaksMenu.Gains[i]}</color>";
            if (MoonoTweaksMenu.Notes[i].Length > 0)
                text += (text.Length > 0 ? "\n" : "") + string.Format(MoonoTweaksMenu.Ui("LAUNCH_OPTION_LINE"), MoonoTweaksMenu.Notes[i]);
            if (changed) text += (text.Length > 0 ? "\n" : "") + MoonoTweaksMenu.Ui("CHANGED_TIP");
            // The mods that patch what the tweak changes (ModOverlaps), last.
            var overlaps = ModOverlapsCore.Tooltip(ModOverlaps.For(MoonoTweaksMenu.Ids[i]), MoonoTweaksMenu.Ui, Warning);
            if (overlaps.Length > 0) text += (text.Length > 0 ? "\n\n" : "") + overlaps;
            return text;
        }

        /// What a row the launcher decides says about it, or null.
        static string LockedTip(int i) => MoonoTweaksMenu.LockedBy[i] switch
        {
            "launcher" => MoonoTweaksMenu.Ui("SANDBOX_IN_LAUNCHER_TIP"),
            "needs-launcher" => MoonoTweaksMenu.Ui("SANDBOX_NEEDS_LAUNCHER_TIP"),
            "sandbox" => MoonoTweaksMenu.Ui("LAUNCHER_FOR_SANDBOX_TIP"),
            "renderer" => MoonoTweaksMenu.Ui("SMOOTH_CAMERA_RENDERER_TIP"),
            _ => null,
        };

        /// What a row says while the row it requires is off: "Needs" and that row's title (and
        /// the choice it needs, for a row with choices).
        static string NeedsTip(int i) => MoonoTweaksMenu.RequiredValues[i] is var v && v >= 0
            ? string.Format(MoonoTweaksMenu.Ui("NEEDS_CHOICE_TIP"), MoonoTweaksMenu.Titles[MoonoTweaksMenu.Requires[i]], MoonoTweaksMenu.Choices[MoonoTweaksMenu.Requires[i]][v])
            : string.Format(MoonoTweaksMenu.Ui("NEEDS_ROW_TIP"), MoonoTweaksMenu.Titles[MoonoTweaksMenu.Requires[i]]);

        /// A row the row it requires (MoonoTweaksMenu.Requires) leaves without effect, as that
        /// row shows now (off, or another choice than the one it needs): grayed out and not
        /// changeable, its value kept.
        bool NeedsOther(int i) => MoonoTweaksMenu.Requires[i] is var r && r >= 0
            && (MoonoTweaksMenu.RequiredValues[i] is var v && v >= 0 ? shown[r] != v : shown[r] == 0);

        /// A row that can't be changed now: the launch options or the game lock it, or it
        /// needs another row that is off.
        bool Fixed(int i) => MoonoTweaksMenu.Locked[i] || NeedsOther(i);

        /// The label beside the control of a row whose required row is off.
        static string NeedsLabel(int i) => MoonoTweaksMenu.RequiredValues[i] is var v && v >= 0
            ? string.Format(MoonoTweaksMenu.Ui("NEEDS_CHOICE"), MoonoTweaksMenu.Titles[MoonoTweaksMenu.Requires[i]].ToUpperInvariant(),
                MoonoTweaksMenu.Choices[MoonoTweaksMenu.Requires[i]][v].ToUpperInvariant())
            : string.Format(MoonoTweaksMenu.Ui("NEEDS_ROW"), MoonoTweaksMenu.Titles[MoonoTweaksMenu.Requires[i]].ToUpperInvariant());

        /// The label beside a locked row's toggle.
        static string LockedLabel(int i) => MoonoTweaksMenu.Unavailable[i] ? MoonoTweaksMenu.Ui("NOT_AVAILABLE")
            : MoonoTweaksMenu.LockedBy[i] switch
            {
                "launcher" or "needs-launcher" => MoonoTweaksMenu.Ui("IN_LAUNCHER"),
                "sandbox" => MoonoTweaksMenu.Ui("SANDBOX_ON"),
                "renderer" => MoonoTweaksMenu.Ui("NOT_THIS_RENDERER"),
                _ => MoonoTweaksMenu.Ui("LAUNCH_OPTION"),
            };

        /// The icon of a row with mod overlaps (and of the main menu's overlap badge): the game's
        /// warning sign, amber for a high-grade overlap and light gray for a low one; for a tweak
        /// that only steps aside, the game's disabled sign in light gray.
        internal static Image OverlapIcon(Transform parent, OverlapGrade grade, float size)
        {
            var icon = new GameObject("OverlapIcon", typeof(RectTransform)).AddComponent<Image>();
            icon.transform.SetParent(parent, worldPositionStays: false);
            icon.preserveAspect = true;
            var sprite = Assets.GetSprite(grade == OverlapGrade.StepsAside ? "icon_priority_disabled" : "iconWarning");
            if (sprite != null) icon.sprite = sprite;
            icon.color = Util.ColorFromHex(grade == OverlapGrade.High ? Warning : Neutral);
            var layout = icon.gameObject.AddComponent<LayoutElement>();
            layout.minWidth = layout.preferredWidth = size;
            layout.minHeight = layout.preferredHeight = size;
            layout.flexibleWidth = layout.flexibleHeight = 0f;
            return icon;
        }

        GameObject Row(int i)
        {
            var entry = Entry(MoonoTweaksMenu.Ids[i]);
            bool locked = MoonoTweaksMenu.Locked[i];
            var title = entry.GetReference<LocText>("Title");
            // The Mods screen's title font, GRAYSTROKE REGULAR SDF: its glyph for "f" is a
            // narrow, cap-height F (the original shows "conFiguration" on that screen too), and
            // "%" overhangs its advance by about a third of a space, so "% " looks unspaced.
            title.text = MoonoTweaksMenu.Titles[i];
            // White, as Klei's headings over body text (the Mods screen's are gray-blue).
            title.color = Color.white;
            var tooltip = Tooltip(i);
            var effect = BodyLine(title, MoonoTweaksMenu.Effects[i]);
            // The measured gain under the effect, in the game's positive color.
            if (MoonoTweaksMenu.Gains[i].Length > 0)
            {
                var gain = Instantiate(effect.gameObject, effect.transform.parent, worldPositionStays: false).GetComponent<LocText>();
                gain.name = "Gain";
                gain.text = $"<color={Constants.POSITIVE_COLOR_STR}>{MoonoTweaksMenu.Gains[i]}</color>";
            }
            changedMarks[i] = ChangedMark(title);
            // One tooltip for the whole row, its background's (the toggle or choice button keeps its
            // own): a part with one of its own would hide it and show it again as the pointer
            // crosses the part's edge.
            tips[i] = RowTip(entry.GetReference<KImage>("BG").gameObject, entry.GetReference<ToolTip>("Description"), tooltip);
            // The label beside the toggle: who set a row that can't be changed here (the section
            // heading says which tweaks change gameplay).
            var label = entry.GetReference<LocText>("Version");
            bool unavailable = MoonoTweaksMenu.Unavailable[i];
            // A row that needs another (MoonoTweaksMenu.Requires): its parts, grayed by Gray
            // while that row is off.
            bool dependent = !locked && MoonoTweaksMenu.Requires[i] >= 0;
            if (locked || dependent)
            {
                label.text = dependent ? NeedsLabel(i) : LockedLabel(i);
                label.fontSize = 12;
                // One line: the effect beside it wraps instead.
                label.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
                var layout = label.GetComponent<LayoutElement>();
                if (layout == null) layout = label.gameObject.AddComponent<LayoutElement>();
                layout.flexibleWidth = 0f;
                // As wide as its text, so that the effect beside it wraps short of it.
                layout.minWidth = layout.preferredWidth = Mathf.Ceil(label.GetPreferredValues(label.text).x) + 4f;
                if (dependent) label.gameObject.SetActive(false);
            }
            else label.gameObject.SetActive(false);
            if (dependent)
                looks[i] = new RowLook
                {
                    Bg = entry.GetReference<KImage>("BG"), Title = title, Label = label,
                    Toggle = entry.GetReference<MultiToggle>("EnabledToggle").gameObject, Button = entry.GetReference<KButton>("ManageButton").gameObject,
                    Effect = effect.gameObject.AddComponent<CanvasGroup>(),
                };
            var toggle = entry.GetReference<MultiToggle>("EnabledToggle");
            // A tweak with mod overlaps: an icon left of its toggle; the row's tooltip names them.
            if (ModOverlapsCore.Worst(ModOverlaps.For(MoonoTweaksMenu.Ids[i])) is { } grade)
            {
                var icon = OverlapIcon(toggle.transform.parent, grade, RowIconSize);
                icon.transform.SetSiblingIndex(toggle.transform.GetSiblingIndex());
                icon.raycastTarget = false;
            }
            foreach (var part in entry.GetComponentsInChildren<LocText>(true))
            {
                if (part.transform.IsChildOf(toggle.transform) || part.transform.IsChildOf(entry.GetReference<KButton>("ManageButton").transform)) continue;
                part.raycastTarget = false;
                if (part.GetComponent<ToolTip>() is { } own) DestroyImmediate(own);
            }
            if (MoonoTweaksMenu.Choices[i] != null)
            {
                ChoiceRow(entry, i, toggle, title, effect, locked);
                entry.gameObject.SetActive(true);
                return entry.gameObject;
            }
            if (MoonoTweaksMenu.Ranges[i] != null)
            {
                NumberRow(entry, i, toggle, title, effect, locked);
                entry.gameObject.SetActive(true);
                return entry.gameObject;
            }
            toggles[i] = toggle;
            toggle.ChangeState(shown[i]);
            var tip = toggle.GetComponent<ToolTip>();
            if (locked)
            {
                // Dimmed, and the toggle does nothing.
                var bg = entry.GetReference<KImage>("BG");
                bg.defaultState = KImage.ColorSelector.Disabled;
                bg.ColorState = KImage.ColorSelector.Disabled;
                title.color = new Color(title.color.r, title.color.g, title.color.b, 0.55f);
                // (A group, not its color: the text style sets the color again when it wakes.)
                effect.gameObject.AddComponent<CanvasGroup>().alpha = 0.55f;
                var dim = toggle.gameObject.AddComponent<CanvasGroup>();
                dim.alpha = 0.45f;
                if (tip != null) tip.OnToolTip = () => unavailable ? MoonoTweaksMenu.Ui("NOT_AVAILABLE_TIP")
                    : LockedTip(i) ?? MoonoTweaksMenu.Ui(shown[i] != 0 ? "LOCKED_ON" : "LOCKED_OFF");
            }
            else
            {
                if (looks[i] != null) looks[i].Control = toggle.gameObject.AddComponent<CanvasGroup>();
                toggle.onClick += () =>
                {
                    if (NeedsOther(i)) return;
                    shown[i] = 1 - shown[i];
                    toggle.ChangeState(shown[i]);
                    Refresh();
                };
                if (tip != null) tip.OnToolTip = () => NeedsOther(i) ? NeedsTip(i)
                    : shown[i] != 0 ? UI.FRONTEND.MODS.TOOLTIPS.ENABLED : UI.FRONTEND.MODS.TOOLTIPS.DISABLED;
            }
            entry.gameObject.SetActive(true);
            return entry.gameObject;
        }

        /// A row that needs another (looks): grayed out as a locked row is, labeled and with its
        /// tooltips saying which row it needs, while that row shows off; as before once it is on.
        void Gray(int i)
        {
            var look = looks[i];
            bool on = NeedsOther(i);
            if (look == null || look.Grayed == on) return;
            look.Grayed = on;
            var c = look.Title.color;
            look.Title.color = new Color(c.r, c.g, c.b, on ? 0.55f : 1f);
            look.Effect.alpha = on ? 0.55f : 1f;
            if (choiceButtons[i] != null) choiceButtons[i].isInteractable = !on;
            else
            {
                look.Bg.defaultState = on ? KImage.ColorSelector.Disabled : KImage.ColorSelector.Inactive;
                look.Bg.ColorState = look.Bg.defaultState;
                if (look.Control != null) look.Control.alpha = on ? 0.45f : 1f;
            }
            if (look.Label.gameObject.activeSelf != on) look.Label.gameObject.SetActive(on);
            tips[i].toolTip = Tooltip(i, on, Changed(i));
        }

        /// The "changed" mark right after a row's title: the sidebar's pink dot, shown while the
        /// row is off its default (its tooltip says so). The title and the mark share a line
        /// (TitleLine).
        GameObject ChangedMark(LocText title)
        {
            var stack = title.transform.parent;
            var line = new GameObject("TitleLine", typeof(RectTransform));
            line.transform.SetParent(stack, worldPositionStays: false);
            line.transform.SetSiblingIndex(title.transform.GetSiblingIndex());
            var row = line.AddComponent<HorizontalLayoutGroup>();
            row.spacing = 7f;
            row.childAlignment = TextAnchor.MiddleLeft;
            row.childControlWidth = row.childControlHeight = true;
            row.childForceExpandWidth = false;
            row.childForceExpandHeight = false;
            title.transform.SetParent(line.transform, worldPositionStays: false);
            // As wide as its text, so that the dot follows it.
            var titleSize = title.GetComponent<LayoutElement>();
            if (titleSize == null) titleSize = title.gameObject.AddComponent<LayoutElement>();
            titleSize.flexibleWidth = 0f;
            var source = entryPrefab.GetComponent<HierarchyReferences>().GetReference<LocText>("Version");
            var mark = Instantiate(source.gameObject, line.transform, worldPositionStays: false);
            mark.name = "Changed";
            if (mark.GetComponent<LayoutElement>() is { } size) DestroyImmediate(size);
            var dot = mark.GetComponent<LocText>();
            dot.text = "●";
            dot.fontSize = 12;
            dot.color = Util.ColorFromHex(ChangedColor);
            dot.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
            mark.SetActive(false);
            return mark;
        }

        /// A row with choices (the GPU's): the Mods rows' Manage button in the toggle's place,
        /// labeled with the choice, stepping to the next one when clicked.
        void ChoiceRow(HierarchyReferences entry, int i, MultiToggle toggle, LocText title, LocText effect, bool locked)
        {
            toggle.gameObject.SetActive(false);
            var button = entry.GetReference<KButton>("ManageButton");
            button.gameObject.SetActive(true);
            choiceButtons[i] = button;
            var rect = button.GetComponent<RectTransform>();
            var size = button.GetComponent<LayoutElement>();
            if (size != null) size.minWidth = size.preferredWidth = 120f;
            else rect.sizeDelta = new Vector2(120f, rect.sizeDelta.y);
            var tip = button.GetComponent<ToolTip>();
            if (tip == null) tip = button.gameObject.AddComponent<ToolTip>();
            ShowChoice(i);
            if (locked)
            {
                button.isInteractable = false;
                title.color = new Color(title.color.r, title.color.g, title.color.b, 0.55f);
                effect.gameObject.AddComponent<CanvasGroup>().alpha = 0.55f;
                tip.toolTip = "";
                tip.OnToolTip = () => LockedTip(i) ?? string.Format(MoonoTweaksMenu.Ui("LOCKED_CHOICE"), MoonoTweaksMenu.Choices[i][shown[i]]);
            }
            else
            {
                tip.toolTip = "";
                tip.OnToolTip = () => NeedsOther(i) ? NeedsTip(i)
                    : string.Format(MoonoTweaksMenu.Ui("NEXT_CHOICE"), string.Join(MoonoTweaksMenu.Ui("LIST_SEPARATOR"), MoonoTweaksMenu.Choices[i]));
                button.onClick += () =>
                {
                    if (NeedsOther(i)) return;
                    shown[i] = (shown[i] + 1) % MoonoTweaksMenu.Choices[i].Length;
                    ShowChoice(i);
                    Refresh();
                };
            }
        }

        /// A row with a number (the FPS limit): a copy of the search box's field in the toggle's
        /// place, for digits; empty for none. A number out of the row's range becomes the nearest
        /// in it when the field is left. Locked, or in a game with no such field, the number on a
        /// button that does nothing.
        void NumberRow(HierarchyReferences entry, int i, MultiToggle toggle, LocText title, LocText effect, bool locked)
        {
            toggle.gameObject.SetActive(false);
            var source = locked ? null : SearchSource(out _);
            if (source == null)
            {
                var button = entry.GetReference<KButton>("ManageButton");
                button.gameObject.SetActive(true);
                button.isInteractable = false;
                Width(button.gameObject);
                button.GetComponentInChildren<LocText>().text = shown[i] == 0 ? MoonoTweaksMenu.Ui("NO_LIMIT").ToUpperInvariant() : Written(shown[i]);
                title.color = new Color(title.color.r, title.color.g, title.color.b, 0.55f);
                effect.gameObject.AddComponent<CanvasGroup>().alpha = 0.55f;
                return;
            }
            var copy = Instantiate(source.gameObject, toggle.transform.parent, worldPositionStays: false);
            copy.name = "Number";
            copy.transform.SetSiblingIndex(toggle.transform.GetSiblingIndex());
            copy.SetActive(true);
            Width(copy);
            var field = numbers[i] = copy.GetComponent<KInputTextField>();
            ClearEvents(field);
            field.contentType = TMP_InputField.ContentType.IntegerNumber;
            // (No minus sign, which an integer field takes.)
            field.onValidateInput = (text, at, c) => c >= '0' && c <= '9' ? c : '\0';
            field.characterLimit = Written(MoonoTweaksMenu.Ranges[i][1]).Length;
            if (field.placeholder != null && field.placeholder.GetComponent<TextMeshProUGUI>() is { } placeholder)
                placeholder.text = MoonoTweaksMenu.Ui("NO_LIMIT");
            ShowNumber(i);
            field.onValueChanged.AddListener(text =>
            {
                var range = MoonoTweaksMenu.Ranges[i];
                int number = Typed(text);
                if (number != 0 && (number < range[0] || number > range[1]) || number == shown[i]) return;
                shown[i] = number;
                Refresh();
            });
            field.onFocus = (System.Action)Delegate.Combine(field.onFocus, (System.Action)(() => isEditing = true));
            field.onEndEdit.AddListener(text =>
            {
                isEditing = false;
                var range = MoonoTweaksMenu.Ranges[i];
                int number = Typed(text);
                shown[i] = number == 0 ? 0 : Mathf.Clamp(number, range[0], range[1]);
                ShowNumber(i);
                Refresh();
            });
        }

        static void Width(GameObject control)
        {
            var size = control.GetComponent<LayoutElement>();
            if (size == null) size = control.AddComponent<LayoutElement>();
            size.minWidth = size.preferredWidth = 120f;
            size.flexibleWidth = 0f;
            size.minHeight = Mathf.Max(size.minHeight, 28f);
        }

        static string Written(int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        static int Typed(string text) => int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : 0;

        void ShowNumber(int i)
        {
            if (numbers[i] != null) numbers[i].SetTextWithoutNotify(shown[i] == 0 ? "" : Written(shown[i]));
        }

        /// A row's control shows its value.
        void Show(int i)
        {
            if (choiceButtons[i] != null) ShowChoice(i);
            else if (MoonoTweaksMenu.Ranges[i] != null) ShowNumber(i);
            else toggles[i].ChangeState(shown[i]);
        }

        /// A row's tooltip on one of its parts, set up and placed as `like` (at the pointer).
        static ToolTip RowTip(GameObject part, ToolTip like, string text)
        {
            var tip = part.GetComponent<ToolTip>();
            if (tip == null) tip = part.AddComponent<ToolTip>();
            tip.toolTipPosition = like.toolTipPosition;
            tip.tooltipPivot = like.tooltipPivot;
            tip.tooltipPositionOffset = like.tooltipPositionOffset;
            tip.parentPositionAnchor = like.parentPositionAnchor;
            tip.SizingSetting = like.SizingSetting;
            tip.WrapWidth = like.WrapWidth;
            tip.toolTip = text;
            return tip;
        }

        void ShowChoice(int i)
        {
            var label = choiceButtons[i].GetComponentInChildren<LocText>();
            label.text = MoonoTweaksMenu.Choices[i][shown[i]].ToUpperInvariant();
        }

        /// The game's small body text (style_bodyTextWhiteSmall: NotoSans-Regular, 12 pt, white),
        /// as its screens set prose under a GRAYSTROKE heading; null when it isn't loaded.
        static TextStyleSetting bodyStyle;
        static TextStyleSetting BodyStyle()
        {
            if (bodyStyle == null)
                foreach (var style in Resources.FindObjectsOfTypeAll<TextStyleSetting>())
                    if (style.name == "style_bodyTextWhiteSmall") bodyStyle = style;
            return bodyStyle;
        }

        /// A line of body text under a row's title: the title and a copy of it, restyled, stacked
        /// in the title's place.
        static LocText BodyLine(LocText title, string text)
        {
            var row = title.transform.parent;
            var stack = new GameObject("TitleAndEffect", typeof(RectTransform));
            stack.transform.SetParent(row, worldPositionStays: false);
            stack.transform.SetSiblingIndex(title.transform.GetSiblingIndex());
            var column = stack.AddComponent<VerticalLayoutGroup>();
            column.childControlWidth = column.childControlHeight = true;
            column.childForceExpandWidth = true;
            column.childForceExpandHeight = false;
            column.spacing = 2f;
            var layout = stack.AddComponent<LayoutElement>();
            layout.flexibleWidth = 1f;
            title.transform.SetParent(stack.transform, worldPositionStays: false);
            var line = Instantiate(title.gameObject, stack.transform, worldPositionStays: false).GetComponent<LocText>();
            line.name = "Effect";
            var style = BodyStyle();
            if (style != null)
            {
                line.textStyleSetting = style;
                line.ApplySettings();
                line.GetComponent<SetTextStyleSetting>()?.SetStyle(style);
            }
            else line.fontSize = 12;
            line.text = text;
            return line;
        }

        /// A line of text at the footer's left, beside its buttons (a copy of the rows' label): one
        /// line in the room the three buttons leave.
        void FooterNote(string text)
        {
            var source = entryPrefab.GetComponent<HierarchyReferences>().GetReference<LocText>("Version");
            var note = Instantiate(source.gameObject, close.transform.parent, worldPositionStays: false);
            note.name = "RestartNote";
            note.SetActive(true);
            var layout = note.GetComponent<LayoutElement>();
            if (layout == null) layout = note.AddComponent<LayoutElement>();
            layout.ignoreLayout = true;
            var rect = note.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 0f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 0.5f);
            rect.anchoredPosition = new Vector2(14f, 0f);
            rect.sizeDelta = new Vector2(360f, 0f);
            var label = note.GetComponent<LocText>();
            label.text = text;
            label.fontSize = 12;
            label.alignment = TMPro.TextAlignmentOptions.MidlineLeft;
            label.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
        }

        /// Moono's version at the title bar's left, small and dimmed (a copy of the rows' label, in
        /// the body font: the title's font draws a commit's "f" as a capital), clear of the
        /// centered title and of the close button at the right.
        void VersionLabel(string text)
        {
            var source = entryPrefab.GetComponent<HierarchyReferences>().GetReference<LocText>("Version");
            var bar = windowTitle.transform.parent;
            var copy = Instantiate(source.gameObject, bar, worldPositionStays: false);
            copy.name = "Version";
            var tip = copy.GetComponent<ToolTip>();
            if (tip != null) Destroy(tip);
            var layout = copy.GetComponent<LayoutElement>();
            if (layout == null) layout = copy.AddComponent<LayoutElement>();
            layout.ignoreLayout = true;
            var rect = copy.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 0f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 0.5f);
            rect.anchoredPosition = new Vector2(8f, 0f);
            rect.sizeDelta = new Vector2(200f, 0f);
            copy.SetActive(true);
            var label = copy.GetComponent<LocText>();
            label.text = text;
            label.fontSize = 11;
            label.alignment = TMPro.TextAlignmentOptions.MidlineLeft;
            label.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
            label.overflowMode = TMPro.TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
            // Dimmed white over the title bar's color (the rows' gray-blue is faint on it).
            copy.AddComponent<CanvasGroup>().alpha = 0.7f;
            label.color = Color.white;
        }

        static bool Differ(int[] a, int[] b)
        {
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return true;
            return false;
        }

        /// A row the player can change that is off its default.
        bool Changed(int i) => !Fixed(i) && shown[i] != MoonoTweaksMenu.Defaults[i];

        /// What the section's button does now: Reset section while a row is off its default; else,
        /// in a tweaks' section with a row on, Turn all off; else nothing (hidden).
        enum SectionDo { None, Reset, TurnAllOff }

        SectionDo ActionFor(int s)
        {
            var (_, first, end) = sections[s];
            bool changed = false, anyOn = false;
            for (int i = first; i < end; i++)
            {
                changed |= Changed(i);
                anyOn |= !Fixed(i) && MoonoTweaksMenu.Choices[i] == null && MoonoTweaksMenu.Ranges[i] == null && shown[i] != 0;
            }
            if (changed) return SectionDo.Reset;
            return !MoonoTweaksMenu.Options[first] && anyOn ? SectionDo.TurnAllOff : SectionDo.None;
        }

        void SectionAction()
        {
            if (query.Trim().Length > 0) return;
            var (_, first, end) = sections[section];
            var action = ActionFor(section);
            // (Which rows can change as the button was pressed: a row that needs another stays
            // as it is, as in the launcher, even when that row comes on.)
            var fixedNow = new bool[shown.Length];
            for (int i = first; i < end; i++) fixedNow[i] = Fixed(i);
            for (int i = first; i < end; i++)
            {
                if (fixedNow[i]) continue;
                if (action == SectionDo.Reset) shown[i] = MoonoTweaksMenu.Defaults[i];
                else if (action == SectionDo.TurnAllOff && MoonoTweaksMenu.Choices[i] == null && MoonoTweaksMenu.Ranges[i] == null) shown[i] = 0;
                else continue;
                Show(i);
            }
            Refresh();
        }

        /// "Restart to apply" shows once the choices differ from what this run has; Reset to
        /// defaults is available while a changeable row is off its default. The rows' "changed"
        /// marks, the sidebar's counts, and the pane's heading and section button follow.
        void Refresh()
        {
            for (int i = 0; i < shown.Length; i++) Gray(i);
            apply.gameObject.SetActive(Differ(shown, MoonoTweaksMenu.Running));
            bool offDefault = false;
            for (int i = 0; i < shown.Length; i++)
            {
                bool changed = Changed(i);
                offDefault |= changed;
                if (changedMarks[i].activeSelf == changed) continue;
                changedMarks[i].SetActive(changed);
                tips[i].toolTip = Tooltip(i, NeedsOther(i), changed);
            }
            reset.isInteractable = offDefault;
            if (sectionButtons == null) return;
            bool searching = query.Trim().Length > 0;
            for (int s = 0; s < sections.Count; s++)
            {
                var (_, first, end) = sections[s];
                int count = 0;
                bool changed = false;
                for (int i = first; i < end; i++)
                {
                    if (!searching || Matches(searchable[i], query)) count++;
                    changed |= Changed(i);
                }
                // A dot before the count marks a section with changes.
                sectionCounts[s].text = (changed ? $"<color=#{ChangedColor}>●</color>  " : "") + $"<color=#{CountColor}>{count}</color>";
            }
            if (searching)
            {
                paneTitle.text = string.Format(MoonoTweaksMenu.Ui("RESULTS_FOR"), query.Trim()).ToUpperInvariant();
                paneTitle.color = Color.white;
                paneNote.gameObject.SetActive(false);
                sectionAction.gameObject.SetActive(false);
                return;
            }
            int at = sections[section].First;
            paneTitle.text = MoonoTweaksMenu.Groups[at].ToUpperInvariant();
            paneTitle.color = MoonoTweaksMenu.ChangesGameplay[at] ? Util.ColorFromHex(Warning) : Color.white;
            paneNote.gameObject.SetActive(MoonoTweaksMenu.ChangesGameplay[at]);
            if (MoonoTweaksMenu.ChangesGameplay[at]) paneNote.text = MoonoTweaksMenu.Ui(MoonoTweaksMenu.BugFixes[at] ? "BUG_FIXES_NOTE" : "CHANGES_GAMEPLAY_NOTE");
            var action = ActionFor(section);
            sectionAction.gameObject.SetActive(action != SectionDo.None);
            if (action != SectionDo.None)
                sectionAction.GetComponentInChildren<LocText>().text = MoonoTweaksMenu.Ui(action == SectionDo.Reset ? "RESET_SECTION" : "TURN_ALL_OFF");
        }

        /// Every row the launch options did not set back to its default, as if toggled.
        void ResetToDefaults()
        {
            var fixedNow = new bool[shown.Length];
            for (int i = 0; i < shown.Length; i++) fixedNow[i] = Fixed(i);
            for (int i = 0; i < shown.Length; i++)
            {
                if (fixedNow[i]) continue;
                shown[i] = MoonoTweaksMenu.Defaults[i];
                Show(i);
            }
            Refresh();
        }

        /// The changeable rows to the settings file; false (after saying why) when it failed.
        bool SaveShown()
        {
            var ids = new List<string>();
            var values = new List<int>();
            for (int i = 0; i < shown.Length; i++)
            {
                if (MoonoTweaksMenu.Locked[i]) continue;
                ids.Add(MoonoTweaksMenu.Ids[i]);
                values.Add(shown[i]);
            }
            var error = MoonoTweaksMenu.Save(ids.ToArray(), values.ToArray());
            if (error != null)
            {
                KMod.Manager.Dialog(gameObject, Title, string.Format(MoonoTweaksMenu.Ui("SAVE_FAILED"), MoonoTweaksMenu.SettingsPath, error));
                return false;
            }
            for (int i = 0; i < shown.Length; i++)
                if (!MoonoTweaksMenu.Locked[i]) MoonoTweaksMenu.Saved[i] = shown[i];
            return true;
        }

        void Apply()
        {
            if (SaveShown()) App.instance.Restart();
        }

        /// Close (or Escape): the choices are kept; when they differ from this run's, the game's
        /// confirm dialog offers the restart that applies them.
        void Close()
        {
            if (Differ(shown, MoonoTweaksMenu.Saved) && !SaveShown()) return;
            if (Differ(MoonoTweaksMenu.Saved, MoonoTweaksMenu.Running))
                KMod.Manager.Dialog(gameObject, Title, MoonoTweaksMenu.Ui("SAVED_RESTART"),
                    UI.FRONTEND.MOD_DIALOGS.RESTART.OK, App.instance.Restart, MoonoTweaksMenu.Ui("LATER"), Deactivate);
            else Deactivate();
        }

        public override void OnKeyDown(KButtonEvent e)
        {
            if (!e.Consumed && e.TryConsume(global::Action.Escape)) Close();
            base.OnKeyDown(e);
        }
    }
}
