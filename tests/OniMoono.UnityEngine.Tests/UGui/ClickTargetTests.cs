using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Xunit;

namespace OniMoono.Tests.UGui
{
    // Which object a mouse click goes to (docs/cleanroom/ugui.md, StandaloneInputModule's
    // Release): the click handler found under the press, even when a parent took the press.
    // Mod Manager's Steam icon is such a child: a click-only component in a mod row whose
    // MultiToggle handles pointer down, up and click. In the original player the icon's click
    // opens the mod's page and the row is not toggled.
    public class ClickTargetTests : UGuiTest
    {
        static readonly Vector2 Centre = new(512f, 384f);

        sealed class Log
        {
            public readonly List<string> Events = new();
        }

        sealed class ClickOnly : MonoBehaviour, IPointerClickHandler
        {
            public Log Log;
            public void OnPointerClick(PointerEventData eventData) => Log.Events.Add(name + " click");
        }

        sealed class PressAndClick : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerClickHandler
        {
            public Log Log;
            public void OnPointerDown(PointerEventData eventData) => Log.Events.Add(name + " down");
            public void OnPointerUp(PointerEventData eventData) => Log.Events.Add(name + " up");
            public void OnPointerClick(PointerEventData eventData) => Log.Events.Add(name + " click");
        }

        TestInput input;
        Log log;
        RectTransform row, icon;

        void Setup()
        {
            var esGo = new GameObject("EventSystem");
            esGo.AddComponent<EventSystem>();
            input = esGo.AddComponent<TestInput>();
            esGo.AddComponent<StandaloneInputModule>().inputOverride = input;
            var canvas = NewCanvas();
            canvas.gameObject.AddComponent<GraphicRaycaster>();
            log = new Log();
            row = NewRect("row", canvas.transform, 400f, 60f, typeof(Image));
            row.gameObject.AddComponent<PressAndClick>().Log = log;
            icon = NewRect("icon", row, 24f, 24f, typeof(Image));
            icon.gameObject.AddComponent<ClickOnly>().Log = log;
            input.Mouse = new Vector2(-50f, -50f);
            Frame();
            Frame();
        }

        void Click(Vector2 at, Vector2 releaseAt)
        {
            input.Mouse = at;
            Frame();
            input.Down = input.Held = true;
            Frame();
            input.Down = false;
            input.Mouse = releaseAt;
            Frame();
            input.Held = false;
            input.Up = true;
            Frame();
            input.Up = false;
            Frame();
        }

        [Fact]
        public void AClickOnAClickOnlyChildGoesToTheChildNotTheParentThatTookThePress()
        {
            Setup();
            Click(Centre, Centre);
            Assert.Equal(new[] { "row down", "row up", "icon click" }, log.Events);
        }

        [Fact]
        public void AClickBesideTheChildGoesToTheParent()
        {
            Setup();
            var beside = Centre + new Vector2(100f, 0f);
            Click(beside, beside);
            Assert.Equal(new[] { "row down", "row up", "row click" }, log.Events);
        }

        [Fact]
        public void APressOnTheChildReleasedBesideItClicksNothing()
        {
            Setup();
            Click(Centre, Centre + new Vector2(5f, 0f) + new Vector2(0f, 20f));
            Assert.Equal(new[] { "row down", "row up" }, log.Events);
        }
    }
}
