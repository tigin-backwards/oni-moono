using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Xunit;

namespace OniMoono.Tests.UGui
{
    /// Inputs Unity draws, lays out or ignores without a word: none may log an error or throw
    /// here (an error is a crash in ONI, see RebuildReentryTests).
    public class OddInputTests : UGuiTest
    {
        public OddInputTests() => UseGameAssets();

        static List<string> Errors(System.Action body) => RebuildReentryTests.Errors(body);

        static readonly Vector2[] OddSizes = { new(-20, -20), Vector2.zero, new(0.001f, 5000), new(1e6f, 1e6f) };

        [Fact]
        public void ImagesOfEveryTypeWithOddSizesAndValues()
        {
            var canvas = NewCanvas();
            var bordered = NewSprite(16, 16, new Vector4(4, 4, 4, 4));
            var images = new List<Image>();
            foreach (Image.Type type in System.Enum.GetValues(typeof(Image.Type)))
                foreach (var sprite in new[] { null, bordered, NewSprite(4, 4) })
                    foreach (var size in OddSizes)
                    {
                        // Unity logs "Too many sprite tiles" for this one, as documented.
                        if (type == Image.Type.Tiled && size.x > 1e5f) continue;
                        var image = NewRect("Image", canvas.transform, size.x, size.y, typeof(Image)).GetComponent<Image>();
                        image.sprite = sprite;
                        image.type = type;
                        image.preserveAspect = true;
                        images.Add(image);
                    }
            var errors = Errors(() =>
            {
                Frame();
                foreach (var image in images)
                {
                    image.fillAmount = -1f;
                    image.fillMethod = Image.FillMethod.Radial360;
                    image.pixelsPerUnitMultiplier = 0f;
                    image.fillCenter = false;
                }
                Frame();
                foreach (var image in images)
                {
                    image.fillAmount = 2f;
                    image.pixelsPerUnitMultiplier = -3f;
                    image.SetNativeSize();
                }
                Frame();
            });
            Assert.Empty(errors);
        }

        [Fact]
        public void TextsWithOddFontsSizesAndRects()
        {
            TmpTestSupport.LoadGameData();
            var canvas = NewCanvas();
            var texts = new List<Graphic>();
            foreach (var size in OddSizes)
            {
                var legacy = NewRect("Legacy", canvas.transform, size.x, size.y, typeof(Text)).GetComponent<Text>();
                legacy.text = "some legacy text";
                texts.Add(legacy);
                var noFont = NewRect("NoFont", canvas.transform, size.x, size.y, typeof(Text)).GetComponent<Text>();
                noFont.font = null;
                noFont.text = "no font";
                texts.Add(noFont);
                var tmp = NewRect("Tmp", canvas.transform, size.x, size.y, typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
                tmp.font = TmpTestSupport.Graystroke;
                tmp.text = "some <b>rich</b> text that wraps and wraps";
                tmp.enableAutoSizing = true;
                texts.Add(tmp);
            }
            var errors = Errors(() =>
            {
                Frame();
                foreach (var g in texts)
                {
                    if (g is Text t)
                    {
                        t.fontSize = 0;
                        t.resizeTextForBestFit = true;
                        t.text = "";
                    }
                    else if (g is TextMeshProUGUI m)
                    {
                        m.enableAutoSizing = false;
                        m.fontSize = 0f;
                        m.maxVisibleCharacters = -1;
                        m.characterSpacing = 1e6f;
                        m.text = "<color=red></color>";
                    }
                }
                Frame();
                foreach (var g in texts)
                {
                    if (g is TextMeshProUGUI m)
                    {
                        m.fontSize = -5f;
                        m.text = "neg\nsize";
                        m.overflowMode = TextOverflowModes.Page;
                        m.pageToDisplay = 99;
                    }
                }
                Frame();
            });
            Assert.Empty(errors);
        }

        [Fact]
        public void LayoutGroupsWithOddSettings()
        {
            var canvas = NewCanvas();
            var grid = NewRect("Grid", canvas.transform, 200, 200, typeof(GridLayoutGroup)).GetComponent<GridLayoutGroup>();
            var row = NewRect("Row", canvas.transform, 200, 50, typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter)).GetComponent<HorizontalLayoutGroup>();
            row.GetComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            var column = NewRect("Column", canvas.transform, 0, 0, typeof(VerticalLayoutGroup)).GetComponent<VerticalLayoutGroup>();
            var elements = new List<LayoutElement>();
            foreach (var parent in new Transform[] { grid.transform, row.transform, column.transform })
                for (int i = 0; i < 3; i++)
                    elements.Add(NewRect("Cell", parent, 10, 10, typeof(Image), typeof(LayoutElement)).GetComponent<LayoutElement>());
            var errors = Errors(() =>
            {
                Frame();
                grid.cellSize = Vector2.zero;
                grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
                grid.constraintCount = 0;
                grid.spacing = new Vector2(-50, -50);
                row.spacing = -100;
                row.padding = new RectOffset(-10, -10, -10, -10);
                column.childAlignment = (TextAnchor)42;
                foreach (var e in elements)
                {
                    e.preferredWidth = -7;
                    e.flexibleWidth = 1e9f;
                    e.minHeight = 1e9f;
                }
                Frame();
                grid.cellSize = new Vector2(-10, -10);
                grid.constraint = GridLayoutGroup.Constraint.FixedRowCount;
                foreach (var e in elements) e.ignoreLayout = true;
                Frame();
                foreach (var e in elements) Object.Destroy(e.gameObject);
                Frame();
            });
            Assert.Empty(errors);
        }

