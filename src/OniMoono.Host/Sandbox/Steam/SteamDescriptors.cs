#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace OniMoono.Host.Sandbox.Steam
{
    /// What a parameter of a Steam export is (tools/SteamBroker/gen.py decides it from the SDK's
    /// steam_api.json): a value, the interface it is called on, or a pointer the stand-in copies
    /// across: a string or struct read, a struct written (or read and written), an array counted
    /// by another parameter (or a fixed count), or a text buffer. Unsupported: a pointer the
    /// stand-in can't carry (a pointer to pointers, a callback, an object of Steam's), so the
    /// export can't be forwarded.
    internal enum ParamKind { Value, Self, InString, InFixed, InOutFixed, OutFixed, InArray, InOutArray, OutArray, OutString, Unsupported }

    /// What an export returns: nothing, a value (up to 8 bytes), a string Steam keeps, a pointer
    /// to one of Steam's objects (never carried), or a struct by value.
    internal enum RetKind { Void, Value, String, Pointer, Struct }

    /// One parameter: `Count` the index of the parameter counting it (-1: none), `Fixed` a count
    /// the SDK fixes, `Elem` an element's size in bytes, or `Type` the Steamworks.NET struct whose
    /// native size it is; `Abi` the value's size in its slot (0: a Steamworks.NET value type).
    internal sealed record ParamDef(string Name, ParamKind Kind, int Count, int Fixed, int Elem, string? Type, int Abi)
    {
        public bool Reads => Kind is ParamKind.InString or ParamKind.InFixed or ParamKind.InOutFixed or ParamKind.InArray or ParamKind.InOutArray;
        public bool Writes => Kind is ParamKind.InOutFixed or ParamKind.OutFixed or ParamKind.InOutArray or ParamKind.OutArray or ParamKind.OutString;
        public bool Counted => Kind is ParamKind.InArray or ParamKind.InOutArray or ParamKind.OutArray or ParamKind.OutString;
    }

    /// One export: its name, the interface whose method it is (null: one of steam_api's own
    /// functions), its parameters, what it returns (`RetType`: the struct), the call result it
    /// starts (the SDK's callresult) and its managed declaration in Steamworks.NET.
    internal sealed record ExportDef(string Name, string? Interface, ParamDef[] Params, RetKind Ret, string? RetType, string? CallResult, string Declaration)
    {
        /// Whether the stand-in can carry the call to the broker: every pointer is one it copies,
        /// and it returns no pointer to Steam's own objects.
        public bool Carried => Ret != RetKind.Pointer && Array.TrueForAll(Params, p => p.Kind != ParamKind.Unsupported);
    }

    /// A public interface: its class, version string, flat accessors and its exports in vtable
    /// order (-1 for a method not bound): MSVC's (Windows) and the Itanium C++ ABI's (Linux,
    /// macOS), which differ where a method has overloads.
    internal sealed record InterfaceDef(string Class, string Version, string[] Accessors, int[] VTable, int[] VTableItanium)
    {
        /// The order on this system.
        public int[] VTableHere => OperatingSystem.IsWindows() ? VTable : VTableItanium;
    }

    /// An export's return, whatever its type (structs up to 64 bytes).
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    internal struct SteamReturn
    {
        public ulong Value;
    }

    internal static partial class SteamExports
    {
        static Dictionary<string, int>? byName;

        /// The export's index, or -1.
        public static int IndexOf(string name)
        {
            if (byName == null)
            {
                var map = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < All.Length; i++) map[All[i].Name] = i;
                byName = map;
            }
            return byName.TryGetValue(name, out var index) ? index : -1;
        }

        /// The native size of a Steamworks.NET struct the descriptors name (set by the host from
        /// Steamworks.NET's own types; tests set their own).
        public static Func<string, int> SizeOf = _ => throw new InvalidOperationException("SteamExports.SizeOf is not set");

        /// A parameter's element size in bytes.
        public static int ElementSize(ParamDef p) => p.Elem > 0 ? p.Elem : p.Type != null ? SizeOf(p.Type) : 1;

        /// The interface a known public version string names, or null (anything else, Steam's
        /// internal ones included, is never answered).
        public static InterfaceDef? InterfaceFor(string version)
        {
            foreach (var i in Interfaces)
                if (i.Version == version) return i;
            return null;
        }

        /// The exports the stand-in answers in the game (the broker refuses a `local` row without one).
        public static readonly string[] LocalNames =
        [
            "SteamAPI_Init", "SteamAPI_Shutdown", "SteamAPI_RestartAppIfNecessary", "SteamAPI_IsSteamRunning", "SteamAPI_GetHSteamPipe",
            "SteamAPI_GetHSteamUser", "SteamAPI_ReleaseCurrentThreadMemory", "SteamAPI_RunCallbacks", "SteamClient", "SteamInternal_CreateInterface",
            "SteamInternal_FindOrCreateUserInterface", "SteamAPI_ManualDispatch_Init", "SteamAPI_ManualDispatch_RunFrame",
            "SteamAPI_ManualDispatch_GetNextCallback", "SteamAPI_ManualDispatch_FreeLastCallback", "SteamAPI_ManualDispatch_GetAPICallResult",
            "SteamAPI_ISteamClient_SetWarningMessageHook", "SteamAPI_ISteamUtils_GetAppID", "SteamAPI_ISteamUtils_GetSteamUILanguage",
            "SteamAPI_ISteamUtils_IsOverlayEnabled", "SteamAPI_ISteamUtils_IsSteamChinaLauncher", "SteamAPI_ISteamUtils_IsSteamRunningOnSteamDeck",
            "SteamAPI_ISteamInput_RunFrame", "SteamAPI_ISteamInput_GetConnectedControllers", "SteamAPI_ISteamInput_GetDigitalActionData",
            "SteamAPI_ISteamInput_GetAnalogActionData", "SteamAPI_ISteamInput_GetInputTypeForHandle", "SteamAPI_ISteamNetworkingSockets_RunCallbacks",
            "SteamAPI_ISteamNetworkingSockets_ReceiveMessagesOnConnection", "SteamAPI_ISteamNetworkingSockets_ReceiveMessagesOnPollGroup",
            "SteamAPI_SteamNetworkingMessage_t_Release", "SteamAPI_ISteamNetworking_IsP2PPacketAvailable", "SteamAPI_ISteamNetworking_ReadP2PPacket",
            "SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel",
        ];

        /// Whether the stand-in answers export `i` itself (its GetISteam* lookups included).
        public static bool Answers(int i)
        {
            var name = SteamExports.All[i].Name;
            return Array.IndexOf(LocalNames, name) >= 0 || name.StartsWith("SteamAPI_ISteamClient_GetISteam", StringComparison.Ordinal);
        }

        /// What a refused call returns: zero (false, null, no handle, k_EResultNone), but where
        /// zero means success or a valid handle: "no license", "invalid ticket", "voice not
        /// started", and the invalid query and update handles.
        public static ulong RefusedValue(int export) => All[export].Name switch
        {
            "SteamAPI_ISteamUser_UserHasLicenseForApp" or "SteamAPI_ISteamGameServer_UserHasLicenseForApp" => 1, // k_EUserHasLicenseResultDoesNotHaveLicense
            "SteamAPI_ISteamUser_BeginAuthSession" or "SteamAPI_ISteamGameServer_BeginAuthSession" => 1, // k_EBeginAuthSessionResultInvalidTicket
            "SteamAPI_ISteamUser_GetAvailableVoice" or "SteamAPI_ISteamUser_GetVoice" or "SteamAPI_ISteamUser_DecompressVoice" => 1, // k_EVoiceResultNotInitialized
            "SteamAPI_ISteamUGC_CreateQueryUserUGCRequest" or "SteamAPI_ISteamUGC_CreateQueryAllUGCRequestPage" or "SteamAPI_ISteamUGC_CreateQueryAllUGCRequestCursor"
                or "SteamAPI_ISteamUGC_CreateQueryUGCDetailsRequest" or "SteamAPI_ISteamUGC_StartItemUpdate" or "SteamAPI_ISteamRemoteStorage_CreatePublishedFileUpdateRequest"
                or "SteamAPI_ISteamRemoteStorage_FileWriteStreamOpen" => ulong.MaxValue, // k_UGCQueryHandleInvalid and the like
            _ => 0,
        };

        /// ISteamClient's version (Steamworks.NET's STEAMCLIENT_INTERFACE_VERSION): the only
        /// object SteamInternal_CreateInterface answers.
        public const string ClientVersion = "SteamClient020";
    }
}
