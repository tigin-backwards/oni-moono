using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace E2eDriver
{
    /// map.capture {world, cell | long + max_cell?, path, screen?, reveal?}: one world of the
    /// colony as a PNG, the whole world and nothing else, `cell` pixels a cell (or the cell size
    /// nearest to `long` pixels on its longer side, at most `max_cell`, default 54, that the
    /// superSizes can give), as the game draws it (the asteroid maps of scripts/seed-maps.py).
    ///
    /// - Reveal (once, unless reveal: false): what worldgen placed (WorldGenSpawner.SpawnEverything,
    ///   as the debug mode's toggle does), no fog of war (PropertyTextures.FogOfWarScale 1, the
    ///   debug mode's), and the game's screenshot mode (DebugHandler.ToggleScreenshotMode: no UI,
    ///   a free camera), its own "Screenshot Mode" label hidden too.
    /// - The world becomes the active one (ClusterManager.SetActiveWorld).
    /// - The window takes the world's shape: WxH pixels with W·s = width·cell and H·s =
    ///   height·cell for the smallest superSize s (at most 16) that fits `screen` (default
    ///   1280x720, the display's size).
    /// - The camera frames the world exactly (its orthographic size half the world's height,
    ///   centred on it), then ScreenCapture.CaptureScreenshot(path, s) renders it s times larger.
    ///
    /// Answers once the file is complete: {path, w, h, super, cell, screen: [W, H], world: {id, name,
    /// offset, size}}, also written beside the PNG as PATH.json. A pass over the request's frames, so its timeout must allow the capture.
    static class MapCapture
    {
        static bool revealed;

        public static void Run(Request request)
        {
            var a = request.Args;
            if (Grid.WidthInCells <= 0 || Game.Instance == null || ClusterManager.Instance == null) throw new DriverError("no world is loaded");
            int id = (int?)a["world"] ?? ClusterManager.Instance.activeWorldId;
            var world = ClusterManager.Instance.GetWorld(id) ?? throw new DriverError($"no world {id}");
            var path = (string)a["path"] ?? throw new DriverError("map.capture needs path");
            int maxW = 1280, maxH = 720;
            if (a["screen"] is JArray screen && screen.Count == 2) { maxW = (int)screen[0]; maxH = (int)screen[1]; }

            var size = world.WorldSize;
            var offset = world.WorldOffset;
            // `cell` exactly, or the cell size nearest to `long` pixels on the world's longer side
            // (at most `max_cell`) that some superSize can give.
            int target = (int?)a["cell"] ?? Math.Min((int?)a["max_cell"] ?? 54, Math.Max(1, ((int?)a["long"] ?? throw new DriverError("map.capture needs cell or long")) / Math.Max(size.x, size.y)));
            int cell = 0, s = 0;
            for (int step = 0; step < (a["cell"] != null ? 1 : 2 * target) && s == 0; step++)
            {
                cell = target + (step % 2 == 0 ? -(step / 2) : (step + 1) / 2);
                if (cell < 1) continue;
                for (int k = 1; k <= 16 && s == 0; k++)
                    if (size.x * cell % k == 0 && size.y * cell % k == 0 && size.x * cell / k <= maxW && size.y * cell / k <= maxH) s = k;
            }
            if (s == 0) throw new DriverError($"no superSize up to 16 gives {size.x}x{size.y} cells at {target} pixels a cell from a window within {maxW}x{maxH}");
            int wPx = size.x * cell, hPx = size.y * cell;
            int W = wPx / s, H = hPx / s;

            if (!revealed && ((bool?)a["reveal"] ?? true))
            {
                SaveGame.Instance.worldGenSpawner.SpawnEverything();
                PropertyTextures.FogOfWarScale = 1f;
                if (!DebugHandler.ScreenshotMode) DebugHandler.ToggleScreenshotMode();
                var label = GameScreenManager.Instance != null ? GameScreenManager.Instance.screenshotModeCanvas : null;
                if (label != null && label.GetComponent<CanvasGroup>() is CanvasGroup group) group.alpha = 0f;
                revealed = true;
            }
            PropertyTextures.FogOfWarScale = 1f;
            ClusterManager.Instance.SetActiveWorld(id);
            Screen.SetResolution(W, H, FullScreenMode.Windowed);
            if (File.Exists(path)) File.Delete(path);

            var center = new Vector3(offset.x + size.x / 2f, offset.y + size.y / 2f, -100f);
            float ortho = size.y / 2f;
            int phase = 0, since = 0;
            long written = -1;
            request.Pending = r =>
            {
                int frames = Time.frameCount - r.StartFrame;
                switch (phase)
                {
                    case 0: // the window's new size, then the camera
                        if (Screen.width != W || Screen.height != H)
                        {
                            if (frames > 600) throw new DriverError($"map.capture: the window stayed {Screen.width}x{Screen.height}, not {W}x{H}");
                            return false;
                        }
                        Frame(center, ortho);
                        phase = 1;
                        since = Time.frameCount;
                        return false;
                    case 1: // a few frames for the property textures and the world's chunks
                        Frame(center, ortho);
                        if (Time.frameCount - since < 10) return false;
                        var cam = Camera.main;
                        if (Mathf.Abs(cam.orthographicSize - ortho) > 0.001f || Mathf.Abs(cam.transform.position.x - center.x) > 0.001f || Mathf.Abs(cam.transform.position.y - center.y) > 0.001f)
                            throw new DriverError($"map.capture: the camera is at {cam.transform.position} ortho {cam.orthographicSize}, not {center} ortho {ortho}");
                        ScreenCapture.CaptureScreenshot(path, s);
                        phase = 2;
                        since = Time.frameCount;
                        return false;
                    default: // the file, once its size holds
                        if (!File.Exists(path))
                        {
                            if (Time.frameCount - since > 600) throw new DriverError("map.capture wrote no file");
                            return false;
                        }
                        long now = new FileInfo(path).Length;
                        if (now == 0 || now != written) { written = now; return false; }
                        r.State = new JObject
                        {
                            ["path"] = path,
                            ["w"] = wPx,
                            ["h"] = hPx,
                            ["super"] = s,
                            ["cell"] = cell,
                            ["screen"] = new JArray(W, H),
                            ["world"] = new JObject
                            {
                                ["id"] = id,
                                ["name"] = world.GetProperName(),
                                ["file"] = world.worldName,
                                ["offset"] = new JArray(offset.x, offset.y),
                                ["size"] = new JArray(size.x, size.y),
                            },
                        };
                        File.WriteAllText(path + ".json", ((JObject)r.State).ToString());
                        return true;
                }
            };
        }

        static readonly PropertyInfo OrthographicSize = typeof(CameraController).GetProperty("OrthographicSize", Values.All);
        static readonly FieldInfo TargetOrthographicSize = typeof(CameraController).GetField("targetOrthographicSize", Values.All);

        /// The camera on the world: its position and orthographic size, set outright (the
        /// controller eases its zoom towards the target over frames).
        static void Frame(Vector3 center, float ortho)
        {
            var controller = CameraController.Instance ?? throw new DriverError("no CameraController");
            controller.SetMaxOrthographicSize(Mathf.Max(ortho * 2f, 50f));
            controller.SnapTo(center, ortho);
            TargetOrthographicSize?.SetValue(controller, ortho);
            if (OrthographicSize != null && OrthographicSize.CanWrite) OrthographicSize.SetValue(controller, ortho);
            else foreach (var cam in Camera.allCameras) if (cam.orthographic) cam.orthographicSize = ortho;
            controller.transform.position = center;
        }
    }
}
