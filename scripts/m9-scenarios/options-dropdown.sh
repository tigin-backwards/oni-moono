# The options screen's graphics page, then its resolution dropdown shown (its caption and items
# are TextMeshPro texts).
FRAMES=640
DUMPS="560 620"
ARGS=(--input "420:click:@MainMenuButtons/*/Text[text=OPTIONS]" --input "470:click:@OptionsMenu/**/GraphicsButton"
      --input "580:click:@Resolution/Resolution/Dropdown")
