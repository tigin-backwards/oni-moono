#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using OniMoono.Host.Launch;

namespace OniMoono.Host.Sandbox
{
    /// A refused access in the game's folder, told by the launcher (Linux, macOS): the game in the
    /// sandbox starts no programs, so it can't show a desktop dialog of its own (WriteDenied sends
    /// the path here instead). The launcher, outside, looks at the path: a link out of the game's
    /// folder (saves moved to another drive) the sandbox didn't follow (SandboxLinks: one made
    /// after the start) is named with where it points; anything else, a followed link's target
    /// too, gets WriteDenied's message. The path is
    /// the game's word: only one in the game's folder is told. Plain .NET: the tests compile it in.
    internal static class SandboxDenied
    {
        /// The message for `asked` in `gameFolder` (its string's name, the text), or null when
        /// the path is not in the game's folder. `links`: the links SandboxLinks found at the
        /// start, each with why it was refused (null: followed).
        public static (string Name, string Text)? Message(string gameFolder, string asked, IReadOnlyDictionary<string, string?>? links = null)
        {
            if (string.IsNullOrEmpty(asked) || asked.Contains('\0') || !Path.IsPathFullyQualified(asked)) return null;
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameFolder));
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(asked));
            if (full != root && !full.StartsWith(root + "/", StringComparison.Ordinal)) return null;
            if (LinkOut(root, full) is { } link)
            {
                string? why = null;
                bool followed = links != null && links.TryGetValue(link.Link, out why) && why == null;
                if (!followed) return (StartText.SandboxLinkOutside, StartText.Text(StartText.SandboxLinkOutside, link.Link, link.Target));
            }
            return (StartText.WriteDeniedOther, StartText.Text(StartText.WriteDeniedOther, full));
        }

        /// The first link on the way from `root` down to `full` that points out of `root`, and
        /// its final target.
        internal static (string Link, string Target)? LinkOut(string root, string full)
        {
            var at = root;
            foreach (var part in full[root.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                at = Path.Combine(at, part);
                try
                {
                    var info = new FileInfo(at);
                    if (info.LinkTarget == null) continue;
                    var target = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName
                                 ?? Path.GetFullPath(info.LinkTarget, Path.GetDirectoryName(at)!);
                    target = Path.TrimEndingDirectorySeparator(target);
                    if (target != root && !target.StartsWith(root + "/", StringComparison.Ordinal)) return (at, target);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            }
            return null;
        }
    }
}
