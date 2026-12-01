# Pointer input by UI path drops what it cannot place: on the main menu, a click on a path that
# matches eight buttons, one on a path that matches none, then Options clicked by its text, and
# with the options screen open, Quit clicked by its text (the screen's background covers it).
# The three dropped clicks must be logged, and the captures must equal the menu scenario's: a
# click that went through would have opened another screen by f400, or quit the game.
REFERENCE=menu
FRAMES=640
DUMPS="400 600"
MASKS=("*:$MENU_TILES")
ARGS=(--input 390:click:@MainMenuButtons/ButtonTemplate --input 392:click:@MainMenuButtons/NoSuchButton
      --input "420:click:@MainMenuButtons/*/Text[text=OPTIONS]"
      --input "560:click:@MainMenuButtons/*/Text[text=QUIT]")
EXPECTED_ERRORS=('f390 click @MainMenuButtons/ButtonTemplate: [2-9] elements match:'
                 'f392 click @MainMenuButtons/NoSuchButton: no active element matches'
                 'f560 click @MainMenuButtons/\*/Text\[text=QUIT\]: .*/OptionsMenu#[0-9]+/.* is on top')
