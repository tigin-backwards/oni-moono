using System;
using System.Collections.Generic;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;

namespace OniMoono.Desktop.Gl
{
    /// Duplicants drawn from 16 atlas textures, not 13 (game tweak `fix-duplicant-atlases`;
    /// docs/tweaks/fix-duplicant-atlases.md). A Duplicant whose drawing needs more than 13 (a
    /// hat, outfit pieces, a mod's face or hair parts and the atlas of the animation it plays)
    /// shows solid red boxes on parts of its body, in the original game too: the game gives the
    /// Duplicants' material 13 atlases (`KAnimBatchManager.MaxAtlasesByMaterialType`), leaves the
    /// textures past them out of the draw ("Atlas overflow" in Player.log), and
    /// `Klei/BatchedAnimationHuman` reads `atlas0` to `atlas12` only, drawing a symbol of any
    /// other atlas red. Each renderer edits the program it draws that shader with in place, adding
    /// `atlas13` to `atlas15` (the names the game's `KAnimBatchManager.AtlasNames` already sets)
    /// and their three branches before the red one:
    /// - OpenGL: the GLCore text (Rewrite), where the driver has the texture units for it;
    /// - Vulkan: Unity's SPIR-V (HumanAtlasSpirv), where the device's descriptor limits allow;
    /// - Direct3D 11: Unity's DXBC (HumanAtlasPatch.Dxbc);
    /// - Metal: Unity's MSL (HumanAtlasPatch.Msl).
    /// No program is compiled that Unity's player would not compile: the edits are made on the
    /// shipped programs (OpenGL and Metal compile their text at run time either way).
    ///
    /// Decided once: the device names its limits as it opens (Decide), and the first to ask
    /// (the tweak, through RenderDevice.MaxHumanAtlases, or the device building the shader's first
    /// program) has every program of the shader the device draws tried (the device's probe). Only
    /// when every one takes the edit does the device draw 16 and the tweak give the game 16;
    /// otherwise every program is drawn as shipped and the game keeps 13, logged once.
    internal static class HumanAtlases
    {
        public const string ShaderName = "Klei/BatchedAnimationHuman";

        /// The atlases the edited programs read.
        public const int Count = 16;

        /// The game's.
        public const int Original = 13;

        /// Texture units the edited GLCore program takes: U60's has 16 samplers in its fragment
        /// stage and 4 in its vertex stage, and the edit adds 3 to the fragment stage.
        public const int FragmentSamplers = 19, ProgramSamplers = 23;

        /// The tweak is on: the host sets it before the device opens.
        public static bool Requested;

        static readonly object gate = new();
        static bool room;
        static string limits;
        static Func<ShaderNative, bool> probe;
        /// 0 until decided, then Count or Original.
        static int decided;
        /// Set by tests: the decision without a device (null: the device's).
        internal static bool? Forced;

        static readonly HashSet<string> logged = new(StringComparer.Ordinal);

        /// As a device opens, before it builds a program: `room` says whether its limits (`about`,
        /// for the log) leave room for the edited programs, `deviceProbe` tries every program of the
        /// shader for the device (true when each takes the edit).
        public static void Decide(bool room, string about, Func<ShaderNative, bool> deviceProbe)
        {
            lock (gate)
            {
                HumanAtlases.room = room;
                limits = about;
                probe = deviceProbe;
                decided = 0;
            }
        }

        /// The atlases the device's program for the Duplicants reads: 16 where every program of the
        /// shader takes the edit, else 13. Decided at the first call, from `shader` or, when null,
        /// the shader of that name (Shader.Find).
        public static int Atlases(ShaderNative shader)
        {
            if (Forced is { } f) return f ? Count : Original;
            lock (gate)
            {
                if (decided != 0) return decided;
                decided = Original;
                if (!Requested || probe == null) return decided;
                if (!room)
                {
                    EngineLog.Engine($"duplicant atlases: 13, as in the original ({limits})");
                    return decided;
                }
                shader ??= UnityEngine.Shader.Find(ShaderName)?.NativeOrThrow as ShaderNative;
                if (shader == null)
                {
                    EngineLog.Engine($"duplicant atlases: 13, as in the original (no shader '{ShaderName}')");
                    return decided;
                }
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                bool all;
                try
                {
                    all = probe(shader);
                }
                catch (Exception e) when (e is System.IO.InvalidDataException or InvalidOperationException or NotSupportedException or ArgumentException)
                {
                    EngineLog.Engine($"duplicant atlases: 13, as in the original ('{ShaderName}' not read: {e.GetType().Name}: {e.Message})");
                    return decided;
                }
                double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (all) decided = Count;
                EngineLog.Engine(all ? $"duplicant atlases: {Count}, the shipped programs edited ({ms:0.0} ms)"
                    : $"duplicant atlases: 13, as in the original ('{ShaderName}' has programs this change does not know)");
                return decided;
            }
        }

