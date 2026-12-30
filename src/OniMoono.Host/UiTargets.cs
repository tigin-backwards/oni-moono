#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using OniMoono.Engine;
using UnityEngine;

namespace OniMoono.Host
{
    /// One level of an element's hierarchy path, as `--dump-ui` keys write it (`Name#SIBLING`),
    /// with the element's own text and the texts of its active subtree read on demand (for
    /// `[text=...]` and `[contains=...]`).
    readonly record struct UiNode(string Name, int Index, Func<string?>? Text = null, Func<IEnumerable<string>>? Texts = null);

    /// A pattern over `--dump-ui` keys (`/SceneInitializerFE#0/.../MainMenuButtons#1/ButtonTemplate#9`).
    /// Segments are separated by '/'. A segment is a name, where `*` matches any run of characters
    /// and `?` one, then an optional `#N` (the sibling index, as the dump writes it) or `#*` (any);
    /// a segment without `#` takes any index. `**` matches any number of levels. A last
    /// `[text=VALUE]` on a segment asks for that element's own text (a TextMeshPro or uGUI Text):
    /// equal after trimming, with or without rich-text tags, or a case-insensitive substring when
    /// VALUE starts with `~`; `[contains=VALUE]` asks for that text on the element or any active
    /// element under it (a settings row by its label). A pattern that starts with '/' is matched from the scene root;
    /// otherwise it may start at any level (a leading `**/` is implied). The last segment names
    /// the element itself; it may not be `**`.
    [RunsRarely("for a test script")]
    sealed class UiPath
    {
        readonly Segment[] segments;

        public string Text { get; }

        sealed class Segment
        {
            public bool AnyDepth;
            public Regex? Name;
            public int Index = -1;
            public string? WantedText;
            public bool InSubtree;
        }

        UiPath(string text, Segment[] segments)
        {
            Text = text;
            this.segments = segments;
        }

        /// The name the last segment asks for (a glob), for listing near misses.
        public Regex LastName => segments[^1].Name!;

        public static UiPath Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("an empty UI path");
            var body = text;
            bool anchored = body.StartsWith('/');
            if (anchored) body = body[1..];
            var parts = Split(body);
            var list = new List<Segment>();
            if (!anchored) list.Add(new Segment { AnyDepth = true });
            foreach (var part in parts)
            {
                if (part.Length == 0) throw new ArgumentException($"UI path '{text}' has an empty segment");
                if (part == "**")
                {
                    if (list.Count == 0 || !list[^1].AnyDepth) list.Add(new Segment { AnyDepth = true });
                    continue;
                }
                list.Add(ParseSegment(part, text));
            }
            if (list.Count == 0 || list[^1].AnyDepth) throw new ArgumentException($"UI path '{text}' must end with an element's name, not '**'");
            return new UiPath(text, list.ToArray());
        }

        /// The segments, split at each '/' outside a `[...]`.
        static List<string> Split(string body)
        {
            var parts = new List<string>();
            var current = new StringBuilder();
            int depth = 0;
            foreach (char c in body)
            {
                if (c == '[') depth++;
                else if (c == ']' && depth > 0) depth--;
                if (c == '/' && depth == 0) { parts.Add(current.ToString()); current.Clear(); }
                else current.Append(c);
            }
            parts.Add(current.ToString());
            return parts;
        }

        static Segment ParseSegment(string part, string whole)
        {
            var segment = new Segment();
            if (part.EndsWith(']'))
            {
                int open = part.IndexOf("[text=", StringComparison.Ordinal), length = 6;
                if (open < 0)
                {
                    open = part.IndexOf("[contains=", StringComparison.Ordinal);
                    length = 10;
                    segment.InSubtree = true;
                }
                if (open < 0) throw new ArgumentException($"UI path '{whole}': '{part}' has a '[...]' other than [text=VALUE] or [contains=VALUE]");
                segment.WantedText = part[(open + length)..^1];
                part = part[..open];
            }
            int hash = part.LastIndexOf('#');
            if (hash >= 0)
            {
                var index = part[(hash + 1)..];
                if (index == "*") part = part[..hash];
                else if (index.Length > 0 && index.All(char.IsAsciiDigit))
                {
                    segment.Index = int.Parse(index, CultureInfo.InvariantCulture);
                    part = part[..hash];
                }
                // Otherwise the '#' is part of the name.
            }
            if (part.Length == 0) throw new ArgumentException($"UI path '{whole}' has a segment without a name (use * for any)");
            segment.Name = new Regex("^" + Regex.Escape(part).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.Singleline | RegexOptions.CultureInvariant);
            return segment;
        }

