# The FMOD steal fix

`fmod-steal-fix` patches, in memory, a write to freed memory inside FMOD itself. It is on by
default, in the General group and part of `exact`, and it applies only to the exact FMOD files it
was written for. Issues #78, #72, #73 and #58.

**The bug.** In FMOD 2.03.12 (build 160365), `EventInstance::changeStateStopped` fires STOPPED,
destroys the instance when the game has released it, and then clears the instance's timeline
position (`this+0x4B0`, what `getTimelinePosition` reads). When the destroy happened there and
then, that store writes 4 zero bytes into the freed instance (offset 0x4B8 of a freed
1,312-byte block). It happens when a bus's instance limit (Stealing = Oldest) steals an instance
that is still loading its sample data: `BusInstance::addPlayingEvent` stops it straight away, the
stack of FMOD's forum thread 24589. In the game, the Duplicants' TileSnow movement sounds share
such a bus: ten of them started and released in one frame write to freed memory twice.

**The patch.** Only that store is skipped, and only when the instance was destroyed before it:

- Linux (`libfmodstudio.so`): the destroy is inlined, and the store follows its call. The
  `test eax,eax; jne epilogue` after the call becomes `jmp epilogue`. eax is 0 after a successful
  destroy, the value the function returned after the store; on an error the original jumped to
  the epilogue too. The paths that defer the destroy jump to the store as before.
- Windows (`fmodstudio.dll`): the destroy is a helper (fmodstudio+0x69790) that destroys at once
  unless the instance is flagged at +0x2F8 (0x80) or the system is in its update (+0x7A8). The
  site jumps to a stub in the slack at the end of the module's code section, which reads those two
  conditions into edi (the helper reads them first thing, unchanged) and jumps back to the
  helper's call, still in the function; after the call, the original's `test eax, eax` and a jump
  to a second stub, which returns an error as before, goes back to the store when the destroy was
  deferred, or skips it, counts it in the slack at the end of the data section and returns 0. The
  stubs call nothing, so the only return address involved is the call's own, in the function, at
  an instruction that is no epilogue: a stack walk from inside the helper unwinds through the
  function's own unwind data. At start, the system's unwinder must take a synthetic stack from the
  new return address to the same caller as from the original one, or the original bytes are put
  back and nothing stays written. edi is saved by the function, used as a loop variable until
  +0x68A3A and dead from there to its restore at +0x68A85.
- U60 ships FMOD's logging build of the same version (`fmodstudioL.dll`, `libfmodstudioL.so`),
  the same code with logging around it. Linux: the `je store` after the destroy's call is
  retargeted to the `xor ebp,ebp; jmp epilogue` just past the store (one byte). Windows: the
  same two stubs, with r15 for the decision (the function saves r15 in its prolog, restores it
  in its epilogue and does not use it after the site; edi holds the call's result there), the
  original's `mov edi, eax` kept after the call, and an error sent to the original's logging
  path.

Every other path runs the same instructions on the same state, and the STOPPED and DESTROYED
callbacks come in the same order.

**When it applies.** It is applied in a postfix on FMODUnity's `RuntimeManager.Initialize` once
FMOD Studio runs, before the game has made any instance, and only when all three match:

- FMOD's version (2.03.12 build 160365, as the core library reports it to the core system's
  getVersion).
- The hash of the loaded Studio library's file (U59's `fmodstudio.dll` and
  `libfmodstudio.so`, which U60 763796, 764025, 764961, 766087 and 766861 ship too, and the
  U60 betas' `fmodstudioL.dll` and `libfmodstudioL.so`, the same from 761015 to 763612). On Linux it is
  the file's SHA-256. On Windows it is the Authenticode image hash: the SHA-256 of the file
  without its signature, the header's checksum and the signature's directory entry, the digest
  a signature itself stores. 764961, 766087 and 766861 ship the same `fmodstudio.dll` with an
  Authenticode signature appended, a new one each build; a new signature leaves the image hash
  as it is, so all six builds are one row, and a build that only re-signs the file needs no new
  one. Any other changed byte, in the code, the data or the headers, gives another hash.
- Every byte the patch relies on: the site and what follows it to the epilogue, and the
  destroy's code (on Windows also the slack still empty).

With anything else, such as a game update that ships another FMOD, nothing is written.
`fmod-steal-fix: not applied, …` names what did not match, and FMOD runs as shipped.
`fmod-steal-fix: FMOD 2.03.12's store …` says it is in. On Windows the line at quit
counts the stores skipped.

**Measured** (2026-11-11):

- **FMOD's own repro,** with the game's banks and library (ten TileSnow instances started and
  released in one batch), on Windows and Linux, synchronous and asynchronous update, with U59's libraries
  and with U60's logging ones: two writes
  to freed memory without the patch, none with it (the Windows counter: 2 stores skipped). With
  the sample data loaded first (the control) there were none either way, and nothing skipped.
  The callbacks come in the same order with and without it.
- **In the game on Windows** the patch is applied at start and the colony plays on. A test that
  started and released ten TileSnow instances every 5 seconds for 50 seconds of a late-game
  colony stole no loading instance (0 skipped). Three sessions of 25 minutes or less without
  the patch logged none of its writes either. On that colony the path is rare.
