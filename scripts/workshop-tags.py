#!/usr/bin/env python3
"""Sets a Workshop item's tags through a running Steam client (docs/WORKSHOP-UPLOAD.md, "Tags").

    workshop-tags.py ITEM TAG... [--allow-unknown] [--dry-run]   set the item's tags, read them back
    workshop-tags.py --show ITEM                                  the item's tags as Steam has them
    workshop-tags.py --create-test-item                           a private item to test on
    workshop-tags.py --delete ITEM                                delete a test item made above

steamcmd's workshop VDF has no tags, so this calls ISteamUGC through Valve's steam_api, as the
launcher does (src/OniMoono.Host/Launcher/LauncherSteam.cs: the flat API, manual dispatch):
StartItemUpdate(457140, ITEM), SetItemTags, SubmitItemUpdate with no change note. Nothing else of
the item changes. It then reads the tags back twice: through ISteamUGC (the owner sees a private
item) and through the public ISteamRemoteStorage/GetPublishedFileDetails (no key; public items
only), and fails if either differs: Steam can take a submit and drop a tag (a comma in one, below).

Steam must run, signed in to the account that owns the item. The process starts Steam's API as
--app. Setting and showing tags default to Klei's uploader, 636750 ("Oxygen Not Included
Uploader"), which may update an item the game (457140) created, so Steam doesn't show the account
playing ONI, which would collide with a game of the account's on another computer. Creating and
deleting default to 457140: an item created as 457140, like Moono's, can be deleted only as 457140
(636750 gets Access Denied). Running as 457140 is refused while Steam on Windows tracks ONI as
running (runq's read of its gameprocess_log.txt).

Tags are checked against the uploader's list (TYPE_TAGS, GAME_TAGS: Klei's uploader, app 636750,
hard-codes them) unless --allow-unknown, and always against Steam's documented client limits:
at most 255 characters, printable, no comma. The steam_api ONI ships doesn't enforce the comma
rule: SetItemTags returned true for "a,b", the submit succeeded and Steam dropped that tag.
--unchecked skips both, to see Steam's own answer (testing only).

--delete refuses an item that isn't the account's, private and titled TEST_TITLE.
"""

import argparse
import ctypes
import json
import os
import sys
import time
import urllib.parse
import urllib.request

CONSUMER_APP = 457140  # Oxygen Not Included
UPLOADER_APP = 636750  # Oxygen Not Included Uploader
REAL_ITEM = 3837112063
TYPE_TAGS = ("language", "worldgen", "new features", "tweaks")
GAME_TAGS = (
    "Base Game",
    "Spaced Out!",
    "The Frosty Planet Pack",
    "The Bionic Booster Pack",
    "The Prehistoric Planet Pack",
    "The Aquatic Planet Pack",
)
KNOWN_TAGS = TYPE_TAGS + GAME_TAGS
TAG_MAX = 255  # isteamugc.h, SetItemTags: "max 255 characters per tag"
TEST_TITLE = "test item, delete me"
STEAM_HOME = os.path.expanduser("~/steam-linux-test")
LIBRARY = "steamapps/common/OxygenNotIncluded/OxygenNotIncluded_Data/Plugins/AnyCPU/libsteam_api.so"
DETAILS_URL = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/"

# Callback ids (k_iClientUGCCallbacks 3400 + n) and EResults used here.
QUERY_COMPLETED, CREATE_RESULT, SUBMIT_RESULT, DELETE_RESULT, CALL_COMPLETED = 3401, 3403, 3404, 3417, 703
RESULTS = {1: "OK", 2: "Fail", 8: "Invalid Param", 9: "File Not Found", 15: "Access Denied", 16: "Timeout", 25: "Limit Exceeded"}
VISIBILITY = {0: "public", 1: "friends", 2: "private", 3: "unlisted"}
PRIVATE = 2
WORKSHOP_TYPE_COMMUNITY = 0
INVALID_HANDLE = 2**64 - 1


def fail(message):
    sys.exit(f"workshop-tags: {message}")


def result_name(code):
    return f"{code} ({RESULTS.get(code, 'EResult')})"


