# Goal: our own bindings in place of BRUTAL

Long-standing, low priority. Work happens on the local branch `own-bindings` (worktree
`out/own-bindings`), which is never pushed. GitHub issues and the user's requests come first.

**Done when** Moono builds, runs and ships on Windows, Linux and macOS with no BRUTAL code,
package, library file or branding, every gate below has passed with its evidence recorded here,
and the user has said to merge.

## What BRUTAL is to us (2026-12-22, master 9abccd4f4, counted from the compiled DLLs)

| Part | Used |
|---|---|
| Vulkan | about 92 functions, 77 structs, 1,150 call sites |
| GLFW | about 110 members, 410 call sites |
| OpenGL | 144 functions, mostly behind `Gl/Gl.cs`: ours since stage 1 |
| VMA, shaderc, stb | about 30 functions |
| Core, Numerics, Strings | a few small types |
| FreeType, SDL | library files; the C# bindings are ours already |

## Principles

1. **Same calls, same bytes.** The replacement gives the driver and the OS what BRUTAL gives them
   today. A deliberate difference is listed below with its reason, and lands as its own commit.
2. **Evidence before belief.** A claim of equality names the check that shows it. A check is
   trusted only once it has caught a planted error (a wrong offset, a dropped call).
3. **Characterize, then replace.** Behavior we rely on is pinned by a test that passes on BRUTAL
   before the replacement is written, and the same test then runs on ours.
4. **Written from the specifications.** Sources: Khronos' XML registries and headers, and the
   headers and documentation of GLFW, VMA, shaderc, stb and FreeType. BRUTAL's code is never
   copied or adapted. Its behavior may be observed and described.
5. **Small and ours.** Only what Moono uses is bound. No general framework, no speculative API.
6. **One change at a time.** C# code and library files are swapped in separate stages.

## Stages

Each ends with its gate, a review and an entry in the log. BRUTAL stays usable until stage 6.

0. **Before replacing anything.**
   - The list of behavior beyond forwarding that we depend on (queue locking, cached window
     state, exceptions held until the next poll, library lookup, ...), each with where we
     depend on it and a test, or why it can't have one:
     [own-bindings-behavior.md](own-bindings-behavior.md).
   - Baselines of today's build against itself: call streams, pixels, input log, CPU time and
     allocations per frame. What differs between two such runs is the noise.
   - The layout and signature check: `tools/ComCheckGen`'s method for C headers.
1. **OpenGL**, end to end: the trial of the method. Stop and reconsider if the method fails here.
2. **stb, shaderc, VMA** and the small types.
3. **Vulkan.** First, what the recordings show as an address or a placeholder:
   - push-descriptor template data: with the template's entries, print the descriptors behind the
     address as the update would read them (our own trace beside the call, or a small layer),
     recorded on BRUTAL first;
   - shader code: a SHA-256 of each module's words, taken where it is created, on both builds.
4. **GLFW.**
5. **Library files**, built from pinned sources at the versions BRUTAL ships (GLFW: RocketWerkz's
   fork, zlib), for each OS, loading on the oldest Linux the current ones do.
6. **Removal:** packages, logo, caption, notice and documentation; then the full release QA.

## Gates

A stage passes when all that apply are green:

- Layouts, constants and function types match the official headers on all three systems.
- Every size, offset and constant we use equals BRUTAL's, in a test that loads both.
- Call streams of the same scenes are equal but for handles and addresses.
- Vulkan's validation layer reports nothing new.
- Fixed scenes are pixel-equal wherever two runs of today's build are.
- The same scripted window and input events give the same log.
- CPU time and allocations per frame are no worse than the noise.
- `scripts/check.sh` passes.

