#!/usr/bin/env python3
"""Generates the sandbox's Steam stand-in (docs/SANDBOX.md, "Steam"): what the game's
Steamworks.NET binds in steam_api64, answered by Moono instead of Valve's library, which the
sandboxed game never loads.

Inputs: Steamworks.NET's bindings (src/ThirdParty/Steamworks.NET/Runtime/autogen/NativeMethods.cs,
the same 20.1.0 the game ships) for each export's name and managed signature (the ABI the game
calls it with), and the Steamworks SDK's steam_api.json (cache/steamworks.net/CodeGen/steam, SDK
1.53a, the one that Steamworks.NET was generated from) for what each pointer is: a string, a struct
read or written, an array and the parameter that counts it. The exports of the separate
sdkencryptedappticket library are not Steam's connection and are left alone.

Outputs, written into src/OniMoono.Host/Sandbox/Steam/:
  SteamExports.g.cs  each export's name, interface and parameters (plain .NET: the tests and
                     the broker read it), and the interfaces' version strings and method order;
  SteamStubs.g.cs    the game side's entry points ([UnmanagedCallersOnly], one per export, with
                     the managed signature's ABI) and the broker side's typed calls of Valve's;
  moono_steam_api64.dll  a PE32+ library with no imports whose exports are those names, each a
                     jump through a slot the game fills with its entry point (an empty slot
                     returns zero);
  libmoono_steam_api.so     the same as an ELF shared object (Linux x86-64, System V);
  libmoono_steam_api.dylib  the same as a Mach-O dylib (macOS arm64, AAPCS64), signed ad hoc as
                     ld64 signs what it links (arm64 code must be signed to run).

  gen.py [--check]   --check: exit 1 when the files differ from what would be written.
"""

import json, os, re, struct, sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
NATIVE_METHODS = os.path.join(ROOT, "src/ThirdParty/Steamworks.NET/Runtime/autogen/NativeMethods.cs")


def _steam_api_json():
    """The SDK's description: this checkout's cache/, else the main checkout's (a worktree)."""
    import subprocess

    for root in (
        ROOT,
        os.path.dirname(
            os.path.abspath(subprocess.run(["git", "-C", ROOT, "rev-parse", "--git-common-dir"], capture_output=True, text=True).stdout.strip() or ROOT)
        ),
    ):
        path = os.path.join(root, "cache/steamworks.net/CodeGen/steam/steam_api.json")
        if os.path.exists(path):
            return path
    sys.exit("gen.py: no cache/steamworks.net (git clone https://github.com/rlabrecque/Steamworks.NET cache/steamworks.net, commit 53d17180)")


STEAM_API_JSON = None
OUT = os.path.join(ROOT, "src/OniMoono.Host/Sandbox/Steam")
DLL_NAME = "moono_steam_api64.dll"
SO_NAME = "libmoono_steam_api.so"
DYLIB_NAME = "libmoono_steam_api.dylib"

# ---------------------------------------------------------------------------------------------
# Steamworks.NET's bindings


def split_params(text):
    """Parameters at the top level (commas inside [] and () belong to attributes)."""
    out, depth, cur = [], 0, ""
    for ch in text:
        if ch in "[(":
            depth += 1
        elif ch in "])":
            depth -= 1
        if ch == "," and depth == 0:
            out.append(cur.strip())
            cur = ""
        else:
            cur += ch
    if cur.strip():
        out.append(cur.strip())
    return out


def parse_bindings(path):
    src = open(path, encoding="utf-8").read()
    # Bindings compiled out of the game's build (the PS3's).
    src = re.sub(r"#if _PS3\n.*?#endif\n", "", src, flags=re.S)
    pattern = re.compile(
        r'\[DllImport\((?P<lib>\w+), EntryPoint = "(?P<entry>\w+)"[^\]]*\]\s*'
        r'(?P<retattr>\[return: [^\]]*\]\s*)?'
        r'public static extern (?P<ret>[\w.\[\]]+) (?P<name>\w+)\((?P<params>[^;]*)\);'
    )
    bindings = []
    for m in pattern.finditer(src):
        if m.group("lib") != "NativeLibraryName":
            continue
        params = []
        for p in split_params(m.group("params")):
            lead = re.match(r"^((?:\[[^\]]*\]\s*)*)(.*)$", p, re.S)
            attrs, rest = lead.group(1).strip(), lead.group(2).strip()
            words = rest.split()
            mod = words[0] if words[0] in ("out", "ref", "in") else ""
            if mod:
                words = words[1:]
            params.append({"attrs": attrs, "mod": mod, "type": words[0], "name": words[1]})
        bindings.append(
            {
                "entry": m.group("entry"),
                "ret": m.group("ret"),
                "retattr": (m.group("retattr") or "").strip(),
                "params": params,
                "signature": re.sub(r"\s+", " ", m.group(0).split("public static extern ", 1)[1]).rstrip(";"),
            }
        )
    return bindings


# Steamworks.NET's delegates: function pointers into the game, never carried to the broker.
CALLBACKS = {"SteamAPIWarningMessageHook_t", "SteamInputActionEventCallbackPointer", "FSteamNetworkingSocketsDebugOutput", "SteamAPI_CheckCallbackRegistered_t"}

# C# types the game passes as themselves (blittable); bool and char are marshaled as one byte.
PRIMITIVES = {"byte": 1, "sbyte": 1, "short": 2, "ushort": 2, "int": 4, "uint": 4, "long": 8, "ulong": 8, "float": 4, "double": 8}


def abi_type(t, mod, attrs):
    """The C# type a parameter or return has at the native boundary."""
    if mod or t.endswith("[]") or t in ("IntPtr", "InteropHelp.UTF8StringHandle") or t in CALLBACKS:
        return "nint"
    if t == "bool":
        return "byte"  # every bool in the bindings is MarshalAs(I1)
    if t == "char":
        return "byte"  # ANSI char (int8 in the SDK)
    if t in PRIMITIVES:
        return t
    return "Steamworks." + t


# ---------------------------------------------------------------------------------------------
# The SDK's description


C_PRIMITIVE_SIZES = {
    "bool": 1,
    "char": 1,
    "unsigned char": 1,
    "signed char": 1,
    "short": 2,
    "unsigned short": 2,
    "int": 4,
    "unsigned int": 4,
    "long long": 8,
    "unsigned long long": 8,
    "float": 4,
    "double": 8,
    "uint64_steamid": 8,
    "uint64_gameid": 8,
    "CSteamID": 8,
    "CGameID": 8,
    "size_t": 8,
}

