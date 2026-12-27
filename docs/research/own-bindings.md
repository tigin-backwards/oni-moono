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
| GLFW | about 110 members, 410 call sites: ours since stage 4, the library file is still the package's |
| OpenGL | 144 functions, mostly behind `Gl/Gl.cs`: ours since stage 1 |
| VMA, shaderc, stb | 28 functions: ours since stage 2, the library files are still the packages' |
| Core, Numerics, Strings | the types BRUTAL's Vulkan and GLFW bindings take: `float4`, `ByteSize32` and `64`, `Ptr`, `Bool32` until stage 3; `int2` and `double2`, converted to our `Int2` and `Double2`, until stage 4 |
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
has g++ compare them with the pinned official headers: 977 constants, 186 structs (1,126
fields) and 389 functions of OpenGL, Vulkan, FreeType, SDL, stb, shaderc and VMA. Nested enums are checked like other
constants, and a nested class is refused. `python3 tools/CHeaderCheckGen/mutation_proof.py` plants
25 mistakes (values, offsets, widths, a struct's size, parameters, a function pointer's type, a
nested enum's value, a nested class; eleven of them in stb's, shaderc's and VMA's) and wants each
named. A new binding adds its surface in `tools/CHeaderCheckGen/Surfaces.cs`.

VMA's functions take our Vulkan structs, compared by field since stage 3. The
functions of SPIRV-Tools that `SpirvTools.cs` looks up itself aren't in the check.

It checks Linux x64 layouts. `scripts/c-header-check-windows.sh PLAYER_DIR` does the same for Windows:
the generator runs there, where C's `long` is 32 bits, on a Windows player, and MSVC compiles the
file with `<windows.h>`. By hand, from WSL; it isn't in `check.sh`. Neither sees literal offsets
in code (`Sdl.DroppedPath`), constants declared outside the listed classes, or the name a function
is looked up by.

### Calls, pixels and events

    scripts/bindings-baseline.py fetch
    scripts/bindings-baseline.py run out/baseline/gl-1 --renderer opengl --only scenes
    scripts/bindings-baseline.py run out/baseline/vk-1 --renderer vulkan --only scenes
    scripts/bindings-baseline.py run out/baseline/glcore-1 --renderer vulkan --only scenes \
        --env ONI_VULKAN_ROUTE=glcore --env ONI_VULKAN_TARGETS=pooled --env ONI_VULKAN_FAIL=heap-limit:2000
    scripts/bindings-baseline.py run out/baseline/game-1 --only game
    scripts/bindings-baseline.py compare out/baseline/gl-1 out/baseline/gl-2

The scenes are the host's `--device-scenes --call-scenes`; the recorders are apitrace and LunarG's
api_dump layer, on Mesa's software drivers. `--call-scenes` (`src/OniMoono.Host/CallScenes.cs`,
`Gl/GlCallScene.cs`) makes the calls the other scenes don't: texture arrays and volumes,
multisampling, mipmaps, several targets, partial uploads, read-backs, timers, deletes and every pass
of every shader. `tools/LibraryCallTrace` stands in for stb's, shaderc's and VMA's libraries, writes
down each call and passes it on. The `glcore` recording compiles every program with shaderc and
gives VMA a heap limit. Two runs each of BRUTAL's build of 2026-12-23 (OpenGL 24f75d250, the rest
ac3ef67e0):

| Part | Recorded | Runs |
|---|---|---|
| OpenGL and GLX calls | 27,366 on 3 threads, with their parameters; buffer contents by size only | equal |
| Functions looked up | 701 names, and whether each was found | equal |
| Vulkan calls | 14,516 on 3 threads, with the fields of their structs; not the contents of buffers, push-descriptor template data or shader code | equal |
| Vulkan calls, `glcore` | 14,838 | equal |
| Library calls | VMA 478 (`glcore` 480), shaderc 19 (`glcore` 4,015), stb 2 | equal |
| Scenes' pictures | 29 on each renderer | equal in every pixel |
| Input | 31 key, text, button and wheel events | equal |
| Window | 7 position, size, refresh and focus events | equal |
| Main menu's picture | frame 600 | 24% of the pixels differ |

So the noise is zero for all but the menu, whose picture is for looking at: its animations start
after a load that takes another number of frames each time. Left out of the comparison, because two
runs differ there: addresses, the values of handles (they are numbered instead), the video memory
in use, when a timer query is ready and its time, and whether a fence waited for was done already.
Reads and polls of one timer query are merged: they count once, at the end of their thread, so a
second poll or a read too many doesn't show. Offsets into buffers do (an address has 9 hex digits
or more; all of these runs' have 12). Function lookups are apart, by name, so that dropping some
doesn't renumber the handles. `GL_NVX_gpu_memory_info` is off in the recording, because llvmpipe's
answer to it is a random number that picks what the host asks next.

A recording says what it is of (`recording.json`: the commit the player logs, the variables set, a
hash of uncommitted source and the SHA-256 of each of the player's libraries), and `compare` prints
both and the libraries that differ (ours name their commit, so most of them do after one). `run` and
`compare` fail on a part that is missing or empty. `compare A B --expect NAME` takes a list of
differences that are meant (`EXPECTED` in the script), each with its count or its names, and its
reason: one missing, one too many or anything else fails. The names glad alone looks up are in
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

- Swapped arguments, where the scenes give both the same value: the width and height of
  `glRenderbufferStorage`, the values of `glVertexAttrib4f`, the offsets and levels of
  `glCopyImageSubData`, x and y of `glViewport`. The header check has the same type for each pair,
  so these rest on reading the code.
- Pointer motion: it is sent, but the input trace has no line for it.
- Contents of uploads: the pictures stand for them. In Vulkan so do push-descriptor template data
  and shader code, until stage 3.

### Images and shaders

`Tool.An_image_corpus_decodes` prints a hash for each file of a folder (`ONI_IMAGE_CORPUS`), decoded
whole, cut in half, to 16 bytes and to none, and encoded as JPEG (`ONI_IMAGE_CORPUS_HASHES`).
`VkGlslTests` does so for the SPIR-V of the game's dumped programs (`ONI_GLSL_DUMP`,
`ONI_GLSL_DUMP_HASHES`). Run both on BRUTAL's build and ours and compare the lines. stb leaves what
it couldn't decode of a cut file as the allocator gave it, so set
`GLIBC_TUNABLES=glibc.malloc.tcache_count=0:glibc.malloc.perturb=165`: without it 29 of 324 lines
differ between two runs of one build, with it none.

### CPU time and allocations

    scripts/bindings-baseline.py perf out/baseline/perf-1 --label A
    ONI_PLAYER_DIR=<a copy of the BRUTAL player> scripts/bindings-baseline.py perf ...

A small colony, OpenGL on llvmpipe, windows of 300 frames (2 paused, then 3 at speed 3), launches
of about 6.5 minutes on a quiet machine. BRUTAL's build is 24f75d250, ours 8cd6a2162, five launches
of each, the last three of each in turn. Average, with the lowest and highest launch:

