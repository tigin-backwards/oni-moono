# What we rely on in the BRUTAL bindings

Stage 0 of [own-bindings.md](own-bindings.md): what the BRUTAL packages do beyond forwarding a
call and that our code needs, so that our bindings do it too or the code that needs it changes.
Observed on the packages Moono builds with on 2026-12-22 (GLFW 2026.10.5, Vulkan 2026.10.3).
Line numbers are those of master e5a6918cc.
Behavior nothing of ours needs is left out, or is under "Not to carry over" when somebody might
copy it.

Paths are under `src/OniMoono.Desktop/` unless they start with `src/`. Tests are in
`tests/OniMoono.UnityEngine.Tests/`. Each passed on BRUTAL before its part was replaced:

| File | Runs on |
|---|---|
| `BindingGlfwTests.cs` (17) | GLFW's Null platform, no display |
| `BindingVulkanTests.cs` (13) | Mesa's lavapipe; skipped without a Vulkan loader or a software device |
| `BindingOpenGlTests.cs` (3) | a driver of the test's functions, no context |
| `BindingToolLibraryTests.cs` (4) | stb and shaderc themselves |

A test's name is given as `Class.Name` with the class shortened to `Glfw`, `Vulkan`, `OpenGl` or
`Tool`.

## Vulkan

Ours since stage 3: `Vulkan/Vk.Generated.cs` and `Vk.cs` (declarations), `Vulkan/VulkanObjects.cs`
(`VulkanLoader`, `VulkanInstance`, `VulkanGpu`, `VulkanDevice`, `VulkanQueue`, `VulkanCommands`).
The table is what BRUTAL's objects did; meant to differ in ours:

- Every negative result throws, whether or not the command lists it (as `VkCheck.Ok` did already).
- Making the instance doesn't list the GPUs and read their properties; `VkContext` does so itself.
  Eight calls fewer at start-up, each asked again right after with the same answer.
- A device's limits are unsigned, as in the C header. BRUTAL's were signed, so a driver's "no limit"
  (0xFFFFFFFF) read as -1: `VkPrograms` then refused the Duplicant atlases and did without dynamic
  uniform buffers. Ours takes both. No recording is of such a driver.
- Enum values are named as the registry has them, in our capitals (`B8G8R8A8Unorm`), and a memory
  heap or type without flags is `0` in the log, not `None`.