# Counts the SDK names by constant (out_array_count).
CONSTANTS = {
    "STEAM_INPUT_MAX_COUNT": 16,
    "STEAM_INPUT_MAX_ACTIVE_LAYERS": 16,
    "STEAM_INPUT_MAX_ORIGINS": 8,
    "STEAM_CONTROLLER_MAX_COUNT": 16,
    "STEAM_CONTROLLER_MAX_ACTIVE_LAYERS": 16,
    "STEAM_CONTROLLER_MAX_ORIGINS": 8,
}


class Sdk:
    def __init__(self, path):
        j = json.load(open(path, encoding="utf-8"))
        self.typedefs = {t["typedef"]: t["type"] for t in j["typedefs"]}
        self.enums = {e["enumname"] for e in j["enums"]}
        for i in j["interfaces"]:
            for e in i.get("enums", []):
                self.enums.add(e["enumname"])
        self.structs = {s["struct"] for s in j["structs"]} | {s["struct"] for s in j["callback_structs"]}
        self.interfaces = j["interfaces"]
        self.methods = {}  # flat name -> (interface, method)
        for i in j["interfaces"]:
            for m in i["methods"]:
                self.methods[m["methodname_flat"]] = (i, m)
        for s in j["structs"] + j["callback_structs"]:
            for m in s.get("methods", []):
                self.methods[m["methodname_flat"]] = ({"classname": s["struct"], "struct": True}, m)
        self.accessors = {}
        for i in j["interfaces"]:
            for a in i.get("accessors", []):
                self.accessors[a["name_flat"]] = (i["classname"], a["kind"])

    def resolve(self, t):
        t = t.strip()
        for _ in range(5):
            if t in self.typedefs:
                t = self.typedefs[t]
        return t

    def scalar_size(self, t):
        """The size of a scalar the SDK names (typedefs and enums), else None."""
        t = self.resolve(t)
        if t in C_PRIMITIVE_SIZES:
            return C_PRIMITIVE_SIZES[t]
        if t in self.enums or t.split("::")[-1] in self.enums:
            return 4
        return None


# Parameter kinds (SteamDescriptors.cs's ParamKind, in this order).
KINDS = ["Value", "Self", "InString", "InFixed", "InOutFixed", "OutFixed", "InArray", "InOutArray", "OutArray", "OutString", "Unsupported"]

# Pointers the SDK's description doesn't size, sized here by hand: "Export.param" -> (kind, count
# parameter or fixed count, element size or Steamworks type). Reviewed against the SDK headers.
MANUAL = {
    "SteamAPI_ISteamNetworking_SendP2PPacket.pubData": ("InArray", "cubData", 1),
    "SteamAPI_ISteamNetworking_ReadP2PPacket.pubDest": ("OutArray", "cubDest", 1),
    "SteamAPI_ISteamNetworkingSockets_SendMessageToConnection.pData": ("InArray", "cbData", 1),
    "SteamAPI_ISteamNetworkingMessages_SendMessageToUser.pubData": ("InArray", "cubData", 1),
    "SteamAPI_ISteamNetworkingSockets_ConnectP2P.pOptions": ("InArray", "nOptions", "SteamNetworkingConfigValue_t"),
    "SteamAPI_ISteamNetworkingSockets_CreateListenSocketP2P.pOptions": ("InArray", "nOptions", "SteamNetworkingConfigValue_t"),
    "SteamAPI_ISteamNetworkingSockets_CreateListenSocketIP.pOptions": ("InArray", "nOptions", "SteamNetworkingConfigValue_t"),
    "SteamAPI_ISteamNetworkingSockets_ConnectByIPAddress.pOptions": ("InArray", "nOptions", "SteamNetworkingConfigValue_t"),
    "SteamAPI_ISteamNetworkingSockets_ConnectToHostedDedicatedServer.pOptions": ("InArray", "nOptions", "SteamNetworkingConfigValue_t"),
    "SteamAPI_ISteamNetworkingSockets_CreateHostedDedicatedServerListenSocket.pOptions": ("InArray", "nOptions", "SteamNetworkingConfigValue_t"),
    "SteamAPI_ISteamNetworkingSockets_ConnectP2PCustomSignaling.pOptions": ("InArray", "nOptions", "SteamNetworkingConfigValue_t"),
    "SteamAPI_ISteamNetworkingSockets_CreateListenSocketP2PFakeIP.pOptions": ("InArray", "nOptions", "SteamNetworkingConfigValue_t"),
    "SteamAPI_ISteamNetworkingSockets_GetConnectionRealTimeStatus.pLanes": ("OutArray", "nLanes", "SteamNetConnectionRealTimeLaneStatus_t"),
    "SteamAPI_ISteamNetworkingUtils_ConvertPingLocationToString.pszBuf": ("OutString", "cchBufSize", 1),
    "SteamAPI_ISteamRemoteStorage_UGCRead.pvData": ("OutArray", "cubDataToRead", 1),
    "SteamAPI_ISteamUtils_GetImageRGBA.pubDest": ("OutArray", "nDestBufferSize", 1),
    "SteamAPI_ISteamUtils_GetEnteredGamepadTextInput.pchText": ("OutString", "cchText", 1),
    "SteamAPI_ISteamApps_GetCurrentBetaName.pchName": ("OutString", "cchNameBufferSize", 1),
    "SteamAPI_ISteamApps_GetLaunchCommandLine.pszCommandLine": ("OutString", "cubCommandLine", 1),
    "SteamAPI_ISteamApps_GetAppInstallDir.pchFolder": ("OutString", "cchFolderBufferSize", 1),
    "SteamAPI_ISteamUser_GetAuthSessionTicket.pTicket": ("OutArray", "cbMaxTicket", 1),
    "SteamAPI_ISteamUser_BeginAuthSession.pAuthTicket": ("InArray", "cbAuthTicket", 1),
    "SteamAPI_ISteamUGC_GetQueryUGCResult.pDetails": ("OutFixed", None, "SteamUGCDetails_t"),
    "SteamAPI_ISteamUGC_GetQueryUGCChildren.pvecPublishedFileID": ("OutArray", "cMaxEntries", "PublishedFileId_t"),
    "SteamAPI_ISteamUGC_GetSubscribedItems.pvecPublishedFileID": ("OutArray", "cMaxEntries", "PublishedFileId_t"),
    "SteamAPI_ISteamUGC_CreateQueryUGCDetailsRequest.pvecPublishedFileID": ("InArray", "unNumPublishedFileIDs", "PublishedFileId_t"),
    "SteamAPI_ISteamFriends_GetFriendGamePlayed.pFriendGameInfo": ("OutFixed", None, "FriendGameInfo_t"),
    "SteamAPI_ISteamMatchmaking_GetLobbyDataByIndex.pchKey": ("OutString", "cchKeyBufferSize", 1),
    "SteamAPI_ISteamMatchmaking_GetLobbyDataByIndex.pchValue": ("OutString", "cchValueBufferSize", 1),
    "SteamAPI_ISteamMatchmaking_SendLobbyChatMsg.pvMsgBody": ("InArray", "cubMsgBody", 1),
    "SteamAPI_ISteamMatchmaking_GetLobbyChatEntry.pvData": ("OutArray", "cubData", 1),
    "SteamAPI_ISteamUserStats_GetAchievementAndUnlockTime.pbAchieved": ("OutFixed", None, 1),
}

