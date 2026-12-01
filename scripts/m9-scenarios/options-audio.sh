# The options screen's audio page (vertices of the elements whose path contains $VERTS).
FRAMES=600
DUMPS="560"
ARGS=(--input "420:click:@MainMenuButtons/*/Text[text=OPTIONS]" --input "470:click:@OptionsMenu/**/AudioButton" --dump-ui-vertices "${VERTS:-SliderContainer#2/}")
