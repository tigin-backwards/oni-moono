// Culling of mirrored objects (lines "PROBE ... NS ..."), at the main menu (10 s in). Found with
// the dig order marker: EasingAnimations scales the placer's "Mask" (a MeshRenderer with
// placerMatMask, Klei/Unlit Transparent, Cull Back) by Vector3.one * s, and s dips below 0 while
// the marker appears; the original draws nothing then.
//
// A camera (orthographic, size 2, at (1000, 0, -10)) renders layer 30 into a 16 x 16 render
// texture cleared to black, read back: "drawn" when a texel's red is above 0.5, else "none".
// The mesh is a unit quad in the z = 0 plane with one winding, clockwise as the camera sees it
// (Unity's front face). Each case draws it once, with a material on
//   back: Klei/Unlit Transparent (Cull Back), white texture;
//   off:  Sprites/Default (Cull Off);
//   placer: the dig placer's own material and mesh (Assets.instance), when the menu has them;
// by one of the paths
//   renderer: a MeshRenderer on an object with the case's local scale and rotation;
//   parent: the same scale on a parent, the child at its own (child-*) scale;
//   drawmesh: Graphics.DrawMesh with Matrix4x4.TRS of the same;
//   now: Graphics.DrawMeshNow with that matrix, from Camera.onPostRender;
//   sprite: a SpriteRenderer (Sprites/Default, and with the back material) with the scale;
// for scales with 0 to 3 negative axes (z alone mirrors nothing on screen: the quad is flat in
// z) and a uniform -0.6 (the marker's dip; smaller ones cover no texel), unturned and turned 180
// degrees about y (the placer's Mask is), which shows the back face with no mirroring.
// Measured (U60 766861, Linux, GLCore): a MeshRenderer whose transform's determinant is negative
// (one or three negative axes, through its parents; z alone too) has its winding turned over;
// a SpriteRenderer, Graphics.DrawMesh and DrawMeshNow keep the winding whatever the scale.
// With PROBE_SCENARIO=negscale only this probe runs; it ends with a NegativeScaleProbeDone canvas.
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SemanticsProbe
{
    public class NegativeScale : MonoBehaviour
    {
        const int Layer = 30;
        static readonly Vector3 At = new Vector3(1000f, 0f, 0f);

        bool started;
        float sceneStart = -1f;
        Camera cam;
        RenderTexture rt;
        Texture2D read;
        System.Action nowDraw;

        static void L(string s) => Rec.Log("NS " + s);
        static string V(Vector3 v) => "(" + v.x.ToString("R", CultureInfo.InvariantCulture) + "," + v.y.ToString("R", CultureInfo.InvariantCulture) + "," + v.z.ToString("R", CultureInfo.InvariantCulture) + ")";

        void Update()
        {
            if (started || SceneManager.GetActiveScene().name != "frontend") return;
            if (sceneStart < 0f) sceneStart = Time.realtimeSinceStartup;
            if (Time.realtimeSinceStartup - sceneStart < 10f) return;
            started = true;
            StartCoroutine(Run());
        }

        static Mesh Quad()
        {
            var m = new Mesh();
            m.SetVertices(new List<Vector3> { new Vector3(-0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f), new Vector3(0.5f, -0.5f, 0f) });
            m.SetUVs(0, new List<Vector2> { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) });
            m.SetColors(new List<Color> { Color.white, Color.white, Color.white, Color.white });
            m.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
            m.RecalculateBounds();
            return m;
        }

        /// "drawn" when any texel is lit (red above 0.5), else "none".
        string Lit()
        {
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            read.ReadPixels(new Rect(0, 0, 16, 16), 0, 0);
            read.Apply();
            RenderTexture.active = prev;
            int lit = 0;
            foreach (var c in read.GetPixels()) if (c.r > 0.5f) lit++;
            return lit > 0 ? "drawn" : "none";
        }

        void OnPostRenderAny(Camera c)
        {
            if (c == cam && nowDraw != null) nowDraw();
        }

        IEnumerator Run()
        {
            L("=== start");
            var camGo = new GameObject("NsCamera");
            cam = camGo.AddComponent<Camera>();
            cam.enabled = false;
            cam.orthographic = true;
            cam.orthographicSize = 2f;
            cam.transform.position = At + new Vector3(0f, 0f, -10f);
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100f;
            cam.cullingMask = 1 << Layer;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            rt = new RenderTexture(16, 16, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            cam.targetTexture = rt;
            read = new Texture2D(16, 16, TextureFormat.RGBA32, false);
            Camera.onPostRender += OnPostRenderAny;
            L("layer " + Layer + " name='" + LayerMask.LayerToName(Layer) + "'");

            var quad = Quad();
            var materials = new List<(string, Material, Mesh)>();
            var backShader = Shader.Find("Klei/Unlit Transparent");
            if (backShader != null)
            {
                var back = new Material(backShader) { mainTexture = Texture2D.whiteTexture };
                if (back.HasProperty("_Color")) back.SetColor("_Color", Color.white);
                materials.Add(("back", back, quad));
            }
            else L("no Klei/Unlit Transparent");
            var offShader = Shader.Find("Sprites/Default");
            if (offShader != null) materials.Add(("off", new Material(offShader) { mainTexture = Texture2D.whiteTexture }, quad));
            var assets = Assets.instance;
            if (assets != null && assets.digPlacerAssets != null && assets.digPlacerAssets.materials != null && assets.digPlacerAssets.materials.Length > 0
                && assets.commonPlacerAssets != null && assets.commonPlacerAssets.mesh != null)
            {
                var placer = new Material(assets.digPlacerAssets.materials[0]);
                L("placer material '" + assets.digPlacerAssets.materials[0].name + "' shader '" + placer.shader.name + "' mesh '" + assets.commonPlacerAssets.mesh.name + "'");
                materials.Add(("placer", placer, assets.commonPlacerAssets.mesh));
            }
            else L("no placer assets at the menu");

            var scales = new[]
            {
                new Vector3(1f, 1f, 1f), new Vector3(-1f, 1f, 1f), new Vector3(1f, -1f, 1f), new Vector3(1f, 1f, -1f),
                new Vector3(-1f, -1f, 1f), new Vector3(-1f, 1f, -1f), new Vector3(1f, -1f, -1f), new Vector3(-1f, -1f, -1f),
                new Vector3(-0.6f, -0.6f, -0.6f),
            };
            var rotations = new[] { ("r0", Quaternion.identity), ("ry180", Quaternion.Euler(0f, 180f, 0f)) };

            foreach (var (mname, mat, mesh) in materials)
                foreach (var (rname, rot) in rotations)
                    foreach (var s in scales)
                    {
                        string tag = mname + " " + rname + " scale=" + V(s);
                        // renderer
                        var go = new GameObject("NsQuad") { layer = Layer };
                        go.transform.position = At;
                        go.transform.rotation = rot;
                        go.transform.localScale = s;
                        go.AddComponent<MeshFilter>().sharedMesh = mesh;
                        go.AddComponent<MeshRenderer>().sharedMaterial = mat;
                        cam.Render();
                        L(tag + " renderer " + Lit());
                        DestroyImmediate(go);

                        // now
                        var matrix = Matrix4x4.TRS(At, rot, s);
                        nowDraw = () =>
                        {
                            mat.SetPass(0);
                            Graphics.DrawMeshNow(mesh, matrix);
                        };
                        cam.Render();
                        nowDraw = null;
                        L(tag + " now " + Lit());

                        // drawmesh (last: a DrawMesh draws in every render of the frame)
                        Graphics.DrawMesh(mesh, Matrix4x4.TRS(At, rot, s), mat, Layer, cam);
                        cam.Render();
                        L(tag + " drawmesh " + Lit());
                        yield return null;
                    }

            // Scales on a parent and its child: the product's sign decides, or each node's?
            if (materials.Count > 0 && materials[0].Item1 == "back")
            {
                var mat = materials[0].Item2;
                var pairs = new[]
                {
                    (new Vector3(-1f, 1f, 1f), new Vector3(1f, 1f, 1f)),
                    (new Vector3(-1f, 1f, 1f), new Vector3(-1f, 1f, 1f)),
                    (new Vector3(-1f, 1f, 1f), new Vector3(1f, -1f, 1f)),
                    (new Vector3(1f, 1f, 1f), new Vector3(-1f, -1f, -1f)),
                    (new Vector3(-1f, -1f, -1f), new Vector3(-1f, -1f, -1f)),
                };
                foreach (var (ps, cs) in pairs)
                {
                    var parent = new GameObject("NsParent") { layer = Layer };
                    parent.transform.position = At;
                    parent.transform.localScale = ps;
                    var child = new GameObject("NsChild") { layer = Layer };
                    child.transform.SetParent(parent.transform, false);
                    child.transform.localScale = cs;
                    child.AddComponent<MeshFilter>().sharedMesh = quad;
                    child.AddComponent<MeshRenderer>().sharedMaterial = mat;
                    cam.Render();
                    L("back parent=" + V(ps) + " child=" + V(cs) + " " + Lit());
                    DestroyImmediate(parent);
                    yield return null;
                }
            }

            // SpriteRenderer (Sprites/Default, Cull Off).
            var sprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0f, 0f, 4f, 4f), new Vector2(0.5f, 0.5f), 4f);
            foreach (var s in scales)
            {
                var go = new GameObject("NsSprite") { layer = Layer };
                go.transform.position = At;
                go.transform.localScale = s;
                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = sprite;
                cam.Render();
                L("sprite scale=" + V(s) + " " + Lit());
                if (materials.Count > 0 && materials[0].Item1 == "back")
                {
                    sr.sharedMaterial = materials[0].Item2;
                    cam.Render();
                    L("sprite-back scale=" + V(s) + " " + Lit());
                }
                DestroyImmediate(go);
                yield return null;
            }

            Camera.onPostRender -= OnPostRenderAny;
            cam.targetTexture = null;
            Destroy(camGo);
            rt.Release();
            var done = new GameObject("NegativeScaleProbeDone", typeof(RectTransform));
            DontDestroyOnLoad(done);
            done.AddComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            L("=== done");
        }
    }
}
