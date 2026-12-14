# Typing into text fields at low frame rates (2026-12-13)

The question: how does typing feel on a late-game colony at 15 to 30 fps, in the build menu's
search above all, which filters the buildings as you type? Is it the work each key costs, or
the wait for the next frame?

**Verdict: the wait for frames, not the work.**

- A key costs the game's thread almost nothing: 0.01 to 0.07 ms of key handling. A frame with a
  key in it is no longer than one without.
- A character shows at the end of the first frame that starts after the key: about half a frame
  of waiting plus a whole frame. On a colony running at 15 to 18 fps that is 64 to 119 ms
  (median) and 112 to 166 ms (p95), before the display's own queue. The original takes 146 to
  173 ms (median) and 200 to 285 ms (p95) on the same colony, as it runs at about 9.5 fps there.
- The build menu filters only once typing pauses for 0.2 s (the game's own delay,
  `KInputTextField`), and shows the filtered buttons a frame after that. The results come 350 to
  450 ms after the last key in Moono, 450 to 650 ms in the original.
- No game-side tweak: the filter's work is 2 to 14 ms once a pause, and Moono already does it in
  less time than the original.

## How it was measured

`scripts/typing-latency.sh` (Windows, through runq as `win-perf`), with PerfProbe's `typing.txt`
scenario (`tools/PerfProbe/Typing.cs`). The setup:

- A late-game colony (cycle 17,077), full screen at 2560x1440 on monitor 2, unfocused, speed 3,
  default tweaks. Moono ran in the sandbox.
- Two fields, each focused as a click does:
  - the build menu's search field
  - a Duplicant's name field (the details screen's title), which filters nothing
- Each field was typed into under four conditions:
  - a 15 and a 30 fps cap (`Application.targetFrameRate` with vsync off; in Moono the same
    deadlines as `--max-frame-rate`, `FramePace`)
  - no cap with vsync
  - frames held to 66 ms, a colony that runs at 15 fps on its own
- At each field's cue, 36 keys were posted to the window, 60 to 200 ms apart: "battery", 7
  Backspaces, "gas pump", 8 Backspaces, "toilet". In Moono they went to the sandbox launcher's
  window, in the original to its player's window. Posted messages take no focus and move no
  pointer.

The probe logs each frame:

- its start (the first `Update`)
- its end of frame (`WaitForEndOfFrame`, just before the present), on the QPC clock
- the field's edits so far
- the time spent in the search (`PlanScreen.RefreshSearch`), the plan screen's update (where the
  buttons refresh), the field's key handling (`TMP_InputField.OnUpdateSelected`) and the canvas
  update (`CanvasUpdateRegistry.PerformUpdate`)

A key's latency runs from its post to the frame that first shows it. The original's Stopwatch
counts from another origin than QPC. The script finds the offset from the keys themselves: each
key falls between the start of the frame before the one that showed it and that frame's start.
Over all keys this pins the offset within 1.6 ms.

The display's queue after the present is not in these numbers: about 2 to 3 refreshes in both
players with vsync ([input-latency.md](input-latency.md)).