| | BRUTAL | Stage 1 |
|---|---|---|
| Bytes a frame, paused, window 1 | 3,383 (3,370 to 3,412) | 3,367 (3,354 to 3,391) |
| Bytes a frame, paused, window 2 | 2,294 (2,283 to 2,306) | 2,289 (2,285 to 2,297) |
| Bytes a frame, running, window 3 | 52,175 (50,899 to 55,996) | 51,883 (50,266 to 54,235) |
| Bytes a frame, running, window 4 | 14,137 (13,259 to 14,965) | 14,201 (13,509 to 15,632) |
| Bytes a frame, running, window 5 | 15,754 (14,412 to 18,966) | 14,491 (13,418 to 15,635) |
| Main thread ms, paused, window 1 | 4.51 (4.42 to 4.70) | 4.48 (4.40 to 4.59) |
| Main thread ms, paused, window 2 | 4.42 (4.38 to 4.46) | 4.43 (4.36 to 4.55) |
| Main thread ms, running, window 3 | 6.51 (6.30 to 6.86) | 6.44 (6.27 to 6.66) |
| Main thread ms, running, window 4 | 6.17 (5.95 to 6.36) | 6.11 (5.97 to 6.38) |
| Main thread ms, running, window 5 | 6.07 (5.92 to 6.28) | 6.02 (5.82 to 6.39) |
| Garbage collections | none | none |

Draws a frame are 243 in every paused window and differ by up to 3% while running. Compare the same
window of each launch, as they fall from one to the next, and use five launches of each: with
three, ours allocated up to 10% more than BRUTAL's highest in a window, and the next two of each
didn't bear it out. An allocation of some 50 bytes or more in every frame shows; a change of the
main thread below 5% doesn't. At 5 frames a second the driver draws on the CPU, so whole frame
times say nothing about a GPU, and the call overhead of a binding needs a benchmark of the calls
themselves (`tools/GlCallBench`).

Stage 2 was measured with `--renderer vulkan`, since OpenGL doesn't reach VMA: the same windows on
lavapipe, stage 1's player (ac3ef67e0) three times and stage 2's (d2e0dada1) four, in turn. That is
fewer than five of each: the machine was busy for hours, and the launches wait for a quiet one.

| | Stage 1 | Stage 2 |
|---|---|---|
| Bytes a frame, paused, window 1 | 14,085 (14,075 to 14,102) | 14,324 (14,053 to 15,080) |
| Bytes a frame, paused, window 2 | 11,802 (11,780 to 11,841) | 11,987 (11,732 to 12,667) |
| Bytes a frame, running, window 3 | 62,333 (60,756 to 64,725) | 59,835 (55,326 to 62,653) |
| Bytes a frame, running, window 4 | 22,694 (22,373 to 22,898) | 24,399 (22,320 to 27,867) |
| Bytes a frame, running, window 5 | 25,948 (24,422 to 27,023) | 26,738 (24,673 to 29,727) |
| Main thread ms, paused, window 1 | 5.81 (5.46 to 6.42) | 5.73 (5.51 to 5.91) |
| Main thread ms, paused, window 2 | 5.73 (5.39 to 6.34) | 5.67 (5.47 to 5.87) |
| Main thread ms, running, window 3 | 8.20 (7.58 to 9.34) | 8.23 (7.73 to 8.81) |
| Main thread ms, running, window 4 | 7.71 (7.28 to 8.51) | 7.82 (7.30 to 8.31) |
| Main thread ms, running, window 5 | 7.36 (6.99 to 7.78) | 7.82 (7.49 to 7.99) |
| Garbage collections | none | none |

- Paused, the other three launches of stage 2 are at 14,053 to 14,100 and 11,732 to 11,780 bytes,
  the same as stage 1's. The high one is the first, whose frames took 254 ms where the others' took
  205 to 235. The game allocates part of this by the second (`RENDER_1000ms` updates rose with the
  time), so slower frames get more each. Why that launch was slow isn't known.
- Running, the windows overlap, but stage 2's highest is above stage 1's in window 4 (22%) and 5
  (10%), one launch each. With this few launches that is neither shown to be noise nor a cost:
  the paused windows, the call streams and `tools/BindingCompare` show none.
- The main thread drifted by up to 18% between launches of one build, so this shows no change
  smaller than that.

## Deliberate differences

**Stage 1, OpenGL:**

- One loader in place of glad's two. 556 functions that nothing of ours calls are no longer looked
  up, and glad's reads of the version and the extensions are gone (`--expect glad-gone`).
- The header check sees more of the types: a GLboolean is a byte, and `glDebugMessageCallback` takes
  the callback's type instead of an untyped address. The sizes passed are the same.
- glad's library file is no longer shipped.

**Stage 2, stb, shaderc, VMA:**

- An allocator that can't be made throws `VkResultError` with VMA's result; BRUTAL's threw a plain
  `Exception`. Both end the attempt at Vulkan and the next renderer is tried.
- `Brutal.Stb`, `Brutal.ShaderC`, `Brutal.Vulkan.Vma` and `Brutal.Interop` are no longer shipped.
- The three libraries are looked up as our other ones are: `--native-override` first, then `plugins/`
  and the game's plugins, then the package's. Assemblies named `Brutal.*` skipped the first ones. No
  plugin of the game has these names.
- shaderc is asked for as `shaderc_shared`; BRUTAL's binding asked for `shaderc_shared.1` on macOS. The
  package has both names of the same file there.

**Stage 3, Vulkan:**

- Making the instance doesn't list the GPUs and read their properties; `VkContext` does so once
  itself (`--expect gpus-listed-once`: eight queries at the start fewer).
- Every negative result throws, whether or not the specification lists it for the command.
- Counts and limits that Vulkan has unsigned are unsigned in ours ("Open before a merge").

**Stage 4, GLFW** (`--expect glfw-unused`):

- State of a window that nothing of ours reads isn't read as the window is made and refreshed:
  title, opacity, user pointer, close flag, minimized.
- Callbacks for events nothing of ours hears aren't set: dropped files, characters with modifiers,
  and the fork's three for trackpads and scroll detail.
- A character above U+FFFF arrives whole. BRUTAL's callback cut it to 16 bits. The game's window had
  a callback of ours in its place already; the sandboxed launcher's window hadn't, so an emoji
  reaches a sandboxed game now.
- As a monitor is connected or disconnected, each window's monitor is read again. GLFW ends full
  screen on a monitor that goes and frees it, and tells the window nothing: the cache kept the freed
  monitor's address, on BRUTAL too, until the next refresh.
- No joystick function is bound at all, so `InitWithoutJoysticks` and its hold on BRUTAL's private
  state are gone.
