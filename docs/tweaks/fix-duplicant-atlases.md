# The Duplicant atlas fix

`fix-duplicant-atlases` fixes a bug in the game's code: a Duplicant drawn from more than 13
textures shows solid red boxes on parts of its body, in the original game as in Moono. It is on
by default, in the Bug fixes group and left out of `exact`.

- **The bug.** A Duplicant's hat, outfit pieces, face and hair parts and the animation it plays
  each come from an atlas texture. Past 13 of them the parts from the others are drawn as solid
  red boxes, and Player.log has `Atlas overflow: (startIndex=N)` with the list of textures. Mods
  that add Duplicant parts (personality mods built on Dupery, for one) make it common, with a
  Bionic Duplicant's interaction animations such as `anim_bionic_absorb` on top.
- **Without mods too.** Two players' logs with no active mod have the overflow, at 14 textures. The
  body takes 3 (2 of the batch's, `body_swap`), a four-piece outfit 4 or an atmo suit 5, head, hair
  and hat 3, blinking and talking 2: 12 or 13 in all. A tool (`excavator`, `constructor_gun`) is one
  more, and so is `anim_loco_swim`, which a Duplicant with the swimming skill keeps out of the water
  too (`SwimMonitor`). A work animation, a held item or an oxygen mask adds one more each, so 17,
  past the fix's 16, isn't ruled out; no log with the fix on has it so far (6 logs).
- **Why.** `KAnimBatchManager.MaxAtlasesByMaterialType` gives the Duplicants' material
  (`MaterialType.Human`) 13 atlases. `KAnimBatch.AtlasList.Apply` leaves the textures past them
  out of the draw, and `Klei/BatchedAnimationHuman` reads `atlas0` to `atlas12` only: its last
  branch draws a part of any other atlas red. The game names 16 atlases already
  (`KAnimBatchManager.AtlasNames`, `atlas0` to `atlas15`), and the UI material has 16.
- **The fix.** Every renderer edits the program Unity ships for that shader in place: `atlas13`
  to `atlas15` are declared after the program's last texture and read in three more branches
  before the red one (`z < 13.5`, `14.5`, `15.5`), with `atlas12`'s sampler, so no program gets a
  new sampler (Direct3D 11 and Metal allow 16 a stage, and the programs have 16). Nothing is
  compiled that Unity's player does not compile: OpenGL and Metal compile their programs' text
  at run time either way, Vulkan and Direct3D 11 take the edited binaries as shipped ones.
  - OpenGL: the GLCore text (`HumanAtlases.Rewrite`), the new samplers at the uniform locations
    after the last either stage uses (20 to 22), where the driver has the texture units: 19 in
    a fragment stage, 23 in a program (`GL_MAX_TEXTURE_IMAGE_UNITS`,
    `GL_MAX_COMBINED_TEXTURE_IMAGE_UNITS`).
  - Vulkan: Unity's SPIR-V (`HumanAtlasSpirv`): the fragment stage disassembled with
    SPIRV-Tools (shipped with shaderc), edited as text (three images like `atlas12`'s at the
    bindings after the program's last, 39 to 41; `atlas12`'s selection's red block turned into
    three more selections, each with its merge block), assembled with the shipped SPIR-V version
    and validated (`spvValidateBinary`). The three textures join the parameter table the device
    binds by. The device checks the edited program against `maxPerStageDescriptorSampledImages`
    and `maxPerStageDescriptorSamplers` (22 and 20: every binding is seen by both stages).
  - Direct3D 11: Unity's DXBC (`HumanAtlasPatch.Dxbc`): `dcl_resource_texture2d t16`-`t18`
    after the last declaration, and in place of the red `mov` three levels of the
    `lt`/`if_nz`/`sample`/`else` that read `atlas12`, each with its `endif`; the code chunk's
    length, the container's offsets and size, the checksum and the program prefix's SRV count
    are written again. The edited container is read again (checksum, declarations) and checked
    against its bindings as every program is.
  - Metal: Unity's MSL (`HumanAtlasPatch.Msl`): three `texture2d` arguments at the texture slots
    after the last (16 to 18) and three `else if` branches; the parameters gain the three.
  - Each edit matches the shape of the game's U60 program (the chain's last comparison with 12.5,
    `atlas12`'s read with its own sampler, the red value) and gives nothing for any other.
- **Decided once.** The device names its limits as it opens; the first to ask (the tweak, or the
  device building the shader's first program) has every program of the shader the device draws
  edited (`HumanAtlases.Atlases`). Only when every one takes the edit does the device answer 16
  (`RenderDevice.MaxHumanAtlases`); otherwise its programs are drawn as shipped and it answers
  13, with a `duplicant atlases: 13` line in Player.log. The tweak reads that number when the
  game first makes its animation batch manager (a postfix on `KAnimBatchManager.CreateInstance`,
  in `Global.Awake`, when the game's shaders are loaded) and raises the Duplicants' entry to it,
  before a batch or a symbol override controller copies it. With the tweak off, no program is
  edited and the entry stays 13.
- **Where it stays.** A game update that changes the shader keeps its programs as shipped, with
  a `duplicant atlases: 13, as in the original` line: Duplicants past 13 atlases are then red
  again, as in the original. Likewise a driver without the units or limits above.
- **Measured.** Earlier (PR #221, Linux, U60 766861), with the shader's GLCore text drawn on
  Vulkan: a Bionic Duplicant wearing a hat, with three more symbol overrides from other builds
  (15 atlases, 16 while it plays `anim_bionic_absorb`), went from up to 15,684 red pixels to none
  on Vulkan (RTX 5070 Ti) and from up to 8,072 to none on OpenGL (Mesa llvmpipe), its pixels
  equal off and on in the normal view and the Temperature and Light overlays.
- **Measured, the shipped programs edited** (Windows, U60 766861, RTX 3090; Dupery Fixed, More
  Bionics and Pholith): the Bionic Duplicant given Lynk's look, a hat and five symbol overrides
  from outfit builds (14 atlases; Player.log's `Atlas overflow`), six frames at speed 1, red
  pixels in each:
  - Vulkan: off, 10,604 to 11,250 in every frame (the hat a red box); on, none in six.
  - Direct3D 11: off, the same; on, none in five, and 677 in one frame where the batch held 17
    atlases (`Atlas overflow` listing 17), past the 16 the fix gives. With the debug layer on
    (`--d3d11-debug`), no warning or error, none red in six.
  - Lighting: a paused frame of the colony's Duplicants (under 13 atlases), normal view and
    Light overlay: their pixels equal with the tweak off and on on both renderers.
  - Metal (the macOS game tests' runner, an arm64 VM with a paravirtual Metal device; the same
    Duplicant, `fix-duplicant-atlases-red-off` and `-red-on`): off, 1,979 to 12,235 in every
    frame; on, none in six. The edited MSL compiles on the device as the probe decides; one
    that did not would leave the shader as shipped and the game at 13.
  - The edit is made once, when the game makes its animation batch manager: 25 to 35 ms on
    Vulkan (SPIRV-Tools loaded, the stage disassembled, assembled and validated), 4 to 5 ms on
    Direct3D 11. Nothing is compiled but the MSL that Metal compiles from text anyway; with
    the tweak off nothing is edited.
- **Checks.** `tests/OniMoono.UnityEngine.Tests/HumanAtlasesTests.cs` checks the GLCore edit on a
  sample of the text, a text of another shape kept and logged once, and the shader left alone
  when the device does not draw it; `HumanAtlasSpirvTests.cs` the SPIR-V edit of the shipped
  stage (it validates; three images, no sampler more) and modules of another shape;
  `tests/OniMoono.Assets.Tests/HumanAtlasPatchTests.cs` the DXBC and MSL edits on samples and on
  the shipped Windows and macOS programs.
  [`tests/e2e/fix-duplicant-atlases.yaml`](../../tests/e2e/fix-duplicant-atlases.yaml) (ours
  only) checks that the game's entry is 16 and that the shader took the change;
  `fix-duplicant-atlases-red-off` and `-red-on` (by hand, also on the macOS runner with its
  `only` input, which uploads the shots) show the Duplicant above with and without the tweak.