Before a merge, also: a test build the user has played, no open confirmed defect, and the
remaining risks (drivers, monitors and window managers we can't test) written down for the user.
A stage may merge on its own if the user wants it. Nothing merges on time spent or on the
argument that it should work.

## Reviews

At the end of every stage, and after any rebase with conflicts in these files. The reviewer did
not write the code, and gets the code and the specifications, not the author's conclusions.

- **Defects:** each finding needs a reachable failure: the inputs or state, the wrong result, and
  the specification text, test or run that shows it. API claims are checked against the
  specification first. A fault only a fake hook can cause is not a finding. What can't be shown
  is recorded as an open question, not fixed. No findings is a valid result.
- **Quality:** duplication, dead code, needless layers and unclear names. Code that is odd for
  speed stays, with its reason in a comment.
- Confirmed defects get a test that fails first, where one is possible.

## Priority

- runq level `burndown`, one job at a time, launched only when nothing from an issue or a user
  request waits. Work stops at the next commit when either needs the machine or the files.
- Rebase on master at the start of each stage and at least every two weeks while work is active.
- Shared fixes found on the way (a defect in master too) go to master as separate changes.

## Checks and baselines

Everything runs on Linux and queues through runq.

### Declarations against the C headers

`scripts/c-header-check.sh` (part of `check.sh`) reads our declarations out of the built player and
has g++ compare them with the pinned official headers: 334 constants, 17 structs (108 fields) and
248 functions of OpenGL, FreeType and SDL. Nested enums are checked like other constants, and a
nested class is refused. `python3 tools/CHeaderCheckGen/mutation_proof.py` plants 14 mistakes
(values, offsets, widths, a struct's size, parameters, a function pointer's type, a nested enum's
value, a nested class) and wants each named. A new binding adds its surface in
`tools/CHeaderCheckGen/Surfaces.cs`.

It checks Linux x64 layouts, and doesn't see literal offsets in code (`Sdl.DroppedPath`),
constants declared outside the listed classes, or the name a function is looked up by.

### Calls, pixels and events

    scripts/bindings-baseline.py fetch
    scripts/bindings-baseline.py run out/baseline/gl-1 --renderer opengl --only scenes
    scripts/bindings-baseline.py run out/baseline/vk-1 --renderer vulkan --only scenes
    scripts/bindings-baseline.py run out/baseline/game-1 --only game
    scripts/bindings-baseline.py compare out/baseline/gl-1 out/baseline/gl-2

The scenes are the host's `--device-scenes --call-scenes`; the recorders are apitrace and
LunarG's api_dump layer, on Mesa's software drivers. `--call-scenes`
(`src/OniMoono.Host/CallScenes.cs`, `Gl/GlCallScene.cs`) makes the calls the other scenes don't:
texture arrays and volumes, multisampling, mipmaps, several targets, partial uploads, read-backs,
timers, deletes and every pass of every shader. Two runs each of BRUTAL's build of 2026-12-23
(commit 24f75d250):

| Part | Recorded | Runs |
|---|---|---|
| OpenGL and GLX calls | 27,366 on 3 threads, with their parameters; buffer contents by size only | equal |
| Functions looked up | 701 names, and whether each was found | equal |
| Vulkan calls | 14,516 on 3 threads, with the fields of their structs; not the contents of buffers, push-descriptor template data or shader code | equal |
| Scenes' pictures | 29 on each renderer | equal in every pixel |
| Input | 31 key, text, button and wheel events | equal |
| Window | 7 position, size, refresh and focus events | equal |
| Main menu's picture | frame 600 | 24% of the pixels differ |

So the noise is zero for all but the menu, whose picture is for looking at: its animations start
after a load that takes another number of frames each time. Left out of the comparison, because
two runs differ there: addresses, the values of handles (they are numbered instead), the video
memory in use, when a timer query is ready and its time, and whether a fence waited for was done
already. Reads and polls of one timer query are merged: they count once, at the end of their
thread, so a second poll or a read too many doesn't show. Offsets into buffers do (an address has 9
hex digits or more; all of these runs' have 12). Function lookups are apart, by name, so that dropping some doesn't renumber the handles.
`GL_NVX_gpu_memory_info` is off in the recording, because llvmpipe's answer to it is a random
number that picks what the host asks next.

A recording says what it is of (`recording.json`: the commit, a hash of uncommitted source and the
SHA-256 of each of the player's libraries), and `compare` prints both and the libraries that differ
(ours name their commit, so most of them do after one). `run` and `compare` fail on a part that is
missing or empty. `compare A B --expect NAME` takes a list of differences that are meant
(`EXPECTED` in the script), each with its count or its names, and its reason: one missing, one too
many or anything else fails. The names glad alone looks up are in
`scripts/bindings-baseline.glad-gone.txt`.

Planted and caught:

| Planted | Result |
|---|---|
| A dropped `glStencilMask` | 13 calls missing; every picture stayed equal |
| OpenGL: a swapped polygon offset, two swapped values of `glUniform4f`, a count of 0 for `glUniform3uiv`, a compressed array layer uploaded to layer 0 | each line named, before and after |
| Vulkan: a sampler's `maxLod` of 0.5 for 0, and of 999 for 1000 (unseen before `--call-scenes`) | the lines named |
| A key event without its modifiers | its line |
| glad's calls taken out of a recording | passes with `--expect glad-gone`, fails without |
| The same, and a function we call isn't looked up, or is under another name that glad had asked for, or a misspelt one | fails, names it |
| The same, and one `glDepthMask`, `glDeleteSync`, timer read or `glGetStringi` of the host's dropped; two functions swapped; a query of the wrong id; fence waits that fail | each fails |
| A wrong offset in the banded read-back (0x1fff6c0 for 0x1fff680) | its line |
| `--expect glad-gone` on two recordings with glad | fails |
| No input events, no window events, no lookups, two empty recordings, no `recording.json` | each fails |
| Another library hash in one recording | the library is named |
| `perf` whose launch fails, over an old result | fails; it returned the old result before |

**The scenes call all 142 OpenGL functions of our binding** (84 without `--call-scenes`). The five
of `GL_ARB_bindless_texture` in `Gl/GlBindless.cs` (`glGetTextureSamplerHandleARB`,
`glMakeTextureHandleResidentARB`, `glMakeTextureHandleNonResidentARB`,
`glProgramUniformHandleui64ARB`, `glIsTextureHandleResidentARB`) can't be reached on llvmpipe,
which lacks the extension. Our code looks them up itself, before stage 1 too, and the header check
has their signatures.

`glUniform1f`,
`2f` and `4f` are called directly by a scene: the splash and the loading bar, which use them, are
drawn by the clock.

Not covered:

- Pointer motion: it is sent, but the input trace has no line for it.
- Contents of uploads: the pictures stand for them. In Vulkan so do push-descriptor template data
  and shader code, until stage 3.

### CPU time and allocations

    scripts/bindings-baseline.py perf out/baseline/perf-1 --label A
    scripts/bindings-baseline.py perf out/baseline/perf-2 --label B
    scripts/perf-spread.py summary out/baseline/perf-summary out/baseline/perf-1/run out/baseline/perf-2/run

A small colony, OpenGL on llvmpipe, windows of 300 frames (2 paused, then 3 at speed 3), one
launch each of about 6.5 minutes on a quiet machine:

| | Launch 1 | Launch 2 |
|---|---|---|
| Allocated a frame, paused | 3,368 and 2,290 bytes | 3,368 and 2,289 bytes |
| Allocated a frame, running, the last two windows | 14,049 and 12,746 bytes | 13,668 and 12,935 bytes |
| Main thread a frame, paused | 4.36 and 4.29 ms | 4.41 and 4.39 ms |
| Main thread a frame, running | 6.19, 5.86 and 5.70 ms | 6.47, 6.05 and 5.87 ms |
| Garbage collections | none | none |

The noise: one byte a frame for paused allocations, up to 3% for running ones, 1 to 2% for the
paused main thread and 3 to 5% for the running one. Draws a frame are 243 in both while paused and
differ by 4% while running, so the summary fails its 3% limit for them here: read its paused rows.
Compare the same window of each launch, as they fall from one to the next. An allocation added to
every frame shows; a change of the main thread below 5% doesn't. At 5 frames a second the driver
draws on the CPU, so whole frame times say nothing about a GPU, and the call overhead of a binding
needs a benchmark of the calls themselves.

## Deliberate differences

**Stage 1, OpenGL:**

- One loader in place of glad's two. 556 functions that nothing of ours calls are no longer looked
  up, and glad's reads of the version and the extensions are gone (`--expect glad-gone`).
- The header check sees more of the types: a GLboolean is a byte, and `glDebugMessageCallback` takes
  the callback's type instead of an untyped address. The sizes passed are the same.
- glad's library file is no longer shipped.

Expected later, with the reasons in own-bindings-behavior.md: every negative Vulkan result throws
(stage 3), characters above U+FFFF arrive whole and a second dispose of a window does nothing
(stage 4).

## Log

- 2026-12-22: branch and goal created. Next: stage 0.
- 2026-12-23: stage 0's work is done; its review is not. The behavior list with 30 tests that pass
  on BRUTAL, the header check, and the baselines above, all on Linux. Learned for the next stages:
  - Stage 1 is small: 144 function pointers, filled once through the loader we already pass, and
    the check that a context is there. Its header check is one more surface. (This entry said that
    only three calls of glad's leave the stream: wrong, see below.)
  - Equal pictures prove little: the call stream found a dropped call that no picture showed.
  - The header check runs on Linux. Its generated C++ has to be compiled on Windows and macOS too
    before the gate "on all three systems" can pass: C's `long` differs on Windows.
  - Not decided: whether BRUTAL's behavior on Windows and macOS (window state, monitors) needs
    baselines there before stage 4. Only Linux ones exist.
- 2026-12-23: stage 0's independent review, and its gaps closed. Rebased on master e5a6918cc.
  - glad's part of the stream was understated. It loads twice, 699 lookups each, and their results
    shared the handles' numbering, so taking them out renumbered every later handle: 5,264 other
    lines in the reviewer's simulation. Lookups are apart now, and the simulation passes with
    exactly the listed differences.
  - `perf` could return an earlier launch's result, two empty recordings compared as equal, and a
    recording didn't say of which build it was. Fixed.
  - The header check passed over nested enums. Fixed.
  - Tests: 33, up from 30, all passing on BRUTAL. Every OpenGL function is checked, not two;
    loading without a current context, the monitor after a change of mode, an unreadable video
    mode, a failed stb decode and shaderc's source length are new. Eleven planted errors, each
    caught by the test it was meant for: two OpenGL functions swapped, one left out, the missing
    context ignored; stb with the file's channels, a decode that didn't fail, one with a size;
    shaderc reading past the length; a second `Init` that sets its joystick callback; the monitor
    not read after `SetFullscreen` or `SetWindowed`; a video mode kept from before.
  - Scenes for 58 of the 60 OpenGL functions none called, recorded on BRUTAL. Repeating the
    recording five times found a difference two runs had not: when a timer query is ready.
  - The baselines are of commit 065c060db. After a rebase, record them again before replacing
    anything.
  - A defect on master found by a scene: see "Found on the way" in own-bindings-behavior.md.