Lists keep the length of the first answer, as our callers made them before: a longer second answer
is cut (`INCOMPLETE` isn't handed on; nothing read it), a shorter one ends in zeroed entries.

| Behavior | Where we need it | Test |
|---|---|---|
| **A `Queue` lets one thread in at a time.** `Submit2`, `PresentKHR` and `WaitIdle` each hold one lock per queue object, `WaitIdle` for the whole wait. Vulkan requires the host's access to a queue to be externally synchronized, and we leave that to this lock. | One queue (`Vulkan/VkContext.cs:470`) used by the render thread (`VkFrames.cs:288`, `VkDevice.Background.cs:97`, `VkDevice.Eviction.cs:351`, `VkSplash.cs:107`) and the presenter's (`VkPresenter.cs:988`, `996`, `1059`, `1163`, `1374`). `VkLoadAnimation.cs:19-23` says so. | `Vulkan.A_queue_lets_one_thread_in_at_a_time` |
| **`GetQueue` gives one object per family and index**, so there is one lock. The lookup itself is not locked. | `VkContext.cs:470`, `LauncherVkPresenter.cs:151` (each once, kept) | `Vulkan.A_queue_is_one_object` |
| **An error result throws `VkResultError` with its code; other results are returned.** `PresentKHR` returns `SUBOPTIMAL` and throws `OUT_OF_DATE`. The lock is given back when it throws. | `VkPresenter.cs:996-999`, `1540`; `VkContext.cs:691`, `806`, `844`, `858`; `VkDevice.cs:232`, `286`, `960`; `VkFault.cs:78`; `VkSplash.cs:70`; `VkDxgiTarget.cs:84`, `262`; `VkRemoteTarget.cs:61`; `LauncherVkPresenter.cs:78`, `97`, `323`, `420`. Our `VkCheck.Ok` throws the same type for raw calls. | `Vulkan.Errors_throw_with_their_code_...`, `Vulkan.A_failed_create_throws` |
| **Lists are read by count, then written** into a span of ours: never more than the span holds, and `INCOMPLETE` (returned, not thrown) when there was more. | `VkContext.cs:671`, `825`; `VkPresenter.cs:221`, `1596`, `1634`; `LauncherVkPresenter.cs:374`, `380`, `397` | `Vulkan.A_list_that_changes_between_its_calls_...` (was `Enumeration_writes_what_fits_...`) |
| **`new T()` sets `sType`; every other field is zero.** The field is not public, so nothing of ours sets it, and `default(T)` has none. | Every `new Vk...Info { ... }`: about 77 struct types | `Vulkan.New_structs_name_their_type`, `Vulkan.New_structs_are_zero_but_for_their_type` |
| **Extension and layer names go in as strings**, each made NUL-terminated UTF-8 for the call. Order is the set's. | `VkContext.cs:338`, `463`; `LauncherVkPresenter.cs:66`, `116` | `Vulkan.Names_reach_the_loader_and_the_driver` |
| **`SupportsExtension` compares whole names** against a list read once per physical device. | `VkContext.cs:393-416`, `LauncherVkPresenter.cs:71`, `133` | `Vulkan.Extensions_are_found_by_their_whole_name` |
| **`GetFirstQueueFamilyWithFlag` is -1 when no family has the flag.** | `VkContext.cs:447`, `LauncherVkPresenter.cs:137` | `Vulkan.A_queue_family_nobody_has_is_minus_one` |
| **Each device has its own function table**, loaded with `vkGetDeviceProcAddr`; a function of an extension that is not enabled is null. | Raw calls through `Device.PInvoke`, e.g. `LauncherVkPresenter.cs:179-286`; push descriptors | `Vulkan.Names_reach_the_loader_...` (the enabled ones are there) |
| **The loader is looked up as the class is first used**: `vulkan-1` in System32, `libvulkan.so.1` then `vulkan`, `libvulkan.1.dylib` and Homebrew's folders. A miss left BRUTAL's class unusable for the process; ours throws `DllNotFoundException` each time. | `VkContext.LoaderPresent` (`VkContext.cs:95`) asks first for that reason, by the first name | None: the class is loaded once per process, and a machine without a loader is needed. `LoaderPresent` stays our check. |
| **Enumerated GPUs are `PhysicalDevice` objects we can also make** from a handle (through its internal constructor). | `VkContext.cs:723` | None: `VulkanGpu` takes a handle |

Not locked: `Device.WaitIdle`, which needs every queue synchronized. Ours are called once the other
threads that submit have ended (`VkContext.cs:858`, `VkDevice.cs:958`, `978`, `999`).

## VMA

Ours since stage 2: `Vulkan/Vma.cs`. The library file is still the package's.

| Behavior | Where we need it | Test |
|---|---|---|
| **`vkGetInstanceProcAddr` and `vkGetDeviceProcAddr` have to be given**, and the instance: the library is built to load the rest through them. BRUTAL's `CreateVmaAllocator` filled them in unasked; `VkContext` now does. | `Vulkan/VkContext.cs`, where the allocator is made | `Vulkan.The_allocator_is_given_its_functions_and_returns_its_failures` |
| **Allocations return their result and never throw** (Vulkan's wrappers throw). | `VkFrames.cs`, `VkImages.cs` pass it to `VkCheck.Ok` | the same |
| **Heap limits and budgets are arrays of one entry for each memory heap**; nothing says their length to the library. | `VkContext.cs`: the limits of `ONI_VULKAN_FAIL=heap-limit`, `DeviceLocalRoom`, `TextureHeapUse`, `HeapBudgets` | `Vulkan.The_allocators_heap_limits_and_budgets_are_the_heaps` |
| **The library reads our structs to its own version's end**: 224 bytes of `VmaVulkanFunctions` and 56 of `VmaAllocationCreateInfo`, 8 more each than in the commit its notice names. | `Vma.VulkanFunctions`, `Vma.AllocationCreateInfo`: the last fields stay 0 | `Vulkan.VMA_stays_within_our_structs` (each struct ends where memory can't be touched) |

## GLFW

| Behavior | Where we need it | Test |
|---|---|---|
| **`Init` again is true and does nothing.** The first one also sets the monitor and joystick callbacks; `InitWithoutJoysticks` exists to leave the second out, and sets the binding's private state to match. | `GlfwPlatform.cs:124-181` | `Glfw.A_second_Init_changes_nothing`, `GlfwJoystickTests` |
| **`Terminate` without a successful `Init` does nothing.** | `GlfwPlatform.cs:138-152` (a failed platform, then another), `1935` | `Glfw.Terminate_without_Init_does_nothing` |
| **GLFW's errors reach the `ErrorCallback` event** from the first use of the class on, before `Init`. | `GlfwPlatform.cs:130` | `Glfw.Errors_reach_the_event_with_their_code_and_text` |
| **A window that can't be made throws `InvalidOperationException`** with GLFW's text; it is never a null window. | `GlfwPlatform.cs:307`, `353`, `670`; `RemotePresent.cs` `Open`. See "Found on the way". | `Glfw.A_window_that_cannot_be_made_throws` |
| **The window's state is a cache.** Position, size, framebuffer size, content scale, focus, maximized, iconified and the monitor are read as the window is made, then by GLFW's callbacks. A read makes no call. | `GlfwPlatform.cs:319`, `377`, `428`, `483`, `532`, `541`, `590`, `764`, `943`, `1261`, `1274-1359`, `1572-1609`, `1946`; `RemotePresent.cs` `Resized` | `Glfw.A_new_window_has_its_state_read`, `Glfw.State_is_what_the_last_callback_said_until_a_refresh` |
| **The cache changes before the event is raised**, so a handler that reads the window sees the new state. | `GlfwPlatform.cs:428`, `483`, and every handler that calls `RefreshWindowState` | `Glfw.Handlers_see_the_state_their_event_brings` |
| **`Refresh()` reads everything again, and GLFW's refresh callback does so too** before `OnRefresh`. X11 and Windows send it with most size changes, which hides a missed callback. | `GlfwPlatform.cs:1387` after a mode change | `Glfw.State_is_what_...` |
| **Setting a position, size or visibility the cache already has makes no call.** Position and size setters leave the cache to the callback; `Visible` reads the state again. | `GlfwPlatform.cs:316-318`, `385`, `1358`, `1572`, `1575`, `1700`, `1913` | `Glfw.State_is_what_...`, `Glfw.Visible_makes_no_call_for_the_state_it_has` |
| **`SetFullscreen` and `SetWindowed` read the window's monitor again themselves**: GLFW has no callback for it. | `GlfwPlatform.cs:532`, `923`, `1397` | `Glfw.SetFullscreen_and_SetWindowed_read_the_monitor_again` |
| **A video mode that can't be read is 0x0 at 0 Hz**: `glfwGetVideoMode` returns NULL, and the binding gives an empty mode instead of reading through it. | `GlfwPlatform.cs:904`, `960` (the size asked for, or the last one known, takes its place), `RemotePresent.cs:113` | `Glfw.A_video_mode_that_cannot_be_read_is_zeros` |
| **`PInvoke.MakeContextCurrent(null)` passes NULL**, which releases the thread's context. | `Gl/GlWorker.cs:110`, `118`; `Gl/GlPresenter.cs:434` | None of its own: the OpenGL recording has the `glXMakeCurrent` with no context |
| **`CenterToMonitor` centers by the cached size**, on the monitor's position and current mode. | `GlfwPlatform.cs:317`, `763` | `Glfw.Windows_are_centered_by_the_size_the_cache_has` |
| **`ShouldClose` turns true as the close callback comes, before `OnClose`**, and a handler can set it back. | `RemotePresent.cs` `Open` (the launcher asks the game) | `Glfw.The_close_button_sets_ShouldClose_...` |
| **An exception in a handler is held and thrown by the next `PollEvents`**, inside an `Exception` that names the event (an `AggregateException` for several), once. It never crosses GLFW's native frames. `WaitEventsTimeout` does not throw it. | `GlfwPlatform.cs:888`, `1682`, `1740`. Most handlers catch their own through `Report` (`:1636`); `OnKey`'s, `OnRefresh`'s and `OnFocus`' (`:405`, `477-484`) rely on this. | `Glfw.A_handlers_exception_waits_for_PollEvents` |
| **The callbacks given to GLFW live until the window is disposed.** | Every window | `Glfw.Callbacks_live_as_long_as_the_window` |
| **Text is UTF-8 both ways**: titles, hints, the clipboard, key names. A key without a name, or an empty clipboard, is null; setting a null clipboard throws. | `GlfwPlatform.cs:251`, `1890`, `1899`; `KeyboardLayout.cs:173` | `Glfw.Text_is_UTF_8_both_ways` |
| **Key events carry GLFW's four numbers unchanged**, unknown keys (-1) too. | `GlfwPlatform.cs:405` | `Glfw.Key_events_carry_what_GLFW_said` |
| **The library comes from the assembly's folder**: `glfw3` on Windows, `glfw` elsewhere. | The player's folder layout | None: stage 5's check that the shipped libraries load covers it |

`GlfwWindow.OnChar` cuts a character to 16 bits. We don't rely on it: `GlfwPlatform.cs:414-417`
puts a callback of ours in its place and keeps it alive. With our binding that workaround goes.
The launcher's window (`RemotePresent.cs` `Open`) uses `OnChar`: see "Open questions".

## OpenGL

| Behavior | Where we need it | Test |
|---|---|---|
| **Loading fails without a current context**: no `glGetString`, or one that gives NULL, gives false. The second is what happens in fact: a driver gives its functions' addresses with no context too. | `Gl/GlDevice.cs:117` throws, and the next renderer is tried | `OpenGl.Loading_fails_without_a_current_context`, `OpenGl.Loading_fails_without_a_driver` |
| **Every function is asked of our loader by name, and is null when it gives none.** They are static: one set for the process, whichever context is current. | All of `Gl/`; the loader is `GlDevice.cs:111` | `OpenGl.Every_function_is_the_one_the_loader_gave_for_its_name` |

Since stage 1 this is `Gl/GlNative.cs`, ours, and the tests run on it. BRUTAL's glad ran two
loaders, a native one whose pointers nothing of ours used, then the C# one. Each asked for 699
functions and read the version and the list of extensions. Ours looks up its 142 functions and asks
for the version once (without a context that is the one lookup that fails, with one error of
GLFW's: `Glfw.OpenGL_without_a_context_is_one_error`): `compare --expect glad-gone` has what left the call stream, line by line.
(Lookups are compared as a set of names: that one is asked for more than once doesn't show.)

No code of ours compares one of these pointers with null, and GLX's lookup gives an address for
any name, so an old driver fails at the call. That stays as it is.

## stb and shaderc

Ours since stage 2: `src/OniMoono.UnityEngine/Core/StbImage.cs` and `Vulkan/Shaderc.cs`.

| Behavior | Where we need it | Test |
|---|---|---|
| **A decode that fails is a null image**, which can be disposed. Its size is 0x0 for most files, but a PNM cut short leaves the size it read, and copying its pixels then throws. Callers ask `IsNull` or catch the exception. | `src/OniMoono.UnityEngine/Core/ImageConversion.cs:102`, `src/OniMoono.Host/Launcher/Gfx.cs:140`, `558` | `Tool.Stb_says_a_failed_decode_with_a_null_image` |
| **The pixels are counted by the channels asked for**, not the file's. | the same, `GlfwPlatform.cs:700` | `Tool.Stb_gives_the_pixels_in_the_channels_asked_for`, `Tool.An_image_corpus_decodes` |
| **shaderc takes the source by its length**, whatever follows it; the file name and entry point are NUL-terminated by us. Its message is read before the result is released. | `Vulkan/VkShaderCompiler.cs` `Run` | `Tool.Shaderc_takes_the_source_by_its_length_...` |

## Not to carry over

- **A second `GlfwWindow.Dispose` frees its callbacks' handles again**, by then possibly another
  object's. The first version of `BindingGlfwTests` did it, and the next window's callback was
  collected: the process ended with "A callback was made on a garbage collected delegate". Our
  code disposes each window once (`GlfwPlatform.Dispose`, `RemotePresent.cs` `Close`; read, not
  proven by a run).
- **An error code the wrapper doesn't know is taken as success.** Each Vulkan wrapper throws only
  for the codes its command listed when BRUTAL generated it. The specification allows a newer
  driver no others, so nothing reachable is known. Ours throws for every negative result.
- Logging of every GLFW call and of undisposed objects: nothing of ours reads it.

## Found on the way

- Fixed on master (9440ba2aa): the fallback for hidden OpenGL windows couldn't run. When the driver
  has no single-buffered pixel format, `HiddenGlWindow` (`GlfwPlatform.cs:670`) looked for a null
  window, and the binding throws instead. It now catches the `InvalidOperationException`, so ours
  has to throw that type: `Glfw.A_window_that_cannot_be_made_throws`.
- Fixed on master (f4b3c9bc1): `GlReadback.DropCopy` deleted its copy texture with
  `GlApi.DeleteTexture`, not `GlBindings.DeleteTexture`, so the cache of bindings still had the
  name bound. After a read-back large enough to go through a copy (32 MB), a new texture that was
  given the name was not bound, and its upload went to texture 0. The `call-readback` scene, which
  found it, now draws with new textures after such a read-back.

## Open questions

- The launcher's window waits with `WaitEventsTimeout` and never calls `PollEvents`
  (`RemotePresent.cs:519`, `MainDispatcher.cs:50`), so an exception in one of its handlers would be
  held and never seen. No input that makes one throw is known.
- The launcher's window takes text from `OnChar`, which is cut to 16 bits, so a character above
  U+FFFF (an emoji from an input method) would reach a sandboxed game as another one. On Windows
  the input method's text goes another way (`Win32Ime`). Not tried on Linux or macOS.
