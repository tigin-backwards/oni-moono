using OniMoono.Desktop.Gl;

namespace OniMoono.Desktop.D3d11
{
    /// The background uploads' device side on Direct3D 11 (GlBackgroundUploads,
    /// IBackgroundUploader): on the device thread while it has no frame to execute and the
    /// presenter no picture due, each texture is made with its texels as initial data (or written
    /// into its storage), in order with the rest of the immediate context's work. As OpenGL's, an
    /// event query after each 32 MiB keeps the GPU at most that far behind them.
    internal sealed unsafe partial class D3d11Device : IBackgroundUploader
    {
        const long InFlightBytes = 32L << 20;
        long sinceQuery;
        ID3D11Query* uploadsQuery;
        bool queryIssued;

        /// Loaded textures go up in the background (main thread, as they load).
        public override bool UploadInBackground(OniMoono.Engine.Rendering.TextureNative texture) => GlBackgroundUploads.Queue(texture);

        public bool CaughtUp()
        {
            if (!queryIssued || lost != null) return true;
            int hr = Ctx->lpVtbl->GetData(Ctx, (ID3D11Asynchronous*)uploadsQuery, null, 0, D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH);
            // S_FALSE (1): not yet. A failure (a removed device) stops waiting for it.
            if (hr == 1) return false;
            queryIssued = false;
            return true;
        }

        public void Upload(DeviceTexture g, TexelUpload u, GlTextures.SamplerSettings sampler, long bytes)
        {
            if (lost != null) return;
            long t = D3d11Timings.Start();
            try
            {
                Upload(g, u);
                ApplySampler(g, sampler);
            }
            catch (System.Exception e)
            {
                // As a recorded command's failure (a lost device stops it).
                CommandFailed(e);
            }
            finally
            {
                D3d11Timings.Add(ref D3d11Timings.TextureUploads, t);
                sinceQuery += bytes;
                if (sinceQuery >= InFlightBytes)
                {
                    sinceQuery = 0;
                    if (uploadsQuery == null)
                    {
                        var desc = new D3D11_QUERY_DESC { Query = D3D11_QUERY.D3D11_QUERY_EVENT };
                        ID3D11Query* q;
                        if (Dev->lpVtbl->CreateQuery(Dev, &desc, &q) >= 0) uploadsQuery = q;
                    }
                    if (uploadsQuery != null)
                    {
                        Ctx->lpVtbl->End(Ctx, (ID3D11Asynchronous*)uploadsQuery);
                        Ctx->lpVtbl->Flush(Ctx);
                        queryIssued = true;
                    }
                }
            }
        }

        /// The event query (ReleaseShared, the device thread stopped).
        void ReleaseBackground()
        {
            Com.Release(ref uploadsQuery);
            queryIssued = false;
        }
    }
}
