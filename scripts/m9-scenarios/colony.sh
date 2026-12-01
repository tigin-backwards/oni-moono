# A large colony (DeCrew, base game): resumed from the main menu, the mod dialog dismissed, the
# Database opened and searched (text input through Event.PopEvent).
SAVE="${ONI_M9_SAVE:-$root/tests/e2e/fixtures/decrew.sav}"
FRAMES=2300
DUMPS="1550 1700 1950 2200"
ARGS=(--input "620:click:@MainMenuButtons/Button_ResumeGame" --input "1600:click:@ConfirmDialog/**/OKButton" --input "1750:click:@TopRightInfoPanelButtons/Toggle:DATABASE"
      --input "1880:click:@Codex/**/Search/LocTextInputField" --input 1950:text:oxygenx --input 2000:key:Backspace)