        /// The shader is the Duplicants' and the device draws it from 16 atlases.
        public static bool Applies(ShaderNative shader) => shader != null && IsHuman(shader.ShaderName) && Atlases(shader) == Count;

        public static bool IsHuman(string shaderName) => shaderName != null && shaderName.Trim() == ShaderName;

        /// A program of another shape where the decision said every one takes the edit (a program
        /// asked for later, its edit failing): logged once, drawn as shipped.
        public static void NotEdited(string shaderName, string why)
        {
            lock (logged)
                if (logged.Add(shaderName.Trim() + "\n" + why)) EngineLog.Engine($"duplicant atlases: a program of '{shaderName.Trim()}' is drawn as shipped ({why}); past the 13th atlas it draws red, as in the original");
        }

        /// The last atlas the game's text reads: `UNITY_LOCATION(11) uniform  sampler2D atlas12;`.
        static readonly System.Text.RegularExpressions.Regex lastDeclared = new(
            @"^(UNITY_LOCATION\()\d+(\)[ \t]+uniform[ \t]+sampler2D[ \t]+)atlas12;[ \t]*\n",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.Multiline);

        /// Its read, then the else that draws red:
        /// `u_xlat0 = texture(atlas12, vs_TEXCOORD0.xy);` and `} else {` on the next line.
        static readonly System.Text.RegularExpressions.Regex lastRead = new(
            @"^([ \t]*)(u_xlat\d+) = texture\(atlas12, (vs_TEXCOORD\d+)\.xy\);\n([ \t]*)\} else \{\n",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.Multiline);

        static readonly System.Text.RegularExpressions.Regex location = new(@"UNITY_LOCATION\((\d+)\)", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// The GLCore fragment stage a program of `shader` is built from: edited where Applies,
        /// as given otherwise (and logged once when the edit does not take).
        public static string Fragment(ShaderNative shader, string vertex, string fragment)
            => fragment == null || !Applies(shader) ? fragment : Edited(shader.ShaderName, vertex, fragment);

        /// Fragment for a shader of that name where the device draws the edited programs.
        internal static string Fragment(string shaderName, string vertex, string fragment)
            => fragment == null || !IsHuman(shaderName) || Atlases(null) != Count ? fragment : Edited(shaderName, vertex, fragment);

        static string Edited(string shaderName, string vertex, string fragment)
        {
            var result = Rewrite(vertex, fragment);
            if (result != null) return result;
            NotEdited(shaderName, "GLCore text of another shape");
            return fragment;
        }

        /// Every GLCore program of the shader takes the edit (the OpenGL device's probe, and the
        /// Vulkan device's for a shader on its GLCore route).
        public static bool GlCoreProbe(ShaderNative shader)
        {
            var programs = shader.Programs;
            if (programs == null) return false;
            int count = 0;
            foreach (var sub in shader.SubShaders)
                foreach (var pass in sub.Passes)
                    foreach (var v in pass.Variants)
                    {
                        var variant = programs.Variant(v.BlobIndex);
                        if (variant == null || Rewrite(variant.VertexSource, variant.FragmentSource) == null) return false;
                        count++;
                    }
            return count > 0;
        }

        /// The fragment stage with `atlas13` to `atlas15` declared after `atlas12` and read in
        /// branches after its own, or null when the text is not the game's shape. Explicit uniform
        /// locations are the program's, across its stages (ARB_explicit_uniform_location): the new
        /// samplers take the three after the last either stage uses (20 to 22 in U60's text).
        internal static string Rewrite(string vertex, string fragment)
        {
            if (fragment == null || fragment.Contains("atlas13", StringComparison.Ordinal)) return null;
            var declared = lastDeclared.Matches(fragment);
            var read = lastRead.Matches(fragment);
            if (declared.Count != 1 || read.Count != 1 || declared[0].Index > read[0].Index) return null;
            int next = 0;
            foreach (System.Text.RegularExpressions.Match m in location.Matches((vertex ?? "") + "\n" + fragment))
                next = Math.Max(next, int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 1);
            var d = declared[0];
            var r = read[0];
            var declarations = new System.Text.StringBuilder();
            var branches = new System.Text.StringBuilder();
            for (int atlas = 13; atlas < Count; atlas++)
            {
                declarations.Append(System.Globalization.CultureInfo.InvariantCulture, $"{d.Groups[1].Value}{next + atlas - 13}{d.Groups[2].Value}atlas{atlas};\n");
                branches.Append(System.Globalization.CultureInfo.InvariantCulture, $"{r.Groups[4].Value}}} else if({r.Groups[3].Value}.z<{atlas}.5){{\n{r.Groups[1].Value}{r.Groups[2].Value} = texture(atlas{atlas}, {r.Groups[3].Value}.xy);\n");
            }
            int readElse = r.Groups[4].Index;
            int declaredEnd = d.Index + d.Length;
            return fragment[..declaredEnd] + declarations + fragment[declaredEnd..readElse] + branches + fragment[readElse..];
        }
    }
}
