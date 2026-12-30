using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using OniMoono.Assets.Shaders;

namespace OniMoono.Desktop.Vulkan
{
    /// `Klei/BatchedAnimationHuman`'s shipped Vulkan fragment stage edited in place to read
    /// `atlas13` to `atlas15` (fix-duplicant-atlases, HumanAtlases): disassembled with SPIRV-Tools,
    /// edited as text, assembled and validated. Unity's module (U60, read with `ShaderSurvey vulkan`)
    /// keeps each atlas as a separate image and sampler (set 0) and reads them in a chain of
    /// selections on the symbol's atlas index; the last one, `z < 12.5`, reads `atlas12`:
    ///
    ///     %H = OpLabel … %c = OpFOrdLessThan %bool %z %float_12_5
    ///          OpSelectionMerge %M None
    ///          OpBranchConditional %c %T %R
    ///     %T = OpLabel                                  atlas12's read
    ///          %i = OpLoad %img %atlas12   %s = OpLoad %smp %sampler12
    ///          %si = OpSampledImage %sampled %i %s
    ///          %v = OpLoad %v4float %vs_TEXCOORD0   %uv = OpVectorShuffle %v2float %v %v 0 1
    ///          %r = OpImageSampleImplicitLod %v4float %si %uv
    ///          OpStore %out %r      OpBranch %M
    ///     %R = OpLabel                                  the red one: four stores of 1, 0, 0, 1
    ///          … OpBranch %M
    ///
    /// The edit declares three images like atlas12's, at the bindings after the program's last
    /// (`firstBinding`), and turns %R into three more selections of the same form (z &lt; 13.5,
    /// 14.5, 15.5, each read with atlas12's sampler), the red stores in the last else, each
    /// selection with its own merge block. A module of any other shape is not edited (null).
    [RunsRarely("once for each of the Duplicants' programs")]
    internal static class HumanAtlasSpirv
    {
        /// The edited stage and the textures it adds (for the parameter table the device binds
        /// by: atlas12's stage and set, the new bindings, atlas12's sampler), or null.
        public static (byte[] Spirv, ShaderTextureParameter[] Added)? Fragment(byte[] spirv, IReadOnlyList<ShaderTextureParameter> textures, int firstBinding)
        {
            ShaderTextureParameter last = default;
            foreach (var t in textures)
            {
                if (t.Name == HumanAtlasPatch.AtlasName(HumanAtlasPatch.First)) return null;
                if (t.Name == HumanAtlasPatch.LastAtlas) last = t;
            }
            if (last.Name == null || last.SamplerIndex < 0 || spirv.Length < 20 || !SpirvTools.Available) return null;
            uint version = BitConverter.ToUInt32(spirv, 4), generator = BitConverter.ToUInt32(spirv, 8);
            // Vulkan 1.0 takes SPIR-V 1.0; Vulkan 1.1 up to 1.3.
            int env = version <= 0x10000 ? SpirvTools.EnvVulkan10 : version <= 0x10300 ? SpirvTools.EnvVulkan11 : -1;
            if (env < 0) return null;
            int set = (last.Index >> 16) & 0xFF;
            string text = SpirvTools.Disassemble(spirv, env);
            var edited = Edit(text, set, last.Index & 0xFFFF, last.SamplerIndex & 0xFFFF, firstBinding);
            if (edited == null) return null;
            var result = SpirvTools.Assemble(edited, env);
            // The version and generator as shipped (the assembler writes its own).
            BitConverter.TryWriteBytes(result.AsSpan(4), version);
            BitConverter.TryWriteBytes(result.AsSpan(8), generator);
            var error = SpirvTools.Validate(result, env);
            if (error != null) throw new InvalidOperationException("the edited module does not validate: " + error);
            int stages = last.Index & unchecked((int)0xFF000000);
            var added = new ShaderTextureParameter[HumanAtlasPatch.Count - HumanAtlasPatch.First];
            for (int k = 0; k < added.Length; k++)
                added[k] = new ShaderTextureParameter(HumanAtlasPatch.AtlasName(HumanAtlasPatch.First + k), stages | set << 16 | (firstBinding + k), last.SamplerIndex, last.Dimension, false);
            return (result, added);
        }

