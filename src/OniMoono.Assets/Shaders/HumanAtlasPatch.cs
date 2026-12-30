using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static OniMoono.Assets.Shaders.DxbcTokenFormat;

namespace OniMoono.Assets.Shaders
{
    /// `Klei/BatchedAnimationHuman`'s shipped fragment programs edited in place to read three more
    /// atlases (fix-duplicant-atlases; docs/tweaks/fix-duplicant-atlases.md). Each program reads
    /// `atlas0` to `atlas12` in a chain of branches on the symbol's atlas index (`z < 1.5`, …,
    /// `z < 12.5`) whose last else draws red. The edit adds `atlas13` to `atlas15` as textures
    /// after the program's last and three branches before the red one; they sample with
    /// `atlas12`'s sampler, so the program declares no new sampler (Direct3D 11 and Metal allow
    /// 16 a stage, and the programs have 16). The game's atlases share one sampler state.
    ///
    /// Each edit matches the shape the game's program has (U60) and gives null for any other: a
    /// program of another shape is kept as shipped. Vulkan's SPIR-V edit needs SPIRV-Tools and
    /// lives with the Vulkan device (OniMoono.Desktop.Vulkan.HumanAtlasSpirv).
    [RunsRarely("once for each of the Duplicants' programs")]
    public static class HumanAtlasPatch
    {
        /// The atlases the edited programs read, and the names of the three added.
        public const int Count = 16;
        public const int First = 13;
        public static string AtlasName(int atlas) => "atlas" + atlas.ToString(CultureInfo.InvariantCulture);

        /// The atlas the game's programs read last, whose sampler the added ones take.
        public const string LastAtlas = "atlas12";

        /// A Direct3D 11 pixel program edited: its program entry (DXBC with the three resources and
        /// branches, a new checksum, the prefix's SRV count raised) and the textures it adds, at
        /// t-registers after its last and `atlas12`'s sampler; null for a program of another
        /// shape. `bindings` are the program's own (D3d11Bindings.From its parameters).
        public static (D3d11Program Program, D3d11TextureBinding[] Added)? Dxbc(D3d11Program entry, D3d11Bindings bindings)
        {
            var last = Array.Find(bindings.Textures, t => t.Name == LastAtlas);
            if (last.Name == null || last.Sampler < 0 || Array.Exists(bindings.Textures, t => t.Name == AtlasName(First))) return null;
            var container = entry.Dxbc;
            DxbcChunk code = default;
            foreach (var c in container.Chunks)
                if (c.Tag == DxbcContainer.SHDR || c.Tag == DxbcContainer.SHEX) code = c;
            var bytes = container.Bytes;
            var tokens = new uint[code.Size / 4];
            for (int i = 0; i < tokens.Length; i++) tokens[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(code.Offset + 4 * i));
            int nextSlot = 0;
            foreach (var r in container.Shader.Resources) nextSlot = Math.Max(nextSlot, r.Slot + 1);
            var edited = DxbcTokens(tokens, last.Slot, last.Sampler, nextSlot);
            if (edited == null) return null;
            var dxbc = DxbcWithCode(bytes, code, edited);
            var program = entry.WithDxbc(dxbc, Count - First);
            var added = new D3d11TextureBinding[Count - First];
            for (int i = 0; i < added.Length; i++) added[i] = new D3d11TextureBinding(AtlasName(First + i), nextSlot + i, last.Sampler, last.Dimension, false);
            return (program, added);
        }

