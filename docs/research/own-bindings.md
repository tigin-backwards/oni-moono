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
     depend on it and a test, or why it can't have one.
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

## Deliberate differences

None yet.

## Log

- 2026-12-22: branch and goal created. Next: stage 0.
