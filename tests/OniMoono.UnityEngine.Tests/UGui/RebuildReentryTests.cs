using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Xunit;

namespace OniMoono.Tests.UGui
{
    /// Changes made from inside the canvas update (layout and graphic rebuilds, the handlers they
    /// fire) and the controls' edge cases: none may log an error where Unity logs none. ONI's
    /// KCrashReporter treats every logged error as a crash (with mods, the error dialog), so an
    /// error only this engine logs is a crash only Moono has (#189).
    public class RebuildReentryTests : UGuiTest
    {
        public RebuildReentryTests() => UseGameAssets();

        /// The errors, exceptions and assertions logged while `body` runs.
        internal static List<string> Errors(System.Action body)
        {
            var errors = new List<string>();
            void Log(string message, string stack, LogType type)
            {
                if (type is LogType.Error or LogType.Exception or LogType.Assert) errors.Add(type + ": " + message + "\n" + stack);
            }
            Application.logMessageReceived += Log;
            try { body(); }
            finally { Application.logMessageReceived -= Log; }
            return errors;
        }

        static DefaultControls.Resources Sprites() => new()
        {
            standard = NewSprite(8, 8, new Vector4(2, 2, 2, 2)), background = NewSprite(8, 8, new Vector4(2, 2, 2, 2)),
            inputField = NewSprite(8, 8), knob = NewSprite(8, 8), checkmark = NewSprite(8, 8),
            dropdown = NewSprite(8, 8), mask = NewSprite(8, 8),
        };

        static T Under<T>(GameObject go, Transform parent) where T : Component
        {
            go.transform.SetParent(parent, false);
            return go.GetComponent<T>();
        }

        static TextMeshProUGUI Tmp(Transform parent, string text, float width = 100f, float height = 30f)
        {
            TmpTestSupport.LoadGameData();
            var rt = NewRect("Label", parent, width, height);
            var t = rt.gameObject.AddComponent<TextMeshProUGUI>();
            t.font = TmpTestSupport.Graystroke;
            t.fontSize = 14f;
            t.text = text;
            return t;
        }

        /// A scroll view whose content is a vertical layout group sized by a ContentSizeFitter.
        static ScrollRect FittedScrollView(Canvas canvas)
        {
            var scroll = Under<ScrollRect>(DefaultControls.CreateScrollView(Sprites()), canvas.transform);
            var content = scroll.content;
            var group = content.gameObject.AddComponent<VerticalLayoutGroup>();
            group.childControlHeight = true;
            group.childForceExpandHeight = false;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return scroll;
        }

        static GameObject Row(ScrollRect scroll, string text)
        {
            var row = NewRect("Row", scroll.content, 100, 40, typeof(Image), typeof(LayoutElement));
            row.GetComponent<LayoutElement>().preferredHeight = 40f;
            Tmp(row, text);
            return row.gameObject;
        }

        [Fact]
        public void AFittedScrollViewGrowsShrinksAndScrollsQuietly()
        {
            var canvas = NewCanvas();
            var scroll = FittedScrollView(canvas);
            var rows = new List<GameObject>();
            var errors = Errors(() =>
            {
                for (int i = 0; i < 10; i++)
                {
                    rows.Add(Row(scroll, "Row " + i));
                    Frame();
                }
                Frame();
                Assert.True(scroll.verticalScrollbar.gameObject.activeSelf);
                scroll.verticalNormalizedPosition = 0f;
                Frame();
                scroll.verticalScrollbar.value = 0.5f;
                Frame();
                foreach (var r in rows) Object.Destroy(r);
                Frame();
                Frame();
            });
            Assert.Empty(errors);
            Assert.False(scroll.verticalScrollbar.gameObject.activeSelf);
        }

