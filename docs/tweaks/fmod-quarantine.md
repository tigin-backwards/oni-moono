# The sound memory guard (retired)

`fmod-quarantine` gave FMOD, the game's sound engine, memory of its own in Moono's executable,
held freed blocks back and checked them, against the writes to freed memory behind the heap
corruption crashes of issues #72, #73, #58 and #78. Those writes came from the game's stale
handles to sounds it had released, which U60 764961 clears; the guard caught no real write in
188 logged test runs, and it cost about 90 MB of memory on a large colony. It was retired with
764961. A launch option naming it is ignored with a line on stderr; a settings file's entry is
kept and ignored, and `ONI_FMOD_QUARANTINE_MB` does nothing.