        /// Whether the element whose chain (scene root first, the element last) this is matches.
        public bool Matches(IReadOnlyList<UiNode> chain)
        {
            var memo = new sbyte[segments.Length + 1, chain.Count + 1];
            return Match(0, 0, chain, memo);
        }

        bool Match(int si, int ci, IReadOnlyList<UiNode> chain, sbyte[,] memo)
        {
            if (memo[si, ci] != 0) return memo[si, ci] > 0;
            bool result;
            if (si == segments.Length) result = ci == chain.Count;
            else if (segments[si].AnyDepth) result = Match(si + 1, ci, chain, memo) || (ci < chain.Count && Match(si, ci + 1, chain, memo));
            else result = ci < chain.Count && SegmentMatches(segments[si], chain[ci]) && Match(si + 1, ci + 1, chain, memo);
            memo[si, ci] = (sbyte)(result ? 1 : -1);
            return result;
        }

        static bool SegmentMatches(Segment s, UiNode node)
        {
            if (s.Index >= 0 && s.Index != node.Index) return false;
            if (!s.Name!.IsMatch(node.Name)) return false;
            if (s.WantedText == null) return true;
            if (!s.InSubtree) return TextMatches(node.Text?.Invoke(), s.WantedText);
            return node.Texts != null && node.Texts().Any(t => TextMatches(t, s.WantedText));
        }

        static readonly Regex tags = new("<[^>]*>");

        /// Exact after trimming (with or without rich-text tags), or a case-insensitive substring
        /// when the wanted text starts with '~' (as E2eDriver's queries).
        public static bool TextMatches(string? actual, string wanted)
        {
            if (actual == null) return false;
            var plain = tags.Replace(actual, "");
            if (wanted.StartsWith('~'))
            {
                var sub = wanted[1..];
                return actual.Contains(sub, StringComparison.OrdinalIgnoreCase) || plain.Contains(sub, StringComparison.OrdinalIgnoreCase);
            }
            return actual.Trim() == wanted.Trim() || plain.Trim() == wanted.Trim();
        }

