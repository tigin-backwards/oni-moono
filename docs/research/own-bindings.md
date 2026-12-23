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
| OpenGL | 144 functions, mostly behind `Gl/Gl.cs` |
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
3. **Vulkan.**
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
106 functions of OpenGL, FreeType and SDL. `python3 tools/CHeaderCheckGen/mutation_proof.py` plants
10 mistakes (values, offsets, widths, a struct's size, parameters, a function pointer's type) and
wants each named. A new binding adds its surface in `tools/CHeaderCheckGen/Surfaces.cs`.

It checks Linux x64 layouts, and doesn't see literal offsets in code (`Sdl.DroppedPath`),
constants declared outside the listed classes, or the name a function is looked up by.

### Calls, pixels and events

    scripts/bindings-baseline.py fetch
    scripts/bindings-baseline.py run out/baseline/gl-1 --renderer opengl --only scenes
    scripts/bindings-baseline.py run out/baseline/vk-1 --renderer vulkan --only scenes
    scripts/bindings-baseline.py run out/baseline/game-1 --only game
    scripts/bindings-baseline.py compare out/baseline/gl-1 out/baseline/gl-2

The scenes are the host's `--device-scenes`; the recorders are apitrace and LunarG's api_dump
layer, on Mesa's software drivers. Two runs of the 2026-12-22 build against itself:

| Part | Recorded | Two runs |
|---|---|---|
| OpenGL and GLX calls | 12,059 on 3 threads, with their parameters; buffer contents by size only | equal |
| Vulkan calls | 8,661 on 3 threads, with every struct field; buffer contents not recorded | equal |
| Scenes' pictures | 16 on each renderer | equal in every pixel |
| Input | 31 key, text, button and wheel events | equal |
| Window | 7 position, size, refresh and focus events | equal |
| Main menu's picture | frame 600 | 24% of the pixels differ |

So the noise is zero for all but the menu, whose picture is for looking at: its animations start
after a load that takes another number of frames each time. Left out of the comparison, because
two runs differ there: addresses, the values of handles (they are numbered instead) and the video
memory in use. `GL_NVX_gpu_memory_info` is off in the recording, because llvmpipe's answer to it is
a random number that picks what the host asks next.

Planted in the host and caught: a dropped `glStencilMask` (13 calls missing; every picture stayed
equal), a sampler's `maxLod` of 0.5 for 0 (1 line of 123,085) and a key event without its
modifiers.

Not covered:

- **The scenes call 84 of the 144 OpenGL functions we use.** Missing are uniforms, queries,
  mipmap generation, compressed and 3D uploads, copies between images, polygon offset, two-sided
  stencil and deletes. Vulkan's scenes have no sampler with mipmaps: a wrong `maxLod` planted there
  went unseen. Each stage needs scenes for what it replaces.
- Pointer motion: it is sent, but the input trace has no line for it.
- Contents of uploads: the pictures stand for them.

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
Compare the same window of each launch, as they fall from one to the next. An allocation added to every frame shows; a change of the main thread below
5% doesn't. At 5 frames a second the driver draws on the CPU, so whole frame times say nothing
about a GPU, and the call overhead of a binding needs a benchmark of the calls themselves.

## Deliberate differences

None yet. Expected, with the reasons in own-bindings-behavior.md: one OpenGL loader in place of two
(stage 1), every negative Vulkan result throws (stage 3), characters above U+FFFF arrive whole and
a second dispose of a window does nothing (stage 4).

## Log

- 2026-12-22: branch and goal created. Next: stage 0.
- 2026-12-23: stage 0's work is done; its review is not. The behavior list with 30 tests that pass
  on BRUTAL, the header check, and the baselines above, all on Linux. Learned for the next stages:
  - **Stage 1 starts with scenes** for the 60 OpenGL functions none calls today, recorded on
    BRUTAL first. Otherwise the call stream says nothing about them.
  - Stage 1 is small: 144 function pointers, filled once through the loader we already pass, and
    the check that a context is there. Its header check is one more surface. The three calls glad
    makes for itself leave the stream, which is the one difference to expect.
  - Equal pictures prove little: the call stream found a dropped call that no picture showed.
  - The header check runs on Linux. Its generated C++ has to be compiled on Windows and macOS too
    before the gate "on all three systems" can pass: C's `long` differs on Windows.
  - Not decided: whether BRUTAL's behavior on Windows and macOS (window state, monitors) needs
    baselines there before stage 4. Only Linux ones exist.
