using HarmonyLib;
using KMod;
using UnityEngine;
using UnityEngine.UI;

namespace MenuWindowTestMod
{
    /// Opens a window over the main menu when the menu spawns (#166): a plain KScreen, not modal,
    /// under FrontEndManager as the game's front-end dialogs are, covering the middle and bottom
    /// of the screen as a mod's new-game window does. Its CloseButton closes it.
    public sealed class Mod : UserMod2
    {
        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            harmony.Patch(AccessTools.Method(typeof(MainMenu), "OnSpawn"), postfix: new HarmonyMethod(typeof(Mod), nameof(Open)));
        }

        static void Open()
        {
            if (FrontEndManager.Instance == null) return;
            var window = new GameObject("MenuWindowTest", typeof(RectTransform));
            window.SetActive(false);
            var rect = (RectTransform)window.transform;
            rect.SetParent(FrontEndManager.Instance.transform, false);
            rect.anchorMin = new Vector2(0.1f, 0.05f);
            rect.anchorMax = new Vector2(0.9f, 0.8f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            window.AddComponent<Image>().color = new Color(0.2f, 0.25f, 0.4f, 1f);

            var close = new GameObject("CloseButton", typeof(RectTransform));
            var closeRect = (RectTransform)close.transform;
            closeRect.SetParent(rect, false);
            closeRect.anchorMin = new Vector2(0.4f, 0.03f);
            closeRect.anchorMax = new Vector2(0.6f, 0.13f);
            closeRect.offsetMin = closeRect.offsetMax = Vector2.zero;
            var image = close.AddComponent<Image>();
            image.color = new Color(0.85f, 0.45f, 0.2f, 1f);
            var button = close.AddComponent<Button>();
            button.targetGraphic = image;

            var screen = window.AddComponent<WindowScreen>();
            button.onClick.AddListener(screen.Deactivate);
            window.SetActive(true);
            screen.Activate();
            Debug.Log("MenuWindowTest: window open");
        }
    }

    /// A KScreen that keeps KScreen's defaults: not modal, sort key 0.
    public sealed class WindowScreen : KScreen
    {
    }
}
