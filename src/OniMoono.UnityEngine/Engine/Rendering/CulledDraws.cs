using UnityEngine;

namespace OniMoono.Engine.Rendering
{
    /// Graphics.DrawMesh with a cull box: for a caller whose mesh has bounds that hold nothing
    /// (KAnimBatchGroup's are infinite: its vertex shader places every quad from textures) but
    /// that knows, from the same data, a box holding everything the draw can put on screen. Each
    /// camera whose view misses the box skips the draw, as it skips a renderer out of view; the
    /// draw is otherwise the same request (its sorting distance still comes from the mesh's
    /// bounds). The game tweak cull-anim-batches (OniMoono.GameTweaks.CullAnimBatches) calls it,
    /// by name (an internal type: the engine's public types are Unity's API alone): that
    /// assembly is built against the game's Unity.
    internal static class CulledDraws
    {
        /// Graphics.DrawMesh(mesh, matrix, material, layer, null, submeshIndex, properties), skipped
        /// by every camera whose view does not meet cullBounds.
        internal static void DrawMesh(Mesh mesh, Matrix4x4 matrix, Material material, int layer, int submeshIndex, MaterialPropertyBlock properties, Bounds cullBounds)
        {
            if (!mesh) throw new System.ArgumentNullException(nameof(mesh));
            Graphics.QueueMesh(mesh, matrix, material, layer, null, submeshIndex, properties, true, cullBounds);
        }
    }
}
