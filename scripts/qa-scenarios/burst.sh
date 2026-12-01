# Clicks arriving together between two frames (a fast double-click at a low frame rate): two
# clicks on Options in one frame open the options screen once, then two on its Graphics button;
# the screens must come up as with single clicks, nothing left held.
FRAMES=900
DUMPS="560 760 880"
# The last click lands on the options screen's background, away from its buttons (150,700, an
# offset from the background's center).
ARGS=(--input "420:burst:@MainMenuButtons/*/Text[text=OPTIONS],2" --input "620:burst:@OptionsMenu/**/GraphicsButton,2"
      --input "800:click:@OptionsMenu/background+-362,317")
MASKS=("*:$MENU_TILES")
