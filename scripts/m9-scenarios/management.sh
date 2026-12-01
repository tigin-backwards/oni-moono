# The DeCrew colony's management screens, opened with their hotkeys and closed with Escape:
# Priorities (L, scrolled with the wheel, the pointer over its table at 512,420, an offset from
# its view: the row under it shows hovered), Vitals (V) and Consumables (F).
SAVE="${ONI_M9_SAVE:-$root/tests/e2e/fixtures/decrew.sav}"
FRAMES=2080
DUMPS="1720 1860 2000"
ARGS=(--input "620:click:@MainMenuButtons/Button_ResumeGame" --input "1600:click:@ConfirmDialog/**/OKButton"
      --input 1640:key:L --input "1680:move:@JobsTableScreen/**/Scroll View/Viewport+109,103" --input 1690:scroll:0,-3 --input 1740:key:Escape
      --input 1780:key:V --input 1880:key:Escape
      --input 1920:key:F)
