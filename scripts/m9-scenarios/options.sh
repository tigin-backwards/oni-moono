# The options screens: Graphics (the color mode and resolution dropdowns opened and closed by the
# blocker, the UI scale slider dragged to 135%, which re-scales the whole UI), back to Options,
# then Audio (a volume slider clicked on its track, another dragged by its handle, a checkbox).
FRAMES=1620
DUMPS="700 800 980 1150 1300 1450 1600"
# UI elements by path (ARCHITECTURE.md, "Development diagnostics"); the dropdowns are closed by
# a click on their blocker at 150,700 (an offset from its center), the track click and the drags
# keep their pixels relative to the slider (the value follows the pointer's position), and the
# drags' moves stay pixels: the UI scale applies while the pointer moves.
ARGS=(--input "420:click:@MainMenuButtons/*/Text[text=OPTIONS]" --input "520:click:@OptionsMenu/**/GraphicsButton"
      --input "720:click:@ColorMode/Dropdown" --input "830:click:@FrontEndManager/Blocker+-362,317"
      --input "900:click:@Resolution/Resolution/Dropdown" --input "1000:click:@FrontEndManager/Blocker+-362,317"
      --input "1050:press:@ScaleSettings/**/Handle Slide Area/Handle+-1,1" --input 1060:move:470,517 --input 1070:move:520,517 --input 1080:release:520,517
      --input "1200:click:@GraphicsOptionsScreen/**/DoneButton" --input "1320:click:@OptionsMenu/**/AudioButton"
      --input "1470:click:@SliderContainer[contains=Music]/Slider+-81,1"
      --input "1500:press:@SliderContainer[contains=SFX]/Slider/**/Handle+1,1" --input 1510:move:680,218 --input 1520:move:600,218 --input 1530:release:600,218
      --input "1550:click:@AlwaysPlayMusicToggle/Checkbox")
