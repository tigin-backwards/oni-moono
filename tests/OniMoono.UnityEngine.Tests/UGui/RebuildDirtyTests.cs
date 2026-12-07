using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Xunit;

namespace OniMoono.Tests.UGui
{
    /// Changes made from inside the graphic and the layout rebuild, and which of them log an
    /// error, as UnityProbe's rebuilddirty scenario measured them in the original
    /// (tools/UnityProbe/RebuildDirty.cs, tests/e2e/probe-rebuilddirty.yaml).
    public class RebuildDirtyTests : UGuiTest
    {
        public RebuildDirtyTests() => UseGameAssets();

        sealed class Hook : ICanvasElement
        {
            public Transform Root;
            public CanvasUpdate When;
            public Action Act;
            public Transform transform => Root;
            public void Rebuild(CanvasUpdate executing)
            {
                if (executing != When || Act == null) return;
                var a = Act;
                Act = null;
                a();
            }
            public void LayoutComplete() { }
            public void GraphicUpdateComplete() { }
            public bool IsDestroyed() => Root == null;
        }

        Canvas canvas;
        TextMeshProUGUI tmp, tmpOff, tmpOn;
        Image img, imgOff, imgOn;
        Text txt;
        ScrollRect scroll, scroll2;
        RectTransform content2a, content2b;
        VerticalLayoutGroup vlg;
        Mask mask;
        RectMask2D rectMask;
        CanvasGroup group;
        Canvas nested;

        RectTransform Rect(string name, float w, float h) => NewRect(name, canvas.transform, w, h);

        TextMeshProUGUI Tmp(string name)
        {
            var t = Rect(name, 100, 30).gameObject.AddComponent<TextMeshProUGUI>();
            t.font = TmpTestSupport.Graystroke;
            t.fontSize = 14;
            t.text = name;
            return t;
        }

        Image Img(string name) => Rect(name, 30, 30).gameObject.AddComponent<Image>();

        List<(string name, Action act, Action reset)> Actions()
        {
            int k = 0;
            return new List<(string, Action, Action)>
            {
                ("tmp.text", () => tmp.text = "t" + (++k), null),
                ("tmp.color", () => tmp.color = new Color(1f, (k++ % 2) * 0.5f, 0f), null),
                ("tmp.fontSize", () => tmp.fontSize += 1, null),
                ("tmp.size", () => tmp.rectTransform.sizeDelta += new Vector2(5, 0), null),
                ("tmp.move", () => tmp.rectTransform.anchoredPosition += new Vector2(1, 0), null),
                ("tmp.SetVerticesDirty", () => tmp.SetVerticesDirty(), null),
                ("tmp.SetMaterialDirty", () => tmp.SetMaterialDirty(), null),
                ("tmp.SetLayoutDirty", () => tmp.SetLayoutDirty(), null),
                ("tmp.SetAllDirty", () => tmp.SetAllDirty(), null),
                ("tmp.ForceMeshUpdate", () => { tmp.text = "f" + (++k); tmp.ForceMeshUpdate(); }, null),
                ("tmp.KForceUpdateDirty", () => { tmp.text = "k" + (++k); tmp.KForceUpdateDirty(); }, null),
                ("tmpOff.hide", () => tmpOff.gameObject.SetActive(false), () => tmpOff.gameObject.SetActive(true)),
                ("tmpOn.show", () => tmpOn.gameObject.SetActive(true), () => tmpOn.gameObject.SetActive(false)),
                ("img.color", () => img.color = new Color(1f, (k++ % 2) * 0.5f, 0f), null),
                ("img.size", () => img.rectTransform.sizeDelta += new Vector2(1, 0), null),
                ("img.SetMaterialDirty", () => img.SetMaterialDirty(), null),
                ("imgOff.hide", () => imgOff.gameObject.SetActive(false), () => imgOff.gameObject.SetActive(true)),
                ("imgOn.show", () => imgOn.gameObject.SetActive(true), () => imgOn.gameObject.SetActive(false)),
                ("img.disable", () => img.enabled = false, () => img.enabled = true),
                ("txt.text", () => txt.text = "x" + (++k), null),
                ("new.img", () => Img("NewImg"), null),
                ("new.tmp", () => Tmp("NewTmp"), null),
                ("scroll.enable", () => scroll.enabled = true, () => scroll.enabled = false),
                ("scroll.content", () => scroll2.content = scroll2.content == content2a ? content2b : content2a, null),
                ("scroll.disable", () => scroll2.enabled = false, () => scroll2.enabled = true),
                ("vlg.enable", () => vlg.enabled = true, () => vlg.enabled = false),
                ("mask.enable", () => mask.enabled = true, () => mask.enabled = false),
                ("rectmask.enable", () => rectMask.enabled = true, () => rectMask.enabled = false),
                ("group.alpha", () => group.alpha = group.alpha > 0.5f ? 0.3f : 1f, null),
                ("canvas.enable", () => nested.enabled = true, () => nested.enabled = false),
            };
        }

