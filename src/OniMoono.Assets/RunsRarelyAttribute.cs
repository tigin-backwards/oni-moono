#nullable enable
using System;
using System.Diagnostics;

// Compiled into OniMoono.Assets (for the engine, the platform and the host) and OniMoono.GameTweaks.
namespace OniMoono
{
    /// On code that runs once (at start-up, for each shader or file), or only when someone asks
    /// for it: the slow C# rules (SpeedAnalyzer; docs/DEVELOPMENT.md, "Slow C#") leave it alone.
    /// `When` says when it runs. Not for code whose cost is only thought to be small: what a frame
    /// or a tick can reach again and again writes the loop.
    /// The compiler drops it: nothing of it is in the assemblies.
    [Conditional("MOONO_LINT")]
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property, Inherited = false)]
    public sealed class RunsRarelyAttribute : Attribute
    {
        public RunsRarelyAttribute(string when) => When = when;

        public string When { get; }
    }
}