# Bindings missing from the SDK's description (steam_api.h's own functions): their parameters.
# Each is answered in the game or refused; none is forwarded with pointers.
HAND = {
    "SteamAPI_ManualDispatch_GetNextCallback": ["Value", "OutFixed:CallbackMsg_t"],
    "SteamAPI_ManualDispatch_GetAPICallResult": ["Value", "Value", "Unsupported", "Value", "Value", "OutFixed:1"],
}


def classify(sdk, binding):
    """(params, ret, interface, call result) for one binding: each parameter's kind, ABI type,
    and count or size."""
    entry = binding["entry"]
    managed = binding["params"]
    found = sdk.methods.get(entry)
    params = []
    interface = None
    callresult = None
    flat_params = None
    if found:
        iface, method = found
        interface = iface["classname"]
        callresult = method.get("callresult")
        flat_params = [{"paramname": "self", "paramtype": interface + " *", "self": True}] + method["params"]
        if len(flat_params) != len(managed):
            flat_params = None
    ret_type = binding["ret"]
    ret_abi = abi_type(ret_type, "", binding["retattr"])
    for k, p in enumerate(managed):
        abi = abi_type(p["type"], p["mod"], p["attrs"])
        d = {"name": p["name"], "abi": abi, "kind": "Value", "count": -1, "fixed": 0, "elem": 0, "type": None}
        is_pointer = abi == "nint"
        if p["type"] in CALLBACKS:
            d["kind"] = "Unsupported"
            params.append(d)
            continue
        if not is_pointer:
            params.append(d)
            continue
        if flat_params is None:
            hand = HAND.get(entry)
            spec = hand[k] if hand else "Unsupported"
            kind, _, size = spec.partition(":")
            d["kind"] = kind
            if size:
                if size.isdigit():
                    d["elem"] = int(size)
                else:
                    d["type"] = size
            params.append(d)
            continue
        fp = flat_params[k]
        if fp.get("self"):
            d["kind"] = "Self" if not found[0].get("struct") else "InOutFixed"
            if found[0].get("struct"):
                d["type"] = interface
            params.append(d)
            continue
        ctype = fp.get("paramtype_flat", fp["paramtype"]).strip()
        manual = MANUAL.get(entry + "." + p["name"])
        names = [q["paramname"] for q in flat_params]
        if manual:
            kind, count, elem = manual
            d["kind"] = kind
            if isinstance(count, str):
                d["count"] = names.index(count)
            if isinstance(elem, int):
                d["elem"] = elem
            else:
                d["type"] = elem
            params.append(d)
            continue
        const = ctype.startswith("const ")
        base = ctype[6:] if const else ctype
        pointee = base.rstrip("*& ").strip()
        stars = base.count("*")
        is_ref = base.endswith("&")
        if pointee in ("char",) and const and stars == 1:
            d["kind"] = "InString"
        elif "out_string_count" in fp and pointee == "char" and stars == 1:
            d["kind"] = "OutString"
            d["count"] = names.index(fp["out_string_count"])
            d["elem"] = 1
            if abi_type(managed[d["count"]]["type"], managed[d["count"]]["mod"], "") == "nint":
                d["kind"] = "Unsupported"  # counted by a pointer
        elif stars + (1 if is_ref else 0) == 1 and pointee not in ("void", "char", "uint8") and not pointee.startswith("ISteam"):
            size = sdk.scalar_size(pointee)
            if size is not None:
                d["elem"] = size
            elif pointee in sdk.structs or pointee in ("SteamNetworkingIdentity", "SteamNetworkingIPAddr", "SteamNetworkPingLocation_t", "SteamIPAddress_t"):
                d["type"] = pointee
            else:
                d["kind"] = "Unsupported"
                params.append(d)
                continue
            if "array_count" in fp or "out_array_count" in fp:
                count = fp.get("out_array_count") or fp.get("array_count")
                if count in CONSTANTS:
                    d["fixed"] = CONSTANTS[count]
                elif count in names:
                    d["count"] = names.index(count)
                else:
                    d["kind"] = "Unsupported"
                    params.append(d)
                    continue
                d["kind"] = "InArray" if const else ("OutArray" if "out_array_count" in fp else "InOutArray")
                if d["count"] >= 0 and abi_type(managed[d["count"]]["type"], managed[d["count"]]["mod"], "") == "nint":
                    d["kind"] = "Unsupported"  # counted by a pointer
            elif const:
                d["kind"] = "InFixed"
            elif p["mod"] == "out" or "out_struct" in fp:
                d["kind"] = "OutFixed"
            else:
                d["kind"] = "InOutFixed"
        else:
            d["kind"] = "Unsupported"
        params.append(d)
    # Return
    ret = {"abi": ret_abi, "kind": "Value"}
    if ret_type == "void":
        ret["kind"] = "Void"
    elif ret_abi == "nint":
        rt = ""
        if found:
            rt = found[1].get("returntype_flat", found[1]["returntype"]).strip()
        ret["kind"] = "String" if rt == "const char *" else "Pointer"
    elif ret_abi.startswith("Steamworks.") and ret_type in ("InputMotionData_t", "InputDigitalActionData_t", "InputAnalogActionData_t", "SteamIPAddress_t"):
        ret["kind"] = "Struct"
    return params, ret, interface, callresult


