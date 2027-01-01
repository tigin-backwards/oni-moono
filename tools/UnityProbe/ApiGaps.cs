// Unity members that mods call and ours lacked ("PROBE ... AG <part> ..."), at the main menu (10 s
// in). With PROBE_SCENARIO=apigaps only this probe runs; it ends with an ApiGapsProbeDone canvas.
// PROBE_AG_PARTS (comma-separated) runs only some parts. Parts:
//   rt      what RenderTexture.active binds: GL.Clear and GL drawing after setting it, against
//           Graphics.SetRenderTarget; the viewport after either; what active is after
//           SetRenderTarget, Blit, a camera's Render (and inside its onPostRender) and null;
//           whether setting it creates the texture.
//   shader  every loaded shader's property introspection (count, names, ids, types, flags,
//           descriptions, attributes, defaults, range limits, texture dimension and default
//           name, FindPropertyIndex), each getter on every property, out-of-range indices.
//   rtctor  each RenderTexture constructor: the description it makes.
//   web     UnityWebRequest.Post(string, string), UploadHandlerRaw, DownloadHandlerBuffer,
//           DownloadHandlerFile and UnityWebRequestTexture against a loopback server that logs
//           the raw request.
//   curve   AnimationCurve.RemoveKey and SmoothTangents.
//   copy    Graphics.CopyTexture between Texture2Ds, readable or not, and what Apply does after.
//   misc    GarbageCollector's incremental members, Camera.ResetCullingMatrix,
//           SpriteRenderer.drawMode, NativeArray with an Allocator.
//   ps      ParticleSystem bursts, velocity over lifetime, start size and rate multiplier.
//   bounds  Collider.bounds and Collider2D.bounds.
//   video   VideoPlayer source, url, renderMode, timeUpdateMode, sendFrameReadyEvents, width,
//           height, errorReceived and frameReady.
//   gui     GUILayout.SelectionGrid and PasswordField: their rects and results.
//   sync    Physics.SyncTransforms: raycasts at a collider moved, scaled and reparented, before
//           and after it; autoSyncTransforms; from a worker thread.
//   mipmap  Texture2D.ignoreMipmapLimit: its defaults, what a texture of three colored levels
//           draws under globalTextureMipmapLimit 0 to 5 as it is toggled, after LoadImage,
//           Reinitialize and Instantiate, on non-readable and loaded textures.
//   srgb    Texture.isDataSRGB: script textures by constructor (linear flag, GraphicsFormat),
//           render textures by readWrite, loaded textures (anim atlases, sprites, fonts),
//           destroyed, from a worker thread; and a texel's round trip through the Blit and
//           ReadPixels a mod built on it does (All Duplicants is black!!!).
//   tempsrgb RenderTexture.GetTemporary's read/write mode: sRGB, graphicsFormat and the
//           descriptor's of each, whether a released temporary of one mode serves another, a
//           descriptor asking for sRGB, and a texel's Blit round trip through each mode.
//   texclone Object.Instantiate of a Texture2D: the clone's name, size, format, color space,
//           sampler settings, texels (applied or not, on the CPU and as drawn), readable or not,
//           of a loaded atlas, and whether the copies share texels.
//   texarray Texture2DArray's constructors (what each makes, invalid arguments), GetPixels,
//           SetPixels and their 32-bit forms by element and mip, Apply's mips and
//           makeNoLongerReadable, Instantiate.
//   cubemap Cubemap's constructors, GetPixel/SetPixel and GetPixels/SetPixels by face and mip,
//           Apply, a non-readable cubemap, Instantiate.
//   scenes  SceneManager.sceneCountInBuildSettings and SceneUtility's build index lookups.
//   volume  AudioSource.volume: its default, what values read back, on disabled, inactive,
//           instantiated and destroyed sources, from a worker thread.
//   unload  Resources.UnloadAsset on each kind of object, made at run time or loaded from a file:
//           whether it throws, what it logs and whether the object lives on.
//   spritemask SpriteRenderer.maskInteraction in a scene without a SpriteMask, over a sprite whose
//           material writes the stencil (U60's vistas): where each setting draws, with a material
//           that tests the stencil and with the default sprite material.
//   angle   Mathf.MoveTowardsAngle (and DeltaAngle) over angles past a turn, both ways round, at
//           and beside the limit, with a negative, infinite and NaN limit: each value's bits.
//   redirect UnityWebRequest.redirectLimit: its default and what it takes, then redirects of each
//           status, chains at, under and over a limit, a POST's method and body after one, a
//           redirect without a Location, and which headers follow to the same and another host.
//   fileurl UnityWebRequest at files whose names hold characters an address gives a meaning
//           (space, #, %, ?, +, accents), by plain path, "file://" + path and Uri: the
//           address it makes and whether the file is read.
//   newer   members mods of late 2026 use: ScreenCapture.CaptureScreenshotAsTexture,
//           SpriteRenderer.tileMode, MainModule.useUnscaledTime, Display.Activate,
//           Canvas.targetDisplay (set), Physics and Physics2D.simulationMode, ProfilerRecorder over GC.Alloc, TMP_UpdateManager's
//           members.
//   ratios  when TextMeshPro sets a material's scale ratios (_ScaleRatioA, B, C), which keep an
//           outline, glow or shadow inside each letter's box: a material with an underlay given
//           to a text through fontMaterial or fontSharedMaterial, changed in place, before and
//           after the mesh is made, on an active, inactive and masked text, and in the shared
//           material of the font (Blueprints Expanded's outlined counts, #248).
//   random  seeded random calls to 33 groups of functions (RandomCalls.cs); only when named.
//   text    Input.inputString while a spec types (tests/e2e/probe-inputstring.yaml): each frame a
//           key went down or the string is not empty, the string, the keys down and the
//           selected object; with no field focused, in a uGUI InputField and in a
//           KInputTextField (TMP); keys held until they repeat; read twice and at the end of
//           the frame; from a worker thread. Ends when its Done button is clicked. Runs only
//           when PROBE_AG_PARTS names it.
#pragma warning disable CS0618 // the obsolete members are what mods call
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using TMPro;
using UnityEngine.EventSystems;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Networking;
using UnityEngine.Rendering;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using UnityEngine.Video;

namespace SemanticsProbe
{
    public class ApiGaps : MonoBehaviour
    {
        bool started;
        float sceneStart = -1f;
        static string part = "";
        static void L(string s) => Rec.Log("AG " + part + " " + s);
        static string F(float f) => f.ToString("R", CultureInfo.InvariantCulture);
        static string F(double f) => f.ToString("R", CultureInfo.InvariantCulture);
        static string V(Vector2 v) => "(" + F(v.x) + "," + F(v.y) + ")";
        static string V(Vector3 v) => "(" + F(v.x) + "," + F(v.y) + "," + F(v.z) + ")";
        static string V(Vector4 v) => "(" + F(v.x) + "," + F(v.y) + "," + F(v.z) + "," + F(v.w) + ")";
        static string R(Rect r) => "(" + F(r.x) + "," + F(r.y) + "," + F(r.width) + "," + F(r.height) + ")";
        static string Ex(Exception e) => e.GetType().Name + ": " + e.Message.Replace("\n", "\\n");

        static string Try(Func<object> f)
        {
            try
            {
                var v = f();
                switch (v)
                {
                    case null: return "null";
                    case float x: return F(x);
                    case Vector2 x: return V(x);
                    case Vector3 x: return V(x);
                    case Vector4 x: return V(x);
                    case Color x: return V((Vector4)x);
                    case string s: return "'" + s + "'";
                    case string[] a: return "[" + string.Join("|", a) + "]";
                    case UnityEngine.Object o: return o == null ? "destroyed" : "'" + o.name + "'";
                    default: return Convert.ToString(v, CultureInfo.InvariantCulture);
                }
            }
            catch (Exception e)
            {
                return "THROWS " + Ex(e);
            }
        }

        void Update()
        {
            if (started || SceneManager.GetActiveScene().name != "frontend") return;
            if (sceneStart < 0f) sceneStart = Time.realtimeSinceStartup;
            if (Time.realtimeSinceStartup - sceneStart < 10f) return;
            started = true;
            StartCoroutine(Run());
        }

        static bool Wanted(string name)
        {
            var parts = Environment.GetEnvironmentVariable("PROBE_AG_PARTS");
            // "text" waits for a spec's typing and "random" is long: they run only when named.
            if (string.IsNullOrEmpty(parts)) return name != "text" && name != "random";
            return parts.Split(',').Contains(name);
        }

        IEnumerator Run()
        {
            Application.logMessageReceived += (msg, trace, type) =>
            {
                if (type != LogType.Log) Rec.Log("AG log " + type + " " + msg.Replace("\n", "\\n"));
            };
            var steps = new (string, Func<IEnumerator>)[]
            {
                ("rt", ActiveParts), ("shader", ShaderParts), ("rtctor", CtorParts), ("web", WebParts), ("webspin", WebSpinParts), ("curve", CurveParts),
                ("copy", CopyParts), ("misc", MiscParts), ("ps", ParticleParts), ("bounds", BoundsParts), ("video", VideoParts),
                ("gui", GuiParts), ("sync", SyncParts), ("mipmap", MipmapParts), ("srgb", SrgbParts), ("volume", VolumeParts),
                ("tempsrgb", TempSrgbParts), ("texclone", TexCloneParts), ("texarray", TexArrayParts), ("cubemap", CubemapParts),
                ("scenes", ScenesParts), ("unload", UnloadParts), ("spritemask", SpriteMaskParts), ("angle", AngleParts), ("redirect", RedirectParts), ("fileurl", FileUrlParts), ("newer", NewerParts), ("ratios", RatiosParts), ("random", () => RandomCalls.Run(L)), ("text", TextParts),
            };
            foreach (var (name, run) in steps)
            {
                if (!Wanted(name)) continue;
                part = name;
                L("begin");
                var e = run();
                while (true)
                {
                    object current;
                    try
                    {
                        if (!e.MoveNext()) break;
                        current = e.Current;
                    }
                    catch (Exception ex)
                    {
                        L("PART THREW " + Ex(ex) + " " + ex.StackTrace.Replace("\n", " | "));
                        break;
                    }
                    yield return current;
                }
                L("end");
            }
            part = "";
            var done = new GameObject("ApiGapsProbeDone", typeof(RectTransform));
            DontDestroyOnLoad(done);
            done.AddComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            L("done");
        }

        // ----- angle -----

        static string Bits(float f) => F(f) + ":" + BitConverter.ToInt32(BitConverter.GetBytes(f), 0).ToString("x8");

        IEnumerator AngleParts()
        {
            float[] angles = { 0f, 0.1f, 10f, 45f, 90f, 179.9f, 180f, 180.1f, 270f, 350f, 359.99f, 360f, 370f, 725.3f, -0.1f, -10f, -180f, -350f, -725.3f, 1e6f };
            float[] limits = { 0f, 0.016f, 5f, 20f, 180f, 1000f, -5f, float.PositiveInfinity, float.NaN };
            foreach (var a in angles)
                foreach (var b in angles)
                    L(F(a) + " " + F(b) + " delta " + Bits(Mathf.DeltaAngle(a, b)) + " move " + string.Join(" ", limits.Select(l => Bits(Mathf.MoveTowardsAngle(a, b, l)))));
            L("nan " + Bits(Mathf.MoveTowardsAngle(float.NaN, 1f, 1f)) + " " + Bits(Mathf.MoveTowardsAngle(1f, float.NaN, 1f)) + " " + Bits(Mathf.MoveTowardsAngle(float.PositiveInfinity, 1f, 1f)));
            yield break;
        }

        // ----- redirect -----

