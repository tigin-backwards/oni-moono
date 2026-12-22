using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using HarmonyLib;
using KMod;
using OniMoono.Tweaks;
using UnityEngine;

namespace OniMoono.GameTweaks
{
    /// Game tweak `fix-crash-blame` (a bug fix, on by default; docs/tweaks/fix-crash-blame.md):
    /// the crash dialog blames the mods the crash's exception shows were at fault, not every mod
    /// whose patches the trace's text mentions.
    ///
    /// The original (KCrashReporter.ShowDialog) reads DebugUtil.RetrieveLastExceptionLogged(),
    /// often an older exception than the one reported, or its own stack when there is none, and
    /// KMod.Manager.SearchForModsInStackTrace sets foundInStackTrace on every loaded mod with an
    /// assembly or a patched method on that stack, or a patched method whose `Type.Method` the
    /// trace's text contains anywhere. ReportErrorDialog.BuildModsList then turns each such mod off
    /// (but Dev mods) without asking. Methods many mods patch (Db.Initialize,
    /// Localization.Initialize, Assets.OnPrefabInit) are on most load-time traces, so about two
    /// thirds of its blame fell on mods that had nothing to do with the crash.
    ///
    /// Here the exception analyzed is the one the dialog reports: the engine's exception for an
    /// Exception log (OniMoono.Engine.EngineLog.CallbackException), the one DebugUtil.LogException
    /// logs for its Error log. KCrashReporter.HandleLog's prefix keeps it with the message (a
    /// held log, FailedLoadDialog's, keeps the first), and ShowDialog finds it by its message,
    /// also when the dialog opens later (SceneInitializerLoader's deferred error). Both
    /// SearchForModsInStackTrace overloads are replaced by CrashBlameCore's rules: definite blame
    /// sets foundInStackTrace as before; a suspect is only shown, in orange, after them
    /// (BuildModsList's postfix). Without an exception (an error logged as text), only the
    /// definite rules apply, to the code that logged it and the message.
    ///
    /// Each decision is a line in Player.log: `[engine] fix-crash-blame: TITLE: definite (RULE): WHERE`.
    [GameMember(GameUse.Prefix, "System.Void KCrashReporter::HandleLog(System.String,System.String,UnityEngine.LogType)")]
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "System.Void DebugUtil::LogException(UnityEngine.Object,System.String,System.Exception)")]
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "System.Void DebugUtil::LogExceptionCallstack(UnityEngine.Object,System.String,System.String,System.Exception)")]
    [GameMember(GameUse.Prefix | GameUse.Finalizer, "System.Boolean KCrashReporter::ShowDialog(System.String,System.String,System.Boolean,System.String[],System.String[])")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void KMod.Manager::SearchForModsInStackTrace(System.Diagnostics.StackTrace)", "550477e57219cb83 linux-744825 linux-763796 linux-764025 linux-764961 linux-766087 linux-766861 win-744825 win-763796 win-764025 win-764961 win-766087 win-766861", "703875fcb82c7e18 linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Prefix | GameUse.Replaces, "System.Void KMod.Manager::SearchForModsInStackTrace(System.String)", "377e59e9819df121 linux-744825 linux-763796 linux-764025 linux-764961 linux-766087 linux-766861 win-744825 win-763796 win-764025 win-764961 win-766087 win-766861", "3415aa70b1e38dbb linux-761015 linux-761211 linux-761654 linux-762107 linux-762230 linux-763023 linux-763325 linux-763612 win-761015 win-761211 win-761211-nosim win-761654 win-762107 win-762230 win-763023 win-763325 win-763612")]
    [GameMember(GameUse.Postfix, "System.Void ReportErrorDialog::BuildModsList()")]
    public static class CrashBlame
    {
        public const string Name = "fix-crash-blame";

        /// A suspect's title in the crash dialog's list.
        static readonly Color SuspectColor = new Color(1f, 0.6f, 0.15f);

        static readonly CrashBlameCore core = new CrashBlameCore();
        static Func<Exception> engineException;
        static Func<string, int, string, string, string, string[], string, bool> references;
        static MethodBase handleLog;

        /// The exception DebugUtil.LogException is logging on this thread.
        [ThreadStatic] static Exception logging;

        /// What the last Error and Exception logs reported: the message, its exception (null for
        /// text alone), and for text alone the stack that logged it.
        sealed class Report
        {
            public string Message;
            public Exception Exception;
            public StackTrace Site;
        }
        const int Kept = 8;
        static readonly List<Report> reports = new List<Report>();

        /// The dialog ShowDialog is making: its report (null when none matches) and its text.
        static Report dialog;
        static string dialogText;
        static bool inDialog;

        /// The suspects of the last analysis, for the dialog's list.
        static readonly HashSet<Mod> suspects = new HashSet<Mod>();

        public static void Install(Harmony harmony)
        {
            var log = Type.GetType("OniMoono.Engine.EngineLog, OniMoono.UnityEngine", false)?.GetMethod("CallbackException", BindingFlags.Public | BindingFlags.Static);
            engineException = log == null ? () => null : (Func<Exception>)Delegate.CreateDelegate(typeof(Func<Exception>), log);
            var refs = Type.GetType("OniMoono.Host.CrashBlameRefs, OniMoono", false)?.GetMethod("References");
            if (refs != null) references = (Func<string, int, string, string, string, string[], string, bool>)Delegate.CreateDelegate(typeof(Func<string, int, string, string, string, string[], string, bool>), refs);
            string runtime = Folder(typeof(object).Assembly.Location), player = Folder(AppContext.BaseDirectory);
            var patchLibrary = typeof(Harmony).Assembly;
            core.IsFramework = a => a == patchLibrary || (!a.IsDynamic && Folder(a.Location) is string dir && dir.Length > 0 && (dir == runtime || dir == player));
            core.OriginalOf = Harmony.GetOriginalMethodFromStackframe;
            core.PatchesOf = PatchesOf;
            core.References = references == null ? null : (Func<BlameMod, MissingMember, bool>)References;
            core.Log = Log;

            handleLog = AccessTools.Method(typeof(KCrashReporter), nameof(KCrashReporter.HandleLog));
            harmony.Patch(handleLog, prefix: new HarmonyMethod(typeof(CrashBlame), nameof(BeforeLog)) { priority = Priority.First });
            harmony.Patch(AccessTools.Method(typeof(DebugUtil), nameof(DebugUtil.LogException)),
                prefix: new HarmonyMethod(typeof(CrashBlame), nameof(BeforeLogException)), finalizer: new HarmonyMethod(typeof(CrashBlame), nameof(AfterLogException)));
            harmony.Patch(AccessTools.Method(typeof(DebugUtil), nameof(DebugUtil.LogExceptionCallstack)),
                prefix: new HarmonyMethod(typeof(CrashBlame), nameof(BeforeLogException)), finalizer: new HarmonyMethod(typeof(CrashBlame), nameof(AfterLogException)));
            harmony.Patch(AccessTools.Method(typeof(KCrashReporter), nameof(KCrashReporter.ShowDialog)),
                prefix: new HarmonyMethod(typeof(CrashBlame), nameof(BeforeDialog)), finalizer: new HarmonyMethod(typeof(CrashBlame), nameof(AfterDialog)));
            harmony.Patch(AccessTools.Method(typeof(Manager), nameof(Manager.SearchForModsInStackTrace), new[] { typeof(StackTrace) }),
                prefix: new HarmonyMethod(typeof(CrashBlame), nameof(Search)));
            harmony.Patch(AccessTools.Method(typeof(Manager), nameof(Manager.SearchForModsInStackTrace), new[] { typeof(string) }),
                prefix: new HarmonyMethod(typeof(CrashBlame), nameof(SearchText)));
            harmony.Patch(AccessTools.Method(typeof(ReportErrorDialog), nameof(ReportErrorDialog.BuildModsList)),
                postfix: new HarmonyMethod(typeof(CrashBlame), nameof(AfterModsList)));
        }

        /// The folder of a file, or a folder ending with a separator itself (AppContext.BaseDirectory).
        static string Folder(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try { return Path.GetDirectoryName(Path.GetFullPath(path)) ?? ""; }
            catch (Exception) { return ""; }
        }

        static void BeforeLogException(Exception e) => logging = e;

        static Exception AfterLogException(Exception __exception)
        {
            logging = null;
            return __exception;
        }

        /// KCrashReporter.HandleLog, first of its prefixes: an Error or Exception log the reporter
        /// may act on is kept with its exception.
        static void BeforeLog(KCrashReporter __instance, string msg, LogType type)
        {
            if ((type != LogType.Exception && type != LogType.Error) || msg == null || __instance.errorScreen != null) return;
            try
            {
                var exception = engineException() ?? logging;
                if (exception == null && Find(msg) != null) return; // a held log replayed: kept when it was logged
                var report = new Report { Message = msg, Exception = exception, Site = exception == null ? new StackTrace(1, false) : null };
                if (reports.Count == Kept) reports.RemoveAt(0);
                reports.Add(report);
            }
            catch (Exception e)
            {
                Log($"the log's report not kept: {e.GetType().Name}: {e.Message}");
            }
        }

        /// The latest kept report whose message the dialog's text ends (HandleLog takes a
        /// DebugUtil call stack's prefix off the message).
        static Report Find(string text)
        {
            for (int i = reports.Count - 1; i >= 0; i--)
                if (reports[i].Message == text || (text.Length > 0 && reports[i].Message.EndsWith(text, StringComparison.Ordinal))) return reports[i];
            return null;
        }

        static void BeforeDialog(string error)
        {
            inDialog = true;
            dialogText = error ?? "";
            dialog = error == null ? null : Find(error);
        }

        static Exception AfterDialog(Exception __exception)
        {
            inDialog = false;
            dialog = null;
            dialogText = null;
            return __exception;
        }

        /// SearchForModsInStackTrace(StackTrace), called by ShowDialog: the analysis instead.
        static bool Search(Manager __instance)
        {
            try { Analyze(__instance); }
            catch (Exception e) { Log($"no mod blamed: the analysis failed: {e}"); }
            return false;
        }

        static bool SearchText() => false;

        static void Analyze(Manager manager)
        {
            suspects.Clear();
            var report = inDialog ? dialog : null;
            var exception = report?.Exception;
            string text = dialogText ?? "";
            if (exception != null)
            {
                // The dialog's text holds the exception's: only the logged message is the message.
                var own = exception.ToString();
                int at = text.IndexOf(own, StringComparison.Ordinal);
                if (at >= 0) text = text.Remove(at, own.Length);
            }
            else
            {
                int line = text.IndexOf('\n');
                if (line >= 0) text = text.Substring(0, line);
            }
            var mods = Mods(manager);
            if (exception != null)
            {
                var chain = CrashBlameCore.Flatten(exception);
                Log($"analyzing the reported {exception.GetType().FullName}" + (chain.Count > 1 ? $", innermost first: {string.Join(" < ", chain.ConvertAll(e => e.GetType().Name))}" : "") + $"; {mods.Count} mods");
            }
            else
                Log(report != null ? $"analyzing an error logged without an exception: the code that logged it and the message; {mods.Count} mods"
                    : $"analyzing the message alone: no log matches the dialog's; {mods.Count} mods");
            var site = exception == null ? LogSite(report?.Site) : null;
            var blames = core.Analyze(mods, exception, text, site);
            if (blames.Count == 0) Log("no mod blamed");
            foreach (var b in blames)
            {
                Log(b.ToString());
                var mod = (Mod)b.Mod.Tag;
                if (b.Definite) mod.foundInStackTrace = true;
                else suspects.Add(mod);
            }
        }

        /// The frames below the logging calls of the log HandleLog was given: those of
        /// HandleLog's caller on, past the engine's log dispatch (the player's frames) and the
        /// game's logging classes (Debug, DebugUtil).
        static StackTrace LogSite(StackTrace stack)
        {
            if (stack == null) return null;
            var frames = stack.GetFrames() ?? new StackFrame[0];
            int start = -1;
            for (int i = 0; i < frames.Length && start < 0; i++)
            {
                MethodBase m = null;
                try { m = Harmony.GetOriginalMethodFromStackframe(frames[i]); }
                catch (Exception) { }
                if (m != null && m.Equals(handleLog)) start = i + 1;
            }
            if (start < 0) return null;
            for (; start < frames.Length; start++)
            {
                var m = frames[start].GetMethod();
                var type = m?.DeclaringType;
                if (type == null || core.IsFramework(type.Assembly) || type == typeof(global::Debug) || type == typeof(DebugUtil)) continue;
                break;
            }
            return start < frames.Length ? new StackTrace(frames[start]) : null;
        }

        /// The mods the dialog lists: every enabled one, and any loaded.
        static List<BlameMod> Mods(Manager manager)
        {
            var loaded = AppDomain.CurrentDomain.GetAssemblies();
            var mods = new List<BlameMod>();
            foreach (var mod in manager.mods)
            {
                if (!mod.IsEnabledForActiveDlc() && mod.loaded_mod_data == null) continue;
                var m = new BlameMod { Title = mod.title, Tag = mod };
                try { m.Folder = mod.label.install_path; }
                catch (Exception) { }
                if (mod.loaded_mod_data?.dlls != null) m.Assemblies.UnionWith(mod.loaded_mod_data.dlls);
                if (!string.IsNullOrEmpty(m.Folder))
                {
                    string folder = Path.GetFullPath(m.Folder).TrimEnd('/', '\\');
                    foreach (var a in loaded)
                    {
                        if (a.IsDynamic) continue;
                        string location;
                        try { location = a.Location; }
                        catch (Exception) { continue; }
                        if (string.IsNullOrEmpty(location)) continue;
                        string full = Path.GetFullPath(location);
                        if (full.Length > folder.Length && full.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (full[folder.Length] == '/' || full[folder.Length] == '\\'))
                            m.Assemblies.Add(a);
                    }
                }
                mods.Add(m);
            }
            return mods;
        }

        static IEnumerable<(MethodInfo Patch, string Kind)> PatchesOf(MethodBase original)
        {
            var info = Harmony.GetPatchInfo(original);
            if (info == null) yield break;
            foreach (var p in info.Prefixes) yield return (p.PatchMethod, "prefix");
            foreach (var p in info.Postfixes) yield return (p.PatchMethod, "postfix");
            foreach (var p in info.Transpilers) yield return (p.PatchMethod, "transpiler");
            foreach (var p in info.Finalizers) yield return (p.PatchMethod, "finalizer");
        }

        static bool References(BlameMod mod, MissingMember missing)
        {
            foreach (var a in mod.Assemblies)
            {
                string path;
                try { path = a.Location; }
                catch (Exception) { continue; }
                if (references(path, (int)missing.Kind, missing.TypeName, missing.Namespace, missing.Name, missing.Parameters, missing.Return)) return true;
            }
            return false;
        }

        /// ReportErrorDialog.BuildModsList: each suspect's row in orange, after the mods blamed.
        static void AfterModsList(ReportErrorDialog __instance)
        {
            if (suspects.Count == 0) return;
            try
            {
                var titles = new HashSet<string>();
                foreach (var m in suspects) if (!m.foundInStackTrace) titles.Add(m.title);
                var parent = __instance.modEntryParent;
                int after = 0;
                var rows = new List<(Transform Row, LocText Title)>();
                foreach (Transform child in parent)
                {
                    var refs = child.GetComponent<HierarchyReferences>();
                    if (refs == null || !child.gameObject.activeSelf) continue;
                    rows.Add((child, refs.GetReference<LocText>("Title")));
                }
                foreach (var (row, title) in rows)
                    if (title != null && title.color == Color.red) after = Math.Max(after, row.GetSiblingIndex() + 1);
                foreach (var (row, title) in rows)
                    if (title != null && titles.Contains(title.text) && title.color != Color.red)
                    {
                        title.color = SuspectColor;
                        row.SetSiblingIndex(after++);
                    }
            }
            catch (Exception e) { Log($"suspects not marked: {e.GetType().Name}: {e.Message}"); }
            finally { suspects.Clear(); }
        }

        static void Log(string line) => global::Debug.Log($"[engine] {Name}: {line}");
    }
}