def vtable_order(methods):
    """An interface's methods in MSVC's vtable order: declaration order, but overloads of one
    name grouped at the first one's place in reverse order."""
    order, seen = [], set()
    for m in methods:
        if m["methodname"] in seen:
            continue
        seen.add(m["methodname"])
        group = [x for x in methods if x["methodname"] == m["methodname"]]
        order.extend(reversed(group) if len(group) > 1 else group)
    return order


def vtable_order_itanium(methods):
    """An interface's methods in the Itanium C++ ABI's vtable order (GCC and Clang, Linux and
    macOS): declaration order, overloads included."""
    return list(methods)


def cs_string(s):
    return '"' + s.replace("\\", "\\\\").replace('"', '\\"') + '"' if s is not None else "null"


def write_exports(sdk, bindings, rows):
    lines = [
        "// <auto-generated> tools/SteamBroker/gen.py from Steamworks.NET 20.1.0's NativeMethods.cs and the",
        "// Steamworks SDK 1.53a's steam_api.json. Don't edit: change gen.py and run it again.",
        "#nullable enable",
        "namespace OniMoono.Host.Sandbox.Steam",
        "{",
        "    internal static partial class SteamExports",
        "    {",
        f"        public const int Count = {len(rows)};",
        '        public const string Sdk = "1.53a", Bindings = "Steamworks.NET 20.1.0";',
        "",
        "        /// Each export Steamworks.NET binds in steam_api64, in the stand-in's order.",
        "        public static readonly ExportDef[] All =",
        "        [",
    ]
    for i, (b, params, ret, iface, callresult) in enumerate(rows):
        ps = ", ".join(
            f"new({cs_string(p['name'])}, ParamKind.{p['kind']}, {p['count']}, {p['fixed']}, {p['elem']}, {cs_string(p['type'])}, {abi_size_expr(p['abi'])})"
            for p in params
        )
        lines.append(
            f"            new({cs_string(b['entry'])}, {cs_string(iface)}, [{ps}], RetKind.{ret['kind']}, {cs_string(ret['abi'] if ret['kind'] == 'Struct' else None)}, {cs_string(callresult)}, {cs_string(b['signature'])}),"
        )
    lines += ["        ];", ""]
    # Interfaces: version strings and vtables.
    lines += [
        "        /// The public interfaces: class, version string (Steamworks.NET's), and the exports in",
        "        /// their vtable's order (-1: a method Steamworks.NET doesn't bind): MSVC's (Windows) and",
        "        /// the Itanium C++ ABI's (Linux, macOS).",
        "        public static readonly InterfaceDef[] Interfaces =",
        "        [",
    ]
    index = {b["entry"]: i for i, (b, *_rest) in enumerate(rows)}
    for iface in sdk.interfaces:
        version = iface.get("version_string")
        if iface["classname"] == "ISteamClient":
            version = "SteamClient020"  # Steamworks.NET's STEAMCLIENT_INTERFACE_VERSION
        elif not version or not any(a["kind"] in ("user", "global") for a in iface.get("accessors", [])):
            continue  # an object of Steam's, or a game server's interface: no token
        slots = ", ".join(str(index.get(m["methodname_flat"], -1)) for m in vtable_order(iface["methods"]))
        itanium = ", ".join(str(index.get(m["methodname_flat"], -1)) for m in vtable_order_itanium(iface["methods"]))
        accessors = ", ".join(cs_string(a["name_flat"]) for a in iface.get("accessors", []) if a["kind"] in ("user", "global"))
        lines.append(f"            new({cs_string(iface['classname'])}, {cs_string(version)}, [{accessors}], [{slots}], [{itanium}]),")
    lines += ["        ];", "    }", "}", ""]
    return "\n".join(lines)


def abi_size_expr(abi):
    if abi == "nint":
        return "8"
    if abi in PRIMITIVES:
        return str(PRIMITIVES[abi])
    return "0"  # a Steamworks value type: its size at run time (SteamDescriptors)


def write_stubs(rows):
    lines = [
        "// <auto-generated> tools/SteamBroker/gen.py. Don't edit: change gen.py and run it again.",
        "#nullable enable",
        "using System.Runtime.CompilerServices;",
        "using System.Runtime.InteropServices;",
        "",
        "namespace OniMoono.Host.Sandbox.Steam",
        "{",
        "    /// The game side's entry points, one per export with the ABI Steamworks.NET calls it",
        "    /// with: each copies its arguments to slots and asks SteamStandIn.Call; and the broker",
        "    /// side's typed calls of Valve's export from the same slots.",
        "    internal static unsafe class SteamStubs",
        "    {",
        "        public static nint[] EntryPoints() =>",
        "        [",
    ]
    for i, (b, params, ret, *_r) in enumerate(rows):
        sig = ", ".join([p["abi"] for p in params] + [ret_cs(ret)])
        lines.append(f"            (nint)(delegate* unmanaged[Cdecl]<{sig}>)&E{i},")
    lines += ["        ];", ""]
    for i, (b, params, ret, *_r) in enumerate(rows):
        n = max(1, len(params))
        args = ", ".join(f"{p['abi']} p{k}" for k, p in enumerate(params))
        body = [f"ulong* a = stackalloc ulong[{n}];"]
        for k, p in enumerate(params):
            body.append(f"a[{k}] = 0; *({p['abi']}*)(a + {k}) = p{k};")
        body.append("SteamReturn r = default;")
        body.append(f"SteamStandIn.Call({i}, a, &r);")
        if ret["kind"] != "Void":
            body.append(f"return *({ret_cs(ret)}*)&r;")
        lines.append(f"        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] // {b['entry']}")
        lines.append(f"        static {ret_cs(ret)} E{i}({args}) {{ {' '.join(body)} }}")
    lines += [
        "",
        "        /// Valve's export `fn` called with the slots `a`; its return in `r`.",
        "        public static void Invoke(int export, nint fn, ulong* a, SteamReturn* r)",
        "        {",
        "            switch (export)",
        "            {",
    ]
    for i, (b, params, ret, *_r) in enumerate(rows):
        sig = ", ".join([p["abi"] for p in params] + [ret_cs(ret)])
        call = f"((delegate* unmanaged[Cdecl]<{sig}>)fn)(" + ", ".join(f"*({p['abi']}*)(a + {k})" for k, p in enumerate(params)) + ")"
        if ret["kind"] == "Void":
            lines.append(f"                case {i}: {call}; break;")
        else:
            lines.append(f"                case {i}: *({ret_cs(ret)}*)r = {call}; break;")
    lines += ["            }", "        }", "    }", "}", ""]
    return "\n".join(lines)