- A second `Dispose` of a window does nothing. BRUTAL's freed its callbacks' handles again.
- A Vulkan flags value of zero is `0` in the log, not `None`.
- An error's line in the log has GLFW's number (`GLFW 0x00010008: ...`), not BRUTAL's name for it.
- `Brutal.Glfw`, `Brutal.Vulkan`, `Brutal.Vulkan.Abstractions`, `Brutal.Numerics`, `Brutal.Strings`,
  `Brutal.Collections`, `Brutal.Memory`, `Brutal.Logging` and VulkanEx's library are no longer
  shipped. `Brutal.Core`, `Brutal.FreeType` and `Brutal.ZLib` still come with FreeType's package
  (stage 5).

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
- 2026-12-23: stage 0's second review passed. Then **stage 1, OpenGL: done, its review is not.**
  Rebased on master f4b3c9bc1 and BRUTAL recorded again first (24f75d250).
  - `Gl/GlNative.cs` has the 142 functions we call, written out from the Khronos registry's gl.xml
    (commit 6af574a14089) and looked up once each. `Ahwoo.BRUTAL.OpenGl` and glad's library are
    gone from the player. The callers pass plain numbers where BRUTAL had a type for each kind of
    name; the wrappers of `glBufferSubData` and `glGetActiveUniformBlockName` had no callers and
    went.
  - Gates, on 8cd6a2162 against BRUTAL's recordings:
    - Declarations: `scripts/c-header-check.sh` passes with the 142 on Linux, and by MSVC. Not
      compiled on macOS, where the player doesn't use OpenGL.
    - Sizes against BRUTAL's: `tools/GlCallBench` finds the number, size and kind of every argument
      and result equal for all 142, and reports a planted one.
    - Calls: equal on all three threads but for `glad-gone`'s 238 lines and 556 names. Vulkan's are
      equal without exception.
    - 29 pictures on each renderer, 31 input and 7 window events: equal.
    - A call costs the same: 1.0 to 1.3 ns in both, for seven kinds of call, and no bytes allocated
      by either (measured again on the committed source, see the review below). Single medians
      differ by up to 0.2 ns in either direction from run to run; `glUniform4fv`, the largest, has
      the same machine code in both but for the function's address.
    - The game: averages of five launches each are within about 1% of BRUTAL's for the main thread,
      and for allocations too, but for 8% fewer in the last window, where one BRUTAL launch was
      high (table above). Single windows of ours above BRUTAL's highest: allocations once (5%), the
      main thread three times (2% or less). Two more pairs were added after three launches each had
      left the allocations open.
    - `scripts/check.sh` passes.
  - Planted on ours, each caught by the test: two names swapped, another of glad's names, one
    function not loaded, no look at the context. By the header check: two wrong types. By the
    scenes: `glUniform2iv` under `glUniform2fv`'s name, a wrong offset in the banded read-back.
  - `check.sh` caught what the plan had missed: `tools/ComCheckGen` wants every function pointer of
    the assembly accounted for.
  - The method held. What it doesn't show: a driver other than llvmpipe, and Windows' lookup, where
    `wglGetProcAddress` has no OpenGL 1.1 functions and GLFW falls back to opengl32.dll. That path
    is GLFW's, as before, but no run has shown it with this loader.
- 2026-12-23: stage 1's independent review passed, with three findings, all fixed:
  - `tools/GlCallBench` didn't compile as committed (a reflow had dropped `using System;`), and the
    script went on with an older binary, so the "no bytes" above weren't of the committed source.
    `check.sh` builds the tool now and the script stops when the build fails. Run again: 0 of 142
    functions with another shape, 0.99 to 1.30 ns ours and 0.99 to 1.28 BRUTAL's, no bytes.
  - A copied player was recorded under the commit of the folder it lay in. The commit is the one the
    player logs now.
  - `docs/LICENSING.md` and `docs/ARCHITECTURE.md` still said that OpenGL comes from BRUTAL.
  - The reviewer's question whether loading without a context gives a warning for each of the 142
    functions: it did. The first failed lookup ends it now (9f105515d).
- 2026-12-23: **stage 2, stb, shaderc and VMA: done, its review is not** (77bb5652a, d2e0dada1).
  - The library files are the same ones, from the same version of BRUTAL's packages (2026.10.3, the
    `.Native` ones). Building them is stage 5.
  - Gates, on d2e0dada1 against BRUTAL's recordings of ac3ef67e0:
    - Declarations: `scripts/c-header-check.sh` passes, on Linux. The new parts weren't compiled by
      MSVC or on macOS.
    - Against BRUTAL's: `tools/BindingCompare` finds 133 sizes, offsets, values and arguments
      equal. `stbi_write_jpg_to_func` isn't in BRUTAL's binding; the header check has it.
    - Calls of Vulkan, `glcore`, OpenGL and the libraries, 29 pictures each, 31 input and 7 window
      events: equal, with no list of differences.
    - 324 image inputs (texels, and JPEGs at 3 qualities and in gray) and the SPIR-V of 559 programs:
      equal. 25 programs aren't supported by either.
    - Costs of a call: a 64x64 decode 7.50 us ours and 7.43 BRUTAL's; a small compilation 318 and
      321 us, 40 bytes allocated and 0.
    - The game: paused, the same allocations; running, open for want of launches ("CPU time and
      allocations").
  - Planted in ours, each caught: VMA's priority of 0.5 for 1, a flush of the whole buffer, shaderc's
    optimization on, results never released, the heap limit left out (seen by `glcore` alone), SPIR-V
    1.5 for 1.3 (all 559 hashes), stb with the file's channels, a JPEG quality one higher. VMA's
    left every picture equal. Eleven wrong declarations, each named by the header check.
  - **BRUTAL's notices don't say which version a library is.** Its `libvma.so` has a function that
    came to VMA on 2026-05-21, six months after the commit its notice names, and reads structs 8
    bytes longer than that commit's. A test with structs that end at an unreadable page crashed and
    showed it; the header is pinned at 3.4.0, whose structs match. Stage 5 has to find each library's
    version from the file, not the notice.
  - Every caller, read side by side:
    - stb: the five decodes ask for the same channels and copy the same span. `ImageConversion`
      still returns false for a null image, the launcher's two for files of the user's still catch
      the exception, and the two for icons decode files the player ships. The JPEG writer was looked
      up by us before and is declared now: same arguments, same clamp.
    - shaderc: the same five options in the same order, source by its UTF-8 length, file and entry
      point with a NUL. The error message is copied before the result is released, and options and
      results are released where they were disposed.
    - VMA, creation: BRUTAL's wrapper added the two lookup functions, ours are given in
      `VkContext`. The limits were `ByteSize`, 8 bytes, and are `ulong`.
    - VMA, buffers and images: flags, usage and priority have the same values; sizes went from
      `long` through `ByteSize` and go to `ulong` now, and none is negative (`Flush` turns -1 into
      the whole size first). Results still go through `VkCheck.Ok`.
    - VMA, budgets: arrays of the device's number of heaps, as before; read as `long` as before.
    - Sizes and positions of windows: `Int2` adds, subtracts and divides as BRUTAL's `int2` does
      (compared over negative and odd values).
- 2026-12-23: stage 2's independent review: one confirmed defect, in a check and not in the player.
  - `com-check` failed on the 25 functions of shaderc and VMA: it read `[NotNative]` on a class for
    function pointers only. The class's functions and nested structs count now, and it passes.
  - `tools/BindingCompare` compares offsets and sizes, not types: `float` for `uint` passes it, and
    the header check catches that. Three other planted mistakes were caught by both.
  - Compared again by the reviewer: the recordings (vk, glcore, gl, game) are the same; VMA's structs
    in the pinned header and in the older commit of our Windows build differ by two fields at the
    end, which we leave 0; a cut-short PNM or TGA fails the same way in both bindings.
- 2026-12-24: stage 2's gate: `check.sh --full` passed at 9e963ff1e (every step but
  `check-windows-host`, which needs a Windows build). Stage 3 is next, after recording push
  descriptors' data and the shader modules' SHA-256 on BRUTAL.
