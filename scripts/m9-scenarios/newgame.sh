# A new game from the main menu through embark: Standard, the base game's cluster style, fixed
# coordinates typed into the destination screen, the story traits and game settings panels (the
# Sandbox Mode checkbox and the Hunger stepper), then start: world generation, the Duplicant
# selection and embark. Worldgen runs in real time on its own thread, so everything after the
# start click (f1480) waits 1500 frames more than it needs on a quiet machine (worldgen takes
# about 300): the run is the same on a loaded one. Buttons are clicked by path (ARCHITECTURE.md,
# "Development diagnostics").
FRAMES=4720
DUMPS="620 800 1150 1250 1350 1450 3300 3900 4700"
ARGS=(--input "420:click:@MainMenuButtons/*/Text[text=NEW GAME]" --input "640:click:@ModeSelectScreen/**/StandardGame"
      --input "820:click:@ClusterCategorySelectionScreen/**/VanillaStyleGame"
      --input "1000:click:@CoordinateContainer/SeedInput" --input 1010:keydown:LeftControl --input 1011:key:A --input 1014:keyup:LeftControl
      --input 1020:text:SNDST-A-12345-0-0-0 --input 1030:key:Return
      --input "1160:click:@MenuTabs/Story Traits Tab" --input "1260:click:@ColonyDestinationScreen2/**/CustomizeButton"
      --input "1370:click:@Prefab_Checkbox[contains=Sandbox Mode]/Checkbox" --input "1390:click:@Prefab_CycleSetting[contains=Hunger]/Cycler/Arrow_Right"
      --input "1460:click:@Customization/Header/CloseButton" --input "1480:click:@ColonyDestinationScreen2/**/LaunchButton"
      --input "3920:click:@MinionSelectScreen/**/ProceedButton")
