# Crash blame

When the game crashes with mods on, its crash window lists the mods and turns off the ones it
blames, before the player sees the list. It blames many mods that had nothing to do with the
crash.

**`fix-crash-blame`** fixes how the game finds the mods to blame:

- **The bug.** The game looks at the last exception logged through its `DebugUtil`, often an
  older one than the crash, or at the crash reporter's own call stack when there is none. It
  blames every loaded mod with code on that stack, every mod that patches a method on it,
  whether or not that patch ran, and every mod with a patched method whose `Type.Method` the
  trace's text contains anywhere. Methods many mods patch (`Db.Initialize`,
  `Localization.Initialize`, `Assets.OnPrefabInit`) are on almost every load-time trace, so a
  crash at load turned off dozens of mods. On a set of 61 crashes whose cause is known (37 of
  them a mod's), about two thirds of the game's blame fell on innocent mods.
- **The fix.** The analysis reads the exception the crash window reports, from the engine or
  from `DebugUtil.LogException`, with its inner exceptions, innermost first. It uses only what
  the runtime knows at the time of the crash; there is no list of methods or mods.

## The rules

The **throw site** is the first frame that is not the runtime's, Moono's or Harmony's. Their
assemblies are known by where they were loaded from: the runtime's folder, the player's folder,
and Harmony's own assembly. A frame of a patched method's replacement stands for the original
method (Harmony maps it).

A mod is **blamed** (turned off, as in the original, in red) when:

- the throw site is in one of its assemblies (its own code, a prefix, postfix or finalizer of
  its, or a method Moono stubbed because it names something the game lacks);
- the exception is a `MissingMethodException`, `MissingFieldException` or `TypeLoadException`
  and it is the only loaded mod whose assembly files reference that member, or the only one of
  those whose code was running (a frame of its own, or the replacement of a method it patches);
- the message names its install folder, or one of its assemblies as the runtime names them
  (`'Name, Version=…'`, `Name.dll`, not a namespace).

A mod is a **suspect** (marked in orange, after the mods blamed, left on) when:

- the throw site is a patched method's own body, and the mod has a transpiler or a prefix on it;
- its code is the nearest mod code below the throw site: it called the code that threw;
- the throw site's assembly, or an assembly the message names, is loaded by several mods (the
  same library shipped in more than one mod: a library merged into each mod's assembly is that
  mod's);
- it is one of several mods referencing the missing member.

**Never evidence:** a patch on a method lower on the stack that was not running, and the
trace's text. **No one is blamed** for an `OutOfMemoryException`, an
`InsufficientExecutionStackException` or a stack overflow.

**An error logged as text**, with no exception object, gets the definite rules only: the code
that logged it (the first frame below the game's `Debug` and `DebugUtil` calls) and the message.

Each decision is a line in Player.log:

```
[engine] fix-crash-blame: analyzing the reported System.NullReferenceException; 12 mods
[engine] fix-crash-blame: Some Mod: definite (throw site in its code): SomeMod.Patches.Postfix (SomeMod)
[engine] fix-crash-blame: Other Mod: suspect (prefixes the method that threw): the patched Game.OnSpawn (Assembly-CSharp)
```

## Measured

`out/crash-blame/score.py` (the study's corpus, not in the repository) replays the game's
method and these rules over Player.logs of crashes whose culprit is known by other means
(the mod alone, a bisection, an issue, the game's own load failure):

| | Culprits caught (of 37) | Innocent mods blamed |
|---|---|---|
| The game's method | 20 | 35, in 15 of 61 crashes |
| `fix-crash-blame`, blamed | 34 | 0 |
| `fix-crash-blame`, blamed or suspect | 35 | 0 |

The two culprits it misses broke the game indirectly: no frame, message or reference of theirs
is in the exception.

## What differs from the original

Fewer mods are turned off after a crash, and some are left on in orange. Dev mods are never
turned off, as in the original. `keep-mods-after-crash` leaves every mod on
([its notes](keep-mods-after-crash.md)).

- **Default.** On by default (the player's choice), in the Bug fixes group and left out of
  `exact`.
- **Game updates.** The tweak replaces `KMod.Manager.SearchForModsInStackTrace` (both
  overloads); a game update that changes them, `KCrashReporter.ShowDialog`, `HandleLog` or
  `ReportErrorDialog.BuildModsList` leaves the tweak out, with a line in Player.log.
- **Tests.** `CrashBlameTests` (unit) and [`crash-blame.yaml`](../../tests/e2e/crash-blame.yaml)
  (a mod whose patch throws).