        /// The edited token stream (version and length tokens first), or null when the program is
        /// not of the game's shape: the declarations, then the instructions, each stepped by its
        /// length as DxbcShader steps them. The shape, around `atlas12`'s read:
        ///   lt rX.c, SRC, l(12.5)
        ///   if_nz rX.c
        ///     sample rD, COORD, t(atlas12), s(atlas12's)
        ///   else
        ///     mov rD, l(1, 0, 0, 1)
        ///   endif
        /// becomes, the mov's place taking three more levels of the same branch:
        ///   else
        ///     lt rX.c, SRC, l(13.5)
        ///     if_nz rX.c
        ///       sample rD, COORD, tN, s(atlas12's)
        ///     else
        ///       … (14.5, tN+1; 15.5, tN+2)
        ///       mov rD, l(1, 0, 0, 1)
        ///     endif endif endif
        ///   endif
        /// with `dcl_resource_texture2d tN…tN+2` (atlas12's declaration, other slots) after the last
        /// dcl_resource.
        internal static uint[]? DxbcTokens(uint[] tokens, int lastSlot, int lastSampler, int nextSlot)
        {
            if (tokens.Length < 2 || tokens[1] > tokens.Length) return null;
            int length = (int)tokens[1];
            var starts = new List<int>();
            for (int pos = 2; pos < length;)
            {
                starts.Add(pos);
                uint token = tokens[pos];
                int size = (int)(token & D3D10_SB_OPCODE_TYPE_MASK) == D3D10_SB_OPCODE_CUSTOMDATA
                    ? (int)tokens[pos + 1]
                    : (int)((token & D3D10_SB_TOKENIZED_INSTRUCTION_LENGTH_MASK) >> D3D10_SB_TOKENIZED_INSTRUCTION_LENGTH_SHIFT);
                if (size <= 0 || pos + size > length) return null;
                pos += size;
            }
            int Op(int i) => (int)(tokens[starts[i]] & D3D10_SB_OPCODE_TYPE_MASK);
            int Len(int i) => (i + 1 < starts.Count ? starts[i + 1] : length) - starts[i];
            bool Plain(int i) => (tokens[starts[i]] & D3D10_SB_OPCODE_EXTENDED_MASK) == 0;
            const int Lt = 49, If = 31, Else = 18, EndIf = 21, Mov = 54, Sample = 69;
            uint Imm(float f) => BitConverter.SingleToUInt32Bits(f);
            int found = -1, lastResource = -1, atlasResource = -1;
            for (int i = 0; i < starts.Count; i++)
            {
                if (Op(i) == D3D10_SB_OPCODE_DCL_RESOURCE)
                {
                    lastResource = i;
                    if (Len(i) == 4 && tokens[starts[i] + 2] == (uint)lastSlot) atlasResource = i;
                }
                if (i + 5 >= starts.Count) continue;
                int lt = starts[i], iff = starts[i + 1], sample = starts[i + 2], mov = starts[i + 4];
                // lt dst, src, l(12.5): 7 tokens, the immediate last; if_nz on lt's register.
                if (Op(i) != Lt || Len(i) != 7 || !Plain(i) || tokens[lt + 5] != 0x00004001 || tokens[lt + 6] != Imm(12.5f)) continue;
                if (Op(i + 1) != If || Len(i + 1) != 3 || tokens[iff + 2] != tokens[lt + 2]) continue;
                // sample dst, coord, t, s: 9 tokens, a resource and a sampler operand of one index.
                if (Op(i + 2) != Sample || Len(i + 2) != 9 || !Plain(i + 2)) continue;
                if (OperandType(tokens[sample + 5]) != D3D10_SB_OPERAND_TYPE_RESOURCE || tokens[sample + 6] != (uint)lastSlot) continue;
                if (OperandType(tokens[sample + 7]) != D3D10_SB_OPERAND_TYPE_SAMPLER || tokens[sample + 8] != (uint)lastSampler) continue;
                if (Op(i + 3) != Else || Len(i + 3) != 1) continue;
                // mov dst, l(1, 0, 0, 1) into the sample's register; then endif.
                if (Op(i + 4) != Mov || Len(i + 4) != 8 || tokens[mov + 1] != tokens[sample + 1] || tokens[mov + 2] != tokens[sample + 2]) continue;
                if (tokens[mov + 3] != 0x00004002 || tokens[mov + 4] != Imm(1) || tokens[mov + 5] != 0 || tokens[mov + 6] != 0 || tokens[mov + 7] != Imm(1)) continue;
                if (Op(i + 5) != EndIf) continue;
                if (found >= 0) return null; // two such chains: not the game's shape
                found = i;
            }
            if (found < 0 || atlasResource < 0 || lastResource < 0) return null;
            var output = new List<uint>(tokens.Length + 40);
            for (int i = 0; i < starts.Count; i++)
            {
                int at = starts[i];
                if (i == found + 4)
                {
                    // The red mov's place: three levels, the mov in the last else.
                    for (int k = 0; k < Count - First; k++)
                    {
                        int lt = starts[found];
                        for (int t = 0; t < 7; t++) output.Add(t == 6 ? Imm(First + k + 0.5f) : tokens[lt + t]);
                        for (int t = 0; t < 3; t++) output.Add(tokens[starts[found + 1] + t]);
                        int sample = starts[found + 2];
                        for (int t = 0; t < 9; t++) output.Add(t == 6 ? (uint)(nextSlot + k) : tokens[sample + t]);
                        output.Add(tokens[starts[found + 3]]);
                    }
                    for (int t = 0; t < Len(i); t++) output.Add(tokens[at + t]);
                    for (int k = 0; k < Count - First; k++) output.Add(tokens[starts[found + 5]] & ~D3D10_SB_OPCODE_EXTENDED_MASK);
                    continue;
                }
                for (int t = 0; t < Len(i); t++) output.Add(tokens[at + t]);
                if (i == lastResource)
                    for (int k = 0; k < Count - First; k++)
                    {
                        int d = starts[atlasResource];
                        output.Add(tokens[d]);
                        output.Add(tokens[d + 1]);
                        output.Add((uint)(nextSlot + k));
                        output.Add(tokens[d + 3]);
                    }
            }
            var result = new uint[2 + output.Count + (tokens.Length - length)];
            result[0] = tokens[0];
            result[1] = (uint)(2 + output.Count);
            output.CopyTo(result, 2);
            // Anything the chunk holds after the program (none in the game's) is kept.
            Array.Copy(tokens, length, result, 2 + output.Count, tokens.Length - length);
            return result;
        }