        void Setup()
        {
            TmpTestSupport.LoadGameData();
            canvas = NewCanvas("RdCanvas");
            tmp = Tmp("Tmp");
            tmpOff = Tmp("TmpOff");
            tmpOn = Tmp("TmpOn");
            tmpOn.gameObject.SetActive(false);
            img = Img("Img");
            imgOff = Img("ImgOff");
            imgOn = Img("ImgOn");
            imgOn.gameObject.SetActive(false);
            txt = Rect("Txt", 100, 30).gameObject.AddComponent<Text>();
            txt.font = UnityEngine.Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            txt.text = "txt";
            var view = Rect("Scroll", 60, 60);
            var content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(view, false);
            scroll = view.gameObject.AddComponent<ScrollRect>();
            scroll.content = (RectTransform)content.transform;
            scroll.enabled = false;
            var view2 = Rect("Scroll2", 60, 60);
            content2a = NewRect("Content2a", view2, 100, 100);
            content2b = NewRect("Content2b", view2, 100, 100);
            scroll2 = view2.gameObject.AddComponent<ScrollRect>();
            scroll2.content = content2a;
            var box = Rect("Box", 60, 60);
            vlg = box.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.enabled = false;
            NewRect("InBox", box, 100, 100, typeof(Image));
            var masked = Img("Masked");
            mask = masked.gameObject.AddComponent<Mask>();
            mask.enabled = false;
            NewRect("MaskedChild", masked.transform, 100, 100, typeof(Image));
            var clip = Rect("Clip", 60, 60);
            rectMask = clip.gameObject.AddComponent<RectMask2D>();
            rectMask.enabled = false;
            NewRect("Clipped", clip, 100, 100, typeof(Image));
            var grouped = Img("Grouped");
            group = grouped.gameObject.AddComponent<CanvasGroup>();
            var sub = Rect("Sub", 60, 60);
            nested = sub.gameObject.AddComponent<Canvas>();
            nested.enabled = false;
            NewRect("InSub", sub, 100, 100, typeof(Image));
            for (int i = 0; i < 3; i++) Frame();
        }

        static void InRebuild(string phase, Hook hook, Action act)
        {
            hook.When = phase == "graphic" ? CanvasUpdate.PreRender : CanvasUpdate.PostLayout;
            hook.Act = act;
            if (phase == "graphic") CanvasUpdateRegistry.RegisterCanvasElementForGraphicRebuild(hook);
            else CanvasUpdateRegistry.RegisterCanvasElementForLayoutRebuild(hook);
            Frame();
            Frame();
        }

        /// "phase action errors" for each action, as the probe prints them.
        string Run()
        {
            Setup();
            var hook = new Hook { Root = canvas.transform };
            var lines = new StringBuilder();
            foreach (var phase in new[] { "graphic", "layout" })
                foreach (var (name, act, reset) in Actions())
                {
                    var errors = RebuildReentryTests.Errors(() => InRebuild(phase, hook, act));
                    lines.Append(phase).Append(' ').Append(name).Append(' ').Append(errors.Count).Append('\n');
                    reset?.Invoke();
                    Frame();
                    Frame();
                }
            return lines.ToString();
        }

