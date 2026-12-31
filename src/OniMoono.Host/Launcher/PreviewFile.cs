#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace OniMoono.Host.Launcher
{
    /// A Workshop mod's preview picture and its kept copy (oni-moono/previews/ID.img).
    internal static class PreviewFile
    {
        /// The most a preview may be.
        public const int MaxBytes = 8_000_000;

        /// The picture: the kept copy when it is newer than the mod's last update (`updated`;
        /// null: not known), else fetched and kept. Null when there is none. A copy that isn't a
        /// picture (cut short by a full disk or a closed launcher) is fetched again, an answer
        /// that isn't one is not kept, and a picture that can't be kept still shows.
        public static async Task<T?> Load<T>(string cache, DateTime? updated, Func<Task<byte[]>>? fetch, Func<byte[], T?> decode) where T : class
        {
            if (updated is { } at && File.Exists(cache) && File.GetLastWriteTimeUtc(cache) > at)
            {
                try { if (decode(await File.ReadAllBytesAsync(cache)) is { } kept) return kept; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            if (fetch == null) return null;
            var bytes = await fetch();
            if (bytes.Length > MaxBytes || decode(bytes) is not { } picture) return null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                await File.WriteAllBytesAsync(cache + ".tmp", bytes);
                File.Move(cache + ".tmp", cache, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return picture;
        }
    }
}
