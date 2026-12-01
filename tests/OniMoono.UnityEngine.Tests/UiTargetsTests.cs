#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using OniMoono.Engine.Platform;
using OniMoono.Host;
using OniMoono.Tests.UGui;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Xunit;

namespace OniMoono.Tests
{
    /// `--input` positions given as UI elements (src/OniMoono.Host/UiTargets.cs): path patterns
    /// over `--dump-ui` keys, the `@PATH[:ANCHOR][+DX,DY]` form, and their resolution in a canvas,
    /// which drops the action when the path names no element, several, or one under another.
    public class UiTargetsTests
    {
        static List<UiNode> Chain(string key, string? text = null)
        {
            var nodes = key.TrimStart('/').Split('/').Select(s =>
            {
                int hash = s.LastIndexOf('#');
                return new UiNode(s[..hash], int.Parse(s[(hash + 1)..]));
            }).ToList();
            if (text != null) nodes[^1] = nodes[^1] with { Text = () => text };
            return nodes;
        }

        const string Options = "/SceneInitializerFE#0/FrontEndManager#1/MainMenu#0/UI Group#1/TopRight#1/MainMenuButtons#1/ButtonTemplate#9";

        [Theory]
        // A dump key matches itself, anchored or as a tail.
        [InlineData(Options, true)]
        [InlineData("MainMenuButtons#1/ButtonTemplate#9", true)]
        [InlineData("ButtonTemplate#9", true)]
        [InlineData("ButtonTemplate#8", false)]
        [InlineData("/MainMenuButtons#1/ButtonTemplate#9", false)] // anchored at the root
        [InlineData("MainMenuButtons#1", false)] // the last segment is the element itself
        // Any index: none written, or #*.
        [InlineData("MainMenuButtons/ButtonTemplate", true)]
        [InlineData("MainMenuButtons#*/ButtonTemplate#*", true)]
        // Name globs, one-level and any-depth wildcards.
        [InlineData("MainMenuButtons#1/Button*#9", true)]
        [InlineData("MainMenuButtons#1/?uttonTemplate#9", true)]
        [InlineData("TopRight#1/*/ButtonTemplate#9", true)]
        [InlineData("TopRight#1/*/*/ButtonTemplate#9", false)]
        [InlineData("/SceneInitializerFE#0/**/ButtonTemplate#9", true)]
        [InlineData("/SceneInitializerFE#0/**/MainMenu#0/**/ButtonTemplate#9", true)]
        [InlineData("FrontEndManager#1/**/UI Group#1/TopRight#1/**/ButtonTemplate#9", true)]
        [InlineData("/**/FrontEndManager#2/**/ButtonTemplate#9", false)]
        public void PathsMatchDumpKeys(string pattern, bool matches)
            => Assert.Equal(matches, UiPath.Parse(pattern).Matches(Chain(Options)));

        [Theory]
        [InlineData("ButtonTemplate[text=OPTIONS]", true)]
        [InlineData("ButtonTemplate[text= OPTIONS ]", true)]
        [InlineData("ButtonTemplate[text=Options]", false)]
        [InlineData("ButtonTemplate[text=~opt]", true)]
        [InlineData("ButtonTemplate[text=QUIT]", false)]
        [InlineData("MainMenuButtons[text=OPTIONS]/ButtonTemplate", false)] // a text asked of an element without one
        public void TextsNarrowAMatch(string pattern, bool matches)
            => Assert.Equal(matches, UiPath.Parse(pattern).Matches(Chain(Options, "<b>OPTIONS</b>")));

        [Fact]
        public void ARowIsFoundByATextUnderIt()
        {
            var checkbox = new List<UiNode>
            {
                new("Columns", 1),
                new("Prefab_Checkbox", 13, () => null, () => ["Sandbox Mode", "On"]),
                new("Checkbox", 3),
            };
            Assert.True(UiPath.Parse("Prefab_Checkbox[contains=Sandbox Mode]/Checkbox").Matches(checkbox));
            Assert.True(UiPath.Parse("Prefab_Checkbox[contains=~sandbox]/Checkbox").Matches(checkbox));
            Assert.False(UiPath.Parse("Prefab_Checkbox[contains=Care Packages]/Checkbox").Matches(checkbox));
            Assert.False(UiPath.Parse("Prefab_Checkbox[text=Sandbox Mode]/Checkbox").Matches(checkbox));
        }

        [Fact]
        public void ATextMayHoldSlashes()
            => Assert.True(UiPath.Parse("Label#0[text=SAVE / LOAD]").Matches(Chain("/Panel#0/Label#0", "SAVE / LOAD")));