def ret_cs(ret):
    return "void" if ret["kind"] == "Void" else ret["abi"]


# ---------------------------------------------------------------------------------------------
# The library


def write_dll(names):
    """A PE32+ DLL with no imports and no relocations: per export, `mov rax, [rip+slot]; test
    rax, rax; jz zero; jmp rax; zero: xor eax, eax; pxor xmm0, xmm0; ret`; the slots in .data;
    MoonoSteam_Slots returns their address and MoonoSteam_Count their number."""
    FILE_ALIGN, SECT_ALIGN, HEADERS, TEXT = 0x200, 0x1000, 0x400, 0x1000
    align = lambda n, a: (n + a - 1) // a * a
    code = bytearray()
    starts, fixups = {}, []
    for k, name in enumerate(names):
        while len(code) % 16:
            code.append(0xCC)
        starts[name] = len(code)
        code += bytes([0x48, 0x8B, 0x05]) + b"\0\0\0\0"  # mov rax, [rip+disp32]
        fixups.append((len(code) - 4, len(code), k * 8))
        code += bytes([0x48, 0x85, 0xC0])  # test rax, rax
        code += bytes([0x74, 0x02])  # jz +2
        code += bytes([0xFF, 0xE0])  # jmp rax
        code += bytes([0x31, 0xC0, 0x66, 0x0F, 0xEF, 0xC0, 0xC3])  # xor eax,eax; pxor xmm0,xmm0; ret
    extra = {}
    for name in ("MoonoSteam_Slots", "MoonoSteam_Count"):
        while len(code) % 16:
            code.append(0xCC)
        extra[name] = len(code)
        if name == "MoonoSteam_Slots":
            code += bytes([0x48, 0x8D, 0x05]) + b"\0\0\0\0"  # lea rax, [rip+disp32]
            fixups.append((len(code) - 4, len(code), 0))
            code += bytes([0xC3])
        else:
            code += bytes([0xB8]) + struct.pack("<I", len(names)) + bytes([0xC3])  # mov eax, n; ret
    starts.update(extra)
    exported = sorted(starts)  # the export name table is sorted (GetProcAddress searches it)
    RDATA = TEXT + align(len(code), SECT_ALIGN)
    rdata = bytearray()
    name_rva = RDATA + len(rdata)
    rdata += DLL_NAME.encode() + b"\0"
    name_rvas = []
    for name in exported:
        name_rvas.append(RDATA + len(rdata))
        rdata += name.encode() + b"\0"
    while len(rdata) % 4:
        rdata.append(0)
    functions_rva = RDATA + len(rdata)
    rdata += b"".join(struct.pack("<I", TEXT + starts[n]) for n in exported)
    names_rva = RDATA + len(rdata)
    rdata += b"".join(struct.pack("<I", r) for r in name_rvas)
    ordinals_rva = RDATA + len(rdata)
    rdata += b"".join(struct.pack("<H", i) for i in range(len(exported)))
    while len(rdata) % 4:
        rdata.append(0)
    export_rva = RDATA + len(rdata)
    rdata += struct.pack("<IIHHIIIIIII", 0, 0, 0, 0, name_rva, 1, len(exported), len(exported), functions_rva, names_rva, ordinals_rva)
    DATA = RDATA + align(len(rdata), SECT_ALIGN)
    slots_size = len(names) * 8
    for at, end, offset in fixups:
        struct.pack_into("<i", code, at, DATA + offset - (TEXT + end))
    size_of_image = DATA + align(slots_size, SECT_ALIGN)
    text_raw = align(len(code), FILE_ALIGN)
    rdata_raw = align(len(rdata), FILE_ALIGN)
    dos = bytearray(64)
    dos[0:2] = b"MZ"
    struct.pack_into("<I", dos, 0x3C, 64)
    coff = struct.pack("<HHIIIHH", 0x8664, 3, 0, 0, 0, 0xF0, 0x2022)
    opt = struct.pack(
        "<HBBIIIIIQIIHHHHHHIIIIHHQQQQII",
        0x20B,
        14,
        0,
        text_raw,
        rdata_raw,
        0,
        0,
        TEXT,
        0x180000000,
        SECT_ALIGN,
        FILE_ALIGN,
        6,
        0,
        0,
        0,
        6,
        0,
        0,
        size_of_image,
        HEADERS,
        0,
        3,
        0x0160,
        0x100000,
        0x1000,
        0x100000,
        0x1000,
        0,
        16,
    )
    opt += struct.pack("<II", export_rva, 40) + b"\0" * 8 * 15

    def section(name, vsize, vaddr, rawsize, rawptr, flags):
        return name.ljust(8, b"\0") + struct.pack("<IIIIIIHHI", vsize, vaddr, rawsize, rawptr, 0, 0, 0, 0, flags)

    sections = section(b".text", len(code), TEXT, text_raw, HEADERS, 0x60000020)
    sections += section(b".rdata", len(rdata), RDATA, rdata_raw, HEADERS + text_raw, 0x40000040)
    sections += section(b".data", slots_size, DATA, 0, 0, 0xC0000080)
    headers = bytes(dos) + b"PE\0\0" + coff + opt + sections
    return headers.ljust(HEADERS, b"\0") + bytes(code).ljust(text_raw, b"\0") + bytes(rdata).ljust(rdata_raw, b"\0")