- 2026-12-24: **stage 3 begun**, nothing replaced yet. Rebased on master f35811394 (v2026.12.24.01).
  `tools/LibraryCallTrace` has a Vulkan layer that writes down shader code (a 64-bit hash) and the
  descriptors a push template reads. It compiles; it has recorded nothing yet. To resume: build the
  Release host, record BRUTAL twice on each Vulkan route and once for `gl` and `game`
  (`out/s3-record.sh`), compare each pair, then plant errors in both kinds of data.
- 2026-12-24: stage 3's recordings of BRUTAL are made (each Vulkan route twice; `gl` and `game`
  once), and the new data layer has **caught two planted errors**: a changed word in shader code
  (`VkPrograms`:
  every module's hash differs, same sizes) and a wrong layout in a pushed image (`VkTextureSet`:
  "layout 5" became "layout 1"). The call streams were the same for both, so only this layer sees
  such errors. `tools/VkBindGen` writes the declarations; next is their header check, then the switch.
- 2026-12-25: stage 3's **declarations pass their checks**; the Vulkan code still uses BRUTAL. The
  official header's check names all six planted errors (a value, a handle, a type, an order, an
  array, a signature), and as generated all match it (661 constants, 182 structs with 1,101 fields,
  386 functions; with stb, shaderc and VMA). Against BRUTAL, 152 structs, 901 fields and 307 values
  are equal; 8 types BRUTAL has under no such name are checked against the header only. Next: the
  switch of the 31 files that use `Brutal.VulkanApi`.