        /// The `--dump-ui` key of a chain.
        public static string Key(IEnumerable<UiNode> chain) => string.Concat(chain.Select(n => "/" + n.Name + "#" + n.Index.ToString(CultureInfo.InvariantCulture)));
    }

    /// A pointer position given as an element: `@PATH[:ANCHOR][+DX,DY]`. ANCHOR is center (the
    /// default), top, bottom, left, right, topleft, topright, bottomleft or bottomright: a point
    /// two pixels inside that edge or corner of the element's screen rectangle. Any other
    /// `:WORD` is part of the path (`Toggle:DATABASE` is an element's name). DX, DY move it
    /// (pixels, y down as in captures; negative values written `+-4,2`).
    sealed class UiTarget
    {
        public UiPath Path { get; }
        public string Anchor { get; }
        public Vector2 Offset { get; }
        public string Text { get; }

        static readonly Regex form = new(
            @"^@(?<path>.+?)(?::(?<anchor>center|topleft|topright|bottomleft|bottomright|top|bottom|left|right))?(?:\+(?<dx>-?\d+(?:\.\d+)?),(?<dy>-?\d+(?:\.\d+)?))?(?<rest>(?:,-?\d+)*)$",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);

        UiTarget(string text, UiPath path, string anchor, Vector2 offset)
        {
            Text = text;
            Path = path;
            Anchor = anchor;
            Offset = offset;
        }

        /// The target and what follows it (`,N` numbers: a button, a click count).
        public static UiTarget Parse(string arg, out string[] rest)
        {
            var m = form.Match(arg);
            if (!m.Success) throw new ArgumentException($"--input: '{arg}' is not @PATH[:ANCHOR][+DX,DY][,N...]");
            var anchor = m.Groups["anchor"].Success ? m.Groups["anchor"].Value : "center";
            var offset = m.Groups["dx"].Success
                ? new Vector2(float.Parse(m.Groups["dx"].Value, CultureInfo.InvariantCulture), float.Parse(m.Groups["dy"].Value, CultureInfo.InvariantCulture))
                : Vector2.zero;
            rest = m.Groups["rest"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var path = m.Groups["path"].Value;
            return new UiTarget(arg[..^m.Groups["rest"].Length],
                UiPath.Parse(path), anchor, offset);
        }

        /// The point (screen coordinates from the bottom left, as Input.mousePosition) of the
        /// anchor in a screen rectangle (min and max corners, bottom left origin), the offset
        /// applied.
        public Vector2 PointIn(Vector2 min, Vector2 max)
        {
            float insetX = Math.Min(2f, (max.x - min.x) / 2f), insetY = Math.Min(2f, (max.y - min.y) / 2f);
            float cx = (min.x + max.x) / 2f, cy = (min.y + max.y) / 2f;
            float x = Anchor switch
            {
                "left" or "topleft" or "bottomleft" => min.x + insetX,
                "right" or "topright" or "bottomright" => max.x - insetX,
                _ => cx,
            };
            float y = Anchor switch
            {
                "top" or "topleft" or "topright" => max.y - insetY,
                "bottom" or "bottomleft" or "bottomright" => min.y + insetY,
                _ => cy,
            };
            return new Vector2(x + Offset.x, y - Offset.y);
        }
    }

    /// One element a path matched: its key, its screen rectangle and whether it can be pointed at.
    readonly record struct UiCandidate(string Key, Vector2 Min, Vector2 Max, string? Hidden, Transform Transform);

    /// Resolution of `@PATH` pointer positions in the running player: the active UI elements
    /// (RectTransforms under a canvas) the path matches, exactly one of which must be on screen,
    /// and EventSystem's raycast at its point, whose top hit must be that element or one inside it.
    [RunsRarely("for a test script")]
    static class UiTargets
    {
        /// Elements a failure lists at most.
        const int Listed = 8;

        /// The pixel (top left origin, as `--input` positions) to point at for TARGET, or null
        /// with `error` saying why nothing may be pointed at.
        public static Vector2? Resolve(UiTarget target, float screenWidth, float screenHeight, out string? error, out string? chosen)
        {
            chosen = null;
            var matched = new List<UiCandidate>();
            var nearMisses = new List<string>();
            var nodes = new Dictionary<Transform, UiNode>();
            var chain = new List<UiNode>();
            foreach (var record in Finder.ActiveGameObjects())
            {
                if (record.Managed is not GameObject go || go.transform is not RectTransform rt) continue;
                chain.Clear();
                for (var t = (Transform)rt; t != null; t = t.parent) chain.Add(NodeOf(t, nodes));
                chain.Reverse();
                if (!target.Path.Matches(chain))
                {
                    if (nearMisses.Count < Listed && target.Path.LastName.IsMatch(chain[^1].Name)) nearMisses.Add(UiPath.Key(chain));
                    continue;
                }
                matched.Add(Candidate(rt, UiPath.Key(chain), target, screenWidth, screenHeight));
            }
            var shown = matched.Where(c => c.Hidden == null).ToList();
            if (shown.Count == 0)
            {
                error = matched.Count == 0
                    ? $"no active element matches{(nearMisses.Count == 0 ? "" : "; elements of that name:" + Lines(nearMisses))}"
                    : $"no element it matches can be pointed at:" + Lines(matched.Take(Listed).Select(c => $"{c.Key} ({c.Hidden})"));
                return null;
            }
            if (shown.Count > 1)
            {
                error = $"{shown.Count} elements match:" + Lines(shown.Take(Listed).Select(c => $"{c.Key} {RectText(c, screenHeight)}"));
                return null;
            }
            var one = shown[0];
            chosen = one.Key;
            var point = target.PointIn(one.Min, one.Max);
            var screen = new Vector2(MathF.Floor(point.x), MathF.Floor(point.y));
            var hits = UiRaycast.Hits(screen);
            if (hits == null)
            {
                error = $"{one.Key}: no EventSystem to raycast with";
                return null;
            }
            if (hits.Count == 0)
            {
                error = $"{one.Key}: nothing takes the pointer at {screen.x},{screenHeight - 1 - screen.y} (a click there would reach the world)";
                return null;
            }
            var top = hits[0].transform;
            if (top != one.Transform && !top.IsChildOf(one.Transform))
            {
                error = $"{one.Key}: {KeyOf(top)} is on top at {screen.x},{screenHeight - 1 - screen.y}; hits there:" + Lines(hits.Take(4).Select(h => KeyOf(h.transform)));
                return null;
            }
            error = null;
            return new Vector2(screen.x, screenHeight - 1 - screen.y);
        }

        static string Lines(IEnumerable<string> lines) => string.Concat(lines.Select(l => "\n    " + l));

        static string RectText(UiCandidate c, float height)
            => FormattableString.Invariant($"rect {c.Min.x:0},{height - c.Max.y:0} {c.Max.x - c.Min.x:0}x{c.Max.y - c.Min.y:0}");

        static UiCandidate Candidate(RectTransform rt, string key, UiTarget target, float width, float height)
        {
            var canvas = RootCanvasOf(rt);
            if (canvas == null) return new UiCandidate(key, default, default, "under no canvas", rt);
            if (!canvas.enabled) return new UiCandidate(key, default, default, "its canvas is disabled", rt);
            var corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            var camera = CameraFor(canvas);
            var min = new Vector2(float.MaxValue, float.MaxValue);
            var max = new Vector2(float.MinValue, float.MinValue);
            foreach (var corner in corners)
            {
                var p = RectTransformUtility.WorldToScreenPoint(camera, corner);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            string? hidden = null;
            if (!(max.x - min.x >= 1f && max.y - min.y >= 1f)) hidden = "empty";
            else
            {
                var point = target.PointIn(min, max);
                if (point.x < 0 || point.y < 0 || point.x >= width || point.y >= height) hidden = "off screen";
            }
            return new UiCandidate(key, min, max, hidden, rt);
        }

        static Canvas? RootCanvasOf(Transform t)
        {
            Canvas? root = null;
            for (var p = t; p != null; p = p.parent)
                if (p.GetComponent<Canvas>() is { } c && c) root = c;
            return root;
        }

        static Camera? CameraFor(Canvas root)
        {
            if (root.renderMode == RenderMode.ScreenSpaceOverlay) return null;
            if (root.renderMode == RenderMode.ScreenSpaceCamera) return root.worldCamera;
            return root.worldCamera != null ? root.worldCamera : Camera.main;
        }

        static UiNode NodeOf(Transform t, Dictionary<Transform, UiNode> nodes)
        {
            if (!nodes.TryGetValue(t, out var node))
                nodes[t] = node = new UiNode(t.name, t.GetSiblingIndex(), () => TextOf(t.gameObject), () => TextsUnder(t));
            return node;
        }

        static string KeyOf(Transform t)
        {
            var chain = new List<UiNode>();
            for (var p = t; p != null; p = p.parent) chain.Add(new UiNode(p.name, p.GetSiblingIndex()));
            chain.Reverse();
            return UiPath.Key(chain);
        }

        static readonly Dictionary<Type, PropertyInfo?> textProperties = new();

        /// The texts of an element and the active elements under it.
        static IEnumerable<string> TextsUnder(Transform t)
        {
            if (TextOf(t.gameObject) is { } text) yield return text;
            for (int i = 0; i < t.childCount; i++)
            {
                var child = t.GetChild(i);
                if (!child.gameObject.activeSelf) continue;
                foreach (var s in TextsUnder(child)) yield return s;
            }
        }

        /// The element's own text: a TextMeshPro text's or a uGUI Text's (read by name, as the
        /// host does not reference the UI packages).
        static string? TextOf(GameObject go)
        {
            foreach (var c in go.GetComponents<Component>())
            {
                if (c == null) continue;
                var type = c.GetType();
                if (!textProperties.TryGetValue(type, out var property))
                {
                    property = null;
                    for (var b = type; b != null; b = b.BaseType)
                        if (b.FullName is "TMPro.TMP_Text" or "UnityEngine.UI.Text")
                        {
                            property = type.GetProperty("text", BindingFlags.Public | BindingFlags.Instance);
                            break;
                        }
                    textProperties[type] = property;
                }
                if (property?.GetValue(c) is string text) return text;
            }
            return null;
        }
    }

    /// uGUI's EventSystem.RaycastAll at a screen point, through reflection: the host does not
    /// reference the UI package it loads.
    [RunsRarely("for a test script")]
    static class UiRaycast
    {
        static Type? eventSystemType, pointerDataType, resultType;
        static MethodInfo? raycastAll;
        static PropertyInfo? current, position, resultObject;
        static bool resolved;

        /// uGUI is loaded, but without a member this uses.
        public static bool Missing { get; private set; }

        /// What the current EventSystem's raycasters hit at a screen point (Input.mousePosition's
        /// coordinates), topmost first; null when there is no EventSystem.
        public static List<GameObject>? Hits(Vector2 screen)
        {
            if (!Resolve()) return null;
            var system = current!.GetValue(null);
            if (system == null || system is UnityEngine.Object o && o == null) return null;
            var data = Activator.CreateInstance(pointerDataType!, system);
            position!.SetValue(data, screen);
            var results = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(resultType!))!;
            raycastAll!.Invoke(system, [data, results]);
            return results.Cast<object>().Select(r => resultObject!.GetValue(r) as GameObject).Where(g => g != null).Select(g => g!).ToList();
        }

        static object? sharedSystem, sharedData;
        static IList? sharedResults;

        /// Whether a GameObject the current EventSystem's raycasters hit at a screen point passes
        /// `match`. For checks every frame: one PointerEventData and result list, reused.
        public static bool AnyHit(Vector2 screen, Func<GameObject, bool> match)
        {
            if (!Resolve()) return false;
            var system = current!.GetValue(null);
            if (system == null || system is UnityEngine.Object o && o == null) return false;
            if (!ReferenceEquals(system, sharedSystem))
            {
                sharedData = Activator.CreateInstance(pointerDataType!, system);
                sharedSystem = system;
            }
            sharedResults ??= (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(resultType!))!;
            position!.SetValue(sharedData, screen);
            sharedResults.Clear();
            raycastAll!.Invoke(system, [sharedData, sharedResults]);
            foreach (var result in sharedResults)
                if (resultObject!.GetValue(result) is GameObject hit && hit != null && match(hit))
                    return true;
            return false;
        }

        static bool Resolve()
        {
            if (resolved || Missing) return resolved;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                eventSystemType ??= assembly.GetType("UnityEngine.EventSystems.EventSystem");
                pointerDataType ??= assembly.GetType("UnityEngine.EventSystems.PointerEventData");
                resultType ??= assembly.GetType("UnityEngine.EventSystems.RaycastResult");
            }
            if (eventSystemType == null || pointerDataType == null || resultType == null) return false; // not loaded yet
            current = eventSystemType.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
            position = pointerDataType.GetProperty("position");
            resultObject = resultType.GetProperty("gameObject");
            raycastAll = eventSystemType.GetMethod("RaycastAll");
            resolved = raycastAll != null && current != null && position != null && resultObject != null;
            Missing = !resolved;
            return resolved;
        }
    }
}
