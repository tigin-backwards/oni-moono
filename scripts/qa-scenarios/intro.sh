# The Spaced Out intro short the main menu plays on a first launch with the DLC (a 1080p VP8 clip
# timed by its audio; it starts seconds behind its clock while it loads): captured as it plays,
# then closed with its button.
DLC=1
FRAMES=900
DUMPS="300 450 600 880"
MOVING="300 450 600" # each a different moment of the video (its timing follows its audio clock)
ARGS=(--input "800:click:@VideoScreen/CloseButton")
MASKS=("880:$MENU_TILES_DLC")