        // Mod-shaped: a scrollbar's onValueChanged, which the scroll rect fires in its PostLayout
        // rebuild, writes texts and colors and shows objects; the scroll rect's own
        // onValueChanged (LateUpdate) also hides them and rebuilds the content's layout.
        [Fact]
        public void ScrollListenersThatChangeGraphicsLogNothing()
        {
            var canvas = NewCanvas();
            var scroll = FittedScrollView(canvas);
            var label = Tmp(canvas.transform, "0");
            var legacy = NewRect("Legacy", canvas.transform, 100, 20, typeof(Text)).GetComponent<Text>();
            legacy.font = UnityEngine.Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var marker = NewRect("Marker", canvas.transform, 10, 10, typeof(Image)).GetComponent<Image>();
            var extra = NewRect("Extra", canvas.transform, 10, 10, typeof(Image));
            extra.gameObject.SetActive(false);
            int calls = 0;
            scroll.verticalScrollbar.onValueChanged.AddListener(v =>
            {
                calls++;
                label.text = v.ToString("0.00");
                legacy.text = v.ToString("0.00");
                marker.color = new Color(v, 1 - v, 0.5f);
                ((RectTransform)marker.transform).sizeDelta = new Vector2(10 + v * 10, 10);
                extra.gameObject.SetActive(true);
            });
            scroll.onValueChanged.AddListener(p =>
            {
                extra.gameObject.SetActive(p.y > 0.5f);
                LayoutRebuilder.ForceRebuildLayoutImmediate(scroll.content);
            });
            var errors = Errors(() =>
            {
                for (int i = 0; i < 8; i++)
                {
                    Row(scroll, "Row " + i);
                    Frame();
                }
                scroll.verticalNormalizedPosition = 0.3f;
                Frame();
                scroll.verticalScrollbar.value = 0.9f;
                Frame();
                Frame();
            });
            Assert.Empty(errors);
            Assert.True(calls > 0);
        }

        // A slider in a layout group: resized by the layout, it moves its handle and fill in the
        // layout rebuild; its listener resizes a layout element and writes a text.
        [Fact]
        public void ASliderResizedByItsLayoutGroupLogsNothing()
        {
            var canvas = NewCanvas();
            var row = NewRect("Row", canvas.transform, 300, 40, typeof(HorizontalLayoutGroup));
            var slider = Under<Slider>(DefaultControls.CreateSlider(Sprites()), row);
            var label = Tmp(row, "0");
            var element = label.gameObject.AddComponent<LayoutElement>();
            slider.onValueChanged.AddListener(v =>
            {
                label.text = v.ToString("0.00");
                element.preferredWidth = 50 + v * 100;
            });
            var errors = Errors(() =>
            {
                Frame();
                for (int i = 0; i <= 4; i++)
                {
                    slider.value = i / 4f;
                    Frame();
                }
                row.sizeDelta = new Vector2(500, 40);
                Frame();
                slider.minValue = 5;
                slider.maxValue = 1;
                Frame();
                slider.value = float.NaN;
                Frame();
            });
            Assert.Empty(errors);
        }

        // A legacy dropdown: shown, its options replaced by its own listener, its value set out
        // of range and with no options, shown with no options.
        [Fact]
        public void DropdownOptionsChangedFromItsListenerLogNothing()
        {
            new GameObject("EventSystem", typeof(EventSystem));
            var canvas = NewCanvas();
            canvas.gameObject.AddComponent<GraphicRaycaster>();
            var dropdown = Under<Dropdown>(DefaultControls.CreateDropdown(Sprites()), canvas.transform);
            dropdown.ClearOptions();
            dropdown.AddOptions(new List<string> { "a", "b", "c" });
            dropdown.onValueChanged.AddListener(v =>
            {
                dropdown.ClearOptions();
                dropdown.AddOptions(new List<string> { "x", "y" });
                dropdown.RefreshShownValue();
            });
            var errors = Errors(() =>
            {
                Frame();
                dropdown.Show();
                Frame();
                Frame();
                dropdown.value = 2;
                Frame();
                dropdown.value = 99;
                dropdown.value = -5;
                Frame();
                dropdown.Hide();
                Frame();
                Frame();
                dropdown.ClearOptions();
                dropdown.value = 3;
                dropdown.Show();
                Frame();
                dropdown.Hide();
                for (int i = 0; i < 20; i++) Frame(0.05f);
            });
            Assert.Empty(errors);
        }