def check_tags(tags, allow_unknown=False):
    """The problems with TAGS, one line each (none: they can be set)."""
    problems = []
    if not tags:
        problems.append("no tags given")
    seen = set()
    for tag in tags:
        shown = json.dumps(tag)
        if tag in seen:
            problems.append(f"{shown} is given twice")
        seen.add(tag)
        if not tag:
            problems.append("an empty tag")
            continue
        if "," in tag:
            problems.append(f"{shown} has a comma, which Steam refuses")
        if len(tag.encode("utf-8")) > TAG_MAX:
            problems.append(f"{shown} is longer than {TAG_MAX} characters")
        if not tag.isprintable():
            problems.append(f"{shown} has a character that isn't printable")
        if tag not in KNOWN_TAGS and not allow_unknown:
            near = [k for k in KNOWN_TAGS if k.lower() == tag.lower()]
            hint = f" (did you mean {json.dumps(near[0])}?)" if near else ""
            problems.append(f"{shown} isn't one of the uploader's tags{hint}; --allow-unknown sets it anyway")
    return problems


def same_tags(want, have):
    """Steam keeps tags as a set: the order it gives them back in doesn't count."""
    return sorted(want) == sorted(have)


def public_details(item, opener=urllib.request.urlopen):
    """GetPublishedFileDetails for ITEM: (result, tags, the raw entry). result 9 for a private or
    deleted item."""
    body = urllib.parse.urlencode({"itemcount": 1, "publishedfileids[0]": item}).encode()
    with opener(urllib.request.Request(DETAILS_URL, data=body), timeout=30) as reply:
        entry = json.load(reply)["response"]["publishedfiledetails"][0]
    return entry.get("result"), [t["tag"] for t in entry.get("tags", [])], entry


def ugc_details_offsets(pack):
    """SteamUGCDetails_t's offsets for the fields read here (LauncherSteam.Parse's layout)."""

    def align(at, size):
        a = min(size, pack)
        return (at + a - 1) // a * a

    title = 24
    owner = align(title + 129 + 8000, 8)
    visibility = owner + 8 + 12
    return {
        "result": 8,
        "creator_app": 16,
        "consumer_app": 20,
        "title": title,
        "owner": owner,
        "visibility": visibility,
        "banned": visibility + 4,
        "tags_truncated": visibility + 6,
        "tags": visibility + 7,
    }


