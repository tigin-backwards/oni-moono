using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace OniMoono.Analyzers
{
    /// Keeps slow, allocating C# out of the code that runs while the game plays
    /// (docs/DEVELOPMENT.md, "Slow C#"):
    ///
    /// - **LINQ** (MOONO010): an iterator, a delegate and usually a closure for every call, and an
    ///   interface call or two for every element.
    /// - **foreach over an interface** (MOONO011): the enumerator is an object, and each element
    ///   two interface calls, where a List, an array or a span has neither.
    /// - **Regex built or looked up at each call** (MOONO012): the static methods and `new Regex`.
    ///
    /// Not checked: code that runs once by its form (static constructors, static field
    /// initializers, Harmony transpilers), an exception being thrown, and what is marked
    /// RunsRarely, with the reason.
    /// Which folders are checked is in .editorconfig.
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class SpeedAnalyzer : DiagnosticAnalyzer
    {
        const string Category = "Speed";

        public static readonly DiagnosticDescriptor Linq = new(
            "MOONO010", "LINQ in code that runs during play",
            "LINQ's {0} allocates and calls through interfaces: write the loop, or mark code that runs once or on demand [RunsRarely(\"when\")]",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor InterfaceLoop = new(
            "MOONO011", "foreach over an interface in code that runs during play",
            "foreach over '{0}' allocates its enumerator: use the List, array or span itself, index it, or mark code that runs once or on demand [RunsRarely(\"when\")]",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor RegexCall = new(
            "MOONO012", "Regex built or looked up at each call",
            "{0}: keep the Regex in a static readonly field, or mark code that runs once or on demand [RunsRarely(\"when\")]",
            Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
            ImmutableArray.Create(Linq, InterfaceLoop, RegexCall);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterOperationAction(Invocation, OperationKind.Invocation);
            context.RegisterOperationAction(Loop, OperationKind.Loop);
            context.RegisterOperationAction(Creation, OperationKind.ObjectCreation);
        }

        static void Invocation(OperationAnalysisContext c)
        {
            var m = ((IInvocationOperation)c.Operation).TargetMethod;
            if (InNamespace(m.ContainingType, "System", "Linq", null)) Report(c, Linq, m.Name);
            else if (m.IsStatic && m.ContainingType?.Name == "Regex" && m.Name != "Escape" && m.Name != "Unescape"
                     && InNamespace(m.ContainingType, "System", "Text", "RegularExpressions"))
                Report(c, RegexCall, $"Regex.{m.Name}");
        }

        static void Loop(OperationAnalysisContext c)
        {
            if (c.Operation is not IForEachLoopOperation loop) return;
            var collection = loop.Collection;
            while (collection is IConversionOperation { IsImplicit: true } conversion) collection = conversion.Operand;
            if (collection.Type is { TypeKind: TypeKind.Interface } type)
                Report(c, InterfaceLoop, type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), collection.Syntax);
        }

        static void Creation(OperationAnalysisContext c)
        {
            if (c.Operation.Type is INamedTypeSymbol { Name: "Regex" } type && InNamespace(type, "System", "Text", "RegularExpressions") && !Kept(c.Operation))
                Report(c, RegexCall, "new Regex");
        }

        /// Stored in a field or a property as it is made: kept for the next call.
        static bool Kept(IOperation op)
        {
            for (op = op.Parent; op is IConversionOperation or ICoalesceOperation or IConditionalOperation; op = op.Parent) { }
            return op is IFieldInitializerOperation or IPropertyInitializerOperation or ICoalesceAssignmentOperation { Target: IMemberReferenceOperation }
                or ISimpleAssignmentOperation { Target: IMemberReferenceOperation };
        }

        static bool InNamespace(INamedTypeSymbol type, string outer, string middle, string inner)
        {
            var n = type?.ContainingNamespace;
            if (inner != null)
            {
                if (n?.Name != inner) return false;
                n = n.ContainingNamespace;
            }
            return n?.Name == middle && n.ContainingNamespace is { } o && o.Name == outer && o.ContainingNamespace.IsGlobalNamespace;
        }

        static void Report(OperationAnalysisContext c, DiagnosticDescriptor rule, string what, SyntaxNode at = null)
        {
            if (RunsRarely(c.ContainingSymbol, c.Operation) || Thrown(c.Operation)) return;
            c.ReportDiagnostic(Diagnostic.Create(rule, (at ?? c.Operation.Syntax).GetLocation(), what));
        }

        /// Once by its form, or marked RunsRarely: the member, or a type it is in.
        static bool RunsRarely(ISymbol s, IOperation at)
        {
            if (s is IMethodSymbol { MethodKind: MethodKind.StaticConstructor }) return true;
            if ((s is IFieldSymbol { IsStatic: true } or IPropertySymbol { IsStatic: true }) && !InKeptDelegate(at)) return true;
            for (; s != null && s is not INamespaceSymbol; s = s.ContainingSymbol)
            {
                if (s is IMethodSymbol m && Transpiler(m)) return true;
                if (Marked(s)) return true;
                if (s is IMethodSymbol { AssociatedSymbol: { } property } && Marked(property)) return true;
            }
            return false;
        }

        /// In a delegate a field's initializer stores (`static readonly Func<…> f = x => …`): it
        /// runs at each call, not with the initializer.
        static bool InKeptDelegate(IOperation op)
        {
            for (; op != null; op = op.Parent)
                if (op is IAnonymousFunctionOperation { Parent: IDelegateCreationOperation { Parent: IFieldInitializerOperation or IPropertyInitializerOperation } }) return true;
            return false;
        }

        /// A Harmony transpiler: it takes the instructions of the method it rewrites.
        static bool Transpiler(IMethodSymbol m)
        {
            foreach (var p in m.Parameters)
                if (p.Type is INamedTypeSymbol { Name: "IEnumerable", TypeArguments: { Length: 1 } arguments } && arguments[0].Name == "CodeInstruction") return true;
            return false;
        }

        static bool Marked(ISymbol s)
        {
            foreach (var a in s.GetAttributes())
                if (a.AttributeClass?.Name == "RunsRarelyAttribute") return true;
            return false;
        }

        static bool Thrown(IOperation op)
        {
            for (; op != null; op = op.Parent)
            {
                if (op is IThrowOperation) return true;
                if (op is IAnonymousFunctionOperation) return false;
            }
            return false;
        }
    }
}
