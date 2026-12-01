# The Database (codex): a category page, then an article with long wrapped text and links (the
# Tutorials entry, pointed at 5 pixels above its center: where the pointer rests shows in the
# article's captures).
SAVE="${ONI_M9_SAVE:-$root/tests/e2e/fixtures/decrew.sav}"
FRAMES=2010
DUMPS="1950 2000"
ARGS=(--input "620:click:@MainMenuButtons/Button_ResumeGame" --input "1600:click:@ConfirmDialog/**/OKButton" --input "1750:click:@TopRightInfoPanelButtons/Toggle:DATABASE"
      --input "1850:move:@PrefabContentContainer/PrefabLabelWithLargeIcon[contains=Tutorials]+0,-5"
      --input "1860:click:@PrefabContentContainer/PrefabLabelWithLargeIcon[contains=Tutorials]+0,-5")