class Steam:
    """Valve's steam_api, started as APP, with its call results taken by manual dispatch."""

    def __init__(self, library, app):
        os.environ["SteamAppId"] = os.environ["SteamGameId"] = str(app)
        self.app = app
        self.lib = ctypes.CDLL(library)
        self.pack = 8 if sys.platform == "win32" else 4
        self.fn("SteamAPI_Init", ctypes.c_bool)
        if not self.lib.SteamAPI_Init():
            fail(f"Steam's API didn't start as app {app} (is Steam running and signed in, and does the account have app {app}?)")
        self.fn("SteamAPI_ManualDispatch_Init", None)()
        self.pipe = self.fn("SteamAPI_GetHSteamPipe", ctypes.c_int32)()
        self.ugc = self.fn("SteamAPI_SteamUGC_v016", ctypes.c_void_p)()
        self.user = self.fn("SteamAPI_SteamUser_v021", ctypes.c_void_p)()
        if not self.ugc or not self.user:
            fail("this steam_api has no ISteamUGC v016 or ISteamUser v021")
        if not self.fn("SteamAPI_ISteamUser_BLoggedOn", ctypes.c_bool, ctypes.c_void_p)(self.user):
            fail("Steam isn't connected to its servers")
        self.me = self.fn("SteamAPI_ISteamUser_GetSteamID", ctypes.c_uint64, ctypes.c_void_p)(self.user)

    def fn(self, name, restype, *argtypes):
        f = getattr(self.lib, name)
        f.restype = restype
        if argtypes:
            f.argtypes = argtypes
        return f

    def wait(self, call, callback, size, timeout=120):
        """The call result of CALL (a SteamAPICall_t) as bytes, once Steam answers."""
        if call == 0:
            fail(f"Steam didn't take the request (callback {callback})")
        run = self.fn("SteamAPI_ManualDispatch_RunFrame", None, ctypes.c_int32)
        nxt = self.fn("SteamAPI_ManualDispatch_GetNextCallback", ctypes.c_bool, ctypes.c_int32, ctypes.c_void_p)
        free = self.fn("SteamAPI_ManualDispatch_FreeLastCallback", None, ctypes.c_int32)
        get = self.fn(
            "SteamAPI_ManualDispatch_GetAPICallResult",
            ctypes.c_bool,
            ctypes.c_int32,
            ctypes.c_uint64,
            ctypes.c_void_p,
            ctypes.c_int32,
            ctypes.c_int32,
            ctypes.POINTER(ctypes.c_bool),
        )
        msg = ctypes.create_string_buffer(32)
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            run(self.pipe)
            while nxt(self.pipe, msg):
                cb = int.from_bytes(msg.raw[4:8], "little")
                param = ctypes.c_void_p.from_buffer(msg, 8).value
                done = cb == CALL_COMPLETED and param and ctypes.c_uint64.from_address(param).value == call
                answer = None
                if done:
                    buf = ctypes.create_string_buffer(size)
                    failed = ctypes.c_bool(False)
                    ok = get(self.pipe, call, buf, size, callback, ctypes.byref(failed))
                    answer = buf.raw if ok and not failed.value else b""
                free(self.pipe)
                if answer is not None:
                    if not answer:
                        fail(f"Steam's answer to callback {callback} failed (I/O failure)")
                    return answer
            time.sleep(0.05)
        fail(f"no answer from Steam in {timeout} s (callback {callback})")

    def details(self, item):
        """The item as the signed-in account sees it (private items too), from Steam, not its cache."""
        p = ctypes.c_void_p
        ids = (ctypes.c_uint64 * 1)(item)
        query = self.fn("SteamAPI_ISteamUGC_CreateQueryUGCDetailsRequest", ctypes.c_uint64, p, ctypes.c_void_p, ctypes.c_uint32)(self.ugc, ids, 1)
        if query == INVALID_HANDLE:
            fail("Steam refused the details query")
        self.fn("SteamAPI_ISteamUGC_SetAllowCachedResponse", ctypes.c_bool, p, ctypes.c_uint64, ctypes.c_uint32)(self.ugc, query, 0)
        try:
            call = self.fn("SteamAPI_ISteamUGC_SendQueryUGCRequest", ctypes.c_uint64, p, ctypes.c_uint64)(self.ugc, query)
            answer = self.wait(call, QUERY_COMPLETED, 280)
            code = int.from_bytes(answer[8:12], "little")
            if code != 1:
                return {"query_result": code}
            buf = ctypes.create_string_buffer(10240)
            if not self.fn("SteamAPI_ISteamUGC_GetQueryUGCResult", ctypes.c_bool, p, ctypes.c_uint64, ctypes.c_uint32, ctypes.c_void_p)(
                self.ugc, query, 0, buf
            ):
                return {"query_result": code, "result": None}
            d, at = buf.raw, ugc_details_offsets(self.pack)
            text = lambda start, most: d[start : start + most].split(b"\0", 1)[0].decode("utf-8", "replace")
            u32 = lambda start: int.from_bytes(d[start : start + 4], "little")
            tags = text(at["tags"], 1025)
            return {
                "query_result": code,
                "result": u32(at["result"]),
                "title": text(at["title"], 129),
                "creator_app": u32(at["creator_app"]),
                "consumer_app": u32(at["consumer_app"]),
                "owner": int.from_bytes(d[at["owner"] : at["owner"] + 8], "little"),
                "visibility": u32(at["visibility"]),
                "banned": d[at["banned"]] != 0,
                "tags_truncated": d[at["tags_truncated"]] != 0,
                "tags": tags.split(",") if tags else [],
            }
        finally:
            self.fn("SteamAPI_ISteamUGC_ReleaseQueryUGCRequest", ctypes.c_bool, p, ctypes.c_uint64)(self.ugc, query)

    def start_update(self, item):
        handle = self.fn("SteamAPI_ISteamUGC_StartItemUpdate", ctypes.c_uint64, ctypes.c_void_p, ctypes.c_uint32, ctypes.c_uint64)(self.ugc, CONSUMER_APP, item)
        if handle == INVALID_HANDLE:
            fail(f"StartItemUpdate({CONSUMER_APP}, {item}) refused")
        return handle

    def set_tags(self, handle, tags):
        """SetItemTags (false: Steam refused the list)."""

        class StringArray(ctypes.Structure):
            _fields_ = [("strings", ctypes.POINTER(ctypes.c_char_p)), ("count", ctypes.c_int32)]

        strings = (ctypes.c_char_p * len(tags))(*[t.encode("utf-8") for t in tags])
        array = StringArray(strings, len(tags))
        return self.fn("SteamAPI_ISteamUGC_SetItemTags", ctypes.c_bool, ctypes.c_void_p, ctypes.c_uint64, ctypes.c_void_p)(
            self.ugc, handle, ctypes.byref(array)
        )

    def submit(self, handle):
        """SubmitItemUpdate with no change note: (EResult, the legal agreement still to accept)."""
        call = self.fn("SteamAPI_ISteamUGC_SubmitItemUpdate", ctypes.c_uint64, ctypes.c_void_p, ctypes.c_uint64, ctypes.c_char_p)(self.ugc, handle, None)
        answer = self.wait(call, SUBMIT_RESULT, 16)
        return int.from_bytes(answer[0:4], "little"), answer[4] != 0

    def create(self):
        call = self.fn("SteamAPI_ISteamUGC_CreateItem", ctypes.c_uint64, ctypes.c_void_p, ctypes.c_uint32, ctypes.c_int32)(
            self.ugc, CONSUMER_APP, WORKSHOP_TYPE_COMMUNITY
        )
        answer = self.wait(call, CREATE_RESULT, 16 if self.pack == 4 else 24)
        item_at = 4 if self.pack == 4 else 8
        return int.from_bytes(answer[0:4], "little"), int.from_bytes(answer[item_at : item_at + 8], "little")

    def delete(self, item):
        call = self.fn("SteamAPI_ISteamUGC_DeleteItem", ctypes.c_uint64, ctypes.c_void_p, ctypes.c_uint64)(self.ugc, item)
        answer = self.wait(call, DELETE_RESULT, 12 if self.pack == 4 else 16)
        return int.from_bytes(answer[0:4], "little")

    def shutdown(self):
        self.fn("SteamAPI_Shutdown", None)()


