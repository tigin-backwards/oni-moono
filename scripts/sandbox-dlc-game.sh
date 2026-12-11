# shellcheck shell=bash disable=SC2034,SC2154  # stub, game: read by the scripts that source it; root: set by scripts/env.sh
# Sourced by the Linux sandbox scripts that load the fixture saves: the DLC content and the
# all-DLC Steam double (out/steamstub-dlc), as e2e's. The fixtures are Spaced Out colonies, which
# without them load with missing prefabs, missing sound events and errors (the ambience's
# NullReferenceException each frame, the mods' error dialog with the test mods). The double lists
# the DLCs (GetDLCCount), the apps the sandbox's broker lets the game ask about: an older double
# (out/local-tools/steamstub-dlc, before the list) answers yes to every DLC unsandboxed, while in
# the sandbox the broker refuses each DLC question and the game starts with none.
#   sandbox_dlc_stub                  sets stub: the double, built from this checkout
#   sandbox_dlc_game WORK             sets game: unless ONI_GAME_DIR is set, a folder of hard
#                                     links in WORK to the game's files and qa.env's DLC content
# Needs root and game (scripts/env.sh).
sandbox_dlc_stub() {
    stub=$("$root/tools/SteamStub/build.sh" --dlc)
}

sandbox_dlc_game() {
    local work=$1 main c dlc_game=""
    main="$(git -C "$root" rev-parse --path-format=absolute --git-common-dir)/.."
    if [ -z "${ONI_GAME_DIR:-}" ]; then
        for c in "$root" "$main"; do
            [ -f "$c/out/local-tools/qa.env" ] || continue
            dlc_game=$(bash -c 'root=$1; source "$root/out/local-tools/qa.env" > /dev/null; echo "${QA_U57_GAME:-}"' _ "$c")
            break
        done
    fi
    # e2e's folder links its files to the game's and the DLC's downloads, which the sandbox
    # doesn't follow, and holds a Steam double as the game's libsteam_api: a folder of hard links
    # (no copy) to the game's files, with Valve's library, and e2e's content (StreamingAssets)
    # stands in.
    if [ -n "$dlc_game" ]; then
        { cp -rL --link "$game" "$work/game" && cp -rL --update=none --link "$dlc_game/OxygenNotIncluded_Data/StreamingAssets/." "$work/game/OxygenNotIncluded_Data/StreamingAssets/"; } \
            || { echo "$dlc_game: no hard links of it in $work (another file system?): set ONI_GAME_DIR"; return 1; }
        game="$work/game"
    fi
    [ -e "$game/OxygenNotIncluded_Data/StreamingAssets/expansion1_bundle" ] || echo "note: $game has no DLC content (out/local-tools/qa.env's QA_U57_GAME, or ONI_GAME_DIR)"
}
