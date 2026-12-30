using System.Linq;
using OniMoono.Engine;
using UnityEngine;

namespace OniMoono.Host
{
    /// Diagnostics (`--log-pointer-hits`): each time the UI element under the mouse changes, the
    /// log gets the frame, the mouse position and what the event system's raycast finds there
    /// (topmost first). Tools hide their cursor icon and hover card while the pointer is over a UI
    /// element, so this names an element that catches the pointer unseen. It uses only uGUI's
    /// public API, through reflection (UiRaycast): the host does not reference the UI package it loads.
    internal static class PointerHitLog
    {
        static bool reported;
        static string? last;

        [RunsRarely("only with --log-pointer-hits")]
        public static void Frame(int frame)
        {
            if (UiRaycast.Missing)
            {
                if (!reported) EngineLog.Engine("--log-pointer-hits: uGUI's EventSystem API not found; not logging");
                reported = true;
                return;
            }
            var mouse = Input.mousePosition;
            var results = UiRaycast.Hits(new Vector2(mouse.x, mouse.y));
            if (results == null) return;
            var hits = results.Take(4).Select(Path).ToList();
            string now = hits.Count == 0 ? "nothing" : string.Join(" | ", hits);
            if (now == last) return;
            last = now;
            EngineLog.Engine($"pointer f{frame} ({mouse.x:F0},{mouse.y:F0}): {now}");
        }

        static string Path(GameObject g)
        {
            var path = g.name;
            for (var t = g.transform.parent; t != null; t = t.parent) path = t.name + "/" + path;
            var rect = g.transform as RectTransform;
            return rect != null ? $"{path} {rect.rect}" : path;
        }
    }
}