        // Toggles joining a group while inactive or before it is enabled, a listener that turns
        // another toggle on, the group disabled and destroyed while toggles are on.
        [Fact]
        public void ToggleGroupEdgeCasesLogNothing()
        {
            var canvas = NewCanvas();
            var groupGo = NewRect("Group", canvas.transform, 100, 100);
            var group = groupGo.gameObject.AddComponent<ToggleGroup>();
            var toggles = new List<Toggle>();
            for (int i = 0; i < 3; i++) toggles.Add(Under<Toggle>(DefaultControls.CreateToggle(Sprites()), groupGo));
            toggles[2].gameObject.SetActive(false);
            var errors = Errors(() =>
            {
                foreach (var t in toggles) t.group = group;
                toggles[0].isOn = true;
                toggles[1].onValueChanged.AddListener(on => { if (on) toggles[0].isOn = true; });
                toggles[1].isOn = true;
                toggles[2].isOn = true;
                toggles[2].gameObject.SetActive(true);
                Frame();
                group.enabled = false;
                toggles[1].isOn = true;
                toggles[0].isOn = true;
                group.enabled = true;
                Frame();
                group.allowSwitchOff = false;
                toggles[0].isOn = false;
                Object.DestroyImmediate(group);
                toggles[1].isOn = true;
                toggles[2].isOn = false;
                Frame();
            });
            Assert.Empty(errors);
        }

        // Auto-sized texts in a fitted layout, changed every frame, under a RectMask2D.
        [Fact]
        public void AutoSizedTextsInAFittedLayoutLogNothing()
        {
            var canvas = NewCanvas();
            var box = NewRect("Box", canvas.transform, 200, 100, typeof(RectMask2D), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            box.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var texts = new List<TextMeshProUGUI>();
            for (int i = 0; i < 3; i++)
            {
                var t = Tmp(box, "text");
                t.enableAutoSizing = true;
                t.fontSizeMin = 6;
                t.fontSizeMax = 30;
                t.overflowMode = i == 0 ? TextOverflowModes.Ellipsis : i == 1 ? TextOverflowModes.Truncate : TextOverflowModes.Overflow;
                texts.Add(t);
            }
            var errors = Errors(() =>
            {
                for (int f = 0; f < 8; f++)
                {
                    foreach (var t in texts) t.text = new string('w', 1 + f * 7) + " end";
                    box.sizeDelta = new Vector2(200 - f * 20, box.sizeDelta.y);
                    Frame();
                }
            });
            Assert.Empty(errors);
        }

        // Mod-shaped TMP_InputField listeners: onValueChanged rewrites the text (a digits-only
        // filter) and resizes a layout element; onEndEdit hides the field's panel and destroys the
        // field.
        [Fact]
        public void InputFieldListenersThatRewriteAndDestroyLogNothing()
        {
            var field = TmpInputTests.NewField(120f);
            var panel = new GameObject("Panel", typeof(RectTransform));
            panel.transform.SetParent(field.transform.parent, false);
            field.transform.SetParent(panel.transform, false);
            var element = field.gameObject.AddComponent<LayoutElement>();
            panel.AddComponent<HorizontalLayoutGroup>();
            field.onValueChanged.AddListener(v =>
            {
                string digits = System.Text.RegularExpressions.Regex.Replace(v, "[^0-9]", "");
                if (digits != v) field.text = digits;
                element.preferredWidth = 50 + digits.Length * 10;
            });
            field.onEndEdit.AddListener(_ =>
            {
                panel.SetActive(false);
                Object.Destroy(field.gameObject);
            });
            var errors = Errors(() =>
            {
                Frame();
                EventSystem.current.SetSelectedGameObject(field.gameObject);
                field.ActivateInputField();
                Frame();
                Frame();
                foreach (char c in "12a34b5678901234567890")
                {
                    Event.Enqueue(new Event { type = EventType.KeyDown, keyCode = KeyCode.None, character = c });
                    Frame();
                }
                Event.Enqueue(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return, character = '\n' });
                Frame();
                Frame();
            });
            Assert.Empty(errors);
            Assert.True(field == null);
        }