        /// Measured in the original (U60 766087, Linux player): the errors each change logs.
        /// TextMeshPro texts log nothing in either rebuild; Images, legacy Text and removals log
        /// as uGUI's registry does; a ScrollRect enabled or given a content in the layout rebuild
        /// logs nothing.
        static readonly string[] Measured =
        {
            "graphic tmp.text 0",
            "graphic tmp.color 0",
            "graphic tmp.fontSize 0",
            "graphic tmp.size 0",
            "graphic tmp.move 0",
            "graphic tmp.SetVerticesDirty 0",
            "graphic tmp.SetMaterialDirty 0",
            "graphic tmp.SetLayoutDirty 0",
            "graphic tmp.SetAllDirty 0",
            "graphic tmp.ForceMeshUpdate 0",
            "graphic tmp.KForceUpdateDirty 0",
            "graphic tmpOff.hide 1",
            "graphic tmpOn.show 0",
            "graphic img.color 1",
            "graphic img.size 1",
            "graphic img.SetMaterialDirty 1",
            "graphic imgOff.hide 1",
            "graphic imgOn.show 3",
            "graphic img.disable 1",
            "graphic txt.text 1",
            "graphic new.img 3",
            "graphic new.tmp 0",
            "graphic scroll.enable 0",
            "graphic scroll.content 0",
            "graphic scroll.disable 1",
            "graphic vlg.enable 0",
            "graphic mask.enable 2",
            "graphic rectmask.enable 0",
            "graphic group.alpha 0",
            "graphic canvas.enable 1",
            "layout tmp.text 0",
            "layout tmp.color 0",
            "layout tmp.fontSize 0",
            "layout tmp.size 0",
            "layout tmp.move 0",
            "layout tmp.SetVerticesDirty 0",
            "layout tmp.SetMaterialDirty 0",
            "layout tmp.SetLayoutDirty 0",
            "layout tmp.SetAllDirty 0",
            "layout tmp.ForceMeshUpdate 0",
            "layout tmp.KForceUpdateDirty 0",
            "layout tmpOff.hide 1",
            "layout tmpOn.show 0",
            "layout img.color 0",
            "layout img.size 0",
            "layout img.SetMaterialDirty 0",
            "layout imgOff.hide 1",
            "layout imgOn.show 0",
            "layout img.disable 1",
            "layout txt.text 0",
            "layout new.img 0",
            "layout new.tmp 0",
            "layout scroll.enable 0",
            "layout scroll.content 0",
            "layout scroll.disable 1",
            "layout vlg.enable 0",
            "layout mask.enable 0",
            "layout rectmask.enable 0",
            "layout group.alpha 0",
            "layout canvas.enable 0",
        };

        [Fact]
        public void ChangesInsideTheRebuildsLogWhatTheOriginalLogs()
            => Assert.Equal(string.Join("\n", Measured) + "\n", Run());

        // A text changed, shown or made inside the graphic rebuild is not laid out by it nor by
        // the frames after (measured: havePropertiesChanged stays true and the parsed text is the
        // old one 11 frames later); a change outside the rebuild lays it out as usual.
        [Fact]
        public void ATextChangedInsideTheGraphicRebuildWaitsForTheNextChange()
        {
            Setup();
            var hook = new Hook { Root = canvas.transform };
            var errors = RebuildReentryTests.Errors(() =>
            {
                InRebuild("graphic", hook, () => tmp.text = "inside");
                for (int i = 0; i < 10; i++) Frame();
                Assert.True(tmp.havePropertiesChanged);
                Assert.Equal("Tmp", tmp.GetParsedText());
                InRebuild("graphic", hook, () => tmpOn.gameObject.SetActive(true));
                for (int i = 0; i < 10; i++) Frame();
                Assert.Equal(0, tmpOn.textInfo.characterCount);
                tmp.color = Color.red;
                Frame();
                Assert.False(tmp.havePropertiesChanged);
                Assert.Equal("inside", tmp.GetParsedText());
            });
            Assert.Empty(errors);
        }
    }
}