def x86_64_stubs(names, slot_of, text_at):
    """x86-64 code (System V and Win64 alike, for the jumps): per export `mov rax, [rip+slot];
    test rax, rax; jz zero; jmp rax; zero: xor eax, eax; xor edx, edx; pxor xmm0, xmm0; ret`,
    then MoonoSteam_Slots (lea rax, [rip+slots]; ret) and MoonoSteam_Count (mov eax, n; ret).
    `slot_of(k)` the address of slot k, `text_at` the code's address. (code, {name: offset})."""
    code = bytearray()
    starts = {}
    for k, name in enumerate(names):
        while len(code) % 16:
            code.append(0xCC)
        starts[name] = len(code)
        code += bytes([0x48, 0x8B, 0x05]) + struct.pack("<i", slot_of(k) - (text_at + len(code) + 7))  # mov rax, [rip+disp32]
        code += bytes([0x48, 0x85, 0xC0, 0x74, 0x02, 0xFF, 0xE0])  # test rax, rax; jz +2; jmp rax
        code += bytes([0x31, 0xC0, 0x31, 0xD2, 0x66, 0x0F, 0xEF, 0xC0, 0xC3])  # xor eax,eax; xor edx,edx; pxor xmm0,xmm0; ret
    while len(code) % 16:
        code.append(0xCC)
    starts["MoonoSteam_Slots"] = len(code)
    code += bytes([0x48, 0x8D, 0x05]) + struct.pack("<i", slot_of(0) - (text_at + len(code) + 7)) + bytes([0xC3])
    while len(code) % 16:
        code.append(0xCC)
    starts["MoonoSteam_Count"] = len(code)
    code += bytes([0xB8]) + struct.pack("<I", len(names)) + bytes([0xC3])
    return bytes(code), starts


def elf_hash(name):
    h = 0
    for c in name.encode():
        h = ((h << 4) + c) & 0xFFFFFFFF
        g = h & 0xF0000000
        if g:
            h ^= g >> 24
        h &= ~g & 0xFFFFFFFF
    return h