        static UnityWebRequest Get(string url, int? limit = null, string method = "GET", string body = null)
        {
            var r = new UnityWebRequest(url, method) { downloadHandler = new DownloadHandlerBuffer() };
            if (body != null) r.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body)) { contentType = "application/json" };
            if (limit.HasValue) r.redirectLimit = limit.Value;
            return r;
        }

        /// The outcome, the address after it, and how many requests the server saw, with the first
        /// and last of them.
        IEnumerator Follow(LoopbackServer server, string what, UnityWebRequest r)
        {
            yield return r.SendWebRequest();
            yield return new WaitForSecondsRealtime(0.1f);
            L(what + ": " + Outcome(r) + " url=" + Try(() => r.url) + " Location=" + Try(() => r.GetResponseHeader("Location")));
            lock (server.Requests)
            {
                L(what + " requests=" + server.Requests.Count + (server.Requests.Count == 0 ? "" : " last: " + server.Requests[server.Requests.Count - 1]));
                server.Requests.Clear();
            }
            r.Dispose();
        }

        IEnumerator RedirectParts()
        {
            var server = new LoopbackServer();
            var other = new LoopbackServer();
            string at = "http://127.0.0.1:" + server.Port + "/redirect/";
            var plain = new UnityWebRequest(at);
            L("default=" + Try(() => plain.redirectLimit));
            foreach (int limit in new[] { 0, 1, 32, 128, 129, 100000, -1, -2, int.MinValue })
                L("set " + limit + ": " + Try(() => { plain.redirectLimit = limit; return plain.redirectLimit; }));
            plain.Dispose();
            L("disposed: " + Try(() => plain.redirectLimit) + " set: " + Try(() => { plain.redirectLimit = 1; return "ok"; }));
            var sent = Get(at + "302/1");
            var op = sent.SendWebRequest();
            L("sent: " + Try(() => { sent.redirectLimit = 1; return "ok " + sent.redirectLimit; }));
            yield return op;
            L("done: " + Try(() => { sent.redirectLimit = 1; return "ok " + sent.redirectLimit; }));
            sent.Dispose();
            yield return new WaitForSecondsRealtime(0.1f);
            lock (server.Requests) server.Requests.Clear();

            foreach (int code in new[] { 300, 301, 302, 303, 304, 305, 307, 308 })
            {
                yield return Follow(server, "GET " + code, Get(at + code + "/1"));
                yield return Follow(server, "GET " + code + " limit 0", Get(at + code + "/1", 0));
                yield return Follow(server, "POST " + code, Get(at + code + "/1", null, "POST", "{}"));
                yield return Follow(server, "PUT " + code, Get(at + code + "/1", null, "PUT", "{}"));
                yield return Follow(server, "GET " + code + " no Location", Get(at + code + "/none"));
                yield return Follow(server, "GET " + code + " no Location limit 0", Get(at + code + "/none", 0));
            }
            yield return Follow(server, "HEAD 302", Get(at + "302/1", null, "HEAD"));
            foreach (var (hops, limit) in new (int, int?)[] { (1, 1), (2, 1), (3, 3), (4, 3), (32, null), (33, null), (40, 64), (2, -1) })
                yield return Follow(server, hops + " hops limit " + (limit.HasValue ? limit.ToString() : "default"), Get(at + "302/" + hops, limit));
            yield return Follow(server, "POST limit 0 200", Get("http://127.0.0.1:" + server.Port + "/x", 0, "POST", "{}"));
            foreach (var to in new[] { "", "/" + other.Port })
            {
                var r = Get(at + "302/1" + to);
                r.SetRequestHeader("Authorization", "Bearer secret");
                r.SetRequestHeader("X-Mine", "1");
                yield return Follow(server, "headers" + (to == "" ? " same host" : " other port"), r);
                lock (other.Requests)
                {
                    foreach (var q in other.Requests) L("other port saw: " + q);
                    other.Requests.Clear();
                }
            }
            var nobody = new UnityWebRequest(at + "302/1") { redirectLimit = 0 };
            yield return Follow(server, "no handler limit 0", nobody);
            server.Stop();
            other.Stop();
        }

        // ----- fileurl -----

        IEnumerator FileUrlParts()
        {
            string dir = Path.Combine(Path.GetTempPath(), "probe-fileurl");
            Directory.CreateDirectory(dir);
            foreach (var name in new[]
            {
                "plain", "a b", "c#1", "100%", "a%20b", "a%2", "a%zz", "plus+", "a+b c", "a+b%20c", "q?x", "é", "日本", "semi;x", "amp&x", "[x]", "{x}", "a'b", "a\\b", "a:b", "a|b", "~x", "@x", "a\"b", "a^b`", "..x", "e\u0301",
            })
            {
                string path = dir + "/" + name;
                L("file '" + name + "': " + Try(() => { File.WriteAllText(path, "<" + name + ">"); return "ok"; }));
                foreach (var (how, url) in new (string, string)[]
                {
                    ("path", path), ("file://", "file://" + path), ("file:///", "file:///" + path), ("file:", "file:" + path), ("FILE://", "FILE://" + path), ("localhost", "file://localhost" + path),
                    ("escaped", "file://" + Uri.EscapeUriString(path)), ("escaped data", "file://" + dir + "/" + Uri.EscapeDataString(name)),
                })
                    yield return ReadFile(how, () => Get(url));
                yield return ReadFile("Uri", () => UnityWebRequest.Get(new Uri(path)));
                yield return ReadFile("AbsoluteUri", () => Get(new Uri(path).AbsoluteUri));
            }
            File.WriteAllText(dir + "/empty", "");
            yield return ReadFile("empty", () => Get("file://" + dir + "/empty"));
            yield return ReadFile("folder", () => Get("file://" + dir));
            yield return ReadFile("folder/", () => Get("file://" + dir + "/"));
            yield return ReadFile("missing", () => Get("file://" + dir + "/none"));
            yield return ReadFile("dots", () => Get("file://" + dir + "/../probe-fileurl/./plain"));
            yield return ReadFile("double slash", () => Get("file://" + dir + "//plain"));
            yield return ReadFile("HEAD", () => Get("file://" + dir + "/plain", null, "HEAD"));
            yield return ReadFile("no handler", () => new UnityWebRequest("file://" + dir + "/plain"));
            foreach (var method in new[] { "POST", "PUT", "DELETE", "get" })
                yield return ReadFile(method, () => Get("file://" + dir + "/plain", null, method, method == "PUT" ? "{}" : null));
            foreach (var (how, name) in new[] { ("missing", "/none"), ("folder", ""), ("empty", "/empty"), ("bad escape", "/a%zz"), ("escaped slash", "%2Fplain") })
                yield return ReadFile("file:/// " + how, () => Get("file:///" + dir + name));
            yield return ReadFile("file:/// HEAD", () => Get("file:///" + dir + "/plain", null, "HEAD"));
            yield return ReadFile("file:/// no handler", () => new UnityWebRequest("file:///" + dir + "/plain"));
            File.Delete(dir + "/locked");
            File.WriteAllText(dir + "/locked", "x");
            if (Path.DirectorySeparatorChar == '\\')
            {
                // Windows: a file another handle keeps to itself, and a network path.
                using (new FileStream(dir + "/locked", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    yield return ReadFile("locked", () => Get("file://" + dir + "/locked"));
                    yield return ReadFile("file:/// locked", () => Get("file:///" + dir + "/locked"));
                }
                string full = Path.GetFullPath(dir), unc = "\\\\localhost\\" + full[0] + "$" + full.Substring(2);
                foreach (var name in new[] { "plain", "a b", "c#1", "none" })
                {
                    string path = unc + "\\" + name;
                    yield return ReadFile("network " + name, () => Get(path));
                    yield return ReadFile("network file:", () => Get("file:" + path.Replace('\\', '/')));
                    yield return ReadFile("network file:///", () => Get("file:///" + path));
                    yield return ReadFile("network Uri", () => UnityWebRequest.Get(new Uri(path)));
                    string backslashes = full + "\\" + name;
                    yield return ReadFile("backslashes", () => Get(backslashes));
                    yield return ReadFile("backslashes file://", () => Get("file://" + backslashes));
                    yield return ReadFile("backslashes file:///", () => Get("file:///" + backslashes));
                }
                yield break;
            }
            using (var chmod = System.Diagnostics.Process.Start("chmod", "000 " + dir + "/locked")) chmod.WaitForExit();
            yield return ReadFile("locked", () => Get("file://" + dir + "/locked"));
            yield return ReadFile("file:/// locked", () => Get("file:///" + dir + "/locked"));
            // A download into a file on a full disk.
            File.WriteAllBytes(dir + "/big", new byte[3000000]);
            foreach (var (how, url) in new[] { ("small", "file://" + dir + "/plain"), ("big", "file://" + dir + "/big"), ("file:/// small", "file:///" + dir + "/plain"), ("file:/// big", "file:///" + dir + "/big") })
                yield return ReadFile("full disk " + how, () => new UnityWebRequest(url) { downloadHandler = new DownloadHandlerFile("/dev/full") });
            yield return ReadFile("unknown scheme", () => Get("foo://" + dir + "/plain"));
            yield return ReadFile("empty address", () => Get(""));
            yield return ReadFile("file:// alone", () => Get("file://"));
        }

        IEnumerator ReadFile(string how, Func<UnityWebRequest> make)
        {
            UnityWebRequest r = null;
            string made = Try(() => { r = make(); return r.url; });
            if (r == null)
            {
                L("  " + how + ": " + made);
                yield break;
            }
            yield return r.SendWebRequest();
            L("  " + how + ": " + made + " " + r.result + " " + r.responseCode + " error=" + Try(() => r.error) + " bytes=" + r.downloadedBytes + " text=" + Try(() => r.downloadHandler?.text)
                + " headers=" + Try(() => r.GetResponseHeaders() is { } h ? string.Join("|", h) : null) + " down=" + F(r.downloadProgress) + " up=" + F(r.uploadProgress));
            r.Dispose();
        }

        // ----- newer -----

        static string Shape(Texture2D t) => t == null ? "null" : t.width + "x" + t.height + " screen=" + (t.width == Screen.width && t.height == Screen.height) + " " + t.format + " " + t.graphicsFormat
            + " mips=" + t.mipmapCount + " readable=" + t.isReadable + " name='" + t.name + "' filter=" + t.filterMode + " wrap=" + t.wrapMode + " srgb=" + t.isDataSRGB + " hide=" + t.hideFlags;

        static string Corners(Texture2D t)
        {
            Color32 P(int x, int y) => t.GetPixels32()[y * t.width + x];
            string H(Color32 c) => c.r.ToString("x2") + c.g.ToString("x2") + c.b.ToString("x2") + c.a.ToString("x2");
            return "bottomleft=" + H(P(2, 2)) + " topleft=" + H(P(2, t.height - 3)) + " bottomright=" + H(P(t.width - 3, 2)) + " topright=" + H(P(t.width - 3, t.height - 3));
        }

        static string OnThread(Func<object> f)
        {
            string result = null;
            var t = new Thread(() => result = Try(f));
            t.Start();
            t.Join();
            return result;
        }

        static IEnumerator Shot(string when)
        {
            Texture2D shot = null;
            L("CaptureScreenshotAsTexture " + when + ": " + Try(() => Shape(shot = ScreenCapture.CaptureScreenshotAsTexture())));
            if (shot != null) L("  " + when + " " + Try(() => Corners(shot)));
            if (shot != null) Destroy(shot);
            yield break;
        }

        IEnumerator NewerParts()
        {
            // Four corner patches over everything, so a capture's rows, columns and alpha show.
            var root = new GameObject("ApiGapsPatches", typeof(RectTransform));
            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 30000;
            var patches = new[] { (new Vector2(0, 0), Color.red), (new Vector2(0, 1), Color.green), (new Vector2(1, 0), Color.blue), (new Vector2(1, 1), new Color(1, 1, 1, 0.5f)) };
            foreach (var (corner, color) in patches)
            {
                var p = new GameObject("patch", typeof(RectTransform), typeof(Image));
                var rect = (RectTransform)p.transform;
                rect.SetParent(root.transform, false);
                rect.anchorMin = rect.anchorMax = rect.pivot = corner;
                rect.anchoredPosition = Vector2.zero;
                rect.sizeDelta = new Vector2(20, 20);
                p.GetComponent<Image>().color = color;
            }
            yield return null;
            yield return null;
            yield return Shot("in update");
            yield return new WaitForEndOfFrame();
            yield return Shot("at end of frame");
            Texture2D super = null;
            L("CaptureScreenshotAsTexture(2) at end of frame: " + Try(() => Shape(super = ScreenCapture.CaptureScreenshotAsTexture(2))));
            if (super != null) { L("  2 " + Try(() => Corners(super))); Destroy(super); }
            // Not from a thread: that ends the original player.
            L("Canvas targetDisplay default=" + canvas.targetDisplay);
            foreach (int d in new[] { 1, 7, 8, -1, 0 }) L("  set " + d + ": " + Try(() => { canvas.targetDisplay = d; return canvas.targetDisplay; }));
            var child = new GameObject("child", typeof(RectTransform)).AddComponent<Canvas>();
            child.transform.SetParent(root.transform, false);
            L("  child set 1: " + Try(() => { child.targetDisplay = 1; return child.targetDisplay + " root " + canvas.targetDisplay; }));
            canvas.targetDisplay = 0;
            Destroy(root);

            L("Display count=" + Display.displays.Length + " active=" + Display.main.active + " Activate: " + Try(() => { Display.main.Activate(); return "ok"; }) + " active=" + Display.main.active);

            var sr = new GameObject("ApiGapsTile").AddComponent<SpriteRenderer>();
            L("tileMode default=" + Try(() => sr.tileMode));
            foreach (int m in new[] { 1, 0, 7 }) L("  set " + m + ": " + Try(() => { sr.tileMode = (SpriteTileMode)m; return (int)sr.tileMode; }));
            L("  clone after 1: " + Try(() => { sr.tileMode = SpriteTileMode.Adaptive; var c = Instantiate(sr); var r = c.tileMode; Destroy(c.gameObject); return r; }));
            Destroy(sr.gameObject);

            var ps = new GameObject("ApiGapsUnscaled").AddComponent<ParticleSystem>();
            var main = ps.main;
            L("useUnscaledTime default=" + Try(() => ps.main.useUnscaledTime) + " set: " + Try(() => { var m = ps.main; m.useUnscaledTime = true; return ps.main.useUnscaledTime; }));
            Destroy(ps.gameObject);

            string Values(Type t) => t.Name + " " + string.Join(",", Enum.GetValues(t).Cast<object>().Select(v => v + "=" + Convert.ToInt32(v)));
            L(Values(typeof(SimulationMode)) + " | " + Values(typeof(SimulationMode2D)) + " | " + Values(typeof(SpriteTileMode)));
            L("Physics.simulationMode default=" + Try(() => Physics.simulationMode) + " autoSimulation=" + Try(() => Physics.autoSimulation) + "; 2D default=" + Try(() => Physics2D.simulationMode));
            foreach (int m in new[] { 2, 1, 7, 0 })
                L("  set " + m + ": 3D " + Try(() => { Physics.simulationMode = (SimulationMode)m; return (int)Physics.simulationMode + " auto=" + Physics.autoSimulation; })
                  + " 2D " + Try(() => { Physics2D.simulationMode = (SimulationMode2D)m; return (int)Physics2D.simulationMode; }));
            L("  from a thread: 3D " + OnThread(() => Physics.simulationMode) + " 2D " + OnThread(() => Physics2D.simulationMode));

            L("GC.Alloc recorder: " + Try(() =>
            {
                var r = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Internal, "GC.Alloc", 128, (Unity.Profiling.ProfilerRecorderOptions)28);
                var text = "valid=" + r.Valid;
                r.Dispose();
                return text;
            }));
            L("TMP_UpdateManager: " + Try(() => string.Join("; ", typeof(TMP_UpdateManager).GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly).Select(m => m.ToString()).OrderBy(m => m, StringComparer.Ordinal))));
        }

        // ----- ratios -----

        static string Ratios(Material m) => m == null ? "null" : "A=" + F(m.GetFloat("_ScaleRatioA")) + " B=" + (m.HasProperty("_ScaleRatioB") ? F(m.GetFloat("_ScaleRatioB")) : "-") + " C=" + F(m.GetFloat("_ScaleRatioC"));

        static Material Shadowed(Material from, float dilate = 1f, float softness = 1f, bool keyword = true)
        {
            var m = new Material(from);
            if (keyword) m.EnableKeyword("UNDERLAY_ON");
            m.SetColor("_UnderlayColor", Color.black);
            m.SetFloat("_UnderlayDilate", dilate);
            m.SetFloat("_UnderlaySoftness", softness);
            return m;
        }

        static float QuadWidth(TMP_Text t)
        {
            var v = t.textInfo.meshInfo[0].vertices;
            return v == null || v.Length < 3 ? float.NaN : v[2].x - v[0].x;
        }

        IEnumerator RatiosParts()
        {
            var root = new GameObject("ApiGapsRatios", typeof(RectTransform));
            root.AddComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            foreach (var name in new[] { "NotoSans-Regular", "GRAYSTROKE REGULAR SDF" })
            {
                var font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().First(f => f.name == name);
                TextMeshProUGUI Make(string what, bool active = true, Transform parent = null)
                {
                    var go = new GameObject(what, typeof(RectTransform));
                    go.SetActive(active);
                    go.transform.SetParent(parent ?? root.transform, false);
                    var t = go.AddComponent<TextMeshProUGUI>();
                    t.font = font;
                    t.text = "x11";
                    return t;
                }
                L(name + " " + font.material.shader.name + " asset " + Ratios(font.material) + " gradient=" + F(font.material.GetFloat("_GradientScale")));
                foreach (var how in new[] { "fontMaterial", "fontSharedMaterial" })
                    foreach (bool active in new[] { true, false })
                        foreach (var (dilate, softness, keyword) in new[] { (1f, 1f, true), (0.2f, 0.1f, true), (1f, 1f, false) })
                        {
                            var t = Make("t", active);
                            yield return null;
                            float plain = QuadWidth(t);
                            var m = Shadowed(t.fontMaterial, dilate, softness, keyword);
                            string made = Ratios(m);
                            if (how == "fontMaterial") t.fontMaterial = m; else t.fontSharedMaterial = m;
                            string set = Ratios(m);
                            yield return null;
                            yield return null;
                            L(name + " " + how + " active=" + active + " dilate=" + F(dilate) + " softness=" + F(softness) + " keyword=" + keyword + ": made " + made + " | set " + set + " | drawn " + Ratios(m) + " same=" + (t.fontSharedMaterial == m)
                              + " rendering " + (active ? Ratios(t.materialForRendering) : "-") + " quad " + plain.ToString("F3") + " -> " + QuadWidth(t).ToString("F3"));
                            Destroy(t.gameObject);
                        }
                // Changed in place once drawn, then told in each way.
                foreach (var how in new[] { "nothing", "SetMaterialDirty", "SetVerticesDirty", "UpdateMeshPadding", "text", "ForceMeshUpdate", "same material" })
                {
                    var t = Make("t");
                    var m = Shadowed(t.fontMaterial, 0.1f, 0.1f);
                    t.fontMaterial = m;
                    yield return null;
                    yield return null;
                    string before = Ratios(m) + " quad " + QuadWidth(t).ToString("F3");
                    m.SetFloat("_UnderlayDilate", 1f);
                    m.SetFloat("_UnderlaySoftness", 1f);
                    switch (how)
                    {
                        case "SetMaterialDirty": t.SetMaterialDirty(); break;
                        case "SetVerticesDirty": t.SetVerticesDirty(); break;
                        case "UpdateMeshPadding": t.UpdateMeshPadding(); break;
                        case "text": t.text = "x12"; break;
                        case "ForceMeshUpdate": t.ForceMeshUpdate(); break;
                        case "same material": t.fontMaterial = m; break;
                    }
                    string now = Ratios(m);
                    yield return null;
                    yield return null;
                    L(name + " in place, " + how + ": " + before + " | now " + now + " | drawn " + Ratios(m) + " quad " + QuadWidth(t).ToString("F3"));
                    Destroy(t.gameObject);
                }
                // In a mask: the material drawn is a stencil copy.
                var mask = new GameObject("mask", typeof(RectTransform), typeof(Image), typeof(Mask));
                mask.transform.SetParent(root.transform, false);
                var masked = Make("masked", true, mask.transform);
                var mm = Shadowed(masked.fontMaterial);
                masked.fontMaterial = mm;
                yield return null;
                yield return null;
                L(name + " masked: " + Ratios(mm) + " rendering " + Ratios(masked.materialForRendering) + " copy=" + (masked.materialForRendering != mm));
                Destroy(mask);
                // Off: the ratios are 1.
                var off = Make("off");
                var om = Shadowed(off.fontMaterial);
                om.EnableKeyword("RATIOS_OFF");
                off.fontMaterial = om;
                yield return null;
                L(name + " RATIOS_OFF: " + Ratios(om));
                Destroy(off.gameObject);
                var direct = Shadowed(font.material);
                L(name + " GetPadding: made " + Ratios(direct) + " padding=" + F(ShaderUtilities.GetPadding(direct, false, false)) + " then " + Ratios(direct));
            }
            Destroy(root);
        }

        // ----- rt -----

        static string Name(RenderTexture t) => t == null ? "null" : t.name;

        static Texture2D readback;

        /// The texture's texels, read through Graphics.SetRenderTarget (which binds in both
        /// players), as "rrggbbaa" per texel bottom row first; the previous target is restored
        /// the same way.
        static string Texels(RenderTexture rt)
        {
            var prev = RenderTexture.active;
            if (readback == null || readback.width != rt.width || readback.height != rt.height)
                readback = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            Graphics.SetRenderTarget(rt);
            readback.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            Graphics.SetRenderTarget(prev);
            var px = readback.GetPixels32();
            var sb = new StringBuilder();
            for (int i = 0; i < px.Length; i++)
            {
                if (i > 0) sb.Append(i % rt.width == 0 ? "/" : " ");
                sb.Append(px[i].r.ToString("x2")).Append(px[i].g.ToString("x2")).Append(px[i].b.ToString("x2")).Append(px[i].a.ToString("x2"));
            }
            return sb.ToString();
        }

        /// A single texel's color name, when the texture is uniform.
        static string Uniform(RenderTexture rt)
        {
            var t = Texels(rt);
            var parts = t.Split(' ', '/').Distinct().ToArray();
            return parts.Length == 1 ? parts[0] : t;
        }

        static void Fill(RenderTexture rt, Color32 c)
        {
            var prev = RenderTexture.active;
            Graphics.SetRenderTarget(rt);
            GL.Clear(true, true, c);
            Graphics.SetRenderTarget(prev);
        }

        static Material colorMat;

        /// A quad over [0,1]² in GL.LoadOrtho's space, colored c.
        static void Quad(Color c)
        {
            if (colorMat == null) colorMat = new Material(Shader.Find("Hidden/Internal-Colored"));
            GL.PushMatrix();
            GL.LoadOrtho();
            colorMat.SetPass(0);
            GL.Begin(GL.QUADS);
            GL.Color(c);
            GL.Vertex3(0, 0, 0);
            GL.Vertex3(1, 0, 0);
            GL.Vertex3(1, 1, 0);
            GL.Vertex3(0, 1, 0);
            GL.End();
            GL.PopMatrix();
        }

        static RenderTexture NewRt(string name, int size = 4)
        {
            var rt = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32) { name = name };
            rt.Create();
            return rt;
        }

        static readonly Color32 Grey = new Color32(40, 40, 40, 255), Red = new Color32(255, 0, 0, 255), Green = new Color32(0, 255, 0, 255),
            Blue = new Color32(0, 0, 255, 255), Yellow = new Color32(255, 255, 0, 255), Cyan = new Color32(0, 255, 255, 255);

        IEnumerator ActiveParts()
        {
            L("start active=" + Name(RenderTexture.active));
            var a = NewRt("A");
            var b = NewRt("B");
            var a8 = NewRt("A8", 8);
            var b8 = NewRt("B8", 8);

            Fill(a, Grey); Fill(b, Grey);
            RenderTexture.active = a;
            L("set A: active=" + Name(RenderTexture.active));
            GL.Clear(false, true, Red);
            L("set A, GL.Clear red: A=" + Uniform(a) + " B=" + Uniform(b));

            Fill(a, Grey); Fill(b, Grey);
            Graphics.SetRenderTarget(b);
            RenderTexture.active = a;
            L("SetRenderTarget B then set A: active=" + Name(RenderTexture.active));
            GL.Clear(false, true, Green);
            L("SetRenderTarget B, set A, GL.Clear green: A=" + Uniform(a) + " B=" + Uniform(b));

            Fill(a, Grey); Fill(b, Grey);
            RenderTexture.active = b;
            Graphics.SetRenderTarget(a);
            L("set B then SetRenderTarget A: active=" + Name(RenderTexture.active));
            GL.Clear(false, true, Yellow);
            L("set B, SetRenderTarget A, GL.Clear yellow: A=" + Uniform(a) + " B=" + Uniform(b));

            Fill(a, Grey); Fill(b, Grey);
            RenderTexture.active = a;
            Quad(Blue);
            L("set A, GL quad blue: A=" + Uniform(a) + " B=" + Uniform(b));

            // The viewport: a small one set on the previous target, then the target changes.
            foreach (var how in new[] { "set", "SetRenderTarget", "set-same", "SetRenderTarget-same" })
            {
                Fill(a8, Grey); Fill(b8, Grey);
                Graphics.SetRenderTarget(a8);
                GL.Viewport(new Rect(0, 0, 2, 2));
                var next = how.EndsWith("-same") ? a8 : b8;
                if (how.StartsWith("set")) RenderTexture.active = next;
                else Graphics.SetRenderTarget(next);
                Quad(Cyan);
                L("viewport 2x2 on A8, then " + how + " " + next.name + ", quad cyan: A8=" + Texels(a8) + " B8=" + Texels(b8));
                Fill(a8, Grey); Fill(b8, Grey);
                Graphics.SetRenderTarget(a8);
                GL.Viewport(new Rect(0, 0, 2, 2));
                if (how.StartsWith("set")) RenderTexture.active = next;
                else Graphics.SetRenderTarget(next);
                GL.Clear(false, true, Cyan);
                L("viewport 2x2 on A8, then " + how + " " + next.name + ", GL.Clear cyan: A8=" + Texels(a8) + " B8=" + Texels(b8));
            }

            // ReadPixels after setting active alone.
            Fill(a, Red); Fill(b, Green);
            Graphics.SetRenderTarget(b);
            RenderTexture.active = a;
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            t.ReadPixels(new Rect(0, 0, 4, 4), 0, 0);
            var c = t.GetPixel(1, 1);
            L("SetRenderTarget B (green), set A (red), ReadPixels: " + V((Vector4)c));

            // Not created: does setting active create it?
            var nc = new RenderTexture(4, 4, 0, RenderTextureFormat.ARGB32) { name = "NotCreated" };
            L("new: created=" + nc.IsCreated());
            RenderTexture.active = nc;
            L("set new: created=" + nc.IsCreated() + " active=" + Name(RenderTexture.active));
            GL.Clear(false, true, Red);
            L("set new, GL.Clear red: NotCreated=" + Uniform(nc));
            RenderTexture.active = null;

            // What active is after the ways a target changes.
            Graphics.SetRenderTarget(a);
            L("after SetRenderTarget A: active=" + Name(RenderTexture.active));
            Graphics.SetRenderTarget(null);
            L("after SetRenderTarget null: active=" + Name(RenderTexture.active));
            RenderTexture.active = a;
            Graphics.Blit(Texture2D.whiteTexture, b);
            L("set A, Blit to B: active=" + Name(RenderTexture.active));
            RenderTexture.active = a;
            Graphics.Blit(Texture2D.whiteTexture, b, colorMat);
            L("set A, Blit to B with a material: active=" + Name(RenderTexture.active));

            var camTarget = new RenderTexture(4, 4, 24, RenderTextureFormat.ARGB32) { name = "CamTarget" };
            camTarget.Create();
            var go = new GameObject("ApiGapsCamera");
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.targetTexture = camTarget;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.cullingMask = 0;
            string inside = "";
            Camera.CameraCallback post = cc =>
            {
                if (cc != cam) return;
                inside += " onPostRender active=" + Name(RenderTexture.active);
                Fill(a, Grey);
                RenderTexture.active = a;
                GL.Clear(false, true, Yellow);
                inside += " (set A, cleared yellow)";
            };
            foreach (var before in new[] { (RenderTexture)null, b })
            {
                inside = "";
                Fill(a, Grey); Fill(camTarget, Grey);
                Camera.onPostRender += post;
                RenderTexture.active = before;
                cam.Render();
                Camera.onPostRender -= post;
                L("set " + Name(before) + ", Render a camera into CamTarget: active=" + Name(RenderTexture.active) + inside + " A=" + Uniform(a) + " CamTarget=" + Uniform(camTarget));
                Fill(a, Grey);
                GL.Clear(false, true, Green);
                L("  then GL.Clear green: A=" + Uniform(a) + " B=" + Uniform(b) + " CamTarget=" + Uniform(camTarget));
            }
            Destroy(go);

            // null: the screen.
            Graphics.SetRenderTarget(a);
            RenderTexture.active = null;
            L("SetRenderTarget A, set null: active=" + Name(RenderTexture.active));
            Fill(a, Grey);
            GL.Clear(false, true, Red);
            var screen = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            screen.ReadPixels(new Rect(0, 0, 4, 4), 0, 0);
            L("SetRenderTarget A, set null, GL.Clear red: A=" + Uniform(a) + " screen(0,0)=" + V((Vector4)screen.GetPixel(0, 0)));
            yield return null;
            L("next frame: active=" + Name(RenderTexture.active));
            RenderTexture.active = a;
            yield return null;
            L("set A, next frame: active=" + Name(RenderTexture.active));
            yield return new WaitForEndOfFrame();
            L("at end of frame: active=" + Name(RenderTexture.active));
            RenderTexture.active = a;
            Fill(b, Grey);
            yield return new WaitForEndOfFrame();
            L("set A, at end of frame: active=" + Name(RenderTexture.active));
            RenderTexture.active = null;
        }

        // ----- shader -----

        IEnumerator ShaderParts()
        {
            var shaders = Resources.FindObjectsOfTypeAll<Shader>().OrderBy(s => s.name, StringComparer.Ordinal).ToArray();
            L("shaders " + shaders.Length);
            foreach (var s in shaders)
            {
                int n = s.GetPropertyCount();
                L("shader '" + s.name + "' count=" + n + " find(_MainTex)=" + Try(() => s.FindPropertyIndex("_MainTex")) + " find(nope)=" + Try(() => s.FindPropertyIndex("nope"))
                  + " find(null)=" + Try(() => s.FindPropertyIndex(null)) + " find('')=" + Try(() => s.FindPropertyIndex("")));
                for (int i = -1; i <= n; i++)
                {
                    int k = i;
                    L("  [" + k + "] name=" + Try(() => s.GetPropertyName(k)) + " id=" + Try(() => s.GetPropertyNameId(k))
                      + " idOk=" + Try(() => s.GetPropertyNameId(k) == Shader.PropertyToID(s.GetPropertyName(k)))
                      + " find=" + Try(() => s.FindPropertyIndex(s.GetPropertyName(k)))
                      + " findUpper=" + Try(() => s.FindPropertyIndex(s.GetPropertyName(k).ToUpperInvariant()))
                      + " type=" + Try(() => s.GetPropertyType(k)) + " flags=" + Try(() => s.GetPropertyFlags(k)) + " (" + Try(() => (int)s.GetPropertyFlags(k)) + ")"
                      + " desc=" + Try(() => s.GetPropertyDescription(k)) + " attrs=" + Try(() => s.GetPropertyAttributes(k))
                      + " float=" + Try(() => s.GetPropertyDefaultFloatValue(k)) + " vector=" + Try(() => s.GetPropertyDefaultVectorValue(k))
                      + " range=" + Try(() => s.GetPropertyRangeLimits(k)) + " dim=" + Try(() => s.GetPropertyTextureDimension(k))
                      + " texdef=" + Try(() => s.GetPropertyTextureDefaultName(k)));
                    if (k >= 0 && k < n) L("  [" + k + "] int=" + Try(() => s.GetPropertyDefaultIntValue(k)));
                }
            }
            yield break;
        }

        // ----- rtctor -----

        static void Describe(string what, Func<RenderTexture> make)
        {
            RenderTexture rt;
            try
            {
                rt = make();
            }
            catch (Exception e)
            {
                L(what + " THROWS " + Ex(e));
                return;
            }
            if (rt == null) { L(what + " null"); return; }
            var d = rt.descriptor;
            L(what + ": " + rt.width + "x" + rt.height + " depth=" + rt.depth + " format=" + Try(() => rt.format) + " graphicsFormat=" + Try(() => rt.graphicsFormat)
              + " depthStencilFormat=" + Try(() => rt.depthStencilFormat) + " stencilFormat=" + Try(() => rt.stencilFormat) + " sRGB=" + rt.sRGB
              + " useMipMap=" + rt.useMipMap + " autoGenerateMips=" + rt.autoGenerateMips + " mipmapCount=" + rt.mipmapCount + " aa=" + rt.antiAliasing
              + " dimension=" + Try(() => rt.dimension) + " volumeDepth=" + rt.volumeDepth + " created=" + rt.IsCreated() + " name='" + rt.name + "'"
              + " filter=" + rt.filterMode + " wrap=" + rt.wrapMode + " aniso=" + rt.anisoLevel + " readable=" + rt.isReadable
              + " | desc " + d.width + "x" + d.height + " colorFormat=" + d.colorFormat + " graphicsFormat=" + d.graphicsFormat + " depthBufferBits=" + d.depthBufferBits
              + " depthStencilFormat=" + Try(() => d.depthStencilFormat) + " sRGB=" + d.sRGB + " mipCount=" + d.mipCount + " msaa=" + d.msaaSamples + " useMipMap=" + d.useMipMap
              + " autoGenerateMips=" + d.autoGenerateMips + " dimension=" + d.dimension + " volumeDepth=" + d.volumeDepth);
            try
            {
                L(what + "   create=" + rt.Create() + " created=" + rt.IsCreated() + " mipmapCount=" + rt.mipmapCount);
                rt.Release();
            }
            catch (Exception e)
            {
                L(what + "   create THROWS " + Ex(e));
            }
            Destroy(rt);
        }

        IEnumerator CtorParts()
        {
            L("colorSpace=" + QualitySettings.activeColorSpace + " LDR=" + SystemInfo.GetGraphicsFormat(DefaultFormat.LDR) + " HDR=" + SystemInfo.GetGraphicsFormat(DefaultFormat.HDR));
            foreach (DefaultFormat f in Enum.GetValues(typeof(DefaultFormat)))
                L("SystemInfo.GetGraphicsFormat(" + f + ")=" + Try(() => SystemInfo.GetGraphicsFormat(f)));
            Describe("(16,8,24)", () => new RenderTexture(16, 8, 24));
            Describe("(16,8,24,ARGB32)", () => new RenderTexture(16, 8, 24, RenderTextureFormat.ARGB32));
            foreach (DefaultFormat f in Enum.GetValues(typeof(DefaultFormat)))
            {
                var ff = f;
                Describe("(16,8,0," + f + ")", () => new RenderTexture(16, 8, 0, ff));
                Describe("(16,8,24," + f + ")", () => new RenderTexture(16, 8, 24, ff));
            }
            foreach (var g in new[] { GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.R8G8B8A8_SRGB, GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.R32_SFloat,
                         GraphicsFormat.B8G8R8A8_UNorm, GraphicsFormat.None, GraphicsFormat.D24_UNorm_S8_UInt, GraphicsFormat.RGBA_DXT5_UNorm })
            {
                var gg = g;
                Describe("(16,8,0," + g + ")", () => new RenderTexture(16, 8, 0, gg));
                Describe("(16,8,24," + g + ")", () => new RenderTexture(16, 8, 24, gg));
                Describe("(16,8,16," + g + ",mip 3)", () => new RenderTexture(16, 8, 16, gg, 3));
            }
            foreach (var mips in new[] { -1, 0, 1, 3, 5, 6, 20 })
            {
                var m = mips;
                Describe("(16,8,24,R8G8B8A8_UNorm,mip " + m + ")", () => new RenderTexture(16, 8, 24, GraphicsFormat.R8G8B8A8_UNorm, m));
                Describe("(16,8,24,ARGB32,mip " + m + ")", () => new RenderTexture(16, 8, 24, RenderTextureFormat.ARGB32, m));
            }
            foreach (var f in new[] { RenderTextureFormat.ARGB32, RenderTextureFormat.Default, RenderTextureFormat.ARGBHalf, RenderTextureFormat.RFloat, RenderTextureFormat.DefaultHDR,
                         RenderTextureFormat.Depth, RenderTextureFormat.R8, RenderTextureFormat.BGRA32 })
            {
                var ff = f;
                Describe("(16,8,0," + f + ",mip 2)", () => new RenderTexture(16, 8, 0, ff, 2));
                foreach (RenderTextureReadWrite rw in Enum.GetValues(typeof(RenderTextureReadWrite)))
                {
                    var r = rw;
                    Describe("(16,8,24," + f + "," + rw + ")", () => new RenderTexture(16, 8, 24, ff, r));
                }
            }
            Describe("(16,8,0,ARGB32,(RenderTextureReadWrite)7)", () => new RenderTexture(16, 8, 0, RenderTextureFormat.ARGB32, (RenderTextureReadWrite)7));
            foreach (var (c, ds) in new[]
                     {
                         (GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.D24_UNorm_S8_UInt), (GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.None),
                         (GraphicsFormat.R8G8B8A8_SRGB, GraphicsFormat.D32_SFloat), (GraphicsFormat.None, GraphicsFormat.D24_UNorm_S8_UInt),
                         (GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.D16_UNorm), (GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.R8G8B8A8_UNorm),
                         (GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.D32_SFloat_S8_UInt), (GraphicsFormat.None, GraphicsFormat.None),
                     })
            {
                var (cc, dd) = (c, ds);
                Describe("(16,8," + c + "," + ds + ")", () => new RenderTexture(16, 8, cc, dd));
                Describe("(16,8," + c + "," + ds + ",mip 3)", () => new RenderTexture(16, 8, cc, dd, 3));
                Describe("(16,8," + c + "," + ds + ",mip 0)", () => new RenderTexture(16, 8, cc, dd, 0));
            }
            Describe("(0,8,24,ARGB32,Linear)", () => new RenderTexture(0, 8, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear));
            var temp = RenderTexture.GetTemporary(16, 8, 0);
            L("GetTemporary(16,8,0): wrap=" + temp.wrapMode + " filter=" + temp.filterMode + " aniso=" + temp.anisoLevel);
            RenderTexture.ReleaseTemporary(temp);
            Describe("(desc 16x8 ARGB32 24)", () => new RenderTexture(new RenderTextureDescriptor(16, 8, RenderTextureFormat.ARGB32, 24)));
            Describe("(8,0,24,ARGB32,Linear)", () => new RenderTexture(8, 0, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear));
            Describe("(16,8,24,ARGB32,mip 6) useMipMap", () => new RenderTexture(16, 8, 24, RenderTextureFormat.ARGB32, 6) { useMipMap = true });
            Describe("(16,8,24,ARGB32,mip 3) useMipMap", () => new RenderTexture(16, 8, 24, RenderTextureFormat.ARGB32, 3) { useMipMap = true });
            Describe("(16,8,16,DepthStencil)", () => new RenderTexture(16, 8, 16, DefaultFormat.DepthStencil));
            Describe("(16,8,32,Shadow)", () => new RenderTexture(16, 8, 32, DefaultFormat.Shadow));
            Describe("(16,8,R8G8B8A8_UNorm,D16_UNorm_S8_UInt)", () => new RenderTexture(16, 8, GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.D16_UNorm_S8_UInt));
            Describe("(16,8,D24_UNorm_S8_UInt,D16_UNorm)", () => new RenderTexture(16, 8, GraphicsFormat.D24_UNorm_S8_UInt, GraphicsFormat.D16_UNorm));
            Describe("(16,8,7,ARGB32,Linear)", () => new RenderTexture(16, 8, 7, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear));
            Describe("(16,8,17,R8G8B8A8_UNorm)", () => new RenderTexture(16, 8, 17, GraphicsFormat.R8G8B8A8_UNorm));
            Describe("(16,8,32,R8G8B8A8_UNorm)", () => new RenderTexture(16, 8, 32, GraphicsFormat.R8G8B8A8_UNorm));
            Describe("(-4,8,0,R8G8B8A8_UNorm,D24_UNorm_S8_UInt)", () => new RenderTexture(-4, 8, GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.D24_UNorm_S8_UInt));
            // Rendering into the sRGB variants: a mid gray cleared and read back.
            foreach (var rw in new[] { RenderTextureReadWrite.Linear, RenderTextureReadWrite.sRGB, RenderTextureReadWrite.Default })
            {
                var rt = new RenderTexture(4, 4, 0, RenderTextureFormat.ARGB32, rw) { name = "rw" };
                Fill(rt, new Color32(128, 128, 128, 255));
                L("clear 128 into ARGB32 " + rw + ": " + Uniform(rt));
                var t2 = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                t2.SetPixel(0, 0, new Color32(128, 128, 128, 255));
                t2.Apply();
                Graphics.Blit(t2, rt);
                L("blit 128 into ARGB32 " + rw + ": " + Uniform(rt));
                Destroy(rt);
            }
            yield break;
        }

        // ----- web -----

        sealed class LoopbackServer
        {
            readonly TcpListener listener;
            public readonly int Port;
            public readonly List<string> Requests = new List<string>();
            public byte[] Png;
            volatile bool stop;

            public LoopbackServer()
            {
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                new Thread(Loop) { IsBackground = true }.Start();
            }

            public void Stop() { stop = true; listener.Stop(); }

            void Loop()
            {
                while (!stop)
                {
                    TcpClient client;
                    try { client = listener.AcceptTcpClient(); }
                    catch { return; }
                    try { Serve(client); }
                    catch (Exception e) { lock (Requests) Requests.Add("SERVER " + Ex(e)); }
                }
            }

            void Serve(TcpClient client)
            {
                using (client)
                {
                    var s = client.GetStream();
                    var head = new List<byte>();
                    while (true)
                    {
                        int b = s.ReadByte();
                        if (b < 0) return;
                        head.Add((byte)b);
                        int n = head.Count;
                        if (n >= 4 && head[n - 4] == '\r' && head[n - 3] == '\n' && head[n - 2] == '\r' && head[n - 1] == '\n') break;
                    }
                    var headText = Encoding.ASCII.GetString(head.ToArray());
                    var lines = headText.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                    int length = 0;
                    bool chunked = false;
                    foreach (var line in lines)
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(line.Substring(15).Trim());
                        if (line.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase) && line.Contains("chunked")) chunked = true;
                    }
                    var body = new MemoryStream();
                    if (chunked)
                    {
                        while (true)
                        {
                            var sizeLine = new StringBuilder();
                            int c;
                            while ((c = s.ReadByte()) >= 0 && c != '\n') if (c != '\r') sizeLine.Append((char)c);
                            int size = int.Parse(sizeLine.ToString().Split(';')[0], NumberStyles.HexNumber);
                            if (size == 0) { s.ReadByte(); s.ReadByte(); break; }
                            var buf = new byte[size];
                            int got = 0;
                            while (got < size) got += s.Read(buf, got, size - got);
                            body.Write(buf, 0, size);
                            s.ReadByte(); s.ReadByte();
                        }
                    }
                    else
                    {
                        var buf = new byte[length];
                        int got = 0;
                        while (got < length) { int r = s.Read(buf, got, length - got); if (r <= 0) break; got += r; }
                        body.Write(buf, 0, got);
                    }
                    var bodyText = Encoding.UTF8.GetString(body.ToArray());
                    var sorted = lines.Skip(1).Where(l => !l.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)).OrderBy(l => l, StringComparer.OrdinalIgnoreCase);
                    lock (Requests) Requests.Add(lines[0] + " {" + string.Join("; ", sorted) + "} chunked=" + chunked + " body[" + body.Length + "]='" + bodyText + "'");
                    var path = lines[0].Split(' ')[1];
                    byte[] payload;
                    string type;
                    if (path.StartsWith("/redirect/"))
                    {
                        // /redirect/STATUS/HOPS[/PORT]: HOPS more redirects, then /x; no Location for HOPS "none".
                        var bits = path.Split('/');
                        int code = int.Parse(bits[2]);
                        string next = "";
                        if (bits[3] != "none")
                        {
                            int hops = int.Parse(bits[3]);
                            string at = bits.Length > 4 ? "http://127.0.0.1:" + bits[4] : "";
                            next = "Location: " + (hops <= 1 ? at + "/x" : "/redirect/" + code + "/" + (hops - 1)) + "\r\n";
                        }
                        var moved = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + " Moved\r\n" + next + "Content-Type: text/plain\r\nContent-Length: 5\r\nConnection: close\r\n\r\nmoved");
                        s.Write(moved, 0, moved.Length);
                        s.Flush();
                        return;
                    }
                    int status = 200;
                    if (path.StartsWith("/png")) { payload = Png; type = "image/png"; }
                    else if (path.StartsWith("/404")) { payload = Encoding.UTF8.GetBytes("missing"); type = "text/plain"; status = 404; }
                    else { payload = Encoding.UTF8.GetBytes("hello é"); type = "text/plain; charset=utf-8"; }
                    var response = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + (status == 200 ? " OK" : " Not Found") + "\r\nContent-Type: " + type + "\r\nContent-Length: " + payload.Length + "\r\nConnection: close\r\n\r\n");
                    s.Write(response, 0, response.Length);
                    s.Write(payload, 0, payload.Length);
                    s.Flush();
                }
            }
        }

        static string Handlers(UnityWebRequest r)
        {
            var u = r.uploadHandler;
            var d = r.downloadHandler;
            return "upload=" + (u == null ? "null" : u.GetType().Name + " contentType=" + Try(() => u.contentType) + " data=" + Try(() => u.data == null ? "null" : u.data.Length.ToString())
                                                    + " progress=" + Try(() => u.progress))
                   + " download=" + (d == null ? "null" : d.GetType().Name)
                   + " method=" + r.method + " Content-Type=" + Try(() => r.GetRequestHeader("Content-Type"))
                   + " chunked=" + Try(() => r.chunkedTransfer) + " useHttpContinue=" + Try(() => r.useHttpContinue);
        }

        static string Outcome(UnityWebRequest r)
        {
            var d = r.downloadHandler;
            return "result=" + r.result + " code=" + r.responseCode + " error=" + Try(() => r.error) + " uploaded=" + r.uploadedBytes + " downloaded=" + r.downloadedBytes
                   + " uploadProgress=" + F(r.uploadProgress)
                   + (d == null ? "" : " text=" + Try(() => d.text) + " data=" + Try(() => d.data == null ? "null" : d.data.Length.ToString()) + " isDone=" + Try(() => d.isDone)
                                       + " dlError=" + Try(() => d.error))
                   + (r.uploadHandler == null ? "" : " uploadProgress(handler)=" + Try(() => r.uploadHandler.progress));
        }

        IEnumerator Send(LoopbackServer server, string what, UnityWebRequest r)
        {
            L(what + " before: " + Handlers(r));
            yield return r.SendWebRequest();
            L(what + " after: " + Outcome(r));
            yield return new WaitForSecondsRealtime(0.2f);
            lock (server.Requests)
            {
                foreach (var q in server.Requests) L(what + " server: " + q);
                server.Requests.Clear();
            }
        }

        // A request's async operation while the main thread blocks (as Mod Manager's Steam Web
        // API lookup spins on operation.isDone with Thread.Sleep(1)): when isDone, the request's
        // isDone and result turn, when completed runs, and what a handler added once isDone is
        // true but before the next frame gets.
        IEnumerator WebSpinParts()
        {
            int mainThread = Thread.CurrentThread.ManagedThreadId;
            var server = new LoopbackServer();
            string url = "http://127.0.0.1:" + server.Port + "/x";
            foreach (var kind in new[] { "buffer", "file", "404" })
            {
                var file = Path.Combine(Path.GetTempPath(), "apigaps-spin-" + Guid.NewGuid().ToString("N") + ".txt");
                var r = new UnityWebRequest(kind == "404" ? "http://127.0.0.1:" + server.Port + "/404" : url, "POST");
                r.uploadHandler = new UploadHandlerRaw(Encoding.ASCII.GetBytes("a=1"));
                r.downloadHandler = kind == "file" ? (DownloadHandler)new DownloadHandlerFile(file) : new DownloadHandlerBuffer();
                int frame = Time.frameCount;
                var op = r.SendWebRequest();
                int firstFired = -1, firstThread = -1;
                op.completed += _ => { firstFired = Time.frameCount - frame; firstThread = Thread.CurrentThread.ManagedThreadId; };
                var watch = System.Diagnostics.Stopwatch.StartNew();
                long opDoneAt = -1, reqDoneAt = -1;
                while (watch.ElapsedMilliseconds < 3000 && opDoneAt < 0)
                {
                    if (reqDoneAt < 0 && r.isDone) reqDoneAt = watch.ElapsedMilliseconds;
                    if (op.isDone) opDoneAt = watch.ElapsedMilliseconds;
                    Thread.Sleep(1);
                }
                if (reqDoneAt < 0 && r.isDone) reqDoneAt = watch.ElapsedMilliseconds;
                L(kind + " spin: op.isDone " + (opDoneAt >= 0 ? "true" : "false after 3 s") + " request.isDone " + (reqDoneAt >= 0 ? "true" : "false")
                  + " request first=" + (reqDoneAt >= 0 && opDoneAt >= 0 ? (reqDoneAt <= opDoneAt ? "yes" : "no") : "-")
                  + " result=" + r.result + " code=" + r.responseCode + " progress=" + F(op.progress)
                  + " data=" + Try(() => r.downloadHandler.data == null ? "null" : r.downloadHandler.data.Length.ToString())
                  + " completed during spin=" + (firstFired >= 0) + " same frame=" + (Time.frameCount == frame));
                int lateFired = -1;
                op.completed += _ => lateFired = Time.frameCount - frame;
                L(kind + " handler added after spin: ran at once=" + (lateFired >= 0) + " first ran=" + (firstFired >= 0));
                for (int i = 0; i < 300 && (firstFired < 0 || lateFired < 0); i++) yield return null;
                L(kind + " completed: first after " + firstFired + " frame(s) on main=" + (firstThread == mainThread) + ", late after " + lateFired + " frame(s)");
                r.Dispose();
                try { File.Delete(file); } catch { }
            }
            server.Stop();
        }

        IEnumerator WebParts()
        {
            var server = new LoopbackServer();
            var png = new Texture2D(4, 2, TextureFormat.RGBA32, false);
            var px = new Color32[8];
            for (int i = 0; i < 8; i++) px[i] = new Color32((byte)(i * 30), 100, 200, 255);
            png.SetPixels32(px);
            png.Apply();
            server.Png = png.EncodeToPNG();
            string url = "http://127.0.0.1:" + server.Port + "/x";

            var raw = new UploadHandlerRaw(new byte[] { 1, 2, 3 });
            L("UploadHandlerRaw([1,2,3]): contentType=" + Try(() => raw.contentType) + " data=" + Try(() => string.Join(",", raw.data)) + " progress=" + Try(() => raw.progress)
              + " sameArray=" + Try(() => ReferenceEquals(raw.data, raw.data)));
            raw.contentType = "application/json";
            L("contentType set: " + Try(() => raw.contentType));
            raw.Dispose();
            L("disposed: data=" + Try(() => raw.data) + " contentType=" + Try(() => raw.contentType));
            var empty = new UploadHandlerRaw(null);
            L("UploadHandlerRaw(null): data=" + Try(() => empty.data) + " contentType=" + Try(() => empty.contentType));
            var zero = new UploadHandlerRaw(new byte[0]);
            L("UploadHandlerRaw([]): data=" + Try(() => zero.data == null ? "null" : zero.data.Length.ToString()));
            var buffer = new DownloadHandlerBuffer();
            L("DownloadHandlerBuffer new: text=" + Try(() => buffer.text) + " data=" + Try(() => buffer.data) + " isDone=" + buffer.isDone + " error=" + Try(() => buffer.error));

            foreach (var data in new[] { "a=1&b=two words", "", "{\"k\":\"é\"}", null })
            {
                var d = data;
                UnityWebRequest r = null;
                L("Post(url, " + (d == null ? "null" : "'" + d + "'") + ") = " + Try(() => (r = UnityWebRequest.Post(url, d)) == null ? "null" : "ok"));
                if (r == null) continue;
                yield return Send(server, "Post '" + d + "'", r);
                r.Dispose();
            }

            var ascii = new StringBuilder();
            for (char ch = ' '; ch < (char)0x7f; ch++) ascii.Append(ch);
            ascii.Append("\t\n\u00ff\u4e2d");
            var all = UnityWebRequest.Post(url, ascii.ToString());
            yield return Send(server, "Post printable ASCII", all);
            all.Dispose();

            var p = UnityWebRequest.Post(url, "");
            p.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes("{\"a\":1}")) { contentType = "application/json" };
            yield return Send(server, "Post '' then raw application/json", p);
            p.Dispose();

            p = UnityWebRequest.Post(url, "");
            p.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes("{\"a\":1}"));
            yield return Send(server, "Post '' then uploadHandler raw", p);
            p.Dispose();

            p = UnityWebRequest.Post(url, "");
            var u2 = new UploadHandlerRaw(Encoding.UTF8.GetBytes("xyz")) { contentType = "application/json" };
            p.uploadHandler = u2;
            p.SetRequestHeader("Content-Type", "text/x-header");
            yield return Send(server, "Post '' then raw application/json + header text/x-header", p);
            p.Dispose();
            L("after Dispose: upload data=" + Try(() => u2.data));

            p = new UnityWebRequest(url, "PUT");
            p.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes("put body"));
            p.downloadHandler = new DownloadHandlerBuffer();
            yield return Send(server, "PUT raw + buffer", p);
            p.Dispose();

            p = new UnityWebRequest(url, "POST");
            p.uploadHandler = new UploadHandlerRaw(new byte[0]);
            p.downloadHandler = new DownloadHandlerBuffer();
            yield return Send(server, "POST empty raw", p);
            p.Dispose();

            p = new UnityWebRequest(url, "GET");
            p.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes("get body"));
            p.downloadHandler = new DownloadHandlerBuffer();
            yield return Send(server, "GET with raw", p);
            p.Dispose();

            p = new UnityWebRequest(url, "POST", new DownloadHandlerBuffer(), new UploadHandlerRaw(Encoding.UTF8.GetBytes("ctor body")));
            yield return Send(server, "ctor(url, POST, buffer, raw)", p);
            p.Dispose();
            p = new UnityWebRequest(new Uri(url), "POST", null, null);
            yield return Send(server, "ctor(uri, POST, null, null)", p);
            p.Dispose();

            p = UnityWebRequest.Get("http://127.0.0.1:" + server.Port + "/404");
            yield return Send(server, "Get 404", p);
            p.Dispose();

            p = UnityWebRequest.Post(url, "x");
            L("Post: set uploadHandler after send? " + Try(() => { p.SendWebRequest(); p.uploadHandler = new UploadHandlerRaw(new byte[] { 1 }); return "set"; }));
            while (!p.isDone) yield return null;
            p.Dispose();
            lock (server.Requests) server.Requests.Clear();

            var file = Path.Combine(Path.GetTempPath(), "apigaps-dl-" + Guid.NewGuid().ToString("N") + ".txt");
            var fh = new DownloadHandlerFile(file);
            L("DownloadHandlerFile new: removeFileOnAbort=" + fh.removeFileOnAbort + " exists=" + File.Exists(file) + " text=" + Try(() => fh.text) + " data=" + Try(() => fh.data));
            p = new UnityWebRequest(url, "GET", fh, null);
            yield return Send(server, "Get into file", p);
            L("file: exists=" + File.Exists(file) + " bytes=" + (File.Exists(file) ? string.Join(",", File.ReadAllBytes(file)) : ""));
            p.Dispose();
            L("disposed: exists=" + File.Exists(file));
            File.Delete(file);
            var dir = Path.Combine(Path.GetTempPath(), "apigaps-dir-" + Guid.NewGuid().ToString("N"));
            var nested = Path.Combine(dir, "a", "b.txt");
            fh = new DownloadHandlerFile(nested, true);
            L("DownloadHandlerFile(nested, append): exists dir=" + Directory.Exists(Path.Combine(dir, "a")));
            p = new UnityWebRequest(url, "GET", fh, null);
            yield return Send(server, "Get into nested file", p);
            L("nested file: exists=" + File.Exists(nested) + " bytes=" + (File.Exists(nested) ? File.ReadAllBytes(nested).Length.ToString() : ""));
            p.Dispose();
            File.WriteAllText(nested, "pre-");
            fh = new DownloadHandlerFile(nested, true);
            p = new UnityWebRequest(url, "GET", fh, null);
            yield return Send(server, "Get appending", p);
            L("appended: '" + File.ReadAllText(nested) + "'");
            p.Dispose();
            fh = new DownloadHandlerFile(nested);
            p = new UnityWebRequest(url, "GET", fh, null);
            yield return Send(server, "Get overwriting", p);
            L("overwritten: '" + File.ReadAllText(nested) + "'");
            p.Dispose();
            fh = new DownloadHandlerFile(nested) { removeFileOnAbort = true };
            p = new UnityWebRequest("http://127.0.0.1:" + server.Port + "/404", "GET", fh, null);
            yield return Send(server, "Get 404 into file", p);
            L("404 file: exists=" + File.Exists(nested) + " text=" + (File.Exists(nested) ? File.ReadAllText(nested) : ""));
            p.Dispose();
            File.WriteAllText(nested, "kept");
            fh = new DownloadHandlerFile(nested);
            p = new UnityWebRequest("http://127.0.0.1:" + server.Port + "/404", "GET", fh, null);
            yield return Send(server, "Get 404 into file, removeFileOnAbort false", p);
            L("404 file kept: exists=" + File.Exists(nested) + " text=" + (File.Exists(nested) ? File.ReadAllText(nested) : ""));
            p.Dispose();
            fh = new DownloadHandlerFile(nested) { removeFileOnAbort = true };
            p = new UnityWebRequest("http://127.0.0.1:1/x", "GET", fh, null);
            yield return Send(server, "Get refused into file, removeFileOnAbort", p);
            L("refused file: exists=" + File.Exists(nested));
            p.Dispose();
            var buf404 = new DownloadHandlerBuffer();
            p = new UnityWebRequest("http://127.0.0.1:1/x", "GET", buf404, null);
            yield return Send(server, "Get refused into buffer", p);
            p.Dispose();
            Directory.Delete(dir, true);

            foreach (var nonReadable in new[] { false, true })
            {
                p = nonReadable ? UnityWebRequestTexture.GetTexture("http://127.0.0.1:" + server.Port + "/png", true) : UnityWebRequestTexture.GetTexture("http://127.0.0.1:" + server.Port + "/png");
                L("GetTexture(" + nonReadable + "): " + Handlers(p));
                yield return Send(server, "GetTexture " + nonReadable, p);
                var dht = (DownloadHandlerTexture)p.downloadHandler;
                var tex = Try(() => { var t = dht.texture; return t == null ? "null" : t.width + "x" + t.height + " " + t.format + " mips=" + t.mipmapCount + " readable=" + t.isReadable + " wrap=" + t.wrapMode + " filter=" + t.filterMode + " name='" + t.name + "'" + (t.isReadable ? " px(1,0)=" + V((Vector4)t.GetPixel(1, 0)) : ""); });
                L("  texture: " + tex + " same=" + Try(() => ReferenceEquals(dht.texture, dht.texture)) + " content=" + Try(() => DownloadHandlerTexture.GetContent(p) == dht.texture));
                p.Dispose();
            }
            p = UnityWebRequestTexture.GetTexture(url);
            yield return Send(server, "GetTexture of text", p);
            L("  texture: " + Try(() => { var t = ((DownloadHandlerTexture)p.downloadHandler).texture; return t == null ? "null" : t.width + "x" + t.height + " " + t.format; }));
            p.Dispose();
            var own = new DownloadHandlerTexture();
            L("DownloadHandlerTexture new: texture=" + Try(() => own.texture) + " text=" + Try(() => own.text));
            server.Stop();
        }

        // ----- curve -----

        static string Keys(AnimationCurve c) => string.Join(" ", c.keys.Select(k => "(" + F(k.time) + "," + F(k.value) + " in=" + F(k.inTangent) + " out=" + F(k.outTangent)
                                                                                     + " wm=" + k.weightedMode + " iw=" + F(k.inWeight) + " ow=" + F(k.outWeight) + ")"));

        IEnumerator CurveParts()
        {
            var c = new AnimationCurve(new Keyframe(0, 0), new Keyframe(0.5f, 1, 2, -1), new Keyframe(1, 0.25f));
            L("curve " + Keys(c));
            c.RemoveKey(1);
            L("RemoveKey(1) " + Keys(c) + " eval(0.5)=" + F(c.Evaluate(0.5f)));
            foreach (var i in new[] { -1, 2, 5 })
            {
                var cc = new AnimationCurve(new Keyframe(0, 0), new Keyframe(1, 1));
                L("RemoveKey(" + i + ") " + Try(() => { cc.RemoveKey(i); return Keys(cc); }));
            }
            var single = new AnimationCurve(new Keyframe(0, 3));
            single.RemoveKey(0);
            L("RemoveKey last: length=" + single.length + " eval=" + F(single.Evaluate(0.3f)));
            var expand = AnimationCurve.EaseInOut(0, 0, 1, 1);
            L("EaseInOut " + Keys(expand));
            expand.RemoveKey(1);
            L("EaseInOut RemoveKey(1) " + Keys(expand) + " eval(0.5)=" + F(expand.Evaluate(0.5f)));
            foreach (var w in new[] { 0f, 0.5f, 1f, -1f, 2f })
            {
                var s = new AnimationCurve(new Keyframe(0, 0, 5, 5), new Keyframe(1, 2, 7, -3), new Keyframe(3, 1, 0, 4), new Keyframe(4, 5));
                for (int i = 0; i < s.length; i++) s.SmoothTangents(i, w);
                L("SmoothTangents w=" + F(w) + " " + Keys(s));
            }
            var u = new AnimationCurve(new Keyframe(0, 0), new Keyframe(1, 2), new Keyframe(1.5f, -1), new Keyframe(4, 4));
            u.SmoothTangents(1, 0);
            u.SmoothTangents(2, 0.3f);
            L("SmoothTangents uneven " + Keys(u));
            var weighted = new AnimationCurve(new Keyframe(0, 0), new Keyframe(1, 1, 3, 3, 0.2f, 0.7f) { weightedMode = WeightedMode.Both }, new Keyframe(2, 0));
            weighted.SmoothTangents(1, 0);
            L("SmoothTangents weighted " + Keys(weighted));
            L("SmoothTangents out of range " + Try(() => { var t = new AnimationCurve(new Keyframe(0, 0)); t.SmoothTangents(3, 0); return Keys(t); }));
            var one = new AnimationCurve(new Keyframe(0, 0, 2, 3));
            one.SmoothTangents(0, 0);
            L("SmoothTangents single " + Keys(one));
            var ends = new AnimationCurve(new Keyframe(0, 0, 2, 3), new Keyframe(1, 1, 4, 5));
            ends.SmoothTangents(0, 0);
            ends.SmoothTangents(1, 0);
            L("SmoothTangents ends " + Keys(ends));
            yield break;
        }

        // ----- copy -----

        static string Shown(Texture t)
        {
            var rt = NewRt("Shown", 4);
            Graphics.Blit(t, rt);
            var r = Uniform(rt);
            Destroy(rt);
            RenderTexture.active = null;
            return r;
        }

        static Texture2D Solid(Color32 c, TextureFormat f = TextureFormat.RGBA32, bool mips = false)
        {
            var t = new Texture2D(4, 4, f, mips);
            var px = new Color32[16];
            for (int i = 0; i < 16; i++) px[i] = c;
            t.SetPixels32(px);
            t.Apply();
            return t;
        }

        IEnumerator CopyParts()
        {
            foreach (var srcReadable in new[] { true, false })
            {
                var src = Solid(Red);
                if (!srcReadable) src.Apply(false, true);
                var dst = Solid(Green);
                Graphics.CopyTexture(src, dst);
                L("readable=" + srcReadable + " src to dst: dst cpu=" + Try(() => V((Vector4)dst.GetPixel(1, 1))) + " gpu=" + Shown(dst));
                dst.Apply();
                L("  then Apply: cpu=" + Try(() => V((Vector4)dst.GetPixel(1, 1))) + " gpu=" + Shown(dst));
                L("  new Texture2D(4,4,RGBA32,12): " + Try(() => new Texture2D(4, 4, TextureFormat.RGBA32, 12, false).mipmapCount));
                var fresh = new Texture2D(4, 4, TextureFormat.RGBA32, 3, false);
                L("  new Texture2D(4,4,RGBA32,3) mips=" + fresh.mipmapCount + " cpu=" + V((Vector4)fresh.GetPixel(1, 1)));
                L("  copy into it: " + Try(() => { Graphics.CopyTexture(src, fresh); return "ok"; }) + " cpu=" + Try(() => V((Vector4)fresh.GetPixel(1, 1))) + " gpu=" + Shown(fresh));
                fresh.Apply();
                L("  then Apply: cpu=" + Try(() => V((Vector4)fresh.GetPixel(1, 1))) + " gpu=" + Shown(fresh));
            }
            var mipped = Solid(Blue, TextureFormat.RGBA32, true);
            var plain = Solid(Green);
            L("mips to none: " + Try(() => { Graphics.CopyTexture(mipped, plain); return "ok"; }) + " cpu=" + Try(() => V((Vector4)plain.GetPixel(1, 1))) + " gpu=" + Shown(plain));
            var other = new Texture2D(8, 8, TextureFormat.RGBA32, false);
            L("size mismatch: " + Try(() => { Graphics.CopyTexture(plain, other); return "ok"; }));
            var rgb = new Texture2D(4, 4, TextureFormat.RGB24, false);
            L("format mismatch RGBA32 to RGB24: " + Try(() => { Graphics.CopyTexture(plain, rgb); return "ok"; }) + " cpu=" + Try(() => V((Vector4)rgb.GetPixel(1, 1))));
            var argb = new Texture2D(4, 4, TextureFormat.ARGB32, false);
            L("format RGBA32 to ARGB32: " + Try(() => { Graphics.CopyTexture(plain, argb); return "ok"; }) + " cpu=" + Try(() => V((Vector4)argb.GetPixel(1, 1))) + " gpu=" + Shown(argb));
            var rt = NewRt("CopyRt", 4);
            Fill(rt, Yellow);
            var fromRt = Solid(Green);
            L("rt to texture: " + Try(() => { Graphics.CopyTexture(rt, fromRt); return "ok"; }) + " cpu=" + Try(() => V((Vector4)fromRt.GetPixel(1, 1))) + " gpu=" + Shown(fromRt));
            var toRt = NewRt("CopyRt2", 4);
            L("texture to rt: " + Try(() => { Graphics.CopyTexture(Solid(Cyan), toRt); return "ok"; }) + " rt=" + Uniform(toRt));
            L("null: " + Try(() => { Graphics.CopyTexture(null, plain); return "ok"; }) + " / " + Try(() => { Graphics.CopyTexture(plain, null); return "ok"; }));
            yield break;
        }

        // ----- misc -----

        IEnumerator MiscParts()
        {
            L("GarbageCollector: mode=" + UnityEngine.Scripting.GarbageCollector.GCMode + " incremental=" + UnityEngine.Scripting.GarbageCollector.isIncremental
              + " slice=" + UnityEngine.Scripting.GarbageCollector.incrementalTimeSliceNanoseconds);
            L("CollectIncremental(0)=" + Try(() => UnityEngine.Scripting.GarbageCollector.CollectIncremental(0)) + " CollectIncremental(1000000)=" + Try(() => UnityEngine.Scripting.GarbageCollector.CollectIncremental(1000000)));
            UnityEngine.Scripting.GarbageCollector.incrementalTimeSliceNanoseconds = 1234567;
            L("slice set 1234567: " + UnityEngine.Scripting.GarbageCollector.incrementalTimeSliceNanoseconds);
            UnityEngine.Scripting.GarbageCollector.incrementalTimeSliceNanoseconds = 3000000;

            var go = new GameObject("ApiGapsCull");
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.orthographic = true;
            cam.orthographicSize = 3;
            go.transform.position = new Vector3(1, 2, -10);
            L("cullingMatrix default=" + cam.cullingMatrix + " vp=" + (cam.projectionMatrix * cam.worldToCameraMatrix));
            cam.cullingMatrix = Matrix4x4.Scale(new Vector3(2, 2, 2));
            L("cullingMatrix set=" + cam.cullingMatrix);
            go.transform.position = new Vector3(5, 5, -10);
            L("moved: cullingMatrix=" + cam.cullingMatrix);
            cam.ResetCullingMatrix();
            L("reset: cullingMatrix=" + cam.cullingMatrix + " vp=" + (cam.projectionMatrix * cam.worldToCameraMatrix));
            cam.orthographicSize = 5;
            L("size 5 after reset: cullingMatrix=" + cam.cullingMatrix + " vp=" + (cam.projectionMatrix * cam.worldToCameraMatrix));
            Destroy(go);

            var sgo = new GameObject("ApiGapsSprite");
            var sr = sgo.AddComponent<SpriteRenderer>();
            L("SpriteRenderer new: drawMode=" + sr.drawMode + " size=" + V(sr.size) + " tileMode=" + Try(() => sr.tileMode) + " adaptive=" + Try(() => sr.adaptiveModeThreshold));
            var tex = Solid(Red);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 2f);
            sr.sprite = sprite;
            L("sprite set: size=" + V(sr.size) + " bounds=" + sr.bounds);
            sr.drawMode = SpriteDrawMode.Sliced;
            L("Sliced: size=" + V(sr.size) + " bounds=" + sr.bounds);
            sr.size = new Vector2(0.01f, 0.01f);
            L("Sliced size 0.01: size=" + V(sr.size) + " bounds=" + sr.bounds);
            sr.size = new Vector2(3, 1);
            L("Sliced size 3x1: bounds=" + sr.bounds);
            sr.sprite = Sprite.Create(tex, new Rect(0, 0, 2, 2), new Vector2(0, 0), 1f);
            L("Sliced, new sprite: size=" + V(sr.size) + " bounds=" + sr.bounds);
            sr.drawMode = SpriteDrawMode.Tiled;
            L("Tiled: size=" + V(sr.size) + " bounds=" + sr.bounds + " drawMode=" + sr.drawMode);
            sr.drawMode = SpriteDrawMode.Simple;
            L("Simple again: size=" + V(sr.size) + " bounds=" + sr.bounds);
            sr.drawMode = (SpriteDrawMode)7;
            L("drawMode 7: " + (int)sr.drawMode + " bounds=" + sr.bounds);
            Destroy(sgo);

            foreach (Allocator a in new[] { Allocator.Temp, Allocator.TempJob, Allocator.Persistent, Allocator.None, Allocator.Invalid, (Allocator)4, (Allocator)9 })
            {
                var aa = a;
                foreach (NativeArrayOptions o in new[] { NativeArrayOptions.ClearMemory, NativeArrayOptions.UninitializedMemory })
                {
                    var oo = o;
                    L("NativeArray<int>(4, " + a + "(" + (int)a + "), " + o + "): " + Try(() =>
                    {
                        var arr = new NativeArray<int>(4, aa, oo);
                        var r = "created=" + arr.IsCreated + " length=" + arr.Length + (oo == NativeArrayOptions.ClearMemory ? " values=" + string.Join(",", arr.ToArray()) : "");
                        arr[1] = 7;
                        r += " [1]=" + arr[1];
                        arr.Dispose();
                        return r + " disposed created=" + arr.IsCreated;
                    }));
                }
            }
            // A negative length ends the original's player ("Overflow in memory allocator", SIGTRAP).
            L("NativeArray<int>(0, Persistent): " + Try(() => { var arr = new NativeArray<int>(0, Allocator.Persistent); var r = "ok " + arr.Length + " created=" + arr.IsCreated; arr.Dispose(); return r; }));
            L("NativeArray<int>(new[]{1,2,3}, Persistent): " + Try(() => { var arr = new NativeArray<int>(new[] { 1, 2, 3 }, Allocator.Persistent); var r = string.Join(",", arr.ToArray()); arr.Dispose(); return r; }));
            yield break;
        }

        // ----- ps -----

        static string Curve(ParticleSystem.MinMaxCurve c) => c.mode + "(" + F(c.constant) + "," + F(c.constantMin) + "," + F(c.constantMax) + " x" + F(c.curveMultiplier) + ")";

        static string Burst(ParticleSystem.Burst b) => "time=" + F(b.time) + " count=" + Curve(b.count) + " min=" + b.minCount + " max=" + b.maxCount + " cycles=" + b.cycleCount
                                                        + " interval=" + F(b.repeatInterval) + " p=" + F(b.probability);

        static string Mutate(ref ParticleSystem.Burst b, int what)
        {
            try
            {
                switch (what)
                {
                    case 0: b.probability = 2f; break;
                    case 1: b.probability = -1f; break;
                    case 2: b.cycleCount = -3; break;
                    case 3: b.repeatInterval = -1f; break;
                    case 4: b.repeatInterval = 0f; break;
                    case 5: b.time = -2f; break;
                    case 6: b.minCount = 9; b.maxCount = 4; break;
                    default: b.count = 7f; break;
                }
                return "'" + Burst(b) + "'";
            }
            catch (Exception e)
            {
                return "THROWS " + Ex(e);
            }
        }

        static string NewBurst(int which)
        {
            try
            {
                return "'" + Burst(which == 0 ? new ParticleSystem.Burst(0f, (short)2, (short)5, 0, 0.1f) : new ParticleSystem.Burst(0f, (short)2, (short)5, 3, 0f)) + "'";
            }
            catch (Exception e)
            {
                return "THROWS " + Ex(e);
            }
        }

        IEnumerator ParticleParts()
        {
            L("Burst(0, 12): " + Burst(new ParticleSystem.Burst(0f, (short)12)));
            L("Burst(1, 2, 5): " + Burst(new ParticleSystem.Burst(1f, (short)2, (short)5)));
            L("Burst(1, 2, 5, 3, 0.5): " + Burst(new ParticleSystem.Burst(1f, (short)2, (short)5, 3, 0.5f)));
            L("Burst(1, curve 4): " + Burst(new ParticleSystem.Burst(1f, new ParticleSystem.MinMaxCurve(4f))));
            L("Burst(1, 3f): " + Burst(new ParticleSystem.Burst(1f, 3f)));
            L("Burst(1, curve 2..6, 2, 0.25): " + Burst(new ParticleSystem.Burst(1f, new ParticleSystem.MinMaxCurve(2f, 6f), 2, 0.25f)));
            // No lambda captures a Burst: a closure's field of a type the player lacks fails
            // the whole assembly's GetTypes (and with it the game's mod loading).
            var bb = new ParticleSystem.Burst(0f, (short)1);
            L("Burst probability 2: " + Mutate(ref bb, 0));
            L("Burst probability -1: " + Mutate(ref bb, 1));
            L("Burst cycleCount -3: " + Mutate(ref bb, 2));
            L("Burst repeatInterval -1: " + Mutate(ref bb, 3));
            L("Burst repeatInterval 0: " + Mutate(ref bb, 4));
            L("Burst time -2: " + Mutate(ref bb, 5));
            L("Burst min 9 max 4: " + Mutate(ref bb, 6));
            L("Burst count 7: " + Mutate(ref bb, 7));
            L("Burst(0, 2, 5, 0, 0.1): " + NewBurst(0));
            L("Burst(0, 2, 5, 3, 0): " + NewBurst(1));
            L("default Burst: " + Burst(default(ParticleSystem.Burst)));

            var go = new GameObject("ApiGapsPs");
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var em = ps.emission;
            L("emission: burstCount=" + em.burstCount + " rate=" + Curve(em.rateOverTime) + " rateMult=" + F(em.rateOverTimeMultiplier));
            em.rateOverTimeMultiplier = 3f;
            L("rateOverTimeMultiplier 3: rate=" + Curve(em.rateOverTime) + " mult=" + F(em.rateOverTimeMultiplier));
            em.rateOverTime = new ParticleSystem.MinMaxCurve(2f, 8f);
            em.rateOverTimeMultiplier = 0.5f;
            L("rate 2..8 then mult 0.5: rate=" + Curve(em.rateOverTime) + " mult=" + F(em.rateOverTimeMultiplier));
            em.burstCount = 1;
            L("burstCount=1: burstCount=" + em.burstCount + " burst0=" + Burst(em.GetBurst(0)));
            em.SetBurst(0, new ParticleSystem.Burst(0f, (short)12));
            L("SetBurst(0, (0,12)): burstCount=" + em.burstCount + " burst0=" + Burst(em.GetBurst(0)));
            L("SetBurst(1): " + Try(() => { em.SetBurst(1, new ParticleSystem.Burst(0.5f, (short)3)); return "ok burstCount=" + em.burstCount; }));
            L("GetBurst(1): " + Try(() => Burst(em.GetBurst(1))));
            L("SetBurst(-1): " + Try(() => { em.SetBurst(-1, new ParticleSystem.Burst(0.5f, (short)3)); return "ok"; }));
            em.burstCount = 3;
            L("burstCount=3: " + em.burstCount + " burst1=" + Try(() => Burst(em.GetBurst(1))) + " burst2=" + Try(() => Burst(em.GetBurst(2))));
            var arr = new ParticleSystem.Burst[em.burstCount];
            L("GetBursts: n=" + em.GetBursts(arr) + " " + string.Join(" | ", arr.Select(Burst)));
            em.burstCount = 0;
            L("burstCount=0: " + em.burstCount);
            L("burstCount=-1: " + Try(() => { em.burstCount = -1; return em.burstCount; }));
            L("burstCount=1000: " + Try(() => { em.burstCount = 1000; return em.burstCount; }));
            em.burstCount = 0;

            var main = ps.main;
            L("main.startSize default=" + Curve(main.startSize) + " mult=" + F(main.startSizeMultiplier));
            main.startSize = 0.3f;
            L("startSize 0.3: " + Curve(main.startSize) + " mult=" + F(main.startSizeMultiplier) + " startSizeX=" + Curve(main.startSizeX));
            main.startSize = new ParticleSystem.MinMaxCurve(0.1f, 0.4f);
            L("startSize 0.1..0.4: " + Curve(main.startSize) + " mult=" + F(main.startSizeMultiplier));

            var vel = ps.velocityOverLifetime;
            L("velocityOverLifetime default: enabled=" + vel.enabled + " x=" + Curve(vel.x) + " y=" + Curve(vel.y) + " z=" + Curve(vel.z) + " space=" + vel.space
              + " xm=" + F(vel.xMultiplier) + " speed=" + Curve(vel.speedModifier) + " orbX=" + Curve(vel.orbitalX) + " radial=" + Curve(vel.radial)
              + " offset=" + Curve(vel.orbitalOffsetX));
            vel.enabled = true;
            vel.x = new ParticleSystem.MinMaxCurve(-0.5f, 0.5f);
            vel.y = new ParticleSystem.MinMaxCurve(0.3f, 1.5f);
            vel.z = new ParticleSystem.MinMaxCurve(-0.5f, 0.5f);
            L("set: enabled=" + vel.enabled + " x=" + Curve(vel.x) + " y=" + Curve(vel.y) + " xm=" + F(vel.xMultiplier) + " ym=" + F(vel.yMultiplier));
            vel.yMultiplier = 2f;
            L("ym 2: y=" + Curve(vel.y) + " ym=" + F(vel.yMultiplier));
            vel.x = new ParticleSystem.MinMaxCurve(1f);
            vel.y = new ParticleSystem.MinMaxCurve(0f);
            vel.z = new ParticleSystem.MinMaxCurve(0f);
            vel.space = ParticleSystemSimulationSpace.World;
            L("x=1 world: space=" + vel.space);

            // The motion: a burst of particles with a constant velocity over lifetime and no start speed.
            main.startSpeed = 0f;
            main.startLifetime = 10f;
            main.gravityModifier = 0f;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.loop = false;
            var shape = ps.shape;
            shape.enabled = false;
            em.rateOverTime = 0f;
            em.burstCount = 1;
            em.SetBurst(0, new ParticleSystem.Burst(0f, (short)3));
            foreach (var space in new[] { ParticleSystemSimulationSpace.Local, ParticleSystemSimulationSpace.World })
            {
                vel.space = space;
                go.transform.rotation = Quaternion.Euler(0, 0, 90);
                go.transform.localScale = new Vector3(2, 2, 2);
                ps.Simulate(0f, true, true, true);
                ps.Simulate(0.5f, true, false, false);
                var parts = new ParticleSystem.Particle[8];
                int n = ps.GetParticles(parts);
                L("simulated 0.5 s, velocity (1,0,0) " + space + ", rotated 90 scaled 2: n=" + n + " p0=" + V(parts[0].position) + " v0=" + V(parts[0].velocity) + " total=" + V(parts[0].totalVelocity));
            }
            go.transform.rotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.speedModifier = new ParticleSystem.MinMaxCurve(2f);
            ps.Simulate(0f, true, true, true);
            ps.Simulate(0.5f, true, false, false);
            {
                var parts = new ParticleSystem.Particle[8];
                int n = ps.GetParticles(parts);
                L("speedModifier 2: n=" + n + " p0=" + V(parts[0].position));
            }
            vel.speedModifier = new ParticleSystem.MinMaxCurve(1f);
            em.SetBurst(0, new ParticleSystem.Burst(0.2f, (short)5, (short)5, 3, 0.1f));
            ps.Simulate(0f, true, true, true);
            ps.Simulate(0.15f, true, false, false);
            L("burst (0.2, 5, cycles 3, interval 0.1) at 0.15: " + ps.particleCount);
            ps.Simulate(0.1f, true, false, false);
            L("  at 0.25: " + ps.particleCount);
            ps.Simulate(0.1f, true, false, false);
            L("  at 0.35: " + ps.particleCount);
            ps.Simulate(0.3f, true, false, false);
            L("  at 0.65: " + ps.particleCount);
            var never = new ParticleSystem.Burst(0f, new ParticleSystem.MinMaxCurve(4f), 1, 0.01f);
            never.probability = 0f;
            em.SetBurst(0, never);
            ps.Simulate(0f, true, true, true);
            ps.Simulate(0.1f, true, false, false);
            L("burst probability 0: " + ps.particleCount);
            Destroy(go);
            yield break;
        }

        // ----- bounds -----

        static string B(Bounds b) => "c=" + V(b.center) + " e=" + V(b.extents);

        IEnumerator BoundsParts()
        {
            var root = new GameObject("ApiGapsBounds");
            root.transform.position = new Vector3(1, 2, 3);
            root.transform.rotation = Quaternion.Euler(0, 0, 30);
            root.transform.localScale = new Vector3(2, 1, 1);
            var box = root.AddComponent<BoxCollider>();
            box.center = new Vector3(0.5f, 0, 0);
            box.size = new Vector3(1, 2, 3);
            L("BoxCollider: " + B(box.bounds));
            box.enabled = false;
            L("BoxCollider disabled: " + B(box.bounds));
            box.enabled = true;
            var sgo = new GameObject("Sphere");
            sgo.transform.position = new Vector3(-1, 0, 0);
            sgo.transform.localScale = new Vector3(1, 3, 2);
            var sphere = sgo.AddComponent<SphereCollider>();
            sphere.radius = 0.75f;
            sphere.center = new Vector3(0, 1, 0);
            L("SphereCollider: " + B(sphere.bounds));
            var cgo = new GameObject("Capsule");
            cgo.transform.rotation = Quaternion.Euler(0, 0, 45);
            var capsule = cgo.AddComponent<CapsuleCollider>();
            capsule.radius = 0.5f;
            capsule.height = 3f;
            L("CapsuleCollider: " + B(capsule.bounds));
            var mgo = GameObject.CreatePrimitive(PrimitiveType.Quad);
            mgo.transform.position = new Vector3(4, 0, 0);
            mgo.transform.rotation = Quaternion.Euler(0, 45, 0);
            L("MeshCollider quad: " + B(mgo.GetComponent<Collider>().bounds));
            var inactive = new GameObject("Inactive");
            inactive.SetActive(false);
            inactive.transform.position = new Vector3(7, 7, 7);
            var ib = inactive.AddComponent<BoxCollider>();
            L("BoxCollider on an inactive object: " + B(ib.bounds));

            var b2 = new GameObject("Box2D");
            b2.transform.position = new Vector3(1, 2, 3);
            b2.transform.rotation = Quaternion.Euler(0, 0, 30);
            b2.transform.localScale = new Vector3(2, 1, 1);
            var box2 = b2.AddComponent<BoxCollider2D>();
            box2.offset = new Vector2(0.5f, 0);
            box2.size = new Vector2(1, 2);
            L("BoxCollider2D: " + B(box2.bounds));
            yield return new WaitForFixedUpdate();
            L("BoxCollider2D after a fixed update: " + B(box2.bounds));
            box2.size = new Vector2(3, 3);
            L("BoxCollider2D resized: " + B(box2.bounds));
            b2.transform.position = new Vector3(5, 5, 5);
            L("BoxCollider2D moved: " + B(box2.bounds));
            yield return new WaitForFixedUpdate();
            L("BoxCollider2D moved, after a fixed update: " + B(box2.bounds));
            box2.enabled = false;
            L("BoxCollider2D disabled: " + B(box2.bounds));
            var c2 = new GameObject("Circle2D");
            c2.transform.localScale = new Vector3(1, 3, 1);
            var circle = c2.AddComponent<CircleCollider2D>();
            circle.radius = 0.5f;
            circle.offset = new Vector2(1, 1);
            L("CircleCollider2D: " + B(circle.bounds));
            var p2 = new GameObject("Poly2D");
            var poly = p2.AddComponent<PolygonCollider2D>();
            L("PolygonCollider2D default: " + B(poly.bounds) + " paths=" + poly.pathCount + " path0=" + string.Join(" ", poly.GetPath(0).Select(V)));
            poly.SetPath(0, new[] { new Vector2(0, 0), new Vector2(2, 0), new Vector2(0, 1) });
            L("PolygonCollider2D triangle: " + B(poly.bounds));
            var e2 = new GameObject("Edge2D");
            var edge = e2.AddComponent<EdgeCollider2D>();
            L("EdgeCollider2D default: " + B(edge.bounds));
            var i2 = new GameObject("Inactive2D");
            i2.SetActive(false);
            var ib2 = i2.AddComponent<BoxCollider2D>();
            L("BoxCollider2D on an inactive object: " + B(ib2.bounds));
            foreach (var g in new[] { root, sgo, cgo, mgo, inactive, b2, c2, p2, e2, i2 }) Destroy(g);
        }

        // ----- video -----

        IEnumerator VideoParts()
        {
            var go = new GameObject("ApiGapsVideo");
            var vp = go.AddComponent<VideoPlayer>();
            vp.playOnAwake = false;
            L("new: source=" + vp.source + " url=" + Try(() => vp.url) + " renderMode=" + vp.renderMode + " timeUpdateMode=" + vp.timeUpdateMode + " sendFrameReadyEvents=" + vp.sendFrameReadyEvents
              + " width=" + vp.width + " height=" + vp.height + " canSetSource=" + Try(() => vp.canSetTime) + " audio=" + vp.audioOutputMode);
            var errors = new List<string>();
            int frames = 0;
            long lastFrame = -2;
            vp.errorReceived += (s, m) => errors.Add("error(" + (s == vp) + "): " + m);
            vp.frameReady += (s, f) => { frames++; lastFrame = f; };
            vp.prepareCompleted += s => errors.Add("prepared w=" + s.width + " h=" + s.height + " frames=" + s.frameCount + " texture=" + (s.texture == null ? "null" : s.texture.width + "x" + s.texture.height));
            vp.source = VideoSource.Url;
            L("source Url: url=" + Try(() => vp.url) + " clip=" + Try(() => vp.clip));
            vp.renderMode = VideoRenderMode.RenderTexture;
            vp.timeUpdateMode = VideoTimeUpdateMode.UnscaledGameTime;
            vp.sendFrameReadyEvents = true;
            L("set: renderMode=" + vp.renderMode + " timeUpdateMode=" + vp.timeUpdateMode + " sendFrameReadyEvents=" + vp.sendFrameReadyEvents + " target=" + Try(() => vp.targetTexture));
            var target = new RenderTexture(32, 32, 0) { name = "VideoTarget" };
            vp.targetTexture = target;

            foreach (var u in new[] { "file:///nonexistent/x.webm", "/nonexistent/x.webm", Path.Combine(Application.streamingAssetsPath, "nope.mp4") })
            {
                errors.Clear();
                vp.url = u;
                L("url='" + u + "': url=" + Try(() => vp.url) + " isPrepared=" + vp.isPrepared);
                vp.Prepare();
                for (int i = 0; i < 60 && errors.Count == 0; i++) yield return null;
                L("  after prepare: isPrepared=" + vp.isPrepared + " width=" + vp.width + " height=" + vp.height + " events=[" + string.Join(" | ", errors) + "]");
                vp.Stop();
            }

            var videoDir = Path.Combine(Application.streamingAssetsPath, "Videos");
            var file = Directory.Exists(videoDir) ? Directory.GetFiles(videoDir, "*.webm").OrderBy(f => new FileInfo(f).Length).FirstOrDefault() : null;
            if (file == null)
            {
                L("no game video under " + videoDir);
            }
            else
            {
                foreach (var u in new[] { file, new Uri(file).AbsoluteUri })
                {
                    errors.Clear();
                    frames = 0;
                    vp.url = u;
                    L("url=" + Path.GetFileName(u) + " (" + (u.StartsWith("file:") ? "uri" : "path") + "): url ends " + Try(() => Path.GetFileName(vp.url)));
                    vp.Prepare();
                    for (int i = 0; i < 300 && !vp.isPrepared && errors.Count == 0; i++) yield return null;
                    L("  prepared=" + vp.isPrepared + " width=" + vp.width + " height=" + vp.height + " frameCount=" + vp.frameCount + " events=[" + string.Join(" | ", errors) + "]");
                    vp.Play();
                    for (int i = 0; i < 30; i++) yield return null;
                    L("  after 30 frames playing: frameReady events>0=" + (frames > 0) + " lastFrame>=0=" + (lastFrame >= 0) + " frame=" + (vp.frame >= 0) + " target=" + Uniform(target).Length);
                    vp.sendFrameReadyEvents = false;
                    frames = 0;
                    for (int i = 0; i < 10; i++) yield return null;
                    L("  frameReady off: events=" + frames);
                    vp.sendFrameReadyEvents = true;
                    vp.Stop();
                    L("  stopped: width=" + vp.width + " height=" + vp.height + " isPrepared=" + vp.isPrepared);
                }
            }
            vp.source = VideoSource.VideoClip;
            L("source VideoClip: url=" + Try(() => vp.url));
            vp.url = "";
            vp.source = VideoSource.Url;
            L("url '' source Url: url=" + Try(() => vp.url));
            vp.url = null;
            L("url null: url=" + Try(() => vp.url));
            Destroy(go);
            Destroy(target);
        }

        // ----- gui -----

        sealed class GuiProbe : MonoBehaviour
        {
            public int Frames;
            public readonly List<string> Lines = new List<string>();
            int sel1 = 1, sel2 = 0, sel3 = 2;
            string pw = "secret", pw2 = "", pw3 = "abcdefghijk";

            void OnGUI()
            {
                if (Event.current.type != EventType.Repaint && Event.current.type != EventType.Layout) return;
                bool log = Event.current.type == EventType.Repaint && Frames == 2;
                GUILayout.BeginArea(new Rect(20, 30, 400, 600));
                sel1 = GUILayout.SelectionGrid(sel1, new[] { "One", "Two", "Three", "Four", "Five" }, 3);
                if (log) Lines.Add("SelectionGrid(5, xCount 3) rect=" + R(GUILayoutUtility.GetLastRect()) + " sel=" + sel1);
                sel2 = GUILayout.SelectionGrid(sel2, new[] { "Alpha", "B" }, 1, GUI.skin.label);
                if (log) Lines.Add("SelectionGrid(2, xCount 1, label) rect=" + R(GUILayoutUtility.GetLastRect()) + " sel=" + sel2);
                sel3 = GUILayout.SelectionGrid(sel3, new[] { "a", "bb", "ccc", "dddd" }, 2, GUI.skin.button, GUILayout.Width(150));
                if (log) Lines.Add("SelectionGrid(4, xCount 2, width 150) rect=" + R(GUILayoutUtility.GetLastRect()) + " sel=" + sel3);
                int s4 = GUILayout.SelectionGrid(7, new[] { "x", "y", "z" }, 0);
                if (log) Lines.Add("SelectionGrid(3, xCount 0, selected 7) rect=" + R(GUILayoutUtility.GetLastRect()) + " sel=" + s4);
                int s5 = GUILayout.SelectionGrid(-1, new string[0], 2);
                if (log) Lines.Add("SelectionGrid(empty) rect=" + R(GUILayoutUtility.GetLastRect()) + " sel=" + s5);
                pw = GUILayout.PasswordField(pw, '*', GUI.skin.textField);
                if (log) Lines.Add("PasswordField('secret', '*', textField) rect=" + R(GUILayoutUtility.GetLastRect()) + " value='" + pw + "'");
                pw2 = GUILayout.PasswordField(pw2, '#');
                if (log) Lines.Add("PasswordField('', '#') rect=" + R(GUILayoutUtility.GetLastRect()) + " value='" + pw2 + "'");
                pw3 = GUILayout.PasswordField(pw3, '●', 4, GUILayout.Width(80));
                if (log) Lines.Add("PasswordField('abcdefghijk', dot, max 4, width 80) rect=" + R(GUILayoutUtility.GetLastRect()) + " value='" + pw3 + "'");
                var sized = GUI.skin.textField.CalcSize(new GUIContent("******"));
                if (log) Lines.Add("textField CalcSize('******')=" + V(sized) + " ('secret')=" + V(GUI.skin.textField.CalcSize(new GUIContent("secret"))));
                GUILayout.EndArea();
                if (Event.current.type == EventType.Repaint)
                {
                    int g1 = GUI.SelectionGrid(new Rect(500, 30, 200, 60), 1, new[] { "p", "q", "r" }, 2);
                    string p1 = GUI.PasswordField(new Rect(500, 100, 200, 20), "hidden", '*');
                    string p2 = GUI.PasswordField(new Rect(500, 130, 200, 20), "hidden", '*', 3);
                    if (log) Lines.Add("GUI.SelectionGrid=" + g1 + " GUI.PasswordField='" + p1 + "' max 3='" + p2 + "'");
                    Frames++;
                }
            }
        }

        IEnumerator GuiParts()
        {
            var go = new GameObject("ApiGapsGui");
            var g = go.AddComponent<GuiProbe>();
            while (g.Frames < 4) yield return null;
            foreach (var l in g.Lines) L(l);
            var path = Environment.GetEnvironmentVariable("PROBE_CAPTURE_DIR");
            if (!string.IsNullOrEmpty(path))
            {
                ScreenCapture.CaptureScreenshot(Path.Combine(path, "apigaps-gui.png"));
                yield return null;
                yield return null;
            }
            Destroy(go);
        }

        // ---- sync: Physics.SyncTransforms (MultiCore Optimizer) ----

        static string Hit(Vector3 origin)
        {
            bool hit = Physics.Raycast(new Ray(origin, Vector3.forward), out var h, 1000f, 1 << 30);
            return hit ? "hit " + h.collider.name + " at " + F(h.distance) : "miss";
        }

        IEnumerator SyncParts()
        {
            L("autoSyncTransforms=" + Try(() => Physics.autoSyncTransforms) + " simulationMode=" + Try(() => Physics.simulationMode));
            // A box on layer 30 (unused by the game), far from the game's colliders.
            var go = new GameObject("SyncBox");
            go.layer = 30;
            go.transform.position = new Vector3(5000, 5000, 10);
            go.AddComponent<BoxCollider>();
            L("added, same frame: at old " + Hit(new Vector3(5000, 5000, 0)) + ", at new " + Hit(new Vector3(5010, 5000, 0)));
            go.transform.position = new Vector3(5010, 5000, 10);
            L("moved, no sync: at old " + Hit(new Vector3(5000, 5000, 0)) + ", at new " + Hit(new Vector3(5010, 5000, 0)));
            L("SyncTransforms " + Try(() => { Physics.SyncTransforms(); return "ok"; }));
            L("after sync: at old " + Hit(new Vector3(5000, 5000, 0)) + ", at new " + Hit(new Vector3(5010, 5000, 0)));
            go.transform.localScale = new Vector3(1, 1, 4);
            L("scaled, no sync: " + Hit(new Vector3(5010, 5000, 0)));
            go.transform.parent = new GameObject("SyncParent").transform;
            go.transform.parent.position = new Vector3(0, 100, 0);
            L("parent moved, no sync: at old " + Hit(new Vector3(5010, 5000, 0)) + ", at new " + Hit(new Vector3(5010, 5100, 0)));
            L("SyncTransforms twice " + Try(() => { Physics.SyncTransforms(); Physics.SyncTransforms(); return "ok"; }));
            yield return null;
            go.SetActive(false);
            L("inactive: " + Hit(new Vector3(5010, 5100, 0)) + " sync " + Try(() => { Physics.SyncTransforms(); return "ok"; }));
            go.SetActive(true);
            string threaded = null;
            var thread = new Thread(() => threaded = Try(() => { Physics.SyncTransforms(); return "ok"; }));
            thread.Start();
            thread.Join();
            L("from a worker thread: " + threaded);
            Destroy(go.transform.parent.gameObject);
            yield return null;
            L("destroyed: " + Hit(new Vector3(5010, 5100, 0)) + " sync " + Try(() => { Physics.SyncTransforms(); return "ok"; }));
        }

        // ---- mipmap: Texture2D.ignoreMipmapLimit (EarthCrops) ----

        static Color Sampled(Texture2D t)
        {
            var rt = RenderTexture.GetTemporary(4, 4, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(t, rt);
            var previous = RenderTexture.active;
            RenderTexture.active = rt;
            var read = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            read.ReadPixels(new Rect(0, 0, 4, 4), 0, 0);
            read.Apply();
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            var c = read.GetPixel(1, 1);
            Destroy(read);
            return c;
        }

        static string Name(Color c)
            => c.r > 0.5f && c.g > 0.5f && c.b > 0.5f ? "white" : c.r > 0.5f ? "red" : c.g > 0.5f ? "green" : c.b > 0.5f ? "blue" : "other " + V((Vector4)c);

        /// 4 × 4 with three levels: red, green, blue.
        static Texture2D Levels()
        {
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, true) { filterMode = FilterMode.Point };
            var colors = new[] { Color.red, Color.green, Color.blue };
            for (int mip = 0; mip < t.mipmapCount; mip++)
            {
                int n = Math.Max(1, 4 >> mip);
                t.SetPixels(Enumerable.Repeat(colors[mip], n * n).ToArray(), mip);
            }
            t.Apply(false);
            return t;
        }

        /// A hash of what `t` draws blitted at its own size.
        static string Hash(Texture2D t)
        {
            var rt = RenderTexture.GetTemporary(t.width, t.height, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(t, rt);
            var previous = RenderTexture.active;
            RenderTexture.active = rt;
            var read = new Texture2D(t.width, t.height, TextureFormat.RGBA32, false);
            read.ReadPixels(new Rect(0, 0, t.width, t.height), 0, 0);
            read.Apply();
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            uint h = 2166136261;
            foreach (var c in read.GetPixels32()) h = (h ^ (uint)(c.r | c.g << 8 | c.b << 16 | c.a << 24)) * 16777619;
            Destroy(read);
            return h.ToString("x8");
        }

        static string Show(Texture2D t) => "ignore=" + Try(() => t.ignoreMipmapLimit) + " active=" + Try(() => t.activeMipmapLimit) + " readable=" + t.isReadable + " size=" + t.width + "x" + t.height + " mips=" + t.mipmapCount + " draws " + Name(Sampled(t));

        IEnumerator MipmapParts()
        {
            int limit = QualitySettings.globalTextureMipmapLimit;
            L("globalTextureMipmapLimit=" + limit);
            L("new Texture2D(4, 4): ignore=" + Try(() => new Texture2D(4, 4).ignoreMipmapLimit));
            L("new Texture2D(4, 4, RGBA32, false): ignore=" + Try(() => new Texture2D(4, 4, TextureFormat.RGBA32, false).ignoreMipmapLimit));
            L("new Texture2D(4, 4, RGBA32, true, true): ignore=" + Try(() => new Texture2D(4, 4, TextureFormat.RGBA32, true, true).ignoreMipmapLimit));
            var t = Levels();
            L("levels, limit 0: " + Show(t));
            QualitySettings.globalTextureMipmapLimit = 1;
            yield return null;
            L("levels, limit 1: " + Show(t));
            L("set false " + Try(() => { t.ignoreMipmapLimit = false; return "ok"; }) + ": " + Show(t));
            L("set false again " + Try(() => { t.ignoreMipmapLimit = false; return "ok"; }) + ": " + Show(t));
            L("filter after set: " + t.filterMode + " wrap " + t.wrapMode + " aniso " + t.anisoLevel);
            L("set true " + Try(() => { t.ignoreMipmapLimit = true; return "ok"; }) + ": " + Show(t));
            t.ignoreMipmapLimit = false;
            QualitySettings.globalTextureMipmapLimit = 0;
            yield return null;
            L("false, limit 0: " + Show(t));
            QualitySettings.globalTextureMipmapLimit = 1;
            yield return null;
            L("false, limit back to 1: " + Show(t));
            QualitySettings.globalTextureMipmapLimit = 2;
            yield return null;
            L("false, limit 2: " + Show(t));
            QualitySettings.globalTextureMipmapLimit = 5;
            yield return null;
            L("false, limit 5: " + Show(t));
            QualitySettings.globalTextureMipmapLimit = 1;
            yield return null;
            // Pixels set but not applied, then the flag toggled.
            t.SetPixels(Enumerable.Repeat(Color.white, 16).ToArray(), 0);
            t.SetPixels(Enumerable.Repeat(Color.white, 4).ToArray(), 1);
            L("unapplied white, toggled to true " + Try(() => { t.ignoreMipmapLimit = true; return "ok"; }) + ": " + Show(t));
            t.Apply(false);
            L("applied: " + Show(t));
            t.ignoreMipmapLimit = false;
            Texture2D copy = null;
            string cloned = Try(() => copy = Instantiate(t));
            L("Instantiate of a false one: " + (copy != null ? Show(copy) : cloned));
            if (copy != null) Destroy(copy);
            var png = Levels().EncodeToPNG();
            L("LoadImage into a false one: " + Try(() => t.LoadImage(png)) + " " + Show(t));
            t.ignoreMipmapLimit = false;
            L("Reinitialize(8, 8) of a false one: " + Try(() => t.Reinitialize(8, 8)) + " ignore=" + Try(() => t.ignoreMipmapLimit) + " mips=" + t.mipmapCount);
            var flat = new Texture2D(4, 4, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            flat.SetPixels(Enumerable.Repeat(Color.red, 16).ToArray());
            flat.Apply();
            L("no mips, set false " + Try(() => { flat.ignoreMipmapLimit = false; return "ok"; }) + ": " + Show(flat));
            var frozen = Levels();
            frozen.ignoreMipmapLimit = false;
            frozen.Apply(false, true);
            L("made non-readable: " + Show(frozen));
            L("non-readable set true: " + Try(() => { frozen.ignoreMipmapLimit = true; return "ok"; }) + " ignore=" + Try(() => frozen.ignoreMipmapLimit));
            L("non-readable set false (unchanged): " + Try(() => { frozen.ignoreMipmapLimit = false; return "ok"; }));
            string threaded = null;
            var other = Levels();
            var thread = new Thread(() => threaded = Try(() => other.ignoreMipmapLimit) + " / " + Try(() => { other.ignoreMipmapLimit = false; return "ok"; }));
            thread.Start();
            thread.Join();
            L("from a worker thread: get / set " + threaded);
            Destroy(frozen);
            L("destroyed: " + Try(() => frozen.ignoreMipmapLimit) + " / " + Try(() => { frozen.ignoreMipmapLimit = true; return "ok"; }));
            // The game's loaded textures (asset files): how many ignore the limit, and a setter on
            // a non-readable one.
            int ignore = 0, follow = 0, readable = 0;
            Texture2D firstLocked = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<Texture2D>())
            {
                if (x.ignoreMipmapLimit) ignore++; else follow++;
                if (x.isReadable) readable++;
                else if (firstLocked == null && !x.ignoreMipmapLimit && x.mipmapCount > 1) firstLocked = x;
            }
            L("loaded textures: ignore " + ignore + " follow " + follow + " readable " + readable);
            if (firstLocked != null) L("loaded non-readable set true: " + Try(() => { firstLocked.ignoreMipmapLimit = true; return "ok"; }) + " active=" + Try(() => firstLocked.activeMipmapLimit));
            // A loaded readable texture with mips that follows the limit: what it draws (a hash of
            // a full-size blit) and its active limit as the limit and the flag change.
            Texture2D loaded = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<Texture2D>())
                if (x.isReadable && !x.ignoreMipmapLimit && x.mipmapCount > 1 && x.width >= 8 && x.height >= 8 && (loaded == null || string.CompareOrdinal(x.name, loaded.name) < 0)) loaded = x;
            if (loaded != null)
            {
                L("loaded readable: " + loaded.width + "x" + loaded.height + " mips=" + loaded.mipmapCount + " format " + loaded.format);
                foreach (var (lim, ign) in new[] { (0, false), (1, false), (1, true), (1, false), (0, true), (2, true), (0, false) })
                {
                    QualitySettings.globalTextureMipmapLimit = lim;
                    string set = Try(() => { loaded.ignoreMipmapLimit = ign; return "ok"; });
                    yield return null;
                    L("loaded readable, limit " + lim + ", set " + ign + " " + set + ": ignore=" + loaded.ignoreMipmapLimit + " active=" + Try(() => loaded.activeMipmapLimit) + " draws " + Hash(loaded));
                }
            }
            // A script texture with three levels: its active limit under limit 1.
            QualitySettings.globalTextureMipmapLimit = 1;
            var s3 = Levels();
            s3.ignoreMipmapLimit = false;
            yield return null;
            L("script false, limit 1: " + Show(s3));
            QualitySettings.globalTextureMipmapLimit = limit;
            yield return null;
        }

        // ---- volume: AudioSource.volume (OniOnline) ----

        IEnumerator VolumeParts()
        {
            var go = new GameObject("VolumeProbe");
            var s = go.AddComponent<AudioSource>();
            L("default " + Try(() => s.volume));
            foreach (var v in new[] { 0.5f, 0.25f, 1f, 2f, 1.0000001f, -1f, -0f, 0f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1e-30f, 0.3f })
            {
                float value = v;
                L("set " + F(value) + " reads " + Try(() => { s.volume = value; return s.volume; }));
            }
            s.volume = 0.4f;
            s.enabled = false;
            L("disabled " + Try(() => s.volume) + " set 0.6 " + Try(() => { s.volume = 0.6f; return s.volume; }));
            s.enabled = true;
            go.SetActive(false);
            L("inactive " + Try(() => s.volume) + " set 0.7 " + Try(() => { s.volume = 0.7f; return s.volume; }));
            go.SetActive(true);
            var copy = Instantiate(go).GetComponent<AudioSource>();
            L("Instantiate " + Try(() => copy.volume));
            var second = go.AddComponent<AudioSource>();
            L("second source " + Try(() => second.volume));
            string threaded = null;
            var thread = new Thread(() => threaded = Try(() => s.volume) + " / " + Try(() => { s.volume = 0.1f; return s.volume; }));
            thread.Start();
            thread.Join();
            L("from a worker thread: get / set " + threaded);
            L("AudioListener.volume " + Try(() => AudioListener.volume));
            Destroy(go);
            Destroy(copy.gameObject);
            yield return null;
            L("destroyed " + Try(() => s.volume) + " / " + Try(() => { s.volume = 0.5f; return "ok"; }));
        }
        // ---- srgb: Texture.isDataSRGB (All Duplicants is black!!!) ----

        static string Srgb(Texture t) => Try(() => t.isDataSRGB);

        /// A texel of `source` copied as the mod does: Blit into a temporary render texture of
        /// the read/write mode its isDataSRGB picks, ReadPixels into a texture of the same linear
        /// flag; the texel read back and the copy's isDataSRGB.
        static string RoundTrip(Texture2D source, int x, int y)
        {
            bool linear = !source.isDataSRGB;
            var copy = new Texture2D(source.width, source.height, TextureFormat.RGBA32, source.mipmapCount > 1, linear);
            var previous = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, linear ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.sRGB);
            Graphics.Blit(source, rt);
            RenderTexture.active = rt;
            copy.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
            RenderTexture.active = previous;
            string rtSrgb = rt.sRGB + "/" + Srgb(rt);
            RenderTexture.ReleaseTemporary(rt);
            var c = copy.GetPixels32()[y * source.width + x];
            string result = "linear=" + linear + " rt sRGB/isDataSRGB=" + rtSrgb + " copy isDataSRGB=" + Srgb(copy) + " texel=" + c.r + "," + c.g + "," + c.b + "," + c.a;
            Destroy(copy);
            return result;
        }

        IEnumerator SrgbParts()
        {
            L("activeColorSpace=" + QualitySettings.activeColorSpace);
            L("new Texture2D(4, 4): " + Srgb(new Texture2D(4, 4)));
            L("new Texture2D(4, 4, RGBA32, false): " + Srgb(new Texture2D(4, 4, TextureFormat.RGBA32, false)));
            L("new Texture2D(4, 4, RGBA32, false, false): " + Srgb(new Texture2D(4, 4, TextureFormat.RGBA32, false, false)));
            L("new Texture2D(4, 4, RGBA32, false, true): " + Srgb(new Texture2D(4, 4, TextureFormat.RGBA32, false, true)));
            L("new Texture2D(4, 4, RGBA32, true, true): " + Srgb(new Texture2D(4, 4, TextureFormat.RGBA32, true, true)));
            L("new Texture2D(4, 4, RGB24, false, true): " + Srgb(new Texture2D(4, 4, TextureFormat.RGB24, false, true)));
            L("new Texture2D(4, 4, RFloat, false, false): " + Srgb(new Texture2D(4, 4, TextureFormat.RFloat, false, false)));
            L("new Texture2D(4, 4, Alpha8, false, false): " + Srgb(new Texture2D(4, 4, TextureFormat.Alpha8, false, false)));
            L("new Texture2D(4, 4, R8G8B8A8_SRGB): " + Srgb(new Texture2D(4, 4, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None)));
            L("new Texture2D(4, 4, R8G8B8A8_UNorm): " + Srgb(new Texture2D(4, 4, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None)));
            var reinit = new Texture2D(4, 4, TextureFormat.RGBA32, false, true);
            reinit.Reinitialize(8, 8);
            L("linear, Reinitialize(8, 8): " + Srgb(reinit));
            L("linear, Instantiate: " + Try(() => Instantiate(reinit).isDataSRGB));
            L("new Texture2DArray(4, 4, 2, RGBA32, false, true): " + Try(() => new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, false, true).isDataSRGB));
            L("new Texture2DArray(4, 4, 2, RGBA32, false, false): " + Try(() => new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, false, false).isDataSRGB));
            L("new Cubemap(4, RGBA32, false): " + Try(() => new Cubemap(4, TextureFormat.RGBA32, false).isDataSRGB));
            foreach (var rw in new[] { RenderTextureReadWrite.Default, RenderTextureReadWrite.Linear, RenderTextureReadWrite.sRGB })
            {
                var rt = new RenderTexture(4, 4, 0, RenderTextureFormat.ARGB32, rw);
                L("new RenderTexture(ARGB32, " + rw + "): before Create " + Srgb(rt) + " sRGB=" + rt.sRGB + ", after " + Try(() => { rt.Create(); return rt.isDataSRGB; }));
                rt.Release();
                var tmp = RenderTexture.GetTemporary(4, 4, 0, RenderTextureFormat.ARGB32, rw);
                L("GetTemporary(ARGB32, " + rw + "): " + Srgb(tmp) + " sRGB=" + tmp.sRGB);
                RenderTexture.ReleaseTemporary(tmp);
                var half = RenderTexture.GetTemporary(4, 4, 0, RenderTextureFormat.ARGBHalf, rw);
                L("GetTemporary(ARGBHalf, " + rw + "): " + Srgb(half));
                RenderTexture.ReleaseTemporary(half);
            }
            L("new RenderTexture(4, 4, 0): " + Srgb(new RenderTexture(4, 4, 0)));
            L("new RenderTexture(R8G8B8A8_SRGB): " + Srgb(new RenderTexture(4, 4, 0, GraphicsFormat.R8G8B8A8_SRGB)));
            // Loaded textures: every one the player has, counted by name prefix kind.
            var loaded = Resources.FindObjectsOfTypeAll<Texture2D>();
            int srgbCount = 0, linearCount = 0;
            var linearNames = new List<string>();
            foreach (var t in loaded)
            {
                if (t.isDataSRGB) srgbCount++;
                else { linearCount++; linearNames.Add(t.name); }
            }
            linearNames.Sort(StringComparer.Ordinal);
            L("loaded Texture2D: sRGB " + srgbCount + " linear " + linearCount);
            L("loaded linear, first 20: " + string.Join("|", linearNames.Take(20)));
            int animSrgb = 0, animLinear = 0;
            Texture2D atlas = null;
            foreach (var anim in Assets.Anims)
            {
                if (anim == null) continue;
                foreach (var t in anim.textureList)
                {
                    if (t == null) continue;
                    if (atlas == null) atlas = t;
                    if (t.isDataSRGB) animSrgb++; else animLinear++;
                }
            }
            L("anim atlases: sRGB " + animSrgb + " linear " + animLinear);
            if (atlas != null)
            {
                L("first atlas '" + atlas.name + "' " + atlas.width + "x" + atlas.height + " " + atlas.format + " mips=" + atlas.mipmapCount + " readable=" + atlas.isReadable + " isDataSRGB=" + Srgb(atlas));
                L("first atlas round trip: " + Try(() => RoundTrip(atlas, atlas.width / 2, atlas.height / 2)));
            }
            var sprite = Assets.Sprites.Values.FirstOrDefault(s => s != null && s.texture != null);
            if (sprite != null) L("sprite '" + sprite.name + "' texture " + sprite.texture.format + " isDataSRGB=" + Srgb(sprite.texture));
            var font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().OrderBy(f => f.name, StringComparer.Ordinal).FirstOrDefault(f => f.atlasTexture != null);
            if (font != null) L("font '" + font.name + "' atlas " + font.atlasTexture.format + " isDataSRGB=" + Srgb(font.atlasTexture));
            // A known texel through the mod's copy, from a script texture of each flag.
            foreach (var linear in new[] { false, true })
            {
                var t = new Texture2D(4, 4, TextureFormat.RGBA32, false, linear);
                t.SetPixels32(Enumerable.Repeat(new Color32(200, 120, 60, 255), 16).ToArray());
                t.SetPixel(1, 1, new Color32(30, 90, 150, 128));
                t.Apply(false, true);
                L("script linear=" + linear + " (not readable) round trip (1,1): " + Try(() => RoundTrip(t, 1, 1)) + "; (2,2): " + Try(() => RoundTrip(t, 2, 2)));
                Destroy(t);
            }
            string threaded = null;
            var shared = new Texture2D(4, 4, TextureFormat.RGBA32, false, true);
            var thread = new Thread(() => threaded = Srgb(shared));
            thread.Start();
            thread.Join();
            L("from a worker thread: " + threaded);
            Destroy(shared);
            yield return null;
            L("destroyed: " + Srgb(shared));
        }

        // ---- tempsrgb, texclone, texarray, cubemap, scenes (Unity Explorer, mods' texture copies) ----

        static string C(Color c) => "(" + F(c.r) + "," + F(c.g) + "," + F(c.b) + "," + F(c.a) + ")";
        static string C32(Color32 c) => c.r + "," + c.g + "," + c.b + "," + c.a;
        static string Cs(Color[] a) => a == null ? "null" : a.Length + ":" + string.Join(" ", a.Take(4).Select(C));
        static string C32s(Color32[] a) => a == null ? "null" : a.Length + ":" + string.Join(" ", a.Take(4).Select(C32));

        /// The texel (x, y) of `source` as drawn: Blit into a linear ARGB32 temporary, ReadPixels.
        static string Drawn(Texture source, int x, int y)
        {
            var rt = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var previous = RenderTexture.active;
            Graphics.Blit(source, rt);
            RenderTexture.active = rt;
            var read = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, true);
            read.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            var c = read.GetPixels32()[y * source.width + x];
            Destroy(read);
            return C32(c);
        }

        static string Tex(Texture t) => Try(() => "'" + t.name + "' " + t.width + "x" + t.height + " mips=" + t.mipmapCount + " readable=" + t.isReadable
            + " isDataSRGB=" + t.isDataSRGB + " dim=" + t.dimension + " filter=" + t.filterMode + " wrap=" + t.wrapModeU + "/" + t.wrapModeV + "/" + t.wrapModeW
            + " aniso=" + t.anisoLevel + " bias=" + F(t.mipMapBias) + " hide=" + t.hideFlags);

        static string Rt(RenderTexture t) => Try(() => "sRGB=" + t.sRGB + " gf=" + t.graphicsFormat + " format=" + t.format + " desc.sRGB=" + t.descriptor.sRGB + " desc.gf=" + t.descriptor.graphicsFormat + " isDataSRGB=" + t.isDataSRGB);

        IEnumerator TempSrgbParts()
        {
            L("activeColorSpace=" + QualitySettings.activeColorSpace);
            foreach (var rw in new[] { RenderTextureReadWrite.Default, RenderTextureReadWrite.Linear, RenderTextureReadWrite.sRGB })
            {
                var tmp = RenderTexture.GetTemporary(4, 4, 0, RenderTextureFormat.ARGB32, rw);
                L("GetTemporary(ARGB32, " + rw + "): " + Rt(tmp) + " created=" + tmp.IsCreated());
                RenderTexture.ReleaseTemporary(tmp);
                var half = RenderTexture.GetTemporary(4, 4, 0, RenderTextureFormat.ARGBHalf, rw);
                L("GetTemporary(ARGBHalf, " + rw + "): " + Rt(half));
                RenderTexture.ReleaseTemporary(half);
                var rt = new RenderTexture(4, 4, 0, RenderTextureFormat.ARGB32, rw);
                L("new RenderTexture(ARGB32, " + rw + "): " + Rt(rt));
                rt.Release();
                Destroy(rt);
            }
            // Does a released temporary of one mode serve a request of another?
            var modes = new[] { RenderTextureReadWrite.sRGB, RenderTextureReadWrite.Linear, RenderTextureReadWrite.Default };
            foreach (var a in modes)
                foreach (var b in modes)
                {
                    if (a == b) continue;
                    var first = RenderTexture.GetTemporary(12, 12, 0, RenderTextureFormat.ARGB32, a);
                    RenderTexture.ReleaseTemporary(first);
                    var second = RenderTexture.GetTemporary(12, 12, 0, RenderTextureFormat.ARGB32, b);
                    L("reuse " + a + " -> " + b + ": " + ReferenceEquals(first, second));
                    RenderTexture.ReleaseTemporary(second);
                }
            var desc = new RenderTextureDescriptor(4, 4, RenderTextureFormat.ARGB32, 0);
            L("descriptor(ARGB32): sRGB=" + desc.sRGB + " gf=" + desc.graphicsFormat);
            desc.sRGB = true;
            L("descriptor sRGB=true: sRGB=" + desc.sRGB + " gf=" + desc.graphicsFormat);
            var fromDesc = RenderTexture.GetTemporary(desc);
            L("GetTemporary(descriptor sRGB): " + Rt(fromDesc));
            RenderTexture.ReleaseTemporary(fromDesc);
            var ctorDesc = new RenderTexture(desc);
            L("new RenderTexture(descriptor sRGB): " + Rt(ctorDesc) + ", after Create " + Try(() => { ctorDesc.Create(); return ctorDesc.graphicsFormat; }));
            ctorDesc.Release();
            Destroy(ctorDesc);
            // A known texel through Blit into each mode and ReadPixels into a texture of each flag.
            var source = new Texture2D(4, 4, TextureFormat.RGBA32, false, false);
            source.SetPixels32(Enumerable.Repeat(new Color32(30, 90, 150, 128), 16).ToArray());
            source.Apply();
            foreach (var rw in modes)
                foreach (var linear in new[] { false, true })
                    L("round trip " + rw + " into linear=" + linear + ": " + Try(() =>
                    {
                        var rt = RenderTexture.GetTemporary(4, 4, 0, RenderTextureFormat.ARGB32, rw);
                        var previous = RenderTexture.active;
                        Graphics.Blit(source, rt);
                        RenderTexture.active = rt;
                        var read = new Texture2D(4, 4, TextureFormat.RGBA32, false, linear);
                        read.ReadPixels(new Rect(0, 0, 4, 4), 0, 0, false);
                        RenderTexture.active = previous;
                        RenderTexture.ReleaseTemporary(rt);
                        var c = read.GetPixels32()[5];
                        Destroy(read);
                        return C32(c);
                    }));
            Destroy(source);
            yield return null;
        }

        IEnumerator TexCloneParts()
        {
            var src = new Texture2D(4, 4, TextureFormat.RGBA32, true, true) { name = "src", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, anisoLevel = 3, mipMapBias = 0.5f };
            src.wrapModeV = TextureWrapMode.Mirror;
            src.SetPixels32(Enumerable.Repeat(new Color32(200, 120, 60, 255), 16).ToArray());
            src.SetPixel(1, 1, new Color32(30, 90, 150, 128));
            src.Apply();
            src.SetPixel(2, 2, new Color32(10, 20, 30, 40)); // not applied
            L("src: " + Tex(src) + " format=" + src.format + " updateCount=" + src.updateCount + " ignoreMipmapLimit=" + Try(() => src.ignoreMipmapLimit));
            Texture2D clone = null;
            L("Instantiate: " + Try(() => (clone = Instantiate(src)) == null ? "null" : "ok"));
            if (clone != null)
            {
                L("clone: " + Tex(clone) + " format=" + Try(() => clone.format) + " updateCount=" + Try(() => clone.updateCount) + " ignoreMipmapLimit=" + Try(() => clone.ignoreMipmapLimit) + " type=" + clone.GetType().Name + " same=" + ReferenceEquals(clone, src) + " ids differ=" + (clone.GetInstanceID() != src.GetInstanceID()));
                L("clone texels: (1,1) " + Try(() => C32(clone.GetPixel(1, 1))) + " (2,2) " + Try(() => C32(clone.GetPixel(2, 2))) + " (0,0) " + Try(() => C32(clone.GetPixel(0, 0))) + " mip1 (0,0) " + Try(() => C(clone.GetPixel(0, 0, 1))));
                L("clone raw bytes: " + Try(() => clone.GetRawTextureData().Length));
                L("drawn: src (1,1) " + Try(() => Drawn(src, 1, 1)) + " (2,2) " + Try(() => Drawn(src, 2, 2)) + "; clone (1,1) " + Try(() => Drawn(clone, 1, 1)) + " (2,2) " + Try(() => Drawn(clone, 2, 2)));
                L("clone SetPixel(1,1) then src (1,1): " + Try(() => { clone.SetPixel(1, 1, Color.red); return C32(src.GetPixel(1, 1)); }) + " clone " + Try(() => C32(clone.GetPixel(1, 1))));
                L("src SetPixel(0,0) then clone (0,0): " + Try(() => { src.SetPixel(0, 0, Color.green); return C32(clone.GetPixel(0, 0)); }));
                var cc = Instantiate(clone);
                L("clone of clone: " + Try(() => "'" + cc.name + "'"));
                Destroy(cc);
                L("Instantiate(texture, parent): " + Try(() => { var p = new GameObject("p"); var t = Instantiate(src, p.transform); var r = "'" + t.name + "'"; Destroy(t); Destroy(p); return r; }));
            }
            var srgbTex = new Texture2D(2, 2) { name = "srgb" };
            L("sRGB clone: " + Try(() => { var c = Instantiate(srgbTex); var r = Tex(c); Destroy(c); return r; }));
            var noName = new Texture2D(2, 2, TextureFormat.RGB24, false);
            L("unnamed RGB24 clone: " + Try(() => { var c = Instantiate(noName); var r = Tex(c) + " format=" + c.format; Destroy(c); return r; }));
            var gfTex = new Texture2D(2, 2, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None) { name = "gf" };
            L("UNorm GraphicsFormat clone: " + Try(() => { var c = Instantiate(gfTex); var r = Tex(c) + " format=" + c.format; Destroy(c); return r; }));
            var locked = new Texture2D(4, 4, TextureFormat.RGBA32, false, false) { name = "locked" };
            locked.SetPixels32(Enumerable.Repeat(new Color32(30, 90, 150, 128), 16).ToArray());
            locked.Apply(false, true);
            Texture2D lockedClone = null;
            L("non-readable Instantiate: " + Try(() => (lockedClone = Instantiate(locked)) == null ? "null" : Tex(lockedClone)));
            if (lockedClone != null)
            {
                L("non-readable clone GetPixel: " + Try(() => C32(lockedClone.GetPixel(1, 1))) + " drawn " + Try(() => Drawn(lockedClone, 1, 1)));
                Destroy(lockedClone);
            }
            yield return null;
            var atlas = Assets.Anims?.Where(a => a != null).SelectMany(a => a.textureList).FirstOrDefault(t => t != null);
            if (atlas != null)
            {
                Texture2D atlasClone = null;
                L("atlas: " + Tex(atlas) + " format=" + atlas.format);
                L("atlas Instantiate: " + Try(() => (atlasClone = Instantiate(atlas)) == null ? "null" : Tex(atlasClone) + " format=" + atlasClone.format));
                if (atlasClone != null)
                {
                    int x = atlas.width / 2, y = atlas.height / 2;
                    L("atlas drawn " + Try(() => Drawn(atlas, x, y)) + " clone drawn " + Try(() => Drawn(atlasClone, x, y)));
                    Destroy(atlasClone);
                }
            }
            yield return null;
            if (clone != null) Destroy(clone);
            yield return null;
            L("destroyed clone name: " + Try(() => clone.name) + " src still " + Try(() => src.name));
            L("Instantiate destroyed: " + Try(() => Instantiate(clone) == null ? "null" : "ok"));
            Destroy(src);
        }

        static string Arr(Texture2DArray t) => Tex(t) + " depth=" + Try(() => t.depth) + " format=" + Try(() => t.format);

        IEnumerator TexArrayParts()
        {
            L("allSlices=" + Try(() => Texture2DArray.allSlices));
            L("(4,4,2,RGBA32,false): " + Try(() => Arr(new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, false))));
            L("(4,4,2,RGBA32,true): " + Try(() => Arr(new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, true))));
            L("(4,4,2,RGBA32,false,true): " + Try(() => Arr(new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, false, true))));
            L("(4,4,2,RGBA32,false,false,true): " + Try(() => Arr(new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, false, false, true))));
            L("(8,4,3,RGB24,mips 2,linear): " + Try(() => Arr(new Texture2DArray(8, 4, 3, TextureFormat.RGB24, 2, true))));
            L("(4,4,2,R8G8B8A8_SRGB,None): " + Try(() => Arr(new Texture2DArray(4, 4, 2, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None))));
            L("(4,4,2,R8G8B8A8_UNorm,MipChain): " + Try(() => Arr(new Texture2DArray(4, 4, 2, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.MipChain))));
            L("(4,4,2,R8G8B8A8_UNorm,MipChain,2): " + Try(() => Arr(new Texture2DArray(4, 4, 2, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.MipChain, 2))));
            L("(4,4,2,DefaultFormat.LDR,None): " + Try(() => Arr(new Texture2DArray(4, 4, 2, DefaultFormat.LDR, TextureCreationFlags.None))));
            L("(4,4,2,DefaultFormat.HDR,None): " + Try(() => Arr(new Texture2DArray(4, 4, 2, DefaultFormat.HDR, TextureCreationFlags.None))));
            L("(4,4,2,ARGB32,false): " + Try(() => Arr(new Texture2DArray(4, 4, 2, TextureFormat.ARGB32, false))));
            L("(4,4,2,RFloat,false): " + Try(() => Arr(new Texture2DArray(4, 4, 2, TextureFormat.RFloat, false))));
            L("(4,4,2,DXT5,false): " + Try(() => Arr(new Texture2DArray(4, 4, 2, TextureFormat.DXT5, false))));
            L("depth 0: " + Try(() => Arr(new Texture2DArray(4, 4, 0, TextureFormat.RGBA32, false))));
            L("width 0: " + Try(() => Arr(new Texture2DArray(0, 4, 2, TextureFormat.RGBA32, false))));
            L("width -1: " + Try(() => Arr(new Texture2DArray(-1, 4, 2, TextureFormat.RGBA32, false))));
            L("mips 9 of 4x4: " + Try(() => Arr(new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, 9, false))));
            var a = new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, true) { name = "arr" };
            L("fresh GetPixels(0): " + Try(() => Cs(a.GetPixels(0))) + " GetPixels32(1, 1): " + Try(() => C32s(a.GetPixels32(1, 1))));
            L("uninitialized GetPixels32(0): " + Try(() => C32s(new Texture2DArray(2, 2, 1, TextureFormat.RGBA32, false, false, true).GetPixels32(0))));
            var red = Enumerable.Repeat(new Color(1f, 0f, 0f, 1f), 16).ToArray();
            var blue = Enumerable.Repeat(new Color32(0, 0, 255, 128), 16).ToArray();
            L("SetPixels(red, 0): " + Try(() => { a.SetPixels(red, 0); return "ok"; }) + " SetPixels32(blue, 1): " + Try(() => { a.SetPixels32(blue, 1); return "ok"; }));
            L("read 0: " + Try(() => Cs(a.GetPixels(0))) + " read 1: " + Try(() => C32s(a.GetPixels32(1))) + " mip1 of 0 before Apply: " + Try(() => Cs(a.GetPixels(0, 1))));
            L("updateCount before Apply " + Try(() => a.updateCount));
            L("Apply(): " + Try(() => { a.Apply(); return "ok"; }) + " mip1 of 0: " + Try(() => Cs(a.GetPixels(0, 1))) + " mip2 of 1: " + Try(() => C32s(a.GetPixels32(1, 2))) + " updateCount " + Try(() => a.updateCount));
            L("SetPixels(colors, 1, 1): " + Try(() => { a.SetPixels(Enumerable.Repeat(Color.green, 4).ToArray(), 1, 1); return C32s(a.GetPixels32(1, 1)); }));
            L("Apply(false): " + Try(() => { a.SetPixels(red, 1); a.Apply(false); return C32s(a.GetPixels32(1, 1)); }));
            L("short array: " + Try(() => { a.SetPixels(new Color[3], 0); return "ok"; }));
            L("short array 32: " + Try(() => { a.SetPixels32(new Color32[3], 0); return "ok"; }));
            L("long array: " + Try(() => { a.SetPixels(new Color[20], 0); return C32s(a.GetPixels32(0)); }));
            L("null array: " + Try(() => { a.SetPixels(null, 0); return "ok"; }));
            L("element 2: " + Try(() => Cs(a.GetPixels(2))) + " set " + Try(() => { a.SetPixels(red, 2); return "ok"; }));
            L("element -1: " + Try(() => Cs(a.GetPixels(-1))) + " set " + Try(() => { a.SetPixels(red, -1); return "ok"; }));
            L("mip 3: " + Try(() => Cs(a.GetPixels(0, 3))) + " set " + Try(() => { a.SetPixels(red, 0, 3); return "ok"; }));
            L("RFloat GetPixels: " + Try(() => { var f = new Texture2DArray(2, 2, 1, TextureFormat.RFloat, false); f.SetPixels(Enumerable.Repeat(new Color(0.25f, 0.5f, 0.75f, 0.5f), 4).ToArray(), 0); return Cs(f.GetPixels(0)); }));
            L("DXT5 GetPixels: " + Try(() => Cs(new Texture2DArray(4, 4, 1, TextureFormat.DXT5, false).GetPixels(0))) + " set " + Try(() => { new Texture2DArray(4, 4, 1, TextureFormat.DXT5, false).SetPixels(red, 0); return "ok"; }));
            L("wrap and filter: " + Try(() => { a.wrapMode = TextureWrapMode.Clamp; a.filterMode = FilterMode.Point; return a.wrapModeU + "/" + a.filterMode; }));
            Texture2DArray copy = null;
            L("Instantiate: " + Try(() => Arr(copy = Instantiate(a))) + " texels " + Try(() => C32s(copy.GetPixels32(1))));
            if (copy != null) Destroy(copy);
            L("Apply(false, true): " + Try(() => { a.Apply(false, true); return Arr(a); }));
            L("non-readable GetPixels: " + Try(() => Cs(a.GetPixels(0))) + " SetPixels: " + Try(() => { a.SetPixels(red, 0); return "ok"; }) + " Apply: " + Try(() => { a.Apply(); return "ok"; }));
            L("non-readable Instantiate: " + Try(() => { var c = Instantiate(a); var r = Arr(c); Destroy(c); return r; }));
            Destroy(a);
            yield return null;
            L("destroyed: " + Try(() => a.depth) + " / " + Try(() => Cs(a.GetPixels(0))));
        }

        static string Cube(Cubemap t) => Tex(t) + " format=" + Try(() => t.format);

        IEnumerator CubemapParts()
        {
            L("(4,RGBA32,false): " + Try(() => Cube(new Cubemap(4, TextureFormat.RGBA32, false))));
            L("(4,RGBA32,true): " + Try(() => Cube(new Cubemap(4, TextureFormat.RGBA32, true))));
            L("(4,RGBA32,false,true): " + Try(() => Cube(new Cubemap(4, TextureFormat.RGBA32, false, true))));
            L("(4,RGBA32,mips 2): " + Try(() => Cube(new Cubemap(4, TextureFormat.RGBA32, 2))));
            L("(4,RGB24,mips 1,true): " + Try(() => Cube(new Cubemap(4, TextureFormat.RGB24, 1, true))));
            L("(4,R8G8B8A8_SRGB,None): " + Try(() => Cube(new Cubemap(4, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None))));
            L("(4,R8G8B8A8_UNorm,MipChain): " + Try(() => Cube(new Cubemap(4, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.MipChain))));
            L("(4,R8G8B8A8_UNorm,MipChain,2): " + Try(() => Cube(new Cubemap(4, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.MipChain, 2))));
            L("(4,DefaultFormat.LDR,None): " + Try(() => Cube(new Cubemap(4, DefaultFormat.LDR, TextureCreationFlags.None))));
            L("(4,DefaultFormat.LDR,None,1): " + Try(() => Cube(new Cubemap(4, DefaultFormat.LDR, TextureCreationFlags.None, 1))));
            L("(4,RFloat,false): " + Try(() => Cube(new Cubemap(4, TextureFormat.RFloat, false))));
            L("(4,DXT5,false): " + Try(() => Cube(new Cubemap(4, TextureFormat.DXT5, false))));
            L("(6,RGBA32,true) non-power-of-two: " + Try(() => Cube(new Cubemap(6, TextureFormat.RGBA32, true))));
            L("width 0: " + Try(() => Cube(new Cubemap(0, TextureFormat.RGBA32, false))));
            L("width -1: " + Try(() => Cube(new Cubemap(-1, TextureFormat.RGBA32, false))));
            var c = new Cubemap(4, TextureFormat.RGBA32, true) { name = "cube" };
            L("fresh GetPixel(PositiveX,0,0): " + Try(() => C(c.GetPixel(CubemapFace.PositiveX, 0, 0))) + " GetPixels(NegativeZ): " + Try(() => Cs(c.GetPixels(CubemapFace.NegativeZ))));
            L("uninitialized GetPixel: " + Try(() => C(new Cubemap(2, TextureFormat.RGBA32, false, true).GetPixel(CubemapFace.PositiveY, 0, 0))));
            L("SetPixel(NegativeX,1,2,red): " + Try(() => { c.SetPixel(CubemapFace.NegativeX, 1, 2, Color.red); return C(c.GetPixel(CubemapFace.NegativeX, 1, 2)) + " other face " + C(c.GetPixel(CubemapFace.PositiveX, 1, 2)); }));
            var blue = Enumerable.Repeat(new Color(0f, 0f, 1f, 0.5f), 16).ToArray();
            L("SetPixels(blue, PositiveY): " + Try(() => { c.SetPixels(blue, CubemapFace.PositiveY); return Cs(c.GetPixels(CubemapFace.PositiveY)); }));
            L("mip1 before Apply: " + Try(() => Cs(c.GetPixels(CubemapFace.PositiveY, 1))));
            L("Apply(): " + Try(() => { c.Apply(); return "ok"; }) + " mip1: " + Try(() => Cs(c.GetPixels(CubemapFace.PositiveY, 1))) + " mip2 NegativeX: " + Try(() => C(c.GetPixel(CubemapFace.NegativeX, 0, 0, 2))));
            L("SetPixels(colors, NegativeY, 1): " + Try(() => { c.SetPixels(Enumerable.Repeat(Color.green, 4).ToArray(), CubemapFace.NegativeY, 1); return Cs(c.GetPixels(CubemapFace.NegativeY, 1)); }));
            L("SetPixel mip 1: " + Try(() => { c.SetPixel(CubemapFace.PositiveZ, 1, 1, Color.white, 1); return C(c.GetPixel(CubemapFace.PositiveZ, 1, 1, 1)); }));
            L("out of range (5,-1): " + Try(() => C(c.GetPixel(CubemapFace.NegativeX, 5, -1))) + " (4,4) " + Try(() => C(c.GetPixel(CubemapFace.NegativeX, 4, 4))) + " (-1,0) " + Try(() => C(c.GetPixel(CubemapFace.NegativeX, -1, 0))));
            L("set out of range (9,9): " + Try(() => { c.SetPixel(CubemapFace.NegativeX, 9, 9, Color.black); return C(c.GetPixel(CubemapFace.NegativeX, 1, 1)); }));
            L("face Unknown: " + Try(() => C(c.GetPixel(CubemapFace.Unknown, 0, 0))) + " GetPixels " + Try(() => Cs(c.GetPixels(CubemapFace.Unknown))) + " SetPixels " + Try(() => { c.SetPixels(blue, CubemapFace.Unknown); return "ok"; }));
            L("face 6: " + Try(() => C(c.GetPixel((CubemapFace)6, 0, 0))) + " GetPixels " + Try(() => Cs(c.GetPixels((CubemapFace)6))));
            L("mip 3: " + Try(() => C(c.GetPixel(CubemapFace.PositiveX, 0, 0, 3))) + " GetPixels " + Try(() => Cs(c.GetPixels(CubemapFace.PositiveX, 3))) + " SetPixels " + Try(() => { c.SetPixels(blue, CubemapFace.PositiveX, 3); return "ok"; }));
            L("short array: " + Try(() => { c.SetPixels(new Color[3], CubemapFace.PositiveX); return "ok"; }));
            L("long array: " + Try(() => { c.SetPixels(new Color[20], CubemapFace.PositiveX); return Cs(c.GetPixels(CubemapFace.PositiveX)); }));
            L("null array: " + Try(() => { c.SetPixels(null, CubemapFace.PositiveX); return "ok"; }));
            L("RFloat: " + Try(() => { var f = new Cubemap(2, TextureFormat.RFloat, false); f.SetPixel(CubemapFace.PositiveX, 0, 0, new Color(0.25f, 0.5f, 0.75f, 0.5f)); return C(f.GetPixel(CubemapFace.PositiveX, 0, 0)) + " " + Cs(f.GetPixels(CubemapFace.PositiveX)); }));
            L("DXT5 GetPixel: " + Try(() => C(new Cubemap(4, TextureFormat.DXT5, false).GetPixel(CubemapFace.PositiveX, 0, 0))) + " GetPixels " + Try(() => Cs(new Cubemap(4, TextureFormat.DXT5, false).GetPixels(CubemapFace.PositiveX))));
            L("updateCount " + Try(() => c.updateCount));
            Cubemap copy = null;
            L("Instantiate: " + Try(() => Cube(copy = Instantiate(c))) + " texel " + Try(() => C(copy.GetPixel(CubemapFace.NegativeX, 1, 2))));
            if (copy != null) Destroy(copy);
            L("Apply(false, true): " + Try(() => { c.Apply(false, true); return Cube(c); }));
            L("non-readable GetPixel: " + Try(() => C(c.GetPixel(CubemapFace.PositiveX, 0, 0))) + " GetPixels " + Try(() => Cs(c.GetPixels(CubemapFace.PositiveX))) + " SetPixels " + Try(() => { c.SetPixels(blue, CubemapFace.PositiveX); return "ok"; }) + " SetPixel " + Try(() => { c.SetPixel(CubemapFace.PositiveX, 0, 0, Color.red); return "ok"; }) + " Apply " + Try(() => { c.Apply(); return "ok"; }));
            Destroy(c);
            yield return null;
            L("destroyed: " + Try(() => c.width) + " / " + Try(() => C(c.GetPixel(CubemapFace.PositiveX, 0, 0))));
        }

        IEnumerator ScenesParts()
        {
            int count = -1;
            L("sceneCountInBuildSettings=" + Try(() => count = SceneManager.sceneCountInBuildSettings) + " sceneCount=" + SceneManager.sceneCount);
            for (int i = -1; i <= Math.Max(count, 0); i++)
            {
                int index = i;
                L("build index " + i + ": path " + Try(() => SceneUtility.GetScenePathByBuildIndex(index)) + " scene " + Try(() => { var s = SceneManager.GetSceneByBuildIndex(index); return s.IsValid() + "/" + s.name + "/" + s.buildIndex; }));
            }
            var active = SceneManager.GetActiveScene();
            L("active '" + active.name + "' path '" + active.path + "' buildIndex " + active.buildIndex);
            foreach (var path in new[] { active.path, active.name, "Assets/scenes/nope.unity", "", null })
                L("GetBuildIndexByScenePath(" + (path == null ? "null" : "'" + path + "'") + "): " + Try(() => SceneUtility.GetBuildIndexByScenePath(path)));
            L("from a worker thread: " + Try(() => { object r = null; var t = new Thread(() => r = Try(() => SceneManager.sceneCountInBuildSettings + " " + SceneUtility.GetScenePathByBuildIndex(0))); t.Start(); t.Join(); return r; }));
            yield return null;
        }

        // ----- unload: Resources.UnloadAsset (a mod's vista made of run-time sprites) -----

        class ProbeAsset : ScriptableObject { }

        static readonly List<string> unloadLogs = new List<string>();

        static void OnUnloadLog(string msg, string trace, LogType type)
            => unloadLogs.Add(type + " '" + msg.Replace("\n", "\\n") + "' trace '" + trace.Trim().Replace("\n", " | ") + "'");

        static void Unload(string label, UnityEngine.Object o)
        {
            unloadLogs.Clear();
            int id = o is null ? 0 : o.GetInstanceID();
            Application.logMessageReceived += OnUnloadLog;
            string result;
            try
            {
                Resources.UnloadAsset(o);
                result = "returns";
            }
            catch (Exception e)
            {
                result = "THROWS " + Ex(e);
            }
            finally { Application.logMessageReceived -= OnUnloadLog; }
            L(label + ": id " + (id > 0 ? "file" : id < 0 ? "runtime" : "none") + " " + result + " alive " + (o != null) + " logs " + unloadLogs.Count);
            foreach (var log in unloadLogs) L(label + " log " + log);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void UnloadClip() => Unload("run-time audio clip", AudioClip.Create("probe", 64, 1, 44100, false));

        IEnumerator UnloadParts()
        {
            Unload("null", null);
            var gone = new Texture2D(4, 4);
            DestroyImmediate(gone);
            Unload("destroyed texture", gone);
            var texture = new Texture2D(4, 4);
            Unload("run-time texture", texture);
            var sprite = Sprite.Create(texture, new Rect(0, 0, 4, 4), Vector2.zero);
            Unload("run-time sprite", sprite);
            Unload("run-time texture of a sprite", texture);
            Unload("run-time render texture", new RenderTexture(4, 4, 0));
            Unload("run-time material", new Material(Shader.Find("Sprites/Default")));
            Unload("run-time mesh", new Mesh());
            Unload("run-time ScriptableObject", ScriptableObject.CreateInstance<ProbeAsset>());
            try { UnloadClip(); }
            catch (MissingMethodException) { L("run-time audio clip: no AudioClip.Create"); }
            var go = new GameObject("probe object", typeof(BoxCollider));
            Unload("GameObject", go);
            Unload("Transform", go.transform);
            Unload("component", go.GetComponent<BoxCollider>());
            Unload("MonoBehaviour", this);
            Destroy(go);

            var file = Resources.Load<Sprite>("vistas/forest/outline_0");
            L("file sprite " + (file != null) + " runtime copies next");
            if (file != null)
            {
                Unload("clone of a file sprite", Instantiate(file));
                var fileTexture = file.texture;
                Unload("file sprite", file);
                L("file sprite after: texture " + (file != null && file.texture != null) + " vertices " + Try(() => file.vertices.Length));
                Unload("file sprite twice", file);
                Unload("file texture", fileTexture);
                Unload("file texture twice", fileTexture);
                L("file sprite loaded again is the same " + ReferenceEquals(Resources.Load<Sprite>("vistas/forest/outline_0"), file));
            }
            foreach (var (label, type) in new (string, Type)[] { ("file material", typeof(Material)), ("file mesh", typeof(Mesh)), ("file font", typeof(Font)), ("file shader", typeof(Shader)), ("file text asset", typeof(TextAsset)), ("file ScriptableObject", typeof(ScriptableObject)) })
            {
                var o = Resources.FindObjectsOfTypeAll(type).Where(x => x.GetInstanceID() > 0).OrderBy(x => x.GetInstanceID()).FirstOrDefault();
                if (o == null) L(label + ": none loaded");
                else Unload(label, o);
            }
            var prefab = Resources.FindObjectsOfTypeAll<GameObject>().Where(x => x.GetInstanceID() > 0 && !x.scene.IsValid()).OrderBy(x => x.GetInstanceID()).FirstOrDefault();
            if (prefab == null) L("prefab: none loaded");
            else
            {
                Unload("prefab", prefab);
                Unload("prefab component", prefab.transform);
            }
            var bundle = AssetBundle.GetAllLoadedAssetBundles().FirstOrDefault();
            if (bundle == null) L("bundle: none loaded");
            else Unload("bundle", bundle);
            L("from a worker thread: " + Try(() => { object r = null; var t = new Thread(() => r = Try(() => { Resources.UnloadAsset(texture); return "returns"; })); t.Start(); t.Join(); return r; }));
            yield return null;
        }

        // ----- spritemask: SpriteRenderer.maskInteraction (U60's vista outlines) -----

        const int MaskLayer = 31;

        static SpriteRenderer MaskSprite(string name, Sprite sprite, Material material, int order)
        {
            var go = new GameObject(name) { layer = MaskLayer };
            go.transform.position = new Vector3(5000f, 5000f, 0f);
            var r = go.AddComponent<SpriteRenderer>();
            r.sprite = sprite;
            r.sharedMaterial = material;
            r.sortingOrder = order;
            return r;
        }

        IEnumerator SpriteMaskParts()
        {
            Shader Find(string name) => Shader.Find(name) ?? Resources.FindObjectsOfTypeAll<Shader>().FirstOrDefault(s => s.name == name);
            Shader mask = Find("Klei/Sprite2DMask"), parallax = Find("Unlit/Beached_Parallax");
            L("shaders " + (mask != null) + " " + (parallax != null));
            if (mask == null || parallax == null) yield break;
            // The body: opaque green on its left half, transparent on its right one.
            var half = new Texture2D(8, 8, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            var full = new Texture2D(8, 8, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                {
                    half.SetPixel(x, y, x < 4 ? Color.green : Color.clear);
                    full.SetPixel(x, y, Color.red);
                }
            half.Apply();
            full.Apply();
            var rect = new Rect(0, 0, 8, 8);
            var center = new Vector2(0.5f, 0.5f);
            var halfSprite = Sprite.Create(half, rect, center, 8f, 0, SpriteMeshType.FullRect);
            var fullSprite = Sprite.Create(full, rect, center, 8f, 0, SpriteMeshType.FullRect);
            var target = new RenderTexture(8, 8, 24, RenderTextureFormat.ARGB32);
            var camera = new GameObject("spritemask camera").AddComponent<Camera>();
            camera.enabled = false;
            camera.transform.position = new Vector3(5000f, 5000f, -10f);
            camera.orthographic = true;
            camera.orthographicSize = 0.5f;
            camera.cullingMask = 1 << MaskLayer;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.targetTexture = target;
            foreach (int reference in new[] { 1, 2, 3 })
            {
                var bodyMaterial = new Material(mask) { renderQueue = 2995 };
                bodyMaterial.SetFloat("_StencilRef", reference);
                var testing = new Material(parallax) { renderQueue = 3000 };
                testing.SetFloat("_StencilRef", reference);
                testing.SetFloat("_Distance", 0f);
                var plain = new Material(Shader.Find("Sprites/Default")) { renderQueue = 3000 };
                foreach (var (label, material) in new[] { ("stencil material", testing), ("default material", plain) })
                    foreach (bool withBody in new[] { true, false })
                        for (int interaction = 0; interaction < 3; interaction++)
                        {
                            var body = MaskSprite("body", halfSprite, bodyMaterial, -6);
                            body.enabled = withBody;
                            var border = MaskSprite("border", fullSprite, material, -1);
                            border.maskInteraction = (SpriteMaskInteraction)interaction;
                            camera.Render();
                            var texels = Texels(target).Split('/')[4].Split(' ');
                            L("ref " + reference + " " + label + (withBody ? " body" : " no body") + " interaction " + interaction + ": inside " + texels[1] + " outside " + texels[6]);
                            DestroyImmediate(body.gameObject);
                            DestroyImmediate(border.gameObject);
                        }
            }
            Destroy(camera.gameObject);
            yield return null;
        }

        // ---- text: Input.inputString (联机 Mod's LAN address prompt) ----

        static string Esc(string s)
        {
            var sb = new StringBuilder();
            foreach (var c in s)
            {
                switch (c)
                {
                    case '\b': sb.Append("\\b"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\\': sb.Append("\\\\"); break;
                    default:
                        if (c < 0x20 || c > 0x7E) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        static readonly KeyCode[] allKeys = ((KeyCode[])Enum.GetValues(typeof(KeyCode))).Distinct().ToArray();

        static RectTransform Box(Transform parent, string name, Vector2 at, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchoredPosition = at;
            rt.sizeDelta = size;
            go.AddComponent<Image>().color = new Color(0.2f, 0.2f, 0.3f, 1f);
            return rt;
        }

        IEnumerator TextParts()
        {
            L("idle " + Try(() => Esc(Input.inputString)));
            string threaded = null;
            var thread = new Thread(() => threaded = Try(() => Esc(Input.inputString)));
            thread.Start();
            thread.Join();
            L("from a worker thread " + threaded);

            var cgo = new GameObject("InputStringProbe", typeof(RectTransform));
            var canvas = cgo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32001;
            cgo.AddComponent<GraphicRaycaster>();
            var root = cgo.transform;
            Box(root, "Pad", new Vector2(-300, 0), new Vector2(160, 60));

            // A uGUI InputField (legacy Text).
            var legacyFont = Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault();
            L("legacy font " + (legacyFont == null ? "none" : legacyFont.name));
            var frt = Box(root, "Field", new Vector2(-100, 0), new Vector2(160, 40));
            var ftext = new GameObject("Text", typeof(RectTransform)).AddComponent<Text>();
            ftext.rectTransform.SetParent(frt, false);
            ftext.rectTransform.anchorMin = Vector2.zero; ftext.rectTransform.anchorMax = Vector2.one; ftext.rectTransform.sizeDelta = Vector2.zero;
            ftext.font = legacyFont; ftext.fontSize = 20; ftext.supportRichText = false;
            var field = frt.gameObject.AddComponent<InputField>();
            field.textComponent = ftext;
            field.onEndEdit.AddListener(v => L("Field endEdit '" + Esc(v) + "'"));

            // A KInputTextField (TMP_InputField), as the game's fields are.
            var font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(x => x.name == "NotoSans-Regular");
            var trt = Box(root, "TmpField", new Vector2(100, 0), new Vector2(160, 40));
            trt.gameObject.SetActive(false);
            var tmp = trt.gameObject.AddComponent<KInputTextField>();
            var vp = new GameObject("Text Area", typeof(RectTransform));
            var vrt = (RectTransform)vp.transform;
            vrt.SetParent(trt, false);
            vrt.anchorMin = Vector2.zero; vrt.anchorMax = Vector2.one; vrt.sizeDelta = Vector2.zero;
            vp.AddComponent<RectMask2D>();
            var tt = new GameObject("Text", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
            tt.rectTransform.SetParent(vrt, false);
            tt.rectTransform.anchorMin = Vector2.zero; tt.rectTransform.anchorMax = Vector2.one; tt.rectTransform.sizeDelta = Vector2.zero;
            tt.font = font; tt.fontSize = 20;
            tmp.textViewport = vrt;
            tmp.textComponent = tt;
            tmp.onFocusSelectAll = false;
            tmp.onEndEdit.AddListener(v => L("TmpField endEdit '" + Esc(v) + "'"));
            trt.gameObject.SetActive(true);

            bool done = false;
            var drt = Box(root, "Done", new Vector2(300, 0), new Vector2(120, 40));
            drt.gameObject.AddComponent<Button>().onClick.AddListener(() => done = true);

            int frames = 0, typedFrames = 0, emptyFrames = 0, changedInFrame = 0, changedAtEnd = 0, sameObject = 0;
            var heldSince = new Dictionary<KeyCode, float>();
            var heldMarked = new HashSet<KeyCode>();
            var endOfFrame = new WaitForEndOfFrame();
            string atEnd = null;
            string previous = null;
            while (!done)
            {
                frames++;
                var s = Input.inputString;
                var again = Input.inputString;
                if (again != s) changedInFrame++;
                if (previous != null && s.Length > 0 && ReferenceEquals(previous, s)) sameObject++;
                previous = s;
                var down = allKeys.Where(Input.GetKeyDown).ToArray();
                if (s.Length > 0 || down.Length > 0)
                {
                    var sel = UnityEngine.EventSystems.EventSystem.current == null || UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject == null ? "none" : UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject.name;
                    L("frame typed '" + Esc(s) + "' down=[" + string.Join(",", down) + "] selected=" + sel);
                }
                if (s.Length > 0) typedFrames++; else emptyFrames++;
                foreach (var k in new[] { KeyCode.X, KeyCode.Backspace })
                {
                    if (!Input.GetKey(k)) { heldSince.Remove(k); continue; }
                    if (!heldSince.ContainsKey(k)) heldSince[k] = Time.realtimeSinceStartup;
                    if (Time.realtimeSinceStartup - heldSince[k] > 1.5f && heldMarked.Add(k))
                    {
                        L("held " + k + " 1.5 s");
                        new GameObject("Held" + k, typeof(RectTransform)).transform.SetParent(root, false);
                    }
                }
                yield return endOfFrame;
                atEnd = Input.inputString;
                if (atEnd != s) changedAtEnd++;
                yield return null;
            }
            L("Field text '" + Esc(field.text) + "' TmpField text '" + Esc(tmp.text) + "'");
            L("frames typed " + typedFrames + " empty>0 " + (emptyFrames > 0) + " changed within a frame " + changedInFrame + " changed by its end " + changedAtEnd + " same string object on consecutive typed frames " + sameObject);
            L("after " + Try(() => Esc(Input.inputString)));
            Destroy(cgo);
        }
    }
}
