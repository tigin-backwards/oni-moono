# Renaming a Duplicant: the colony's name has no field in play (the top-left label is plain
# text; only the new-game screen names a colony), so the first Vitals row's portrait (Joshua) is
# double-clicked to select him, his details screen's rename button opens the title bar's name
# field (a KInputTextField), whose text is selected (Ctrl+A), typed over ("Qa Renamedx", then
# Backspace) and submitted with Enter. The UI dumps check the field's text while editing and the
# title afterward, so a missed click fails the scenario.
SAVE="${ONI_M9_SAVE:-$root/tests/e2e/fixtures/decrew.sav}"
FRAMES=1960
DUMPS="1810 1950"
ARGS=(--input "620:click:@MainMenuButtons/Button_ResumeGame" --input "1600:click:@ConfirmDialog/**/OKButton"
      --input 1640:key:V --input "1700:click:@VitalsTableScreen/**/Joshua/MinionPortrait" --input "1706:click:@VitalsTableScreen/**/Joshua/MinionPortrait"
      --input "1760:click:@DetailsScreen/TitleBar/**/RenameButton"
      --input 1780:keydown:LeftControl --input 1781:key:A --input 1784:keyup:LeftControl
      --input "1790:text:Qa Renamedx" --input 1800:key:Backspace --input 1820:key:Return)
DUMP_MATCH=('1810:DetailsScreen#0/TitleBar#1/.*/LocTextInputField#[0-9]+[[:space:]].*text="Qa Renamed"'
            '1950:DetailsScreen#0/TitleBar#1/.*/Label#0[[:space:]].*text="Qa Renamed"')
DUMP_ABSENT=('1950:DetailsScreen#0/TitleBar#1/.*/Label#0[[:space:]].*text="Joshua"')