        [Fact]
        public void AHashWithoutAnIndexIsPartOfTheName()
        {
            var chain = new List<UiNode> { new("Root", 0), new("Item #x", 3) };
            Assert.True(UiPath.Parse("Item #x#3").Matches(chain));
            Assert.True(UiPath.Parse("Item #x").Matches(chain));
        }

        [Theory]
        [InlineData("")]
        [InlineData("A//B")]
        [InlineData("A/**")]
        [InlineData("**")]
        [InlineData("A/#3")]
        [InlineData("A/B[name=x]")]
        public void MalformedPathsAreRefused(string pattern)
            => Assert.Throws<ArgumentException>(() => UiPath.Parse(pattern));

        [Fact]
        public void TheFormCarriesAnchorOffsetAndTrailingNumbers()
        {
            var plain = UiTarget.Parse("@Panel#0/Button#2", out var rest);
            Assert.Equal("center", plain.Anchor);
            Assert.Equal(Vector2.zero, plain.Offset);
            Assert.Empty(rest);
            Assert.Equal("@Panel#0/Button#2", plain.Text);

            var full = UiTarget.Parse("@Panel#0/Button#2:topleft+3,-4,1", out rest);
            Assert.Equal("topleft", full.Anchor);
            Assert.Equal(new Vector2(3, -4), full.Offset);
            Assert.Equal(["1"], rest);
            Assert.Equal("@Panel#0/Button#2:topleft+3,-4", full.Text);
            Assert.True(full.Path.Matches(Chain("/Canvas#0/Panel#0/Button#2")));

            var button = UiTarget.Parse("@Slider#1/Handle,2", out rest);
            Assert.Equal(["2"], rest);
            Assert.True(button.Path.Matches(Chain("/Canvas#0/Slider#1/Handle#0")));

            // A colon and a word that is no anchor belong to a name.
            var named = UiTarget.Parse("@Buttons/Toggle:DATABASE:top", out _);
            Assert.Equal("top", named.Anchor);
            Assert.True(named.Path.Matches([new UiNode("Buttons", 0), new UiNode("Toggle:DATABASE", 8)]));
            Assert.Throws<ArgumentException>(() => UiTarget.Parse("@Panel/**", out _));
        }

        [Theory]
        // A 100 x 40 rect at (200, 300)-(300, 340), bottom left origin; insets of two pixels.
        [InlineData("center", 250, 320)]
        [InlineData("topleft", 202, 338)]
        [InlineData("right", 298, 320)]
        [InlineData("bottom", 250, 302)]
        [InlineData("bottomright+-10,5", 288, 297)] // y down in the offset, as in captures
        public void AnchorsArePointsInsideTheRect(string anchor, float x, float y)
        {
            var target = UiTarget.Parse("@A:" + anchor, out _);
            Assert.Equal(new Vector2(x, y), target.PointIn(new Vector2(200, 300), new Vector2(300, 340)));
        }
    }

    /// Resolution in a live canvas with an EventSystem (the headless 1024x768 screen): the action
    /// happens only for exactly one element on screen that a click at its point would hit.
    public class UiTargetsResolveTests : UGuiTest
    {
        readonly Canvas canvas;
        readonly RectTransform panel, ok, cancel;

        public UiTargetsResolveTests()
        {
            new GameObject("EventSystem").AddComponent<EventSystem>();
            canvas = NewCanvas();
            canvas.gameObject.AddComponent<GraphicRaycaster>();
            panel = NewRect("Panel", canvas.transform, 400, 200);
            ok = NewRect("Button", panel, 100, 40, typeof(Image));
            ok.anchoredPosition = new Vector2(-100, 0);
            cancel = NewRect("Button", panel, 100, 40, typeof(Image));
            cancel.anchoredPosition = new Vector2(100, 0);
            NewRect("Label", cancel, 80, 20, typeof(Text)).GetComponent<Text>().text = "Cancel";
            Frame();
            Frame();
        }

        static Vector2? Resolve(string spec, out string? error) => UiTargets.Resolve(UiTarget.Parse(spec, out _), Screen.width, Screen.height, out error, out _);

        [Fact]
        public void OneElementResolvesToItsCenterPixel()
        {
            // The panel is centered on 512,384 (bottom left); the first button 100 to its left.
            Assert.Equal(new Vector2(412, 767 - 384), Resolve("@Canvas#0/Panel#0/Button#0", out var error));
            Assert.Null(error);
            // A child that takes the hit counts as the element (the label is a raycast target).
            Assert.Equal(new Vector2(612, 767 - 384), Resolve("@Panel/Button#1", out error));
            Assert.Null(error);
            Assert.Equal(new Vector2(612, 767 - 384), Resolve("@Panel/Button/Label[text=Cancel]", out error));
            Assert.Equal(new Vector2(612, 767 - 384), Resolve("@Panel/Button[contains=Cancel]", out error));
            Assert.Equal(new Vector2(566, 767 - 402), Resolve("@Panel/Button#1:topleft+2,0", out error));
        }

