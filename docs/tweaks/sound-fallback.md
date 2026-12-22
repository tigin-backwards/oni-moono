# The game without its sound device

Issue #219: in Moono's Windows sandbox, one player's game stayed at the Klei logo, with no
crash and no error screen. FMOD, the game's sound library, could not start, and the original
game's start-up never moves past a failed FMOD start:

- FMODUnity's `RuntimeManager.Initialize` throws `SystemNotInitializedException`, and the
  RuntimeManager keeps that exception and throws it at every later use.
- `KFMOD.Initialize` catches the first, but its `CollectSoundDescriptions` uses the
  RuntimeManager again outside the catch. `LaunchInitializer.Update` throws every frame before it
  disables itself, so the logo stays.
- `Initialize` retries a failed `Studio::System::initialize` once with FMOD's `NOSOUND` output,
  but not a failed `Studio::System::create`.

On Windows, `create` fails with `ERR_OUTPUT_INIT` whatever the output type when Windows refuses
the process the device-change notices FMOD registers for at its first `create`
(`IMMDeviceEnumerator::RegisterEndpointNotificationCallback`, in FMOD 2.03.12's platform set-up).
FMOD goes on when the register succeeds, and when it answers that Windows' audio service is
missing (`0x80070424`), but then on its `NOSOUND` output, without sound and without an error
(#227). The sandbox without `lpacMedia` and `lpacServicesManagement` is refused them
(`E_ACCESSDENIED`), and the game stays at the logo as in the issue.

`sound-fallback` is always on, whatever tweaks are chosen, and has no row in Moono Tweaks:

- At start, on Windows, a thread logs a `sound device:` line: the Windows version, whether
  device-change notices register, the active outputs, the default output (its description,
  adapter, bus and form factor; not a Bluetooth device's name), its mix format, whether a
  shared-mode stream on it opens, and spatial sound.
- Before FMOD's first `create`, when Windows refuses the notices to this process,
  `fmodstudio.dll`'s import of `CoCreateInstance` (that module's import table entry, nothing
  else) wraps the `MMDeviceEnumerator` FMOD makes. The wrapper passes every call on, except that
  a refused register answers success (and so does that client's unregister): FMOD opens its
  WASAPI output as usual and doesn't follow a new default device. A refused enumerator becomes
  one with no devices, whose register answers `0x80070424`. Without the refusal nothing is
  wrapped.
- An output error that still comes out of `Initialize` (`ERR_OUTPUT_*`) is logged with where it
  came from, and `Initialize` runs again with the output type answered as `NOSOUND`. The game
  then starts without sound. Any other error goes on as before.
- When this fallback started FMOD with no sound output, a dialog on the main menu says the game
  has no sound, once a session.
- After `initialize`, a `sound: FMOD plays through` line gives FMOD's output type, its driver
  count and the driver in use (`NOSOUND` there is a game without sound).
- FMOD's own `create` and `initialize` failures are logged: FMODUnity logs none, as the game's
  `LoggingLevel` is `NONE`. So is FMODUnity's own retry with no sound output after a failed
  `initialize`, which stays silent otherwise, as in the original (Linux test players, whose ALSA
  output can't open, start that way).

Checked with the Windows sandbox at Relaxed without `lpacMedia` and `lpacServicesManagement`
(the test hooks' `ONI_TEST_SANDBOX_DROP_CAPS`): before, 2,399 frames at the logo with the
issue's exception; after, the notices were refused, FMOD's enumerator wrapped, FMOD started at
once and the colony loaded. The `NOSOUND` step was not reached there: FMOD's output started with
no devices.

#227: on Windows 10 in the sandbox at Relaxed, with `lpacMedia`, the notices were refused while
the device and a shared stream opened, and the first wrapper's `0x80070424` started FMOD on
`NOSOUND`: the game had no sound. Checked on Windows 11 outside the sandbox with the notices
taken as refused (the test hooks' `ONI_TEST_SOUND_NOTICES_REFUSED=1`): before, FMOD played
through `NOSOUND`; after, through `WASAPI` on the default device.
