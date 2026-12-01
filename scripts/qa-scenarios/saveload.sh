# Save and load: the DeCrew colony saved from the pause menu (over its own file, confirmed),
# then that save loaded back through the pause menu's load screen (the colony, its newest save),
# and the reloaded colony captured (the newest save is the load screen's first entry,
# SaveTemplate(Clone)#1). The reload brings no mod-differences dialog (the save is
# ours, with no mods), so nothing is clicked after it: the pointer only moves off the load
# screen's button to a natural tile, and nothing may be selected (DetailsScreen).
SAVE="${ONI_M9_SAVE:-$root/tests/e2e/fixtures/decrew.sav}"
FRAMES=3200
DUMPS="1720 1960 2100 3150"
TOLERANCE=0.06
ARGS=(--input "620:click:@MainMenuButtons/Button_ResumeGame" --input "1600:click:@ConfirmDialog/**/OKButton" --input 1640:key:Escape
      --input "1700:click:@PauseScreen/**/SaveButton" --input "1760:click:@ConfirmDialog/**/OKButton"
      --input "1880:click:@PauseScreen/**/LoadButton" --input "1990:click:@ColonyList/**/Prefab_ColonyButton[contains=DeCrew]"
      --input "2120:click:@ColonyView/**/SaveTemplate(Clone)#1/LoadButton"
      --input 3050:move:511,500) # 3050: a natural tile, a world pixel
KEPT_MAX=2 # the first colony's targets stay referenced after the reload (kept by reachability, as Unity keeps them)
# The colony's inventory, which captures barely show. The first load (Resume Game, the clock
# running) counts it: rations and pinned resource amounts. The reload goes through the load
# screen, which stops the clock (Time.timeScale 0) and leaves the game paused: in the original no
# pickupable becomes fetchable until the game runs, so rations read 0 kcal and the pinned
# amounts "..." (measured with a reload probe mod in both players).
DUMP_MATCH=('1720:CurrentRations#1.*text="[1-9][0-9,]* kcal"' '3150:CurrentRations#1.*text="0 kcal"'
            '3150:PinnedResourcesPanel#.*ValueLabel#.*text="\.\.\."')
DUMP_ABSENT=('1720:PinnedResourcesPanel#.*ValueLabel#.*text="\.\.\."' '3150:/DetailsScreen#0[[:space:]]')