        [Fact]
        public void ScrollRectsWithOddSetups()
        {
            var canvas = NewCanvas();
            var resources = new DefaultControls.Resources();
            var a = DefaultControls.CreateScrollView(resources).GetComponent<ScrollRect>();
            a.transform.SetParent(canvas.transform, false);
            var b = DefaultControls.CreateScrollView(resources).GetComponent<ScrollRect>();
            b.transform.SetParent(canvas.transform, false);
            var c = DefaultControls.CreateScrollView(resources).GetComponent<ScrollRect>();
            c.transform.SetParent(canvas.transform, false);
            var errors = Errors(() =>
            {
                // Read and set before its first layout.
                a.verticalNormalizedPosition = 0.5f;
                _ = a.normalizedPosition;
                Frame();
                a.content = a.viewport;
                b.content = null;
                b.horizontalScrollbar = null;
                b.verticalScrollbar = null;
                c.content.sizeDelta = Vector2.zero;
                c.elasticity = 0f;
                c.decelerationRate = 0f;
                Frame();
                c.normalizedPosition = new Vector2(float.NaN, 2f);
                c.velocity = new Vector2(1e6f, -1e6f);
                Frame();
                c.verticalScrollbar.size = float.NaN;
                c.verticalScrollbar.numberOfSteps = 1;
                c.verticalScrollbar.value = -3;
                Frame();
                // The content destroyed: its scrollbars are left alone (Unity throws there too).
                Object.Destroy(c.content.gameObject);
                Frame();
                b.content = (RectTransform)new GameObject("Late content", typeof(RectTransform)).transform;
                b.content.SetParent(b.viewport, false);
                Frame();
            });
            Assert.Empty(errors);
        }

        // ----- Pointer targets destroyed or hidden mid-gesture -----

        sealed class Hides : MonoBehaviour, IPointerDownHandler, IBeginDragHandler, IDragHandler, IEndDragHandler
        {
            public System.Action<string> On;
            public void OnPointerDown(PointerEventData e) => On?.Invoke("down");
            public void OnBeginDrag(PointerEventData e) => On?.Invoke("begin");
            public void OnDrag(PointerEventData e) => On?.Invoke("drag");
            public void OnEndDrag(PointerEventData e) => On?.Invoke("end");
        }

        static readonly Vector2 Centre = new(512f, 384f);

        static TestInput NewInput()
        {
            var esGo = new GameObject("EventSystem");
            esGo.AddComponent<EventSystem>();
            var input = esGo.AddComponent<TestInput>();
            esGo.AddComponent<StandaloneInputModule>().inputOverride = input;
            input.Mouse = new Vector2(-50f, -50f);
            return input;
        }

        static void Press(TestInput input, Vector2 at, Vector2 to)
        {
            input.Mouse = at;
            Frame();
            input.Down = input.Held = true;
            Frame();
            input.Down = false;
            for (int i = 1; i <= 3; i++)
            {
                input.Mouse = Vector2.Lerp(at, to, i / 3f);
                Frame();
            }
            input.Held = false;
            input.Up = true;
            Frame();
            input.Up = false;
            Frame();
        }

        [Theory]
        [InlineData("click-destroy")]
        [InlineData("click-destroy-now")]
        [InlineData("click-hide")]
        [InlineData("down-hide")]
        [InlineData("down-destroy-now")]
        [InlineData("begin-hide")]
        [InlineData("drag-destroy-now")]
        [InlineData("end-destroy-now")]
        public void PointerTargetsRemovedMidGestureLogNothing(string what)
        {
            var input = NewInput();
            var canvas = NewCanvas();
            canvas.gameObject.AddComponent<GraphicRaycaster>();
            var panel = NewRect("Panel", canvas.transform, 400, 300, typeof(Image));
            var button = NewRect("Button", panel, 200, 100, typeof(Image), typeof(Button)).GetComponent<Button>();
            var target = button.gameObject.AddComponent<Hides>();
            string[] parts = what.Split('-', 2);
            void Act()
            {
                switch (parts[1])
                {
                    case "destroy": Object.Destroy(panel.gameObject); break;
                    case "destroy-now": Object.DestroyImmediate(panel.gameObject); break;
                    case "hide": panel.gameObject.SetActive(false); break;
                }
            }
            if (parts[0] == "click") button.onClick.AddListener(Act);
            else target.On = e => { if (e == parts[0]) Act(); };
            Frame();
            var errors = Errors(() =>
            {
                Press(input, Centre, Centre + (parts[0] == "click" ? Vector2.zero : new Vector2(60, 0)));
                input.Mouse = Centre + new Vector2(5, 5);
                Frame();
                Frame();
            });
            Assert.Empty(errors);
        }

        [Fact]
        public void TheSelectedObjectDestroyedLeavesSubmitAndNavigationQuiet()
        {
            var input = NewInput();
            var canvas = NewCanvas();
            canvas.gameObject.AddComponent<GraphicRaycaster>();
            var button = NewRect("Button", canvas.transform, 200, 100, typeof(Image), typeof(Button)).GetComponent<Button>();
            var errors = Errors(() =>
            {
                EventSystem.current.SetSelectedGameObject(button.gameObject);
                Frame();
                Object.DestroyImmediate(button.gameObject);
                Frame();
                Frame();
                EventSystem.current.SetSelectedGameObject(null);
                Frame();
            });
            Assert.Empty(errors);
        }
    }
}
