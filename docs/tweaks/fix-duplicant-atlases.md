# The Duplicant atlas fix

`fix-duplicant-atlases` fixes a bug in the game's code: a Duplicant drawn from more than 13
textures shows solid red boxes on parts of its body, in the original game as in Moono. It is on
by default, in the Bug fixes group and left out of `exact`.

- **The bug.** A Duplicant's hat, outfit pieces, face and hair parts and the animation it plays
  each come from an atlas texture. Past 13 of them the parts from the others are drawn as solid
  red boxes, and Player.log has `Atlas overflow: (startIndex=N)` with the list of textures. In
  the base game a Duplicant rarely gets there; mods that add Duplicant parts (personality mods
  built on Dupery, for one) make it common, with a Bionic Duplicant's interaction animations
  such as `anim_bionic_absorb` on top.
- **Why.** `KAnimBatchManager.MaxAtlasesByMaterialType` gives the Duplicants' material
  (`MaterialType.Human`) 13 atlases. `KAnimBatch.AtlasList.Apply` leaves the textures past them
  out of the draw, and `Klei/BatchedAnimationHuman` reads `atlas0` to `atlas12` only: its last
  branch draws a part of any other atlas red. The game names 16 atlases already
  (`KAnimBatchManager.AtlasNames`, `atlas0` to `atlas15`), and the UI material has 16.
- **The fix.** Decided once, before the renderer builds a program:
  - The engine adds `atlas13` to `atlas15` to the shader's GLCore fragment stage, with their
    three branches before the red one (`HumanAtlases` in
    `src/OniMoono.Desktop/Gl/GlPrograms.cs`). The new samplers take the uniform locations after
    the last either stage uses (20 to 22). The OpenGL device builds that text where its driver
    has the texture units: 19 in a fragment stage, 23 in a program
    (`GL_MAX_TEXTURE_IMAGE_UNITS`, `GL_MAX_COMBINED_TEXTURE_IMAGE_UNITS`, queried as the device
    opens). Unity's Vulkan program has the 13 samplers compiled in, so the Vulkan device draws
    this one shader from its GLCore text compiled to SPIR-V, the route mods' shaders take, where
    the device's per-stage limits allow 23 samplers.
  - That route is lit as Unity's Vulkan program is. Its SPIR-V (read with
    `ShaderSurvey vulkan`) takes the light buffer at the pixel's own world row
    (`vs_TEXCOORD1.y * _WorldSizeInfo.w`), where the GLCore text turns it into `1 - y / height`,
    so the turn is dropped there, as OpenGL drops it on Windows (`AnimationLight`, issue #76).
    The other textures, the atlases, `_WorldZoneTex` and `_DiseaseOverlayTex`, both programs
    read at the same coordinates.
  - The tweak reads how many atlases the device draws (`RenderDevice.MaxHumanAtlases`) and, when
    the game makes its animation batch manager (a postfix on `KAnimBatchManager.CreateInstance`),
    raises the Duplicants' entry to it, before a batch or a symbol override controller copies it.
- **Where it stays.** Direct3D 11 and Metal draw the shipped programs (DXBC; Metal's source with
  its parameter table), which cannot take a text change: the device says 13, and the tweak logs
  `fix-duplicant-atlases: Duplicants keep the game's 13 atlases`. Windows' `auto` starts with
  Direct3D 11 on an integrated GPU. A driver without the units or limits above also keeps 13,
  with a `duplicant atlases: 13` line in Player.log. A game update that changes the shader's
  text keeps its own text, with a `duplicant atlases: ... does not know` line; Duplicants past
  13 atlases are then red again, as in the original.
- **Measured.** Linux, U60 766861, a colony with Dupery Fixed, More Bionics and Pholith: a Bionic
  Duplicant wearing a hat, with three more symbol overrides from other builds (15 atlases, 16 while it
  plays `anim_bionic_absorb`), red pixels in a crop on it over six frames:
  - Vulkan (RTX 5070 Ti): off, `Atlas overflow` in Player.log and up to 15,684 red pixels (three of six
    frames); on, no overflow and none in six frames.
  - OpenGL (Mesa llvmpipe): off, `Atlas overflow` and up to 8,072 (two of six); on, none in six.
  - Light on Vulkan, the same paused frame with the Duplicant lit: its pixels equal with the tweak off
    and on, in the normal view and the Temperature and Light overlays. Drawn on the GLCore route
    without the turn dropped (`ONI_VULKAN_ROUTE=glcore`), they differ in 2,147 pixels by up to 9 levels.
- **Checks.** `tests/OniMoono.UnityEngine.Tests/HumanAtlasesTests.cs` checks the change on a
  sample of the text, a text of another shape kept and logged once, and the shader left alone
  when the device does not draw it.
  [`tests/e2e/fix-duplicant-atlases.yaml`](../../tests/e2e/fix-duplicant-atlases.yaml) (ours
  only) checks that the game's entry is 16 and that the shader took the change.