        // A mod's layout controller that, while the layout rebuild sets its size, enables a
        // scroll rect and gives it a new content: in the original neither logs (UnityProbe
        // rebuilddirty).
        sealed class EnablesScroll : UIBehaviour, ILayoutSelfController
        {
            public ScrollRect Target;
            public RectTransform Spare;
            public int Calls;
            public void SetLayoutHorizontal() { }
            public void SetLayoutVertical()
            {
                if (Target == null) return;
                Calls++;
                Target.enabled = true;
                Target.content = Target.content == Spare ? (RectTransform)Target.viewport.GetChild(0) : Spare;
            }
        }

        [Fact]
        public void AScrollRectEnabledFromTheLayoutRebuildLogsNothing()
        {
            var canvas = NewCanvas();
            var other = Under<ScrollRect>(DefaultControls.CreateScrollView(Sprites()), canvas.transform);
            var spare = NewRect("Spare", other.viewport, 100, 300);
            other.enabled = false;
            var controller = NewRect("Controller", canvas.transform, 50, 50).gameObject.AddComponent<EnablesScroll>();
            Frame();
            controller.Target = other;
            controller.Spare = spare;
            var errors = Errors(() =>
            {
                LayoutRebuilder.MarkLayoutForRebuild((RectTransform)controller.transform);
                Frame();
                Frame();
            });
            Assert.Empty(errors);
            Assert.True(controller.Calls > 0);
            Assert.True(other.enabled);
            Assert.Same(spare, other.content);
        }

        // UI built from a component's OnEnable activated by a handler in the layout rebuild.
        sealed class BuildsOnEnable : MonoBehaviour
        {
            void OnEnable()
            {
                var rt = NewRect("Built", transform, 20, 20, typeof(Image));
                Tmp(rt, "built");
            }
        }

        [Fact]
        public void UiBuiltInOnEnableDuringTheLayoutRebuildLogsNothing()
        {
            var canvas = NewCanvas();
            var scroll = FittedScrollView(canvas);
            var holder = NewRect("Holder", canvas.transform, 50, 50);
            holder.gameObject.SetActive(false);
            holder.gameObject.AddComponent<BuildsOnEnable>();
            scroll.verticalScrollbar.onValueChanged.AddListener(_ => holder.gameObject.SetActive(true));
            var errors = Errors(() =>
            {
                for (int i = 0; i < 8; i++)
                {
                    Row(scroll, "Row " + i);
                    Frame();
                }
                Frame();
            });
            Assert.Empty(errors);
            Assert.True(holder.gameObject.activeSelf);
        }

        // Masks: a RectMask2D and a stencil Mask nested; the culled state's listener toggles a
        // sibling's activity and color.
        [Fact]
        public void CullStateListenersLogNothing()
        {
            var canvas = NewCanvas();
            var outer = NewRect("Outer", canvas.transform, 100, 100, typeof(Image), typeof(Mask));
            var inner = NewRect("Inner", outer, 80, 80, typeof(RectMask2D));
            var item = NewRect("Item", inner, 20, 20, typeof(Image)).GetComponent<Image>();
            var text = Tmp(inner, "moving");
            var other = NewRect("Other", canvas.transform, 10, 10, typeof(Image)).GetComponent<Image>();
            item.onCullStateChanged.AddListener(culled =>
            {
                other.color = culled ? Color.red : Color.green;
                other.gameObject.SetActive(!culled);
            });
            text.onCullStateChanged.AddListener(culled => other.color = culled ? Color.blue : Color.white);
            var errors = Errors(() =>
            {
                for (int i = 0; i < 6; i++)
                {
                    float x = i % 2 == 0 ? 500f : 0f;
                    ((RectTransform)item.transform).anchoredPosition = new Vector2(x, 0);
                    text.rectTransform.anchoredPosition = new Vector2(x, 0);
                    Frame();
                }
                text.text = "changed and moved";
                text.rectTransform.anchoredPosition = new Vector2(500, 0);
                Frame();
                Frame();
            });
            Assert.Empty(errors);
        }
    }
}
