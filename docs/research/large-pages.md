# Large memory pages on Linux (2026-12-23)

Status: shipped as the `large-pages` option (Linux, off by default; [TWEAKS.md](../TWEAKS.md#large-memory-pages), `src/OniMoono.Host/LargePages.cs`).

## The idea

The CPU keeps recent address translations in its TLB. A large colony uses about 8 GB of managed
heap and 2 GB of other memory; in 4 KB pages that is far more than the TLB covers, and the game
reads all over it. A 2 MB page needs one translation in place of 512. Linux gives such pages to
ordinary memory (transparent huge pages).

## What works

- **Asking at the start** (`MADV_HUGEPAGE` on the garbage collector's whole reservation, malloc's
  huge-page tunable): only 12-17% of the heap became large. The runtime commits its memory piece
  by piece, so at first use a 2 MB block is mostly not yet all there.
- **Merging after the load** (`MADV_COLLAPSE` of each 2 MB block, Linux 6.1): nearly all of it.
  In one go it stopped the game for 6.3-6.6 s.
- **Merging in the background** (what ships): one block at a time from a thread that rests four
  times as long as each block took. 7.9-8.1 GB took 28-30 s, 5.8-6.2 s of it work.

## Measurements

Linux under WSL2 (6.18), a large late-game colony at speed 3, a quiet machine, release builds
with default tweaks. The main thread's CPU time per frame.

Within one launch, memory switched between small and large pages (the 6 s version): 7% and 12%
less.

Separate launches of the shipped option, on and off in turn, in 8 s segments. The memory is merged
during the second to fourth; "after" is the mean of the six that follow:

| Launch | CPU per frame, after | Mean frame, after | Longest frame, second to fourth segment |
|---|---|---|---|
| on 1 | 13.1 ms | 13.5 ms | 199, 32, 49 ms |
| off 1 | 15.0 ms | 15.4 ms | 194, 49, 30 ms |
| on 2 | 11.4 ms | 11.7 ms | 201, 28, 27 ms |
| off 2 | 16.2 ms | 16.6 ms | 197, 44, 31 ms |

- Both launches with it on beat both with it off, by about 20% on average; launches differ by up
  to 15% among themselves, so take it as a direction, not a figure.
- Merging adds no frame longer than those a load leaves behind anyway. The longest block took
  25-29 ms on the quiet machine, 130 ms on a busy one, in which case a hitch is possible.
- Resident memory stayed within what launches without it use. Collection pauses did not change.

## Open

- One PC and one colony, in a virtual machine, where a translation doesn't cost what it does on Linux
  itself. Native Linux and a Steam Deck are untested.
- Memory taken after the merge (about 1 GB a minute into play) starts on small pages. The kernel's
  own thread (khugepaged) merges advised memory, but slowly at its defaults (16 MB every 10 s).
  Long sessions are not measured.
- Windows has large pages only for memory allocated so, with a privilege users lack by default.
  macOS can't merge memory in use.
