using OniMoono.Desktop.Gl;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// The background uploads' device side on Metal (GlBackgroundUploads, IBackgroundUploader): on
    /// the device thread while it has no frame to execute, each texture is made and its texels
    /// blitted in, in order with the rest of the queue's work. As OpenGL's fence and Direct3D 11's
    /// event query, the command buffer is committed after each 32 MiB, and no more is uploaded
    /// until the GPU has run it: the staging buffers it holds go with it.
    internal sealed unsafe partial class MetalDevice : IBackgroundUploader
    {
        const long InFlightBytes = 32L << 20;
        long sinceCommit;
        nint uploadsDone;

        public bool CaughtUp()
        {
            if (uploadsDone == 0 || lost != null) return true;
            var status = (nint)SendU(uploadsDone, S.status);
            if (status < Mtl.StatusCompleted) return false;
            ObjC.Release(ref uploadsDone);
            return true;
        }

        public void Upload(DeviceTexture g, TexelUpload u, GlTextures.SamplerSettings sampler, long bytes)
        {
            if (lost != null) return;
            try
            {
                Upload(g, u);
                ApplySampler(g, sampler);
            }
            catch (System.Exception e)
            {
                CommandFailed(e);
            }
            finally
            {
                sinceCommit += bytes;
                if (sinceCommit >= InFlightBytes && uploadsDone == 0)
                {
                    sinceCommit = 0;
                    // The target's waiting clear stays waiting: committing ends no pass it needs.
                    uploadsDone = Retain(commandBuffer);
                    Commit(wait: false);
                }
            }
        }
    }
}
