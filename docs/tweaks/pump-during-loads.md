# The window during a save's read

`SaveLoader.Load` reads every object of a save through KSerialization's
`DeserializationMapping.Deserialize`. That code calls nothing of the engine's between objects,
so the window takes no messages while it runs. On a late-game colony (cycle 17,080) the read of
its 17,079 days of reports alone took 6 s. Windows calls a window hung after 5 s without
messages, so it ghosted the game's window, and the hang watcher wrote a dump that paused the
load 1.9 s more. The load then finished normally.

The engine's own long steps already take the window's messages every 100 ms (`MainThreadPump`,
ARCHITECTURE §3, "Window messages during long frames"). `pump-during-loads` does the same for
`Deserialize`:

- A prefix counts its calls. Every 256th call on the main thread it moves the colony load's
  progress count for the hang watcher (`Breadcrumbs.LoadProgressed`, ARCHITECTURE §7, "Hangs")
  and asks the engine's pump. The pump takes the messages when 100 ms have passed since the last.
- Every object goes through `Deserialize`, nested ones too. So it covers any large save, not
  only its reports.
- Nothing the pump receives reaches the game within the frame. The engine keeps GLFW's
  callbacks (keys, mouse, focus, size) and replays them at the next frame's poll, and the pump
  calls no game code. The bytes read and the objects made are the game's.

It is always on and has no row in Moono Tweaks. It stands down for the session when another
owner patches `Deserialize` (`ForeignPatches.Find`), with `pump-during-loads: off (...)` in the
log. `LoadPump.Pumps` counts the pumps for tests.

Measured on the late-game colony on Windows, the same build with and without the pump: the
load's longest gap without window messages went from 4.1 to 5.0 s (Windows called the window
hung once) to 1.1 s, with 152 pumps in place of 113. The save's read (SaveManager.Load) took
11.1 s with the pump and 11.3 and 11.9 s without, so the change in load time is below the
spread between runs.
