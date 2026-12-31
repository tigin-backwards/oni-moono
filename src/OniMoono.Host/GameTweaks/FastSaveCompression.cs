using System.IO;
using System.IO.Compression;
using HarmonyLib;
using OniMoono.Tweaks;

namespace OniMoono.Host.GameTweaks
{
    /// Game tweak `fast-save-compression`: the game compresses and
    /// decompresses saves with Ionic.Zlib, a managed deflate; this uses .NET's zlib instead. Both
    /// write the zlib format (RFC 1950), so saves stay readable by the original game and the
    /// original's saves by this one (checked both ways on a 690 MB colony). On that colony saving
    /// compresses in 1.3–1.5 s instead of 5.0–5.5 s and loading decompresses in 1.1–1.5 s instead
    /// of 2.5–3.7 s; the file is about 14% larger.
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void SaveLoader::CompressContents(System.IO.BinaryWriter,System.Byte[],System.Int32)", "7027ce9ea9fd4d7b linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "772347a4c67b2ad9 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612", Conditional = true)]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Byte[] SaveLoader::DecompressContents(System.Byte[])", "7f27a2ec6323e63c linux-744825 win-744825 linux-763796 win-763796 linux-764025 win-764025 linux-764961 win-764961 linux-766087 win-766087 linux-766861 win-766861", "37900e5ea424bf3e linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761211 win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    internal static class FastSaveCompression
    {
        public const string Name = GameTweakNames.FastSaveCompression;

        /// `compress`: false when background-save does the compressing (with this zlib).
        public static void Install(Harmony harmony, bool compress)
        {
            // Mods' prefixes run first (Better Save takes the body itself; one that reads its own
            // format would otherwise be passed by).
            if (compress) harmony.Patch(AccessTools.Method("SaveLoader:CompressContents"), prefix: new HarmonyMethod(typeof(FastSaveCompression), nameof(Compress)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method("SaveLoader:DecompressContents"), prefix: new HarmonyMethod(typeof(FastSaveCompression), nameof(Decompress)) { priority = Priority.Last });
        }

        /// SaveLoader.CompressContents(BinaryWriter, byte[], int): the compressed body follows the
        /// header already written, and the file is closed when the stream is, as before. A writer
        /// that is not the game's file (Better Save's, into memory) is left to the game.
        static bool Compress(BinaryWriter fileWriter, byte[] uncompressed, int length)
        {
            if (fileWriter.BaseStream is not FileStream) return true;
            using var zlib = new ZLibStream(fileWriter.BaseStream, CompressionLevel.Fastest);
            zlib.Write(uncompressed, 0, length);
            return false;
        }

        /// SaveLoader.DecompressContents(byte[]): the save's body.
        static bool Decompress(byte[] compressed, ref byte[] __result)
        {
            var input = new MemoryStream(compressed, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            var output = new MemoryStream((int)System.Math.Min((long)compressed.Length * 4, System.Array.MaxLength));
            // The loading screen's bar reads how far through the compressed bytes it is.
            OniMoono.Engine.LoadProgress.Decompressing = input;
            try
            {
                zlib.CopyTo(output);
            }
            finally
            {
                if (OniMoono.Engine.LoadProgress.Decompressing == input) OniMoono.Engine.LoadProgress.Decompressing = null;
            }
            __result = output.ToArray();
            return false;
        }
    }
}