def write_so(names):
    """An ELF64 shared object (x86-64) with no dependencies and no relocations: the exports are
    jumps through slots in its writable segment (x86_64_stubs), found by name through its
    dynamic symbol table and SysV hash table, as dlsym finds them."""
    align = lambda n, a: (n + a - 1) // a * a
    PAGE = 0x1000
    exported = sorted(names + ["MoonoSteam_Count", "MoonoSteam_Slots"])
    # .dynstr: "", the soname, then each name.
    dynstr = bytearray(b"\0")
    soname_at = len(dynstr)
    dynstr += SO_NAME.encode() + b"\0"
    name_at = {}
    for n in exported:
        name_at[n] = len(dynstr)
        dynstr += n.encode() + b"\0"
    nsyms = len(exported) + 1
    nbucket = max(1, nsyms // 2) | 1
    hash_size = 4 * (2 + nbucket + nsyms)
    PHNUM = 4
    hash_off = align(64 + 56 * PHNUM, 8)
    dynsym_off = align(hash_off + hash_size, 8)
    dynstr_off = dynsym_off + 24 * nsyms
    text_off = align(dynstr_off + len(dynstr), 16)
    # The code's size doesn't depend on where the slots are: lay it out once to measure.
    code, _ = x86_64_stubs(names, lambda k: 0, 0)
    rw_off = align(text_off + len(code), PAGE)
    dyn_entries = 7
    dynamic_off = rw_off
    data_off = align(dynamic_off + 16 * dyn_entries, 16)
    data_size = 8 * len(names)
    code, starts = x86_64_stubs(names, lambda k: data_off + 8 * k, text_off)
    # The SysV hash table.
    buckets = [0] * nbucket
    chains = [0] * nsyms
    for i, n in enumerate(exported, start=1):
        b = elf_hash(n) % nbucket
        chains[i] = buckets[b]
        buckets[b] = i
    hashtab = struct.pack(f"<II{nbucket}I{nsyms}I", nbucket, nsyms, *buckets, *chains)
    TEXT_SHNDX = 4
    dynsym = bytearray(24)
    stubs = set(names)
    for n in exported:
        size = 23 if n in stubs else 8
        dynsym += struct.pack("<IBBHQQ", name_at[n], 0x12, 0, TEXT_SHNDX, text_off + starts[n], size)
    dynamic = struct.pack(
        "<" + "qQ" * dyn_entries,
        4,
        hash_off,  # DT_HASH
        5,
        dynstr_off,  # DT_STRTAB
        6,
        dynsym_off,  # DT_SYMTAB
        10,
        len(dynstr),  # DT_STRSZ
        11,
        24,  # DT_SYMENT
        14,
        soname_at,  # DT_SONAME
        0,
        0,  # DT_NULL
    )
    shstrtab = b"\0.hash\0.dynsym\0.dynstr\0.text\0.dynamic\0.data\0.shstrtab\0"
    sh_name = lambda s: shstrtab.index(s.encode() + b"\0")
    shstr_off = data_off + data_size
    sh_off = align(shstr_off + len(shstrtab), 8)

    def section(name, kind, flags, addr, off, size, link=0, info=0, alignment=1, entsize=0):
        return struct.pack("<IIQQQQIIQQ", sh_name(name) if name else 0, kind, flags, addr, off, size, link, info, alignment, entsize)

    sections = [
        bytes(64),
        section(".hash", 5, 2, hash_off, hash_off, hash_size, link=2, alignment=8, entsize=4),
        section(".dynsym", 11, 2, dynsym_off, dynsym_off, len(dynsym), link=3, info=1, alignment=8, entsize=24),
        section(".dynstr", 3, 2, dynstr_off, dynstr_off, len(dynstr), alignment=1),
        section(".text", 1, 6, text_off, text_off, len(code), alignment=16),
        section(".dynamic", 6, 3, dynamic_off, dynamic_off, len(dynamic), link=3, alignment=8, entsize=16),
        section(".data", 1, 3, data_off, data_off, data_size, alignment=8),
        section(".shstrtab", 3, 0, 0, shstr_off, len(shstrtab), alignment=1),
    ]
    ehdr = b"\x7fELF" + bytes([2, 1, 1, 0]) + bytes(8)
    ehdr += struct.pack("<HHIQQQIHHHHHH", 3, 0x3E, 1, 0, 64, sh_off, 0, 64, 56, PHNUM, 64, len(sections), len(sections) - 1)
    rw_end = data_off + data_size
    phdrs = struct.pack("<IIQQQQQQ", 1, 5, 0, 0, 0, text_off + len(code), text_off + len(code), PAGE)  # PT_LOAD r-x
    phdrs += struct.pack("<IIQQQQQQ", 1, 6, rw_off, rw_off, rw_off, rw_end - rw_off, rw_end - rw_off, PAGE)  # PT_LOAD rw-
    phdrs += struct.pack("<IIQQQQQQ", 2, 6, dynamic_off, dynamic_off, dynamic_off, len(dynamic), len(dynamic), 8)  # PT_DYNAMIC
    phdrs += struct.pack("<IIQQQQQQ", 0x6474E551, 6, 0, 0, 0, 0, 0, 16)  # PT_GNU_STACK: not executable
    out = bytearray(sh_off + 64 * len(sections))
    for at, blob in (
        (0, ehdr),
        (64, phdrs),
        (hash_off, hashtab),
        (dynsym_off, dynsym),
        (dynstr_off, dynstr),
        (text_off, code),
        (dynamic_off, dynamic),
        (shstr_off, shstrtab),
        (sh_off, b"".join(sections)),
    ):
        out[at : at + len(blob)] = blob
    return bytes(out)


def uleb(n):
    out = bytearray()
    while True:
        b = n & 0x7F
        n >>= 7
        out.append(b | (0x80 if n else 0))
        if not n:
            return bytes(out)


def export_trie(exports):
    """A Mach-O export trie (what dlsym walks) of `exports` (name -> address from the image's
    start): a radix tree, edges split where names share a prefix, so a walk never takes an edge
    that is only a prefix of the name it looks for."""

    class Node:
        def __init__(self):
            self.edges = []  # (label, Node)
            self.address = None
            self.offset = 0

    root = Node()
    for name, address in sorted(exports.items()):
        node, rest = root, name
        while True:
            for i, (label, child) in enumerate(node.edges):
                common = os.path.commonprefix([label, rest])
                if not common:
                    continue
                if common == label:
                    node, rest = child, rest[len(common) :]
                    break
                middle = Node()  # split the edge where the names part
                middle.edges.append((label[len(common) :], child))
                node.edges[i] = (common, middle)
                node, rest = middle, rest[len(common) :]
                break
            else:
                leaf = Node()
                node.edges.append((rest, leaf))
                node = leaf
                rest = ""
            if not rest:
                break
        node.address = address
    nodes = []

    def walk(n):
        nodes.append(n)
        for _, child in n.edges:
            walk(child)

    walk(root)

    def encode(n):
        terminal = uleb(0) + uleb(n.address) if n.address is not None else b""
        out = uleb(len(terminal)) + terminal + bytes([len(n.edges)])
        for label, child in n.edges:
            out += label.encode() + b"\0" + uleb(child.offset)
        return out

    while True:  # offsets as ULEB128 change sizes: until they settle
        at, changed = 0, False
        for n in nodes:
            if n.offset != at:
                n.offset, changed = at, True
            at += len(encode(n))
        if not changed:
            return b"".join(encode(n) for n in nodes)


def arm64_stubs(names, slot_of, text_at):
    """arm64 code (AAPCS64): per export `adrp x16, slot@PAGE; ldr x16, [x16, slot@PAGEOFF];
    cbz x16, zero; br x16; zero: mov x0, #0; mov x1, #0; movi d0, #0; ret`, then
    MoonoSteam_Slots (adrp; add; ret) and MoonoSteam_Count (mov w0, #n; ret)."""
    code = bytearray()
    starts = {}

    def adrp(rd, target):
        imm = ((target >> 12) - ((text_at + len(code)) >> 12)) & 0x1FFFFF
        return 0x90000000 | ((imm & 3) << 29) | ((imm >> 2) << 5) | rd

    def put(*words):
        for w in words:
            code.extend(struct.pack("<I", w))

    for k, name in enumerate(names):
        starts[name] = len(code)
        slot = slot_of(k)
        put(adrp(16, slot))
        put(0xF9400000 | (((slot & 0xFFF) // 8) << 10) | (16 << 5) | 16)  # ldr x16, [x16, #pageoff]
        put(0xB4000000 | (2 << 5) | 16)  # cbz x16, +8
        put(0xD61F0000 | (16 << 5))  # br x16
        put(0xD2800000, 0xD2800001, 0x2F00E400, 0xD65F03C0)  # mov x0, #0; mov x1, #0; movi d0, #0; ret
    starts["MoonoSteam_Slots"] = len(code)
    slots = slot_of(0)
    put(adrp(0, slots))
    put(0x91000000 | ((slots & 0xFFF) << 10) | (0 << 5) | 0)  # add x0, x0, #pageoff
    put(0xD65F03C0)
    starts["MoonoSteam_Count"] = len(code)
    put(0x52800000 | (len(names) << 5), 0xD65F03C0)  # mov w0, #n; ret
    return bytes(code), starts


def write_dylib(names):
    """A Mach-O dylib (arm64) whose only dependency is libSystem and which has no fixups: the
    exports are jumps through slots in __DATA (arm64_stubs), found by name through its export
    trie (LC_DYLD_INFO_ONLY) as dlsym finds them, with a symbol table for the tools. Signed ad
    hoc as ld64 signs what it links: a code directory of SHA-256 page hashes, no requirements
    (CS_ADHOC | CS_LINKER_SIGNED); arm64 code without a signature isn't run."""
    import hashlib

    align = lambda n, a: (n + a - 1) // a * a
    PAGE = 0x4000
    ident = DYLIB_NAME.rsplit(".", 1)[0]
    install_name = b"@rpath/" + DYLIB_NAME.encode()
    libsystem = b"/usr/lib/libSystem.B.dylib"
    exported = sorted(["_" + n for n in names] + ["_MoonoSteam_Count", "_MoonoSteam_Slots"])

    def lc_str(cmd, fixed, text):
        size = align(len(fixed) + 8 + len(text) + 1, 8)
        return struct.pack("<II", cmd, size) + fixed + text + bytes(size - 8 - len(fixed) - len(text))

    n_cmds = 11
    sizeof_cmds = (
        (72 + 80) * 2
        + 72
        + len(lc_str(0xD, struct.pack("<IIII", 24, 1, 0, 0), install_name))
        + 48
        + 24
        + 80
        + 24
        + 24
        + len(lc_str(0xC, struct.pack("<IIII", 24, 2, 0, 0), libsystem))
        + 16
    )
    text_off = align(32 + sizeof_cmds, 16)
    code, _ = arm64_stubs(names, lambda k: 0, 0)
    text_seg_size = align(text_off + len(code), PAGE)
    data_off = text_seg_size
    data_size = 8 * len(names)
    data_seg_size = align(data_size, PAGE)
    code, starts = arm64_stubs(names, lambda k: data_off + 8 * k, text_off)
    linkedit_off = data_off + data_seg_size
    address = {"_" + n if not n.startswith("_") else n: text_off + at for n, at in starts.items()}
    trie = export_trie({n: address[n] for n in exported})
    trie_off = linkedit_off
    symtab_off = align(trie_off + len(trie), 8)
    strtab = bytearray(b" \0")
    nlist = bytearray()
    for n in exported:
        nlist += struct.pack("<IBBHQ", len(strtab), 0x0F, 1, 0, address[n])  # N_SECT | N_EXT, section 1 (__text)
        strtab += n.encode() + b"\0"
    while len(strtab) % 8:
        strtab.append(0)
    strtab_off = symtab_off + len(nlist)
    sig_off = align(strtab_off + len(strtab), 16)
    n_slots = (sig_off + 4095) // 4096
    cd_size = 88 + len(ident) + 1 + 32 * n_slots
    sig_size = align(12 + 8 + cd_size, 16)
    linkedit_size = sig_off + sig_size - linkedit_off

    def segment(name, vmaddr, vmsize, fileoff, filesize, prot, sections):
        head = struct.pack("<II16sQQQQIIII", 0x19, 72 + 80 * len(sections), name, vmaddr, vmsize, fileoff, filesize, prot, prot, len(sections), 0)
        return head + b"".join(sections)

    def sect(name, seg, addr, size, offset, alignment, flags):
        return struct.pack("<16s16sQQIIIIIIII", name, seg, addr, size, offset, alignment, 0, 0, flags, 0, 0, 0)

    cmds = segment(b"__TEXT", 0, text_seg_size, 0, text_seg_size, 5, [sect(b"__text", b"__TEXT", text_off, len(code), text_off, 4, 0x80000400)])
    cmds += segment(b"__DATA", data_off, data_seg_size, data_off, data_seg_size, 3, [sect(b"__data", b"__DATA", data_off, data_size, data_off, 3, 0)])
    cmds += segment(b"__LINKEDIT", linkedit_off, align(linkedit_size, PAGE), linkedit_off, linkedit_size, 1, [])
    cmds += lc_str(0xD, struct.pack("<IIII", 24, 1, 0x10000, 0x10000), install_name)  # LC_ID_DYLIB, 1.0.0
    cmds += struct.pack("<II10I", 0x80000022, 48, 0, 0, 0, 0, 0, 0, 0, 0, trie_off, len(trie))  # LC_DYLD_INFO_ONLY
    cmds += struct.pack("<IIIIII", 0x2, 24, symtab_off, len(exported), strtab_off, len(strtab))  # LC_SYMTAB
    cmds += struct.pack("<II18I", 0xB, 80, 0, 0, 0, len(exported), len(exported), 0, *([0] * 12))  # LC_DYSYMTAB
    uuid_at = 32 + len(cmds) + 8
    cmds += struct.pack("<II", 0x1B, 24) + bytes(16)  # LC_UUID, filled below
    cmds += struct.pack("<IIIIII", 0x32, 24, 1, 0x000B0000, 0x000B0000, 0)  # LC_BUILD_VERSION: macOS 11.0
    cmds += lc_str(0xC, struct.pack("<IIII", 24, 2, 0x05110000, 0x10000), libsystem)  # LC_LOAD_DYLIB
    cmds += struct.pack("<IIII", 0x1D, 16, sig_off, sig_size)  # LC_CODE_SIGNATURE
    assert len(cmds) == sizeof_cmds, (len(cmds), sizeof_cmds)
    header = struct.pack("<IiiIIIII", 0xFEEDFACF, 0x0100000C, 0, 6, n_cmds, len(cmds), 0x1 | 0x4 | 0x80 | 0x100000, 0)
    out = bytearray(sig_off + sig_size)
    for at, blob in ((0, header + cmds), (text_off, code), (trie_off, trie), (symtab_off, nlist), (strtab_off, strtab)):
        out[at : at + len(blob)] = blob
    # A UUID from the image's bytes (its signature and UUID left out).
    uuid = bytearray(hashlib.sha256(bytes(out[:sig_off])).digest()[:16])
    uuid[6] = (uuid[6] & 0x0F) | 0x50
    uuid[8] = (uuid[8] & 0x3F) | 0x80
    out[uuid_at : uuid_at + 16] = uuid
    # The signature: a superblob holding one code directory (big-endian).
    hashes = b"".join(hashlib.sha256(bytes(out[i : min(i + 4096, sig_off)])).digest() for i in range(0, sig_off, 4096))
    cd = struct.pack(
        ">IIIIIIIIIBBBBIIIIQQQQ",
        0xFADE0C02,
        cd_size,
        0x20400,
        0x20002,
        88 + len(ident) + 1,
        88,
        0,
        n_slots,
        sig_off,
        32,
        2,
        0,
        12,
        0,
        0,
        0,
        0,
        0,
        0,
        text_seg_size,
        0,
    )
    cd += ident.encode() + b"\0" + hashes
    assert len(cd) == cd_size
    blob = struct.pack(">III", 0xFADE0CC0, 12 + 8 + cd_size, 1) + struct.pack(">II", 0, 20) + cd
    out[sig_off : sig_off + len(blob)] = blob
    return bytes(out)


def main(args):
    check = "--check" in args
    bindings = parse_bindings(NATIVE_METHODS)
    sdk = Sdk(_steam_api_json())
    rows = []
    for b in bindings:
        params, ret, iface, callresult = classify(sdk, b)
        rows.append((b, params, ret, iface, callresult))
    outputs = {
        "SteamExports.g.cs": write_exports(sdk, bindings, rows).encode(),
        "SteamStubs.g.cs": write_stubs(rows).encode(),
        DLL_NAME: write_dll([b["entry"] for b in bindings]),
        SO_NAME: write_so([b["entry"] for b in bindings]),
        DYLIB_NAME: write_dylib([b["entry"] for b in bindings]),
    }
    differ = []
    for name, data in outputs.items():
        path = os.path.join(OUT, name)
        old = open(path, "rb").read() if os.path.exists(path) else None
        if old != data:
            differ.append(name)
            if not check:
                os.makedirs(OUT, exist_ok=True)
                open(path, "wb").write(data)
    unsupported = sum(1 for r in rows if any(p["kind"] == "Unsupported" for p in r[1]))
    print(f"gen.py: {len(rows)} exports ({unsupported} with a pointer the stand-in can't carry)", file=sys.stderr)
    if check and differ:
        print("gen.py: out of date: " + ", ".join(differ), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
