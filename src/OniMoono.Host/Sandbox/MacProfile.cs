#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OniMoono.Host.Sandbox
{
    /// What the macOS launcher found for one start (SandboxLauncherMac fills it with real paths,
    /// every link resolved, since the sandbox matches the resolved path; tests make it).
    /// `WorkshopDir`: the Workshop's downloads of the game's items, null when there are none
    /// (Steam's client runs outside the sandbox, in the launcher's broker: nothing of Steam's is
    /// in the profile). `Extra`: a test run's own folders.
    internal sealed record MacProfileInputs(
        string Home,
        string PlayerDir,
        string GameDir,
        string DataDir,
        string LogsDir,
        string TempDir,
        string LibrariesDir,
        string CacheDir,
        string UserTempDir,
        string BundleId,
        string PrefsDomain,
        SandboxLevel Level,
        string BrokerSocket,
        string? WorkshopDir,
        IReadOnlyList<PolicyFolder> Folders,
        IReadOnlyList<(string Path, bool Write, string Why)>? Extra = null,
        IReadOnlyList<string>? Own = null);

    /// The game's Seatbelt profile on macOS (docs/SANDBOX.md, "macOS"): a fixed SBPL text
    /// (Template), the same for every start, with its paths as parameters
    /// (sandbox_init_with_parameters), and the policy's folders and a test run's as rules of
    /// their own; then the rules no folder can undo (Never). Each rule here was measured on a Mac
    /// (docs/SANDBOX.md says how). Plain .NET: the tests check the text and its parameters.
    internal static class MacProfile
    {
        /// The parameters the template reads, in order.
        public static readonly string[] ParameterNames =
            ["HOME", "PLAYER", "GAME", "DATA", "LOGS", "TMP", "LIBS", "CACHE", "USER_TEMP", "BUNDLE", "PREFS", "LEVEL", "BROKER", "WORKSHOP"];

        /// No path at all (the Workshop's when there are no downloads): matches nothing that exists.
        public const string Nowhere = "/nonexistent/oni-moono-sandbox";

        public const string Template = """
(version 1)
; Moono's sandbox on macOS (docs/SANDBOX.md): the game applies this to itself at its start
; (sandbox_init_with_parameters), before any mod's code runs. Everything not allowed is refused.
(deny default)
(import "system.sb")
(system-graphics)

(define (home-path p) (string-append (param "HOME") p))

; ----- the process itself -----
(allow process-info* (target self))
(allow signal (target self))
(allow file-read-metadata)
; A file's path from its volume and ID (fsgetpath) is checked as file-test-existence, which passes
; where no rule refuses it: counting the IDs gave every file's name in the home (Documents, .ssh,
; Steam's userdata) and on other volumes. None there but the folders the game reads (below and
; each folder of the policy's).
(deny file-test-existence
      (subpath "/Users")
      (subpath "/Volumes")
      (subpath (param "HOME")))
(allow pseudo-tty)
(allow system-socket)
(allow mach-register (local-name-prefix ""))
(allow iokit-get-properties)
; .NET's named semaphores (the runtime's start-up ones, /clrst and /clrco) and shared memory;
; not every name: Steam's semaphores (/MTX/…, /BSem/…, /Evt/…) are named too.
(allow ipc-posix-sem
       (ipc-posix-name-prefix "/clr")
       (ipc-posix-name-prefix "/dotnet")
       (ipc-posix-name-prefix "dotnet"))
(allow ipc-posix-shm-read* ipc-posix-shm-write-data ipc-posix-shm-write-create ipc-posix-shm-write-unlink
       (ipc-posix-name-prefix "/dotnet")
       (ipc-posix-name-prefix "dotnet"))

; ----- files: read -----
(allow file-read*
       (subpath (param "PLAYER"))
       (subpath (param "GAME"))
       (subpath "/Library/Fonts")
       (subpath "/Library/Audio")
       (subpath "/private/var/db/mds")
       (literal "/private/etc/hosts")
       (subpath (home-path "/Library/Fonts"))
       (subpath (home-path "/Library/Keyboard Layouts"))
       (subpath (home-path "/Library/Input Methods"))
       (literal (home-path "/.CFUserTextEncoding"))
       (literal (home-path "/Library/Preferences/.GlobalPreferences.plist"))
       (literal (home-path "/Library/Preferences/com.apple.HIToolbox.plist")))
(allow file-map-executable
       (subpath (param "PLAYER"))
       (subpath (param "GAME")))
; The folders on the way to the game's (their names, not their files).
(allow file-read-data
       (path-ancestors (param "DATA"))
       (path-ancestors (param "GAME"))
       (path-ancestors (param "PLAYER"))
       (path-ancestors (param "LOGS")))
(allow file-test-existence
       (subpath (param "PLAYER"))
       (subpath (param "GAME"))
       (subpath (param "DATA"))
       (subpath (param "LOGS"))
       (subpath (param "LIBS"))
       (subpath (home-path "/Library/Fonts"))
       (subpath (home-path "/Library/Keyboard Layouts"))
       (subpath (home-path "/Library/Input Methods"))
       (literal (home-path "/.CFUserTextEncoding"))
       (literal (home-path "/Library/Preferences/.GlobalPreferences.plist"))
       (literal (home-path "/Library/Preferences/com.apple.HIToolbox.plist"))
       (path-ancestors (param "DATA"))
       (path-ancestors (param "GAME"))
       (path-ancestors (param "PLAYER"))
       (path-ancestors (param "LOGS")))

; ----- files: read and write -----
; The game's folder (saves, mods, settings, Moono's settings), its log, its own temporary
; folder, Metal's shader caches, AppKit's saved window state.
(allow file-read* file-write*
       (subpath (param "DATA"))
       (subpath (param "LOGS"))
       (subpath (param "TMP"))
       (subpath (string-append (param "CACHE") "/com.apple.metal"))
       (subpath (string-append (param "CACHE") "/com.apple.metalfe"))
       (subpath (string-append (param "CACHE") "/com.apple.gpuarchiver"))
       (subpath (string-append (param "CACHE") "/" (param "BUNDLE")))
       (subpath (string-append (param "USER_TEMP") "/" (param "BUNDLE") ".savedState")))
; Metal compiles in MTLCompilerService, sandboxed by the system, which writes the game's shader
; caches and reads the app bundle only through extensions the game issues for them (refused, a
; program from source never compiled and the Metal device didn't start): for those folders only.
(allow file-issue-extension
       (require-all
        (extension-class "com.apple.app-sandbox.read-write")
        (require-any
         (subpath (string-append (param "CACHE") "/com.apple.metal"))
         (subpath (string-append (param "CACHE") "/com.apple.metalfe"))
         (subpath (string-append (param "CACHE") "/com.apple.gpuarchiver"))
         (subpath (string-append (param "CACHE") "/" (param "BUNDLE"))))))
(allow file-issue-extension
       (require-all
        (extension-class "com.apple.app-sandbox.read")
        (subpath (param "PLAYER"))))
; Mods' native libraries, in the game's folder.
(allow file-map-executable (subpath (param "DATA")))
; The runtime's diagnostics socket (dotnet-trace, dotnet-counters), in the game's temporary folder.
(allow network-bind network-inbound (local unix-socket (subpath (param "TMP"))))
; The libraries the launcher writes for the game (MonoMod's helper: MonoModHelper): read and
; loaded, never written (every file the game writes is quarantined, and doesn't load).
(allow file-read* file-map-executable (subpath (param "LIBS")))

; ----- preferences: the game's PlayerPrefs; the system's, to read -----
(allow user-preference-read user-preference-write (preference-domain (param "PREFS")))
(allow user-preference-read
       (preference-domain "kCFPreferencesAnyApplication")
       (preference-domain "com.apple.HIToolbox")
       (preference-domain "com.apple.Accessibility")
       (preference-domain "com.apple.universalaccess")
       (preference-domain "com.apple.AppKit")
       (preference-domain "com.apple.coreaudio")
       (preference-domain "com.apple.CoreGraphics")
       (preference-domain "com.apple.mouse")
       (preference-domain "com.apple.trackpad")
       (preference-domain "com.apple.driver.AppleBluetoothMultitouch.mouse")
       (preference-domain "com.apple.driver.AppleBluetoothMultitouch.trackpad")
       (preference-domain "com.apple.GameController")
       ; AppKit's text input reads these at start (refused in the preference sweep, harmless to read).
       (preference-domain "com.apple.speech.recognition.applespeechrecognition.prefs")
       (preference-domain "com.apple.gms.availability")
       (preference-domain (param "BUNDLE")))

; ----- the window, input, sound, the GPU -----
; Launch Services: AppKit checks the app in at its start (without it NSApplication aborts).
; It could also start a program the game wrote; the launcher quarantines every file the game
; writes, which Launch Services won't start, and an app made outside the sandbox (a Workshop
; download) is refused below (Never) (docs/SANDBOX-MACOS.md, "Launch Services"). Not its database's
; changes (com.apple.lsd.modifydb): the game set a URL scheme's handler for the user with it.
; Not fontd (com.apple.fonts): through it the game registered a font of its folder for the user,
; for every app and every login; text draws without it (CoreText reads the fonts' folders).
(allow mach-lookup
       (global-name "com.apple.windowserver.active")
       (global-name "com.apple.windowmanager.server")
       (global-name "com.apple.dock.server")
       (global-name "com.apple.dock.fullscreen")
       (global-name "com.apple.coreservices.launchservicesd")
       (global-name "com.apple.CoreServices.coreservicesd")
       (global-name "com.apple.lsd.mapdb")
       (global-name "com.apple.distributed_notifications@Uv3")
       (global-name "com.apple.pasteboard.1")
       (global-name "com.apple.tsm.uiserver")
       (global-name "com.apple.inputmethodkit.launchagent")
       (global-name "com.apple.inputmethodkit.launcher")
       (global-name "com.apple.inputmethodkit.getxpcendpoint")
       (global-name "com.apple.TextInputMenuAgent")
       (global-name "com.apple.iohideventsystem")
       (global-name "com.apple.backboard.hid-services.xpc")
       (global-name "com.apple.FontObjectsServer")
       (global-name "com.apple.audio.coreaudiod")
       (global-name "com.apple.audio.audiohald")
       (global-name "com.apple.audio.AudioComponentRegistrar")
       (global-name "com.apple.audio.AudioSession")
       (global-name "com.apple.gamepolicyd.app")
       (global-name "com.apple.GameController.gamecontrollerd")
       (global-name "com.apple.window_proxies")
       (global-name "com.apple.MTLCompilerService")
       (global-name "com.apple.PowerManagement.control")
       (global-name "com.apple.colorsync.useragent"))
(allow iokit-open
       (iokit-user-client-class "AGXDeviceUserClient")
       (iokit-user-client-class "AGXSharedUserClient")
       (iokit-user-client-class "IOSurfaceRootUserClient")
       (iokit-user-client-class "IOHIDParamUserClient")
       (iokit-user-client-class "RootDomainUserClient")
       (iokit-user-client-class "AppleUpstreamUserClient")
       (iokit-user-client-class "IOAudioControlUserClient")
       (iokit-user-client-class "IOAudioEngineUserClient"))

; ----- the network -----
; The launcher's socket, at every level (its requests, pages, restarts, the block log).
(allow network-outbound (remote unix-socket (path-literal (param "BROKER"))))
; Relaxed: the internet itself (not this machine's own ports).
(if (equal? (param "LEVEL") "relaxed")
    (begin
      (system-network)
      (allow network-outbound
             (literal "/private/var/run/mDNSResponder")
             (remote ip "*:*"))
      (allow file-read* (literal "/private/etc/resolv.conf") (literal "/private/var/run/resolv.conf")
                        (literal "/Library/Preferences/com.apple.networkd.plist"))
      (allow mach-lookup (global-name "com.apple.SystemConfiguration.configd")
                         (global-name "com.apple.SystemConfiguration.DNSConfiguration")
                         ; .NET's TLS checks certificates through Security.framework, which asks
                         ; securityd (measured: without it every HTTPS request failed with "bad
                         ; certificate format"). The keychains' files stay refused (Never).
                         (global-name "com.apple.SecurityServer"))
      (deny network-outbound (remote ip "localhost:*"))))

; ----- the Workshop's downloads (mods): read and loaded. Steam itself runs in the launcher's
; broker, outside the sandbox: no Mach service, shared memory or file of Steam's here -----
(if (not (equal? (param "WORKSHOP") "/nonexistent/oni-moono-sandbox"))
    (begin
      (allow file-read* file-map-executable (subpath (param "WORKSHOP")))
      (allow file-read* (path-ancestors (param "WORKSHOP")))
      (allow file-test-existence (subpath (param "WORKSHOP")) (path-ancestors (param "WORKSHOP")))))

""";

        /// The rules no folder of the policy's can undo (the last rule that matches decides):
        /// persistence (launch agents, login items, shell start-up files), the policy file's
        /// folder and Moono's installs, the user's keys; no programs, no Apple events.
        public const string Never = """
; ----- never, whatever a folder above allows (the last rule that matches decides) -----
(deny file-write*
      (subpath (home-path "/Library/LaunchAgents"))
      (subpath (home-path "/Library/LaunchDaemons"))
      (subpath (home-path "/Library/Application Support/com.apple.backgroundtaskmanagementagent"))
      (subpath (home-path "/Library/Application Support/oni-moono"))
      (subpath (home-path "/Library/Preferences"))
      (subpath (home-path "/Library/Keychains"))
      (subpath (home-path "/.ssh"))
      (literal (home-path "/.zshrc"))
      (literal (home-path "/.zprofile"))
      (literal (home-path "/.zshenv"))
      (literal (home-path "/.zlogin"))
      (literal (home-path "/.bashrc"))
      (literal (home-path "/.bash_profile"))
      (literal (home-path "/.profile"))
      (subpath (param "PLAYER"))
      (subpath (param "LIBS")))
(deny file-read* file-write*
      (subpath (home-path "/Library/Keychains"))
      (subpath (home-path "/Library/Application Support/oni-moono/sandbox"))
      (subpath (home-path "/.ssh")))
; Launch Services starts an app the game can read, outside the sandbox: an app bundle made
; outside it (Steam writes the Workshop's downloads executable and without a quarantine, a
; mod's folder made before the sandbox) is not readable, but the player's, the game's and the
; input methods' (text input reads them; the system's and those the user installed).
(deny file-read* file-map-executable
      (require-all
       (regex #"\.[aA][pP][pP]$")
       (require-not (subpath (param "PLAYER")))
       (require-not (subpath (param "GAME")))
       (require-not (subpath "/System/Library/Input Methods"))
       (require-not (subpath "/Library/Input Methods"))
       (require-not (subpath (home-path "/Library/Input Methods")))
       (require-not (path-ancestors (param "PLAYER")))
       (require-not (path-ancestors (param "GAME")))))
; No symbolic link of the game's: the launcher follows the links it finds in the game's folder
; at each start (SandboxLinks), so each must be the player's.
(deny file-write-create (vnode-type SYMLINK))
(deny process-exec* process-fork)
(deny appleevent-send)
(deny mach-lookup
      (global-name "com.apple.coreservices.appleevents")
      (global-name "com.apple.tccd")
      (global-name "com.apple.tccd.system"))
""";

        /// An SBPL string: the path in quotes, `\` and `"` escaped. A path with a control
        /// character can't be one (FormatException).
        public static string Quote(string path)
        {
            if (path.Any(char.IsControl)) throw new FormatException($"\"{path}\" holds a control character");
            return "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        static string Absolute(string name, string path)
        {
            if (string.IsNullOrEmpty(path) || path[0] != '/') throw new FormatException($"{name}: \"{path}\" is not a full path");
            if (path.Any(char.IsControl)) throw new FormatException($"{name}: \"{path}\" holds a control character");
            return path.Length > 1 ? path.TrimEnd('/') : path;
        }

        /// The profile's text and its parameters (name, value, name, value…), for
        /// sandbox_init_with_parameters.
        public static (string Text, string[] Parameters) Make(MacProfileInputs i)
        {
            var values = new[]
            {
                Absolute("HOME", i.Home), Absolute("PLAYER", i.PlayerDir), Absolute("GAME", i.GameDir), Absolute("DATA", i.DataDir),
                Absolute("LOGS", i.LogsDir), Absolute("TMP", i.TempDir), Absolute("LIBS", i.LibrariesDir), Absolute("CACHE", i.CacheDir), Absolute("USER_TEMP", i.UserTempDir),
                i.BundleId, i.PrefsDomain, SandboxLevels.Name(i.Level), Absolute("BROKER", i.BrokerSocket),
                i.WorkshopDir != null ? Absolute("WORKSHOP", i.WorkshopDir) : Nowhere,
            };
            if (i.Level == SandboxLevel.Off) throw new ArgumentException("no profile for the level off");
            if (i.BundleId.Length == 0 || i.PrefsDomain.Length == 0 || i.BundleId.Any(char.IsControl) || i.PrefsDomain.Any(char.IsControl))
                throw new FormatException("the bundle identifier and the preferences domain must be names");
            var parameters = new List<string>();
            for (int k = 0; k < ParameterNames.Length; k++) { parameters.Add(ParameterNames[k]); parameters.Add(values[k]); }

            var text = new StringBuilder(Template);
            var folders = (i.Extra ?? []).Select(e => (e.Path, e.Write, e.Why))
                .Concat(i.Folders.Select(f => (f.Path, f.Write, Why: "the policy's folder")));
            bool any = false;
            foreach (var (path, write, why) in folders)
            {
                if (!any) text.Append("; ----- more folders -----\n");
                any = true;
                var quoted = Quote(Absolute("folder", path));
                text.Append($"; {why.Replace('\n', ' ')}\n");
                // Read and run, or modify, as on Windows.
                text.Append(write
                    ? $"(allow file-read* file-write* file-map-executable (subpath {quoted}))\n"
                    : $"(allow file-read* file-map-executable (subpath {quoted}))\n");
                text.Append($"(allow file-read-data (path-ancestors {quoted}))\n");
                text.Append($"(allow file-test-existence (subpath {quoted}) (path-ancestors {quoted}))\n");
            }
            text.Append('\n').Append(Never).Append('\n');
            // Moono's own folders where they are (a test run's in its run home): never written,
            // whatever folder above them the policy shares (the last rule that matches decides).
            foreach (var own in i.Own ?? [])
                text.Append($"(deny file-write* (subpath {Quote(Absolute("own", own))}))\n");
            return (text.ToString(), parameters.ToArray());
        }

        /// A file Launch Services or a person would run (a planted program for later, which is
        /// why a folder holding one is shared to read only, as on Windows): an app or other
        /// bundle that runs, a script or a library, or a file marked executable.
        public static bool IsProgram(string path, Func<string, bool>? executable = null)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".app" or ".command" or ".tool" or ".terminal" or ".workflow" or ".action" or ".scpt" or ".scptd" or ".applescript"
                or ".sh" or ".zsh" or ".bash" or ".dylib" or ".so" or ".bundle" or ".plugin" or ".pkg" or ".mpkg" or ".jar" or ".webloc" or ".inetloc" or ".fileloc")
                return true;
            return (executable ?? IsExecutable)(path);
        }

        static bool IsExecutable(string path)
        {
            if (OperatingSystem.IsWindows()) return false;
            try { return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        /// The first program in `folder` (IsProgram, folders named like a bundle too), or null.
        public static string? FirstProgramIn(string folder, int most = 20000)
        {
            try
            {
                int seen = 0;
                foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    bool directory = Directory.Exists(entry);
                    if (directory ? IsBundleName(entry) : IsProgram(entry)) return entry;
                    if (++seen >= most) return $"more than {most} files, not all checked";
                }
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        static bool IsBundleName(string path) => Path.GetExtension(path).ToLowerInvariant() is ".app" or ".bundle" or ".plugin" or ".framework" or ".workflow" or ".scptd";
    }
}