- 2026-12-25: stage 3's **switch**: the renderer runs on our own Vulkan objects (cd30cf6e3 to
  5f27c4ee8).
  Every number below is of 5f27c4ee8 unless it says otherwise.
  - Declarations: 977 constants, 186 structs (1,126 fields) and 389 functions match the official
    headers on Linux, and seven planted errors were each named. Against BRUTAL, 155 structs, 922
    fields and 604 values are equal.
  - Call streams (`vk`, `glcore`): the same but for eight queries at the start, which BRUTAL's
    instance asks twice (`--expect gpus-listed-once`, "Deliberate differences"). That exception
    fails on a changed value, a dropped call and a removed query. Shader code, descriptors, VMA,
    shaderc and the 29 pictures are equal. OpenGL calls, input and window events are equal (at
    cd30cf6e3).
  - Validation (`--validation`, which fails when the layer wasn't loaded): 7 messages in the scenes
    and 3 in the menu, the same as BRUTAL's. A planted wrong image layout was reported.
  - 146 unit tests of the Vulkan code pass.
  - `check.sh` failed on three things around the code: two Python files' format, no rule for
    `tools/VkBindGen` in `check-plan.py`, and `com-check`, which wants every native declaration
    marked. Marked `[NotNative]`, as VMA's, since the Windows SDK has no Vulkan header.
- 2026-12-25: stage 3's independent review: two confirmed defects, both fixed with a test.
  - A loader of Vulkan 1.0 has no `vkEnumerateInstanceVersion`, and the start called it: a crash.
  - Enum values went to the log as numbers, where BRUTAL's have names.
- 2026-12-25: `check.sh` passes at 6aabb0228, the check plan's steps for this branch's changes. The
  colony (`vk-gate`) and the loading animation pass on Vulkan with the validation layer on.
- 2026-12-25: the sandboxed game on Linux (`sandbox-present-proto-linux.sh launcher-vsync
  local-free`, player 6aabb0228): 3,000 frames shown by the launcher and 3,000 by the game itself,
  exit 0 and no error line in either. So the exported memory works through ours (corrected
  2026-12-26: not the semaphores, which lavapipe doesn't share). The
  validation layer couldn't load inside the sandbox (its folder isn't shared), so it checked neither.
- 2026-12-25: stage 4's code: `Desktop/Glfw/`, about 75 functions as pointers and two small classes.
  BRUTAL's library is GLFW 3.5.1 from RocketWerkz's public fork (branch `rocketwerkz`, d02a9def75dc),
  eight commits over upstream's: trackpad and scroll-detail callbacks, and a display mode for macOS'
  full screen. Its headers only add to upstream's.
  - Declarations: the check has a `glfw` surface now, against the 3.5.1 headers: 1,144 constants,
    188 structs (1,135 fields) and 470 functions in all match on Linux. Against BRUTAL, 176 values
    and fields and 81 functions are equal.
  - The recorder writes every call of GLFW with its parameters, in the scenes, the menu and a new
    part that changes the window's size and mode 13 times. Two recordings of BRUTAL are equal.
    Calls of every frame are left out, and in the menu and the new part so is what GLFW wrote to an
    address: a size read right after a change is a race with the X server.
  - Ours against BRUTAL, OpenGL and Vulkan: the same but for the list above, and one place that read
    a monitor's position before its mode (`CenterToMonitor`), now in BRUTAL's order.
  - Planted errors: six in the declarations, each named by the header check; nine in a recording, each
    found by the comparison; 18 in the window class. The tests missed two of those. A size that isn't
    cached was hidden by the Null platform's refresh callback: the test takes that callback off now.
    A second destroy gets a handle of 0, which GLFW ignores: no fault.
- 2026-12-25: stage 4's independent review, by reading (its test job got no turn): no defect a player
  would see. `--check-natives` had lost GLFW with its P/Invokes and has it again, by the functions the
  binding looks up. Also fixed: the disconnected monitor (list above) and a lock on held exceptions.
  Given another library in GLFW's place, the check fails with 78 functions missing.
- 2026-12-25: stage 4 passes `check.sh` (aa53aa864). Its unit tests, and 77 of 77 GLFW functions
  in the arm64 library for macOS, and every planted error above is caught, the two missed ones and
  the one for the monitors after a change to the tests.
- 2026-12-25: stage 4's windows.
  - Linux, the sandboxed game (`sandbox-present-proto-linux.sh launcher-free`): 900 frames in the
    launcher's window, exit 0.
  - Windows (GeForce RTX 3090, unfocused, second monitor), with eight changes between window sizes
    and borderless full screen: BRUTAL's and ours twice each on Vulkan give the same 41 window
    events and the same three kinds of validation warnings, all of shader outputs that nothing
    reads. On OpenGL, one run each with two maximized steps as well, the same 93 events. BRUTAL's
    was the build of 2026-12-22 (master's `out/win`).
- 2026-12-25: stage 5 on Linux: the library files build from pinned sources
  (`scripts/build-native-libs-linux.sh`, in the Steam Runtime's container). The player doesn't use
  them yet.
  - The versions are the ones BRUTAL's notices name. Every C function its files export is in ours.
    They need glibc 2.29 at most; BRUTAL's need 2.35. zlib and libpng are inside FreeType's file.
  - `tools/NativeLibCompare` against BRUTAL's: SDL's drivers and versions, 55 fonts at five sizes,
    402 images and 1,331 shaders are equal, in the same CPU time. It caught another FreeType, a
    changed JPEG constant and a changed shaderc message. The JPEG one only after JPEGs were added:
    the first images were PNG alone.
  - SDL took five options BRUTAL's lacks from the container (JACK, KMS/DRM, udev, libdecor, the X11
    screen saver); they are off. libdecor would give the launcher a title bar on GNOME's Wayland:
    a change for later, on its own.
  - Two faults of upstream's, in BRUTAL's files as in ours: glslang reads past the words of a bare
    `#pragma STDGL` and may crash, and stb leaves memory it never wrote in some JPEGs cut short.

- 2026-12-25: stage 5 on Linux and Windows: both players run on our library files, with no BRUTAL
  package in their builds (`src/OniMoono.NativeLibs/NativeLibs.props`). macOS still takes them.
  - Two clean Linux builds gave the same bytes.
  - Linux, against stage 4's recordings (our C#, BRUTAL's files): every OpenGL, Vulkan and library
    call, picture, input and window event is the same.
  - The first Vulkan recording was not: VMA asked for the device's properties through another
    function. BRUTAL's notice names commit e722e57 and its file is 3.4.0 (3aa9212). Both players
    build 3.4.0 now. Master's Windows player ships e722e57.
  - Windows, `tools/NativeLibCompare`: SDL's drivers and versions, 55 font results, 402 images and
    1,331 shaders are equal. A `stb.dll` with one JPEG constant changed differed in 390 images.
    Exports are those of BRUTAL's files; `stb.dll` lacked two until it took stb's UTF-8 option too.
  - Windows, the scripted window: Vulkan twice, the same 41 events and 3 kinds of validation
    warnings; OpenGL, the same 48 events. (Stage 4's 93 were with maximized steps, removed since.)
  - Deliberate differences: libpng and zlib are inside FreeType's file; the Windows files have the
    static C runtime (#126); the Linux ones need glibc 2.29 at most, not 2.35.
  - `check.sh --full` and the review are still to come.

2026-12-26: `check.sh --full` passed on stage 5 (j0029177, before the rebase below). The branch is
on master d32e7b431 now (from 7fca9cd2e). Three commits needed merging by hand: the usage text, and
master's fix for the sandboxed game's hidden window (`MaximizeWindow` and `RestoreWindow` in
GlfwPlatform.cs) on our vectors and our GLFW binding. The independent review of stage 5 reads the
branch from before the rebase (d39b49aa6).

2026-12-26, stage 5's independent review (of d39b49aa6; it found nothing that stops the player):

- Our Linux SDL had two parts BRUTAL's lacks, IBus and HIDAPI's libusb: both options are on by
  default. Reachable on a Wayland compositor without `text-input-v3`, and in the crash window's
  gamepad code. Both are off now. `compare.py` had not seen it, as no driver list shows them: it
  compares the libraries and D-Bus services the SDL file names too. It names both on the old file
  (63 against BRUTAL's 58) and none on the new one (58 and 58). The other seven files stayed the
  same, and every export of BRUTAL's SDL is there.
- NOTICE.txt lacked the notices of code inside FreeType, SDL, SDL_ttf and GLFW: added from the
  pinned sources' own files.
- An existing checkout could keep old Linux files, after a change of the container image or a build
  with `ONI_NATIVE_LIBS`. Every build asks the script now, which replaces only files that differ
  (j0029264: a second build changes nothing, and an old SDL file is replaced). release.sh ignores
  `ONI_NATIVE_LIBS`.
- check-linux-archive.py's text claimed more than its check: it says what it checks.
- Linux and Windows builds shared one unfinished download's name: each has its own.
- Comments that still called the files BRUTAL's.
- The Linux jobs of macos.yml, perf-spread.yml and game-nightly.yml keep the libraries between runs,
  and sandbox-exfat.yml builds the Windows ones. The workflows can't run before a push.

2026-12-26, after the review's fixes: `check.sh --full` passes (j0029268, at 91dc3652e). The branch
is on master 9b848142d. `build.ps1` ran on Windows for the first time, from an exported copy whose
path has a space, without its last step (setup). It failed three times before it passed (j0029482):

- Master's own fault: its list of OniMoono.exe's sources lacked three headers, so a build from
  source with the C++ build tools had failed since 2026-12-10. Fixed on master (9b848142d).
- PowerShell quoted the command for cmd.exe again, so Git's Bash didn't start. It is called directly.
- tar read the `C:` of `ONI_NATIVE_SOURCES` as a host. The script turns it into Bash's form.

It builds the player with our eight files from source in 3 minutes; none of them needs the Visual
C++ runtime (check-windows-natives.py; BRUTAL's do, on master). With `ONI_NATIVE_LIBS` it takes a
folder's files, and it stops with the file's name when the folder lacks one.

2026-12-26, our Windows player (`build-windows.sh`, f5c058109; GeForce RTX 3090, unfocused, second
monitor):

- The sandboxed game on Vulkan in the launcher's window, through four sizes, maximized and full
  screen (`sandbox-present-proto.sh launcher-resize`, j0029493): 4,800 frames, exit 0, and no second
  visible window, so master's fix works on our GLFW binding too.
- 900 frames of the menu with the validation layer (j0029494): exit 0. Its warnings are of the three
  kinds BRUTAL's gave, of shader outputs nothing reads.
- Neither compiled a program with shaderc: only sky materials do (`VkDevice.SkyMaterial.cs`).

2026-12-26, **CPU time and allocations: passed** (stages 2 to 5 together). Master 9b848142d with
BRUTAL against this branch (0c617fb5b), Vulkan on lavapipe, five launches of each in turn on a quiet
machine (j0029531 to j0029540). Average, with the lowest and highest launch:

| | BRUTAL | Ours |
|---|---|---|
| Bytes a frame, paused, window 1 | 14,252 (14,095 to 14,856) | 14,201 (14,122 to 14,377) |
| Bytes a frame, paused, window 2 | 11,902 (11,797 to 12,300) | 11,806 (11,783 to 11,857) |
| Bytes a frame, running, window 3 | 41,170 (40,797 to 41,708) | 41,943 (40,394 to 46,283) |
| Bytes a frame, running, window 4 | 22,816 (22,323 to 23,562) | 22,699 (21,872 to 23,521) |
| Bytes a frame, running, window 5 | 25,199 (24,297 to 26,982) | 25,754 (24,236 to 27,614) |
| Main thread ms, paused, window 1 | 5.71 (5.43 to 6.54) | 5.77 (5.45 to 6.60) |
| Main thread ms, paused, window 2 | 5.56 (5.42 to 6.00) | 5.62 (5.41 to 6.12) |
| Main thread ms, running, window 3 | 7.65 (7.59 to 7.72) | 7.62 (7.56 to 7.82) |
| Main thread ms, running, window 4 | 7.31 (7.16 to 7.45) | 7.28 (7.13 to 7.52) |
| Main thread ms, running, window 5 | 7.22 (7.04 to 7.56) | 7.24 (7.00 to 7.56) |

No garbage collection in any window. The averages differ by at most 2.2%, in both directions, and
every range overlaps. One launch of ours is 11% above BRUTAL's highest in window 3; the other four
are within BRUTAL's range or below it, but for one 0.4% above. The limits of the method are those of
"CPU time and allocations" above, and it measures the CPU side, on Linux only.

2026-12-26, **frame rates on Windows** (j0029848; GeForce RTX 3090, unfocused, High priority). The
200-Duplicant colony at speed 3, 1920x1080, Vulkan, no vsync, default settings, three launches of
each in the order BRUTAL, ours, ours, BRUTAL, BRUTAL, ours; 7,800 frames each, the first 600 left
out:

| | BRUTAL | Ours |
|---|---|---|
| Frames a second | 87, 94, 96 | 110, 103, 93 |
| Worst 1% of frames, ms (median of the windows) | 26.3, 27.2, 28.1 | 22.5, 25.0, 26.2 |
| Render stage, ms (median) | 0.91, 0.96, 0.95 | 0.84, 0.92, 0.96 |

Ours averaged 102 against 92, which looked like a gain. Six more launches of each, in a balanced
order and with the whole machine's CPU load sampled (j0029967, `out/win-fps2.sh`), don't repeat it:

| | BRUTAL | Ours |
|---|---|---|
| Frames a second | 80, 85, 89, 98, 108, 109 | 71, 75, 82, 97, 99, 115 |
| Average | 94.8 | 89.7 |

Over all 18 launches the averages are 93.9 and 93.8, with a standard error of 6 on the difference.
In the twelve, the frame time follows the machine's load (Windows and WSL together, 25% to 47%, the
game included; correlation 0.89, about 0.2 ms a point). What the other load was isn't known: runq
had no other job running. At equal load ours is 0.5 ms a frame slower, with a standard error of 0.5,
so no difference is shown either way. This excludes only differences well above 10%; the finer
measurement is the CPU time on Linux above.

2026-12-26, **used by hand**, by real key and mouse events on Linux and by messages posted to the
window on Windows (no focus taken, the pointer not moved, the clipboard not touched):

- Linux, OpenGL (j0029851), beside BRUTAL's build (j0029877): typing in the game's search with
  accents, Cyrillic, Chinese, Japanese and Korean, arrows, Home, End, Shift selection, Delete, held
  keys, copy and paste; wheel, drags, right click; resizing; full screen at another resolution and
  back; a save named "Colonie d'été 殖民地" written with its picture and loaded; overlays, the
  starmap; quitting with exit 0.
- Windows, Vulkan, in the sandbox (j0029870) and without it (j0029866, j0029892): the same typing,
  an emoji sent as two WM_CHAR, resizing, minimizing and restoring, the monitor's modes in the
  resolution list, closing by the window and by the menu. In the sandbox also the mouse, Save As and
  loading. Without it the game follows the real pointer, as on master, so clicks weren't tried there.
- The launcher on Linux, ours beside BRUTAL's (j0029894, j0029895): 17 pictures after the same
  typing, clicks, wheel, dialog and resize are equal but for the version's text. On Windows,
  `check-launcher-windows.sh` passes (56 checks) and resizing was seen to work.
- Windows, shaderc: with the smooth camera on, the sky behind the temperature overlay is compiled.
  `issue-71-space-overlay` passes so, with our `shaderc_shared.dll` seen loaded (j0029903).
- Windows on AMD's driver (Radeon integrated, 2026.04.17, j0029909): starts, the 16 atlases are on,
  Duplicants, the overlay and typing are right.
- Specs of the changed areas on Linux (j0029907): eight pass (build search, keyboard layouts, the
  Chinese drop-down and tweak search, full screen, no monitor at start, quitting). The typed text
  and font fallback probes, on both builds: 3,193 lines and three pictures, all equal.
- Seen in both builds, so not ours: an emoji is one empty box in the game's own fields, and Xvfb's
  own mode is listed as 0Hz. On lavapipe, at about 3 frames a second, `e2e.py`'s typing of
  characters no key has loses and doubles some, in BRUTAL's build too: it takes the character off
  the key before the player has looked it up.

2026-12-26, **the header check on Windows** (`scripts/c-header-check-windows.sh`; MSVC 14.44.35207,
SDK 10.0.26100.0): 1,144 constants, 188 structs and 470 functions, 5,244 asserts, all hold. Ten
planted errors, at least one in each library, were all caught. The Linux check still passes.

2026-12-26, **more Vulkan calls against BRUTAL's build** (j0029984 ours, j0029985 BRUTAL; api_dump on
lavapipe): splash, loading animation, a colony with the smooth camera, five window sizes and modes,
and pushed descriptors written both ways. 1.23 million calls each, of the same 86 functions. Two
runs of the game don't make the same frames, so what is compared is each function's set of distinct
calls, without handles, addresses and float values. 78 sets are equal, among them five functions no
recording had (`vkCmdPushConstants`, `vkCmdPushDescriptorSetKHR`, `vkGetFenceStatus`,
`vkDestroySemaphore`, `vkDestroySwapchainKHR`). The other eight, each read:

- memory offsets (two), heap use, and the animations' clears and vertex counts: how far each run was;
- `vkCmdBlitImage`: one more size, 1000x600, as the window changed during ours' loading animation;
- `vkQueuePresentKHR`: `OUT_OF_DATE` twice for ours, at a change of size;
- `vkQueueSubmit2`: the last call, cut off at the exit in both files.

Three planted errors (a push constant's size, a bind point, a result) were each found. The values
pushed aren't in the dump.

2026-12-26, **Vulkan calls in the Linux sandbox against BRUTAL's build** (j0030005 ours, j0030021
BRUTAL, with our build's executable, as BRUTAL's build here had the SDK's; 300 frames, the launcher
and the game recorded apart, compared as above).

- The launcher: 4,279 calls of ours, 44 functions; 43 sets are equal, and `vkGetMemoryFdKHR` differs in the
  descriptor's number only.
- The game: 69 functions, 57 sets equal. The others: that number in the import, offsets, buffer
  sizes and index counts, heap use, the last call cut off, and three 96x32 textures more that BRUTAL's
  had uploaded by the end; in the longer run above the sets of texture copies are equal.

2026-12-26, **shared semaphores in the Linux sandbox** (j0030045 ours, j0030046 BRUTAL, 300 frames
each on SwiftShader, Chromium's software Vulkan 1.3, which shares them where lavapipe doesn't).
Both log "imported by opaque descriptor, two semaphores" and exit 0.

- The launcher: 4,001 calls in both, 45 functions, 43 sets equal. `vkGetMemoryFdKHR` (1) and
  `vkGetSemaphoreFdKHR` (2) succeed in both and differ in the descriptor's number only.
- The game: 526,002 calls of BRUTAL's build and 524,108 of ours, 69 functions, 57 sets equal, those
  of `vkCreateSemaphore` and `vkQueueSubmit2` among them. `vkImportSemaphoreFdKHR` (2) succeeds in
  both and differs in that number only. The other 11 differ as in the run above: offsets, buffer
  sizes, index counts, heap use and what the exit cut off.

2026-12-26, **the logs of the two builds on Windows** (the 18 launches of j0029848 and j0029967,
NVIDIA 610.88): what `vkGetPhysicalDeviceImageFormatProperties2` and
`vkGetMemoryWin32HandlePropertiesKHR` answer is on a line of the log, the same in all 18. The
other lines of Vulkan, the presenter and the window say the same but for the spelling of formats, a
zero flag, and the driver's ID, whose name ours had lost ("driver ID 4 (4)"): it has it again, with a
test.

2026-12-26, **stage 6 begun** (the user's word, ahead of macOS): BRUTAL's logo on the main menu, its
two specs and their test mod are gone, as are "Built on BRUTAL" in the READMEs and the mentions in
ARCHITECTURE, PLAN and the code's comments that no longer hold. Still there until macOS has our
libraries: the packages (`NativeLibs.props`), their notice (`NOTICE.txt`), LICENSING's macOS part, the
macOS workflows and scripts, and the tools that compare with BRUTAL (`BindingCompare`,
`GlCallBench`). No macOS player may be given out from this branch before then: BRUTAL's license asks
for the logo. Research notes keep their mentions as history.

2026-12-26, **buffer and image copies recorded, the full check after the cleanup**:

- Vulkan with staged meshes, the smooth camera and two screen captures, on llvmpipe, 400 frames, two
  runs of each build (j0030303 and j0030350 ours, j0030304 and j0030349 BRUTAL's). `vkCmdCopyBuffer`
  is called 1,046 to 1,054 times and `vkCmdCopyImage` twice a run, never in a recording before. No
  call returned an error in the first pair. Each run calls the same 85 functions. In the first pair
  the distinct calls of 70 are equal, `vkCmdCopyImage` among them; with offsets, sizes, counts and
  memory use left out, 83 are. The rest over the four runs: four records cut off in the middle (three
  submits and a barrier), and one image barrier (the depth aspect alone), which one run of each build
  has. Nothing whole is in ours alone. The captures weren't compared: the colony moves on between runs.
- check.sh on the rebased branch (j0030182) passed but for `check-native-crash`'s blocked-file case on
  Windows, which ran a player from before the cleanup, with the file's old name. With the player
  rebuilt, that check passes on Windows: 303 of 303 (j0030306).

2026-12-26, rebased on master cae619809 (the conflicts were the README translations' hash lines) and
a fresh Windows test build for the user's play test, da0a49781 (j0030371). On Windows:

- 900 frames of the menu with the validation layer (j0030380): exit 0, the same warnings as the build
  before; the menu shows no BRUTAL logo.
- `check-launcher-windows.sh` (j0030376): every check ok.
- The sandboxed game through the launcher's window sizes (j0030377): 4,800 pictures, exit 0.

NOTICE.txt in it still names BRUTAL (stage 6, after macOS).

2026-12-27, the user's play test of da0a49781 on Windows: passed ("my own gameplay feels ok"). One
sandboxed session on Vulkan (RTX 3090) with their mods, 3 h 56 min and 1.49 million frames when its
log was read, still running then. No exception, no Vulkan error and no lost device in the log. What
they did in the launcher (typing, copy and paste, exclusive full screen) wasn't recorded, so those
stay open above as not scripted.

The build tools stage 5 needs (docs/DEVELOPMENT.md lists them) are settled: the user has them and
sees no reason to weigh them further.

Rebased on master 5ce5717e9, without conflicts.

2026-12-27, **macOS** (a rented Mac mini M4, macOS 26.7.5, Xcode's clang 21, SDK 26.5):

- **The header check** compiles there: 1,172 constants, 188 structs (1,135 fields) and 470 functions
  match. Five planted errors (a constant, two offsets, two functions) are each named.
- **Library files.** `scripts/build-native-libs-unix.sh macos` builds the eight from the pinned
  sources with Xcode's command line tools and a pinned CMake, in 2 min 25 s on 4 jobs, for macOS 15.0
  as BRUTAL's. Two builds in different folders are byte-identical. They link the system's libraries
  alone, and export the C functions BRUTAL's do. shaderc's lacks one variable, `spvTargetEnvNameMap`,
  which no header has. They record SDK 26.5, BRUTAL's 15.2 and 15.5.
  - Newer SDKs turned on Apple's HVF fonts in FreeType: off, as BRUTAL's has none.
  - SDL3_ttf showed HarfBuzz's functions: hidden, as in BRUTAL's.
- `tools/NativeLibCompare` against BRUTAL's: SDL's drivers and versions, 33 fonts at five sizes, 324
  images and 1,331 shaders are equal, in the same CPU time.
- **The player** publishes there with nothing of BRUTAL's. `--check-natives`: 77 of 77 functions of
  GLFW, 17 of FreeType, 3 of stb; with another library in GLFW's place it fails with 77 missing. A
  colony loads headless: exit 0, no new error.
- **Unit tests**: 15 of 5,563 fail there, none of the bindings': 13 write numbers with the Mac's
  French comma, one wants a newer game build's files than were there, and one sleep ended 1.4 us under
  its limit. The Vulkan ones are skipped (no loader; the Mac player draws with Metal).
- **BRUTAL is out** (stage 6): the last packages, the notice, the license section, `BindingCompare`
  and `GlCallBench`, whose results stand above.
- Found on the way, on master: the Mac build refused the crash window's new export (65c27f058).
- **On its screen, against BRUTAL's build** of master:
  - The Metal device scenes: 17 pictures identical, no check failed.
  - 13 size and mode changes, 1,380 frames: GLFW is called the same, in the same order, but for 105
    calls dropped on purpose (the queries nothing used). 51 window events in each, equal but for how
    the log spells sizes and focus.
  - `scripts/macos-input.py` (menu, colony, occlusion, scroll): the pointer, clicks, 75 of 77 keys, the
    wheel, a trackpad's swipes, typing, copy and paste, Option's dead key, the edges dragged, full
    screen and back, a covered window. Both builds give the same results. F14 and F15 give nothing in
    either. BRUTAL's run of the last start from the preferences was cut short by our guard (a press near
    another program's prompt); ours passed it.
  - The crash window: 16 of 24 pictures identical (4 languages, 2 themes); the other 8 show the
    sample's file name, which was BRUTAL's. Live, it opens over a real crash and ends with exit 139.
  - `scripts/sandbox-check-mac.sh`, ours: strict, standard, relaxed, restart, crash, spoof, launcher and
    present pass.
- Not run there: typing with an input method (it needs a system setting changed), Valve's own
  libsteam_api in the sandbox (a stand-in was used), the full game's content (the files are stripped),
  a display at 2x, and Intel.

2026-12-27, **review of the macOS stage** by a reviewer who didn't write it (reading only): nothing
wrong in the packaged player, five small findings, all fixed:

- Without Xcode's command line tools the build stopped at Apple's stand-in `python3`, before our
  message. The tools are now asked for first, and `build.sh` says it at the start. Tried on the Mac
  with failing stand-ins for both, with an empty and a filled cache; two builds at once still take turns
  and give the same files.
- `macos-probe.yml` gave the x64 program an arm64 GLFW. It builds x86_64's now (the eight build for it
  on the Mac), with a cache key of its own and 45 minutes. The workflow hasn't run.
- NOTICE.txt lacked the macOS file names, and ARCHITECTURE said a publish from Linux has the SDL
  libraries.
- `real-mac/on-mac.sh wipe` left `~/.cache/oni-moono`.

`check-macos-archive.py` asks for all eight libraries now, as Linux's does.

2026-12-27, rebased on master 65c27f058 (one conflict, a line of ARCHITECTURE both changed). On
b7707fdcc, with the review's fixes:

- The Windows debug build, its library files built again from source (j0030598): exit 0.
- `check.sh --full` (j0030599): exit 0. 5,563 unit tests, 0 failed, 11 skipped; check-native-crash
  577 of 577, check-types 141 of 141, check-windows-host 15 of 15.

2026-12-27, **release QA** (Stage 6) on d9bca4e2e:

- The release list, `e2e.py --player both --list tests/e2e/release.txt` (j0030665): exit 0. 73 runs
  passed (28 of them the original game's), 0 failed; 1 spec skipped by the mod gate (Fast Track, not
  on this game version).
- The release archives for Windows and Linux, `scripts/release.sh` (j0030666): exit 0, its checks
  included.
- Both archives searched for "brutal" in every file's name and bytes (ASCII, UTF-16): no file name.
  The text left is Moono's old name (OniBrutal: setup's and the cache's clean-up of an old install,
  the start-up log's group, the old settings folder) and a game controller called BrutalLegendTest in
  the lists of GLFW and SDL. The same search finds the `Brutal.*.dll` files in the release
  v2026.12.25.01.

Then rebased on master bbf97139e without a conflict (two sandbox and log fixes).

2026-12-27, **merged and released**: the user said to merge. f237c8d23 is on master after a build and
the unit tests on it (j0031170: 5,567, 0 failed, 11 skipped), and v2026.12.27.01 (d7a9f448b) is the
first release with it:

- `check.sh --full` on the released commit (j0031212): exit 0.
- CI: all runs green, those of the changed macOS workflows included (macOS, macOS package, macOS
  native host, macOS original player, macOS input). The first push failed 15 Vulkan tests on a
  machine with the Vulkan loader but no driver; they are skipped there now.
- The release's own files, before it was published: Windows, 1,500 frames with a colony in the
  sandbox on Vulkan (j0031252); Linux in a NixOS machine, at standard and relaxed (j0031250): exit 0.

2026-12-27, **CPU time and allocations on Windows**, from the logs of the 18 launches of j0029848 and
j0029967 (above; nine of each build, a running colony on Vulkan, frames past the first 600). Average of
the launches, with the lowest and highest; the times are each launch's median of 140 windows of 60
frames:

| | BRUTAL | Ours |
|---|---|---|
| KB allocated a frame | 118.6 (105.3 to 150.6) | 113.9 (101.9 to 130.1) |
| Main thread ms, all stages | 10.34 (8.87 to 12.18) | 10.56 (8.46 to 12.82) |
| Render stage ms, where the Vulkan calls are | 0.95 (0.85 to 1.04) | 0.98 (0.83 to 1.13) |

The differences (-4%, +2%, +3%) are within the launches' spread (standard deviations of 9 to 11% for
allocations, 11 to 15% for the main thread and 6 to 11% for the render stage). It is coarser than the
Linux measurement: the colony is larger, runs on, and the machine wasn't quiet.

2026-12-27, **CPU time and allocations on macOS**: eight runs of the frame profile workflow on GitHub's
arm64 Macs, four of the release v2026.12.25.01 (BRUTAL) and four of v2026.12.27.01 (ours). Each plays
an early colony for 6 minutes at speed 3 on Metal. Average of the runs, with the lowest and highest;
the start of each run is left out, and the times are medians without the wait to present:

| | BRUTAL | Ours |
|---|---|---|
| KB allocated a frame, average | 32.2 (32.0 to 32.5) | 32.0 (31.2 to 32.4) |
| KB allocated a frame, median window | 23.7 (23.6 to 23.9) | 23.2 (23.2 to 23.3) |
| Main thread ms, all stages | 10.81 (10.59 to 11.01) | 10.21 (7.99 to 11.82) |
| Render stage ms | 2.37 (2.32 to 2.40) | 2.29 (1.84 to 2.52) |

Allocations are no higher. The times show no loss, but ours spread much more (standard deviation 17%
against 2%), all stages together, as from faster and slower machines: a loss below some 10% wouldn't
show. The two releases also differ in other changes. On macOS the game draws with Metal, so only GLFW,
FreeType and stb are of this work.

## Open at the merge

- macOS: what the log's entry of 2026-12-27 lists as not run, and the
  workflows started by hand that the merge changed.

- Stage 4 on Windows: exclusive full screen (it would change the user's display mode), copy and
  paste (the user's clipboard), typing and clicks in the launcher (SDL takes them only with the
  focus).

- Stage 3: `vkGetDeviceFaultInfoEXT` is in no recording of both builds (it takes a real driver crash). The recorder doesn't write the three `vkEnumerate...` questions of the start; the
  lists of layers both builds log from them are the same.
- Semaphores shared in the Linux sandbox have run with ours on a software driver only (above), not
  on a real GPU's.
- A Chinese IME on Windows hasn't been typed with on this branch (the user skips it; their Windows
  has no Chinese input). Low risk: `Win32Ime.cs`, `ImeInput.cs` and the launcher's text input code
  are unchanged, `Win32Ime` calls imm32 itself and gets its window from the same GLFW call, and SDL
  is the version BRUTAL ships. A player with Pinyin could settle it in the launcher's search and
  the build menu's.