def windows_in_oni():
    """Steam on Windows tracks ONI as running (runq's read of its gameprocess_log.txt)."""
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
    from runqlib import winenv

    return bool(winenv.read_steam_tracked())


def show(label, d):
    if d.get("result") != 1:
        print(f"{label}: query {result_name(d.get('query_result'))}, item {result_name(d['result']) if d.get('result') is not None else 'not returned'}")
        return
    print(
        f"{label}: \"{d['title']}\", {VISIBILITY.get(d['visibility'], d['visibility'])}, creator app {d['creator_app']}, "
        f"consumer app {d['consumer_app']}, banned {d['banned']}, tags {json.dumps(d['tags'])}" + (" (truncated)" if d["tags_truncated"] else "")
    )


def show_public(item, want=None, tries=1):
    """The public endpoint's view; with WANT, waits up to TRIES looks for it to match."""
    for n in range(tries):
        result, tags, entry = public_details(item)
        if want is None or (result == 1 and same_tags(want, tags)) or result != 1:
            break
        time.sleep(10)
    extra = {k: entry[k] for k in ("visibility", "banned", "ban_reason", "creator_app_id", "consumer_app_id") if k in entry}
    print(f"public GetPublishedFileDetails: result {result_name(result)}" + (f", tags {json.dumps(tags)}, {json.dumps(extra)}" if result == 1 else ""))
    return result, tags


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("item", nargs="?", type=int)
    ap.add_argument("tags", nargs="*")
    ap.add_argument("--allow-unknown", action="store_true", help="set tags that aren't on the uploader's list")
    ap.add_argument("--unchecked", action="store_true", help="skip every check, to see Steam's own answer (testing only)")
    ap.add_argument("--dry-run", action="store_true", help="check the tags and print the plan; Steam isn't started")
    ap.add_argument("--show", action="store_true", help="print ITEM's tags and quit")
    ap.add_argument("--create-test-item", action="store_true", help=f'create a private item titled "{TEST_TITLE}"')
    ap.add_argument("--delete", action="store_true", help="delete ITEM, a test item made by --create-test-item")
    ap.add_argument("--app", type=int, help=f"the app id Steam's API runs as (default {UPLOADER_APP}, Klei's uploader; {CONSUMER_APP} to create or delete)")
    ap.add_argument("--steam-home", default=os.environ.get("STEAM_TEST_HOME", STEAM_HOME), help="HOME of the Steam client to use (default %(default)s)")
    ap.add_argument("--library", help="steam_api to load (default: ONI's in --steam-home's library)")
    args = ap.parse_args(argv)

    modes = sum([args.show, args.create_test_item, args.delete])
    if modes > 1:
        ap.error("--show, --create-test-item and --delete go alone")
    if args.create_test_item and (args.item or args.tags):
        ap.error("--create-test-item takes no item")
    if (args.show or args.delete) and (not args.item or args.tags):
        ap.error("--show and --delete take an item and no tags")
    if not modes and not args.item:
        ap.error("give an item and its tags")
    if args.app is None:
        args.app = CONSUMER_APP if args.create_test_item or args.delete else UPLOADER_APP

    if not modes:
        problems = [] if args.unchecked else check_tags(args.tags, args.allow_unknown)
        if problems:
            fail("refused:\n  " + "\n  ".join(problems))
        print(
            f"plan: item {args.item}: StartItemUpdate({CONSUMER_APP}, {args.item}), SetItemTags {json.dumps(args.tags)}, "
            f"SubmitItemUpdate with no change note, as app {args.app}; then read the tags back"
        )
        if args.dry_run:
            show_public(args.item)
            return 0
    elif args.dry_run:
        ap.error("--dry-run is for setting tags")

    if args.delete and args.item == REAL_ITEM:
        fail(f"{REAL_ITEM} is Moono's item; --delete is for test items")
    if args.app == CONSUMER_APP and windows_in_oni():
        fail("Steam on Windows tracks ONI as running; running as app 457140 would collide with it")
    os.environ["HOME"] = args.steam_home
    library = args.library or os.path.join(args.steam_home, ".steam/debian-installation", LIBRARY)
    steam = Steam(library, args.app)
    try:
        if args.create_test_item:
            code, item = steam.create()
            print(f"CreateItem({CONSUMER_APP}, community) as app {args.app}: {result_name(code)}, item {item}")
            if code != 1:
                return 1
            handle = steam.start_update(item)
            ok_title = steam.fn("SteamAPI_ISteamUGC_SetItemTitle", ctypes.c_bool, ctypes.c_void_p, ctypes.c_uint64, ctypes.c_char_p)(
                steam.ugc, handle, TEST_TITLE.encode()
            )
            ok_vis = steam.fn("SteamAPI_ISteamUGC_SetItemVisibility", ctypes.c_bool, ctypes.c_void_p, ctypes.c_uint64, ctypes.c_int32)(
                steam.ugc, handle, PRIVATE
            )
            if not (ok_title and ok_vis):
                print(f"SetItemTitle {ok_title}, SetItemVisibility {ok_vis}: delete item {item} with --delete")
                return 1
            code, legal = steam.submit(handle)
            print(f"SubmitItemUpdate (title, private): {result_name(code)}" + (", the Workshop legal agreement is still to accept" if legal else ""))
            show("ISteamUGC", steam.details(item))
            return 0 if code == 1 else 1

        before = steam.details(args.item)
        show("ISteamUGC", before)
        if args.show:
            show_public(args.item)
            return 0
        if before.get("result") != 1:
            fail(f"Steam has no item {args.item} this account can see")

        if args.delete:
            if before["owner"] != steam.me or before["visibility"] != PRIVATE or before["title"] != TEST_TITLE:
                fail(f'refused: {args.item} isn\'t this account\'s private "{TEST_TITLE}"')
            code = steam.delete(args.item)
            print(f"DeleteItem({args.item}): {result_name(code)}")
            show("ISteamUGC after", steam.details(args.item))
            show_public(args.item)
            return 0 if code == 1 else 1

        handle = steam.start_update(args.item)
        if not steam.set_tags(handle, args.tags):
            fail("SetItemTags returned false: Steam refused the list (nothing was submitted)")
        code, legal = steam.submit(handle)
        print(f"SubmitItemUpdate (tags only): {result_name(code)}" + (", the Workshop legal agreement is still to accept" if legal else ""))
        if code != 1:
            return 1
        after = steam.details(args.item)
        show("ISteamUGC after", after)
        wrong = []
        if after.get("result") != 1 or not same_tags(args.tags, after["tags"]):
            wrong.append("ISteamUGC")
        if after.get("visibility") == 0:
            result, tags = show_public(args.item, args.tags, tries=9)
            if result != 1 or not same_tags(args.tags, tags):
                wrong.append("GetPublishedFileDetails")
        else:
            show_public(args.item)
            print("(not public: the public endpoint can't see it, so ISteamUGC's answer stands)")
        if wrong:
            fail(f"the stored tags differ from those set ({', '.join(wrong)})")
        print("tags stored as set")
        return 0
    finally:
        steam.shutdown()


if __name__ == "__main__":
    sys.exit(main())