**The machine was loaded.** System memory was at 95% when the game quit. Both players ran far
below this colony's usual rates: Moono at 17 to 20 fps uncapped, the original at 8.4 to 9.8. So
the 30 fps cap and the uncapped rows are, in effect, more runs at the colony's own 15 to 18 fps
(the original's at 9.5). Each player was run once.

## Numbers

Latency is from the key's post to the end of the frame that showed it, in ms. `merged` counts
keys that landed in a frame together with another key.

| Field, condition | Moono p50 / p95 | Original p50 / p95 | Moono frame | Original frame | Merged (Moono / original) |
|---|---|---|---|---|---|
| Build search, cap 15 | 64 / 122 | 151 / 260 | 70.8 ms | 104.3 ms | 0 / 2 |
| Build search, cap 30 | 80 / 124 | 147 / 224 | 48.9 ms | 102.9 ms | 0 / 2 |
| Build search, vsync | 75 / 112 | 146 / 237 | 54.2 ms | 104.5 ms | 0 / 2 |
| Build search, 66 ms frames | 119 / 146 | 173 / 285 | 75.1 ms | 104.8 ms | 0 / 4 |
| Name field, cap 15 | 97 / 140 | 162 / 248 | 66.7 ms | 109.7 ms | 0 / 1 |
| Name field, cap 30 | 89 / 128 | 170 / 253 | 59.4 ms | 111.9 ms | 0 / 1 |
| Name field, vsync | 104 / 155 | 149 / 203 | 65.4 ms | 102.2 ms | 0 / 2 |
| Name field, 66 ms frames | 117 / 152 | 149 / 237 | 75.8 ms | 108.3 ms | 1 / 2 |

No key was dropped, except in one phase of Moono's run: in the build search at the 15 fps cap,
the 14 keys after "gas pump" never reached the field. In another phase two letters arrived
uppercase. Both point to the desktop's own keyboard in use during the run; the other seven
phases took every key.

### Where a key's time goes

| Cost | Moono | Original |
|---|---|---|
| Key handling, per frame | 0.01–0.02 ms (at most 1.5) | 0.03–0.07 ms (at most 2.9) |
| Canvas update (layouts, text meshes), per frame | 0.4–4.6 ms, the same with or without a key | 0.7–5.7 ms, the same with or without a key |
| A frame with a key, against one without | 66.1 vs 66.9, 50.7 vs 48.6, 55.0 vs 54.0 ms | 105.1 vs 103.9, 103.2 vs 102.7 ms |
| Build search: the filter (`RefreshSearch`), once a pause | 2–14 ms (36.5 the first time) | 4–19 ms (46.8 the first time) |
| Build search: the buttons' refresh, the frame after | 1–4.6 ms | 2–7.5 ms |

The filter runs in `KInputTextField.LateUpdate` once 0.2 s of unscaled time have passed since
the last edit (at once when the field is emptied). It scores every building's name, description,
effect and recipes against the text (`SearchUtil`'s fuzzy match), sorts the buttons
(`SetAsLastSibling`) and asks for every button's refresh. The refresh runs in the plan screen's
next `ScreenUpdate`, a frame later. In the 66 ms frames the filter's two frames came to 80 + 90 ms
against 75 ms.

## Does it feel bad?

At 15 fps, yes, somewhat: 65 to 120 ms (p95 up to 165 ms) plus the display's 30 to 50 ms puts
the echo above the 100 ms at which typing stops feeling immediate. It is all frame time: the same
colony running faster echoes faster, and no work a key starts can be cut to change it. Moono
takes about half the original's time on the same colony, and merges no keys where the original
merges one or two a phase.

The search results come later: the game's own 0.2 s delay, then one to two frames. A faster
filter would not change that; it already takes a fraction of a frame.

## What could cut it

**One frame off the search's results (small).** A postfix on `PlanScreen.RefreshSearch` could run
the plan screen's refresh at once (`UpdateBuildingButtonList` with the forced refresh it just
asked for) instead of at the next `ScreenUpdate`. The buttons would be the same, a frame earlier
(67 ms at 15 fps), and the frame in which the buttons are already sorted but not yet filtered
would go. It changes when the game's UI work runs, not what it does. It is not built: the result
still waits for the 0.2 s delay, and the gain is one frame of 350 to 450 ms.

**The echo at the display's refresh (larger).** Only the game's thread can run uGUI and
TextMeshPro, so a character can only be drawn by the game in its next frame. The presenter
already draws on its own thread at the display's refresh: the world moved by the smooth camera,
the HUD layer over it, the hover card as a third layer that follows the pointer. A fourth layer
could echo the typed characters before the game's frame does:

- While a text field has the focus, each game frame sends the presenter, over the presenter's
  connection:
  - the field's text rectangle, mask and caret position
  - the text's font size, color and alignment
  - the glyph metrics and kerning of the characters typed so far
  - once per font, its SDF atlas (a texture the game already holds)
- The launcher sees each key before the game does: it forwards it (sandbox) or reads it through
  the raw-input hook the smooth camera uses (outside it). On a plain character or a Backspace,
  with the caret at the text's end and no selection or IME composition, it draws the predicted
  glyphs from the caret at the next refresh. TextMeshPro's SDF shading would be ported to
  Vulkan, Direct3D 11 and OpenGL.
- Each frame already carries the number of the last input event the game took (`CameraKeys`).
  The first game frame whose number covers a key replaces the prediction with the game's own
  text. Any other case (selection, IME, rich text, text that scrolls in the field, a key the game
  refused) makes no prediction, as now.
- The gain: a character on screen one refresh after the key (17 ms at 60 Hz) plus the present,
  instead of half a frame, a frame and the present: about 30 ms in place of 100 to 170 at
  15 fps.
- The cost:
  - **2 to 3 weeks:** the sandbox's display thread on Windows and Linux (glyph data in the frame
    message, SDF drawing in three renderers, caret and replacement rules, tests posting keys as
    this script does)
  - **About a week more:** the non-sandbox native display thread (keys from raw input)
  - **Separately:** macOS (Metal)
  - **The risk:** an echo that differs from the game's for a frame (kerning, a font fallback, a
    field that filters what it takes). Where they differ, the game's frame corrects it, but the
    text visibly jumps.

UI-only frames on the game's thread were rejected before
([frame-pacing-and-jank.md](frame-pacing-and-jank.md#c-ui-only-frames)): game and mod code
would see them as frames. They would also help only a capped game with time to spare between
frames; a colony that runs at 15 fps on its own has none.
