using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Xunit;

namespace OniMoono.Tests.UGui
{
    // Private fields that mods reach by name, as Harmony's AccessTools.Field finds them (the type,
    // then its bases), named as in Unity's UnityEngine.UI.dll. UniverseLib (Unity Explorer) sets an
    // input module's m_EventSystem and reads a slider's m_FillImage and m_HandleContainerRect.
    public class PrivateFieldNameTests : UGuiTest
    {
        static object Field(object target, string name)
        {
            for (var t = target.GetType(); t != null; t = t.BaseType)
                if (t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is { } field)
                    return field.GetValue(target);
            throw new MissingFieldException(target.GetType().Name, name);
        }

        [Fact]
        public void InputModuleKeepsItsEventSystemInMEventSystem()
        {
            var go = new GameObject("EventSystem");
            var system = go.AddComponent<EventSystem>();
            var module = go.AddComponent<StandaloneInputModule>();
            Assert.Same(system, Field(module, "m_EventSystem"));
            Assert.Null(Field(module, "m_InputOverride"));
        }

        [Fact]
        public void SliderKeepsItsFillImageAndContainers()
        {
            var canvas = NewCanvas();
            var root = NewRect("Slider", canvas.transform, 200f, 20f);
            var fillArea = NewRect("Fill Area", root, 0f, 0f);
            var fill = NewRect("Fill", fillArea, 0f, 0f, typeof(Image));
            var handleArea = NewRect("Handle Slide Area", root, 0f, 0f);
            var handle = NewRect("Handle", handleArea, 0f, 0f, typeof(Image));
            var slider = root.gameObject.AddComponent<Slider>();
            slider.fillRect = fill;
            slider.handleRect = handle;
            Assert.Same(fill.GetComponent<Image>(), Field(slider, "m_FillImage"));
            Assert.Same(fillArea, Field(slider, "m_FillContainerRect"));
            Assert.Same(handleArea, Field(slider, "m_HandleContainerRect"));
        }

        [Fact]
        public void EventSystemKeepsItsModuleSelectionAndList()
        {
            var go = new GameObject("EventSystem");
            var system = go.AddComponent<EventSystem>();
            go.AddComponent<StandaloneInputModule>();
            system.SetSelectedGameObject(go);
            Assert.Same(go, Field(system, "m_CurrentSelected"));
            Assert.Equal(false, Field(system, "m_SelectionGuard"));
            Frame();
            Assert.Same(system.currentInputModule, Field(system, "m_CurrentInputModule"));
            var list = typeof(EventSystem).GetField("m_EventSystems", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.False(list.IsInitOnly);
            Assert.Contains(system, (System.Collections.Generic.List<EventSystem>)list.GetValue(null));
        }

        [Fact]
        public void ScrollRectKeepsItsPositionsAsVectors()
        {
            foreach (var name in new[] { "m_ContentStartPosition", "m_PrevPosition" })
            {
                FieldInfo field = null;
                for (var t = typeof(ScrollRect); t != null && field == null; t = t.BaseType)
                    field = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                Assert.NotNull(field);
                Assert.Equal(typeof(Vector2), field.FieldType);
            }
        }

        [Fact]
        public void ScrollbarKeepsItsContainerRect()
        {
            var canvas = NewCanvas();
            var track = NewRect("Scrollbar", canvas.transform, 20f, 200f);
            var area = NewRect("Sliding Area", track, 0f, 0f);
            var handle = NewRect("Handle", area, 0f, 0f, typeof(Image));
            var bar = track.gameObject.AddComponent<Scrollbar>();
            bar.handleRect = handle;
            Assert.Same(area, Field(bar, "m_ContainerRect"));
        }
    }
}