        static int OperandType(uint token) => (int)((token & D3D10_SB_OPERAND_TYPE_MASK) >> D3D10_SB_OPERAND_TYPE_SHIFT);

        /// The container with its code chunk's tokens replaced: the chunks after it moved, the
        /// offsets and total size rewritten and the checksum computed again (DxbcChecksum).
        internal static byte[] DxbcWithCode(byte[] container, DxbcChunk code, uint[] tokens)
        {
            int oldSize = code.Size, newSize = tokens.Length * 4, delta = newSize - oldSize;
            var result = new byte[container.Length + delta];
            int codeStart = code.Offset; // after the chunk's tag and size
            container.AsSpan(0, codeStart).CopyTo(result);
            for (int i = 0; i < tokens.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(codeStart + 4 * i), tokens[i]);
            container.AsSpan(codeStart + oldSize).CopyTo(result.AsSpan(codeStart + newSize));
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(codeStart - 4), (uint)newSize);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(24), (uint)result.Length);
            int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(28));
            for (int i = 0; i < count; i++)
            {
                int at = DxbcContainer.HeaderBytes + 4 * i;
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(at));
                if (offset > (uint)codeStart) BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at), (uint)(offset + delta));
            }
            DxbcChecksum.Compute(result, result.AsSpan(4, 16));
            return result;
        }

        /// `texture2d<float, access::sample > atlas12 [[ texture(11) ]] ,` in the fragment
        /// function's arguments.
        static readonly Regex mslDeclared = new(@"^([ \t]*)texture2d<float, access::sample >[ \t]+atlas12[ \t]+\[\[[ \t]*texture\([ \t]*\d+[ \t]*\)[ \t]*\]\][ \t]*,[ \t]*\n",
            RegexOptions.Compiled | RegexOptions.Multiline);

        /// atlas12's read, then the else that draws red.
        static readonly Regex mslRead = new(@"^([ \t]*)(u_xlat\d+) = atlas12\.sample\((\w+), (input\.TEXCOORD\d+)\.xy\);\n([ \t]*)\} else \{\n",
            RegexOptions.Compiled | RegexOptions.Multiline);

        static readonly Regex mslTextureSlot = new(@"\[\[[ \t]*texture\([ \t]*(\d+)[ \t]*\)[ \t]*\]\]", RegexOptions.Compiled);

        /// A Metal fragment program's MSL edited (the three textures after `atlas12`'s argument, at
        /// the texture slots after the program's last, read with `atlas12`'s sampler in branches
        /// before the red one), and the textures it adds; null for a source of another shape.
        /// `textures` are its parameters' textures, whose `atlas12` names its sampler slot.
        public static (string Source, ShaderTextureParameter[] Added)? Msl(string source, IReadOnlyList<ShaderTextureParameter> textures)
        {
            ShaderTextureParameter last = default;
            foreach (var t in textures)
            {
                if (t.Name == AtlasName(First)) return null;
                if (t.Name == LastAtlas) last = t;
            }
            if (last.Name == null || last.SamplerIndex < 0 || source.Contains(AtlasName(First), StringComparison.Ordinal)) return null;
            var declared = mslDeclared.Matches(source);
            var read = mslRead.Matches(source);
            if (declared.Count != 1 || read.Count != 1 || declared[0].Index > read[0].Index) return null;
            int next = 0;
            foreach (Match m in mslTextureSlot.Matches(source)) next = Math.Max(next, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 1);
            var d = declared[0];
            var r = read[0];
            string sampler = r.Groups[3].Value, coordinate = r.Groups[4].Value;
            var declarations = new StringBuilder();
            var branches = new StringBuilder();
            var added = new ShaderTextureParameter[Count - First];
            for (int k = 0; k < added.Length; k++)
            {
                string name = AtlasName(First + k);
                declarations.Append(CultureInfo.InvariantCulture, $"{d.Groups[1].Value}texture2d<float, access::sample > {name} [[ texture({next + k}) ]] ,\n");
                branches.Append(CultureInfo.InvariantCulture, $"{r.Groups[5].Value}}} else if({coordinate}.z<{First + k}.5){{\n{r.Groups[1].Value}{r.Groups[2].Value} = {name}.sample({sampler}, {coordinate}.xy);\n");
                added[k] = new ShaderTextureParameter(name, next + k, last.SamplerIndex, last.Dimension, false);
            }
            int declaredEnd = d.Index + d.Length, readElse = r.Groups[5].Index;
            return (source[..declaredEnd] + declarations + source[declaredEnd..readElse] + branches + source[readElse..], added);
        }
    }
}