        const string Id = @"%[\w]+";

        /// The assembly edited (as the class describes), or null when it is not of that shape.
        /// `binding` and `samplerBinding` are atlas12's image and sampler in `set`.
        internal static string Edit(string text, int set, int binding, int samplerBinding, int firstBinding)
        {
            if (text.Contains("%moono_", StringComparison.Ordinal)) return null;
            text = text.Replace("\r\n", "\n");
            var lines = text.Split('\n').Select(l => l.Trim()).ToList();
            // Decorations: each variable's set and binding.
            var sets = new Dictionary<string, int>(StringComparer.Ordinal);
            var bindings = new Dictionary<string, int>(StringComparer.Ordinal);
            var bindingLine = new Dictionary<string, int>(StringComparer.Ordinal);
            var decoration = new Regex($@"^OpDecorate ({Id}) (DescriptorSet|Binding) (\d+)$");
            for (int i = 0; i < lines.Count; i++)
            {
                var m = decoration.Match(lines[i]);
                if (!m.Success) continue;
                int value = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                if (m.Groups[2].Value == "DescriptorSet") sets[m.Groups[1].Value] = value;
                else
                {
                    bindings[m.Groups[1].Value] = value;
                    bindingLine[m.Groups[1].Value] = i;
                }
            }
            string Variable(int b)
            {
                var found = bindings.Where(kv => kv.Value == b && sets.GetValueOrDefault(kv.Key, -1) == set).Select(kv => kv.Key).ToList();
                return found.Count == 1 ? found[0] : null;
            }
            string image = Variable(binding), sampler = Variable(samplerBinding);
            if (image == null || sampler == null) return null;
            if (bindings.Any(kv => sets.GetValueOrDefault(kv.Key, -1) == set && kv.Value >= firstBinding && kv.Value < firstBinding + 3)) return null;
            // atlas12's image: a UniformConstant variable of a sampled 2D float image type.
            int imageLine = lines.FindIndex(l => l.StartsWith(image + " = OpVariable ", StringComparison.Ordinal));
            if (imageLine < 0) return null;
            var variable = Regex.Match(lines[imageLine], $@"^{Regex.Escape(image)} = OpVariable ({Id}) UniformConstant$");
            if (!variable.Success) return null;
            string pointer = variable.Groups[1].Value;
            var pointee = lines.Select(l => Regex.Match(l, $@"^{Regex.Escape(pointer)} = OpTypePointer UniformConstant ({Id})$")).FirstOrDefault(m => m.Success);
            if (pointee == null) return null;
            string imageType = pointee.Groups[1].Value;
            if (!lines.Exists(l => Regex.IsMatch(l, $@"^{Regex.Escape(imageType)} = OpTypeImage {Id} 2D 0 0 0 1 Unknown$"))) return null;

            // Constants by value and their type.
            var constants = new Dictionary<string, (string Type, string Value, int Line)>(StringComparer.Ordinal);
            var constant = new Regex($@"^({Id}) = OpConstant ({Id}) (\S+)$");
            for (int i = 0; i < lines.Count; i++)
            {
                var m = constant.Match(lines[i]);
                if (m.Success) constants[m.Groups[1].Value] = (m.Groups[2].Value, m.Groups[3].Value, i);
            }
            bool Is(string id, string value) => constants.TryGetValue(id, out var c) && c.Value == value;

            // atlas12's read block: exactly one.
            string e = Regex.Escape(image), s = Regex.Escape(sampler);
            var reads = new Regex(
                $@"^({Id}) = OpLabel\n({Id}) = OpLoad ({Id}) {e}\n({Id}) = OpLoad ({Id}) {s}\n({Id}) = OpSampledImage ({Id}) \2 \4\n" +
                $@"({Id}) = OpLoad ({Id}) ({Id})\n({Id}) = OpVectorShuffle ({Id}) \8 \8 0 1\n({Id}) = OpImageSampleImplicitLod ({Id}) \6 \11\n" +
                $@"OpStore ({Id}) \13\nOpBranch ({Id})\n", RegexOptions.Multiline);
            string joined = string.Join("\n", lines) + "\n";
            var readMatches = reads.Matches(joined);
            if (readMatches.Count != 1) return null;
            var read = readMatches[0];
            string readLabel = read.Groups[1].Value, imageLoad = read.Groups[3].Value, samplerType = read.Groups[5].Value, sampledType = read.Groups[7].Value;
            string vectorType = read.Groups[9].Value, coordinate = read.Groups[10].Value, uvType = read.Groups[12].Value, resultType = read.Groups[14].Value;
            string output = read.Groups[15].Value, merge = read.Groups[16].Value;
            if (imageLoad != imageType) return null;

            // Its selection: merge %M, the false target the red block.
            var header = new Regex($@"^OpSelectionMerge {Regex.Escape(merge)} None\nOpBranchConditional ({Id}) {Regex.Escape(readLabel)} ({Id})\n", RegexOptions.Multiline).Matches(joined);
            if (header.Count != 1) return null;
            string red = header[0].Groups[2].Value;
            // The header block compares with 12.5 (Unity's module keeps the result in a private
            // variable and loads it for the branch): one comparison, its type the comparisons'
            // bool, 12.5's the float.
            int headerStart = joined.LastIndexOf(" = OpLabel\n", header[0].Index, StringComparison.Ordinal);
            if (headerStart < 0) return null;
            var compares = new Regex($@"^{Id} = OpFOrdLessThan ({Id}) ({Id}) ({Id})$", RegexOptions.Multiline).Matches(joined[headerStart..header[0].Index]);
            if (compares.Count != 1 || !Is(compares[0].Groups[3].Value, "12.5")) return null;
            var compare = compares[0];
            string boolType = compare.Groups[1].Value, floatType = constants[compare.Groups[3].Value].Type;

            // The red block: four stores of 1, 0, 0, 1 to the read's output, components 0 to 3.
            // Per component k, groups 4k+1 (the access chain), 4k+2 (its type), 4k+3 (the index),
            // 4k+4 (the value stored).
            var redPattern = new StringBuilder($@"^{Regex.Escape(red)} = OpLabel\n");
            for (int k = 0; k < 4; k++)
                redPattern.Append(CultureInfo.InvariantCulture, $@"({Id}) = OpAccessChain ({Id}) {Regex.Escape(output)} ({Id})\nOpStore \{4 * k + 1} ({Id})\n");
            redPattern.Append(CultureInfo.InvariantCulture, $@"OpBranch {Regex.Escape(merge)}\n");
            var redBlock = new Regex(redPattern.ToString(), RegexOptions.Multiline).Matches(joined);
            if (redBlock.Count != 1) return null;
            var rb = redBlock[0];
            string[] stored = ["1", "0", "0", "1"];
            for (int k = 0; k < 4; k++)
                if (!Is(rb.Groups[4 * k + 3].Value, k.ToString(CultureInfo.InvariantCulture)) || !Is(rb.Groups[4 * k + 4].Value, stored[k])) return null;
            string redStores = rb.Value[(rb.Value.IndexOf('\n') + 1)..rb.Value.LastIndexOf("OpBranch ", StringComparison.Ordinal)];

            // The constants 13.5 to 15.5 (declared after 12.5's when the module has none).
            var halves = new string[3];
            var newConstants = new StringBuilder();
            for (int k = 0; k < 3; k++)
            {
                string value = (HumanAtlasPatch.First + k).ToString(CultureInfo.InvariantCulture) + ".5";
                halves[k] = constants.FirstOrDefault(c => c.Value.Type == floatType && c.Value.Value == value).Key;
                if (halves[k] == null)
                {
                    halves[k] = $"%moono_float_{HumanAtlasPatch.First + k}_5";
                    newConstants.Append(CultureInfo.InvariantCulture, $"{halves[k]} = OpConstant {floatType} {value}\n");
                }
            }

            // The chain in the red block's place.
            var chain = new StringBuilder();
            for (int k = 0; k < 3; k++)
            {
                int atlas = HumanAtlasPatch.First + k;
                string label = k == 0 ? red : $"%moono_else{atlas - 1}";
                chain.Append(CultureInfo.InvariantCulture, $"{label} = OpLabel\n");
                chain.Append(CultureInfo.InvariantCulture, $"%moono_v{atlas} = OpLoad {vectorType} {coordinate}\n");
                chain.Append(CultureInfo.InvariantCulture, $"%moono_z{atlas} = OpCompositeExtract {floatType} %moono_v{atlas} 2\n");
                chain.Append(CultureInfo.InvariantCulture, $"%moono_c{atlas} = OpFOrdLessThan {boolType} %moono_z{atlas} {halves[k]}\n");
                chain.Append(CultureInfo.InvariantCulture, $"OpSelectionMerge %moono_merge{atlas} None\n");
                chain.Append(CultureInfo.InvariantCulture, $"OpBranchConditional %moono_c{atlas} %moono_read{atlas} %moono_else{atlas}\n");
                chain.Append(CultureInfo.InvariantCulture, $"%moono_read{atlas} = OpLabel\n");
                chain.Append(CultureInfo.InvariantCulture, $"%moono_i{atlas} = OpLoad {imageType} %moono_atlas{atlas}\n");
                chain.Append(CultureInfo.InvariantCulture, $"%moono_s{atlas} = OpLoad {samplerType} {sampler}\n");
                chain.Append(CultureInfo.InvariantCulture, $"%moono_si{atlas} = OpSampledImage {sampledType} %moono_i{atlas} %moono_s{atlas}\n");
                chain.Append(CultureInfo.InvariantCulture, $"%moono_t{atlas} = OpLoad {vectorType} {coordinate}\n");
                chain.Append(CultureInfo.InvariantCulture, $"%moono_uv{atlas} = OpVectorShuffle {uvType} %moono_t{atlas} %moono_t{atlas} 0 1\n");
                chain.Append(CultureInfo.InvariantCulture, $"%moono_r{atlas} = OpImageSampleImplicitLod {resultType} %moono_si{atlas} %moono_uv{atlas}\n");
                chain.Append(CultureInfo.InvariantCulture, $"OpStore {output} %moono_r{atlas}\n");
                chain.Append(CultureInfo.InvariantCulture, $"OpBranch %moono_merge{atlas}\n");
            }
            int lastAtlas = HumanAtlasPatch.Count - 1;
            chain.Append(CultureInfo.InvariantCulture, $"%moono_else{lastAtlas} = OpLabel\n");
            chain.Append(redStores);
            chain.Append(CultureInfo.InvariantCulture, $"OpBranch %moono_merge{lastAtlas}\n");
            for (int atlas = lastAtlas; atlas >= HumanAtlasPatch.First; atlas--)
            {
                chain.Append(CultureInfo.InvariantCulture, $"%moono_merge{atlas} = OpLabel\n");
                chain.Append(CultureInfo.InvariantCulture, $"OpBranch {(atlas == HumanAtlasPatch.First ? merge : $"%moono_merge{atlas - 1}")}\n");
            }

            // Declarations: the images after atlas12's variable, their decorations after its
            // binding, the constants after 12.5's.
            var variables = new StringBuilder();
            var decorations = new StringBuilder();
            for (int k = 0; k < 3; k++)
            {
                int atlas = HumanAtlasPatch.First + k;
                variables.Append(CultureInfo.InvariantCulture, $"%moono_atlas{atlas} = OpVariable {pointer} UniformConstant\n");
                decorations.Append(CultureInfo.InvariantCulture, $"OpDecorate %moono_atlas{atlas} DescriptorSet {set}\nOpDecorate %moono_atlas{atlas} Binding {firstBinding + k}\n");
            }
            int twelve = constants[compare.Groups[3].Value].Line;
            var insertAfter = new SortedDictionary<int, string> { [bindingLine[image]] = decorations.ToString(), [imageLine] = variables.ToString() };
            if (newConstants.Length > 0)
            {
                // A constant must precede its use; 12.5's line does, and the variables follow it
                // or not: each insertion keeps its own place.
                insertAfter[twelve] = insertAfter.TryGetValue(twelve, out var already) ? already + newConstants : newConstants.ToString();
            }
            var edited = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                edited.Append(lines[i]).Append('\n');
                if (insertAfter.TryGetValue(i, out var add)) edited.Append(add);
            }
            string result = edited.ToString();
            int at = result.IndexOf(rb.Value, StringComparison.Ordinal);
            if (at < 0) return null;
            return result[..at] + chain + result[(at + rb.Value.Length)..];
        }
    }
}
