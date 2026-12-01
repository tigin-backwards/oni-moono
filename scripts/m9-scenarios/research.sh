# The research screen (measurement): opened, then zoomed out with the wheel, dumped before and
# after the zoom. The wheel zooms around the pointer, put at 512,400 by an offset from the tree's
# scroll view.
SAVE="${ONI_M9_SAVE:-$root/tests/e2e/fixtures/decrew.sav}"
FRAMES=1760
DUMPS="1645 1660 1680 1700 1715 1740"
ARGS=(--input "620:click:@MainMenuButtons/Button_ResumeGame" --input "1600:click:@ConfirmDialog/**/OKButton"
      --input 1640:key:R --input "1690:move:@ResearchScreen/Content/ScrollRectRoot+-187,17" --input 1710:scroll:0,-5)
