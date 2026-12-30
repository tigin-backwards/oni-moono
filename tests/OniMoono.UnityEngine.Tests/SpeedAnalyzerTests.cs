using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using OniMoono.Analyzers;
using Xunit;

namespace OniMoono.Tests
{
    /// The slow C# rules (SpeedAnalyzer; docs/DEVELOPMENT.md, "Slow C#"): each line of a sample
    /// that ends in `// MOONOnnn` must get that diagnostic, and no other line any.
    public class SpeedAnalyzerTests
    {
        const string Sample = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Text.RegularExpressions;
            using OniMoono;
            namespace OniMoono
            {
                sealed class RunsRarelyAttribute : Attribute { public RunsRarelyAttribute(string when) { } }
            }
            class CodeInstruction { }
            static class Play
            {
                static readonly int[] once = Enumerable.Range(0, 4).Select(i => i * 2).ToArray();
                static readonly Func<List<int>, int> later = l => l.Sum(); // MOONO010
                static readonly Regex word = new Regex("a+");
                static int[] Property { get; } = once.Where(i => i > 1).ToArray();
                static Regex made;

                static Play() => made = new Regex(once.First().ToString());

                static int Linq(List<int> list, int[] array)
                {
                    int sum = list.Sum(); // MOONO010
                    if (list.Any(i => i > 2)) sum++; // MOONO010
                    var query = from i in array select i + 1; // MOONO010
                    if (array.Length == 0) throw new ArgumentException(string.Join(",", list.Select(i => i + 1)));
                    int Local() => list.Max(); // MOONO010
                    return sum + Local() + (query == null ? 0 : 1);
                }

                static int Loops(List<int> list, int[] array, IEnumerable<int> any, IReadOnlyList<int> readOnly, Dictionary<int, int> map, HashSet<int> set)
                {
                    int n = 0;
                    foreach (var i in list) n += i;
                    foreach (var i in array) n += i;
                    foreach (var i in array.AsSpan()) n += i;
                    foreach (var (k, v) in map) n += k + v;
                    foreach (var i in map.Values) n += i;
                    foreach (var i in set) n += i;
                    for (int i = 0; i < readOnly.Count; i++) n += readOnly[i];
                    foreach (var i in any) n += i; // MOONO011
                    foreach (var i in readOnly) n += i; // MOONO011
                    return n;
                }

                static bool Patterns(string s)
                {
                    bool x = Regex.IsMatch(s, "b"); // MOONO012
                    x |= new Regex("c").IsMatch(s); // MOONO012
                    var local = new Regex("d"); // MOONO012
                    if (made == null) made = new Regex(s);
                    made ??= new Regex(s);
                    return x | word.IsMatch(s) | local.IsMatch(Regex.Escape(s));
                }

                static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
                {
                    foreach (var i in code.ToList()) yield return i;
                }

                [RunsRarely("at start-up")]
                static int Marked(IEnumerable<int> any)
                {
                    int Local() => any.Count();
                    return any.Sum() + Local();
                }

                [RunsRarely("for a dump")]
                static int MarkedProperty => once.Sum();

                static int Unmarked => once.Sum(); // MOONO010
            }
            [RunsRarely("at start-up")]
            static class Setup
            {
                static int M(int[] a) => a.Sum();
                static class Nested
                {
                    static int M(int[] a) => a.Sum();
                }
            }
            """;

        [Fact]
        public async Task SlowCallsAreFoundWhereTheGameCanReachThem()
        {
            var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal))
                .Select(p => MetadataReference.CreateFromFile(p));
            var cancel = TestContext.Current.CancellationToken;
            var compilation = CSharpCompilation.Create("Sample", [CSharpSyntaxTree.ParseText(Sample, cancellationToken: cancel)], references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Assert.Empty(compilation.GetDiagnostics(cancel).Where(d => d.Severity == DiagnosticSeverity.Error));

            var found = (await compilation.WithAnalyzers([new SpeedAnalyzer()]).GetAnalyzerDiagnosticsAsync(cancel))
                .Select(d => (Line: d.Location.GetLineSpan().StartLinePosition.Line + 1, d.Id)).OrderBy(d => d.Line);
            var expected = Sample.Split('\n').Select((line, i) => (Line: i + 1, Id: Regex.Match(line, @"// (MOONO\d{3})\s*$").Groups[1].Value))
                .Where(e => e.Id.Length > 0);
            Assert.Equal(string.Join("\n", expected), string.Join("\n", found));
        }

        /// The projects whose code runs during play; one that dropped the analyzer would build
        /// without the rules (the others that do: IdentityAnalyzerTests).
        [Theory]
        [InlineData("OniMoono.Assets")]
        [InlineData("OniMoono.GameTweaks")]
        public void TheProjectRunsTheAnalyzer(string project)
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "OniMoono.slnx"))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            Assert.Contains("OniMoono.Analyzers.csproj\" OutputItemType=\"Analyzer\"", File.ReadAllText(Path.Combine(dir, "src", project, project + ".csproj")));
        }
    }
}