        [Fact]
        public void SeveralMatchesFailWithTheCandidates()
        {
            Assert.Null(Resolve("@Panel#0/Button", out var error));
            Assert.StartsWith("2 elements match:", error);
            Assert.Contains("/Canvas#0/Panel#0/Button#0 rect", error);
            Assert.Contains("/Canvas#0/Panel#0/Button#1 rect", error);
        }

        [Fact]
        public void NoMatchFailsWithElementsOfThatName()
        {
            Assert.Null(Resolve("@Dialog#0/Button#0", out var error));
            Assert.StartsWith("no active element matches; elements of that name:", error);
            Assert.Contains("/Canvas#0/Panel#0/Button#0", error);
            Assert.Null(Resolve("@Nothing", out error));
            Assert.Equal("no active element matches", error);
        }

        [Fact]
        public void HiddenAndOffscreenElementsDoNotCount()
        {
            cancel.gameObject.SetActive(false);
            Assert.Equal(new Vector2(412, 767 - 384), Resolve("@Panel#0/Button", out var error));
            Assert.Null(error);
            ok.anchoredPosition = new Vector2(-2000, 0);
            Frame();
            Assert.Null(Resolve("@Panel#0/Button", out error));
            Assert.StartsWith("no element it matches can be pointed at:", error);
            Assert.Contains("/Canvas#0/Panel#0/Button#0 (off screen)", error);
        }

        [Fact]
        public void AnElementUnderAnotherFailsWithWhatIsOnTop()
        {
            var cover = NewRect("Cover", canvas.transform, 300, 300, typeof(Image));
            Frame();
            Assert.Null(Resolve("@Panel#0/Button#0", out var error));
            Assert.StartsWith("/Canvas#0/Panel#0/Button#0: /Canvas#0/Cover#1 is on top at 412,383; hits there:", error);
            cover.GetComponent<Image>().raycastTarget = false;
            Assert.NotNull(Resolve("@Panel#0/Button#0", out error));
            // A graphic that takes no hit itself, with nothing under it: the world gets the click.
            Assert.Null(Resolve("@Panel#0", out error));
            Assert.StartsWith("/Canvas#0/Panel#0: nothing takes the pointer at 512,383", error);
        }

        [Fact]
        public void AFailedPathDeliversNothing()
        {
            var input = new ScriptedInput();
            input.Add("1:move:5,6");
            input.Add("2:click:@Panel#0/Button");
            input.Add("4:press:@Missing#0");
            input.Add("6:burst:@Panel/Button#7,2");
            for (int f = 1; f <= 8; f++)
            {
                input.Apply(f);
                InputState.Instance.BeginFrame(0f);
                Assert.False(InputState.Instance.Key(KeyCode.Mouse0), $"frame {f}");
                Assert.Equal(new Vector3(5, 767 - 6, 0), InputState.Instance.MousePosition);
                Frame();
            }
            Assert.Equal(3, input.Failures.Count);
            Assert.StartsWith("ScriptedInputError: f2 click @Panel#0/Button: 2 elements match:", input.Failures[0]);
            Assert.StartsWith("ScriptedInputError: f4 press @Missing#0: no active element matches", input.Failures[1]);
            Assert.StartsWith("ScriptedInputError: f6 burst @Panel/Button#7: no active element matches", input.Failures[2]);
        }

        [Fact]
        public void PixelPositionsAreAsBefore()
        {
            // No path, no resolution: the pixel as given, whatever is there, the button after it.
            var input = new ScriptedInput();
            input.Add("1:click:10,20,1");
            input.Apply(1);
            InputState.Instance.BeginFrame(0f);
            Assert.True(InputState.Instance.Key(KeyCode.Mouse1));
            Assert.Equal(new Vector3(10, 767 - 20, 0), InputState.Instance.MousePosition);
            input.Apply(2);
            InputState.Instance.BeginFrame(0f);
            Assert.False(InputState.Instance.Key(KeyCode.Mouse1));
            Assert.Empty(input.Failures);
        }

        [Fact]
        public void AResolvedPathClicksItsElement()
        {
            var input = new ScriptedInput();
            input.Add("1:click:@Panel#0/Button#1");
            input.Apply(1);
            InputState.Instance.BeginFrame(0f);
            Assert.True(InputState.Instance.Key(KeyCode.Mouse0));
            Assert.Equal(new Vector3(612, 384, 0), InputState.Instance.MousePosition);
            input.Apply(2);
            InputState.Instance.BeginFrame(0f);
            Assert.False(InputState.Instance.Key(KeyCode.Mouse0));
            Assert.Empty(input.Failures);
        }
    }
}
