<!-- translated from README.md blob a7dc4c57a634aba53e579dbb9b4d6ea5061a93d5 -->
# Moono

[English](README.md) | [简体中文](README.zh-CN.md) | [한국어](README.ko.md) | [Русский](README.ru.md) | Deutsch | [Português (Brasil)](README.pt-BR.md) | [日本語](README.ja.md) | [Français](README.fr.md) | [Español](README.es.md) | [Tiếng Việt](README.vi.md)

Ein inoffizieller, superschneller, super sussy Ersatz für die Unity-Schicht von Oxygen Not Included,
handwerklich liebevoll von Claude gefertigt. In einer Kolonie im späten Spiel läuft das Spiel mit bis zu 13× der
Bildrate des Originals ([Leistung](#leistung)).

<p align="center"><img src="docs/images/moo-comet.webp" alt="Eine Gasende Muh, die als Komet herabfällt" height="240"></p>

Ich habe das hauptsächlich aus Spaß gemacht, um zu sehen, wie weit die Leistung von Oxygen Not Included
auf einer modernen .NET-Runtime (CoreCLR) gehen kann. Die Idee hatte ich schon länger, aber keiner der
vorhandenen C#-Renderer hat bei mir Freude entfacht. Als [BRUTAL](https://github.com/ahwootech/BRUTAL) Open Source wurde,
war das eine gute Ausrede, ein neues, sexy Spielzeug auszuprobieren.

Moono führt Kleis originale DLLs aus und patcht sie beim Laden dort, wo sich Mono und .NET
[unterscheiden](docs/ARCHITECTURE.md). Alles, was sie von Unity brauchen, ist hier neu implementiert.

## Einrichtung

Du brauchst deine eigene Kopie des Spiels auf Steam, unter Windows, Linux oder macOS auf Apple Silicon
(ab macOS 15; Intel-Macs werden nicht unterstützt). Direkt unterstützt
werden nur Steam-Kopien. Kopien aus anderen Quellen, etwa aus dem Epic Games Store oder von WeGame
(China), können funktionieren, wenn du Moono mit `--game "<Spielordner>"` startest
([Details](docs/INSTALL-MODES.md#direct-launch---game)), sind aber nicht getestet.

Moono ersetzt die Engine, statt das Spiel zu patchen, und kann daher nicht als gewöhnlicher Harmony-Mod
ausgeliefert werden. Das Workshop-Objekt oder ein Setup-Skript hängt es in die Steam-Startoptionen des Spiels ein, und du startest das Spiel
weiterhin wie gewohnt über Steam.

### Aus dem Steam Workshop (Option A)

Abonniere [Moono im Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3837112063)
und starte das Spiel über Steam. Klicke auf **Installieren & Startoption kopieren**, wenn Moono fragt, füge die
Zeile in Steam in die **Startoptionen** von Oxygen Not Included ein, beende dann das Spiel und klicke auf „Spielen“. Danach
aktualisiert sich Moono mit dem Workshop-Objekt selbst.

### Aus GitHub-Releases (Option B)

1. Lade das neueste Release von der
   [Release-Seite](https://github.com/tigin-backwards/oni-moono/releases/latest) herunter:
   `oni-moono-…-windows-x64.zip`, `oni-moono-…-linux-x64.tar.gz` oder `oni-moono-…-osx-arm64.tar.gz`,
   und entpacke es an einen beliebigen Ort.
   (Oder klone dieses Repository; das Setup baut den Player dann selbst und installiert dafür das .NET SDK
   für deinen Benutzer, falls du es nicht hast.) Die Releases sind für das aktuelle Update des Spiels, U60; für
   U59 nimm [2026.11.19.03](https://github.com/tigin-backwards/oni-moono/releases/tag/v2026.11.19.03).
2. Führe das Setup-Skript im entpackten Ordner `oni-moono` aus:
   - Windows: Doppelklick auf `setup.cmd` (es führt `setup.ps1` aus und lässt das Fenster offen)
   - Linux: `./setup.sh`
   - macOS: `bash setup.sh` im Terminal

   Es findet deine Installation von Oxygen Not Included über Steam, gibt eine Zeile für die Startoptionen
   des Spiels aus und legt sie, wo möglich, in deine Zwischenablage.
3. Klicke in Steam mit der rechten Maustaste auf Oxygen Not Included → Eigenschaften → Startoptionen und füge die Zeile ein.

   ![Der Eigenschaften-Dialog von Steam mit dem Feld für die Startoptionen](docs/images/steam-launch-options.png)

Dann klicke wie gewohnt in Steam auf „Spielen“.

- **Optimierungen:** Wähle die optionalen Optimierungen (siehe unten) im Spiel aus, in **Moono Tweaks** im
  Hauptmenü, unter Mods.
- **Aktualisieren:** Hol dir die neue Version und führe das Setup erneut aus. Die Startoptionen und deine Auswahl
  an Optimierungen bleiben erhalten.
- **Zurück zum Original:** Leere die Startoptionen, um zum originalen Spiel zurückzukehren.

Unter Linux führt Steam als Flatpak oder Snap Spiele in einer Sandbox aus, die den Großteil deines
Home-Ordners nicht sieht. Das Setup bemerkt das und installiert den Player im Ordner der Sandbox. Snap ist
getestet, Flatpak noch nicht.

Auf dem Mac entfernt das Setup außerdem die Quarantäne des Downloads vom entpackten Ordner, damit
macOS den Player starten lässt ([Details](docs/INSTALL-MODES.md#macos)).

Du brauchst einen Grafiktreiber mit Vulkan 1.3, oder OpenGL 4.5 als Fallback (auf dem Mac nutzt Moono
Metal). Das Spiel nutzt dein normales Steam-Konto, deine DLCs, Spielstände,
Einstellungen und Mods.

### Manuelle Installation

Das Setup-Skript oben ist auf den meisten Systemen der einfachste Weg. Folge diesen manuellen Schritten, wenn
du mehr Kontrolle willst, die Installation anpassen musst oder in einer Sandbox-Umgebung arbeitest und
dort kein Skript von außerhalb ausführen möchtest. Den Player selbst zu bauen, wird hier nicht behandelt. Die
Build-Schritte findest du in den Setup-Skripten oder in [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

<details>
<summary>Linux</summary>

Die Beispielpfade entsprechen denen von `setup.sh`, mit `~/Downloads/oni-moono/` als Ort
der heruntergeladenen und entpackten Dateien. Du kannst andere Pfade wählen, musst sie dann aber in den
Befehlen und den Steam-Startoptionen unten überall gleich anpassen.

1. **Finde den Spielordner.** Er muss `OxygenNotIncluded` und
   `OxygenNotIncluded_Data/Managed` enthalten. Übliche Orte der Steam-Bibliothek sind:

   - Standard-Steam: `~/.steam/steam/steamapps/common/OxygenNotIncluded` oder
     `~/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Snap-Steam: `~/snap/steam/common/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Flatpak-Steam:
     `~/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/common/OxygenNotIncluded`

   Liegt das Spiel in einer anderen Steam-Bibliothek, nimm stattdessen den Ordner `steamapps/common/OxygenNotIncluded`
   dieser Bibliothek. Prüfe, dass `OxygenNotIncluded` die Linux-Programmdatei ist; eine Windows-Installation
   über Kompatibilitätstools (Proton) funktioniert nicht.

2. **Leg den Player dort ab, wo Steam darauf zugreifen kann.** Im heruntergeladenen Archiv sollte der Ordner `player`
   die Programmdatei `OniMoono` und die zugehörigen Dateien enthalten.

   (Die `rm -rf`-Befehle in den folgenden Beispielen entfernen einen vorherigen `player`-Ordner, falls du
   aktualisierst. Prüfe den Pfad, bevor du sie ausführst, oder nimm stattdessen deinen Dateimanager.)

   Bei einer normalen Steam-Installation kannst du den Ordner `player` dort lassen, wo du das
   Archiv entpackt hast (so macht es `setup.sh`), oder ihn an einen praktischen Ort kopieren:

   ```bash
   # Default Steam
   mkdir -p "$HOME/.local/bin/oni-moono"
   rm -rf "$HOME/.local/bin/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" "$HOME/.local/bin/oni-moono/player"
   ```

   Snap- und Flatpak-Steam laufen in Sandboxes und kommen eventuell nicht an Dateien an anderen Stellen deines
   Home-Ordners heran. Kopiere den Player an den Ort, den die Sandbox von Steam sieht:

   ```bash
   # Snap Steam
   mkdir -p "$HOME/snap/steam/common/oni-moono"
   rm -rf "$HOME/snap/steam/common/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" "$HOME/snap/steam/common/oni-moono/player"
   ```

   ```bash
   # Flatpak Steam
   mkdir -p "$HOME/.var/app/com.valvesoftware.Steam/data/oni-moono"
   rm -rf "$HOME/.var/app/com.valvesoftware.Steam/data/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" \
     "$HOME/.var/app/com.valvesoftware.Steam/data/oni-moono/player"
   ```

3. **Prüfe das Ausführungsrecht.** Die Player-Programmdatei `OniMoono` muss ausführbar sein. Setze das Recht bei Bedarf,
   mit dem Pfad, an dem du den Player abgelegt hast:

   ```bash
   chmod +x "$HOME/.local/bin/oni-moono/player/OniMoono"
   ```

   Für Snap oder Flatpak nimm die entsprechenden Pfade von oben. Prüfe mit `ls -l`, dass die Datei existiert und
   ausführbar ist.

4. **Setze die Startoptionen in Steam.** Klicke in Steam mit der rechten Maustaste auf Oxygen Not Included → Eigenschaften →
   Startoptionen. Gib eine Zeile ein und ersetze den Beispielpfad durch den vollständigen Pfad zu deinem Player:

   ```text
   "/home/your-username/.local/bin/oni-moono/player/OniMoono" -- %command%
   ```

   Für Snap lautet der Pfad zur Programmdatei typischerweise:

   ```text
   "/home/your-username/snap/steam/common/oni-moono/player/OniMoono" -- %command%
   ```

   Für Flatpak typischerweise:

   ```text
   "/home/your-username/.var/app/com.valvesoftware.Steam/data/oni-moono/player/OniMoono" -- %command%
   ```

   Ersetze `/home/your-username` durch den tatsächlichen Pfad deines Home-Ordners. Verwende in den Startoptionen kein
   wörtliches `~` oder `$HOME`. Lass die Anführungszeichen um den Pfad zur Programmdatei stehen, besonders wenn er
   Leerzeichen enthält.

Klicke in Steam auf „Spielen“. Startet das Spiel nicht, prüfe, ob der Pfad in den Startoptionen zum tatsächlichen
Ort des Players passt, ob `OniMoono` ausführbar ist und ob der Spielordner die
Linux-Version enthält. Hilft das nicht, starte Steam aus einem Terminal und achte nach dem Klick auf „Spielen“
in der Ausgabe auf einen Hinweis.

Für Updates lädst du das neue Release-Archiv herunter und wiederholst die Schritte, wobei du den Ordner `player` ersetzt.

Um Moono zu entfernen und zum originalen Spiel zurückzukehren, lösche den Ordner `player` dort, wo du ihn
abgelegt hast, und leere die Startoptionen in Steam.

</details>

<details>
<summary>Windows</summary>

1. **Leg den Player ab.** Im heruntergeladenen Archiv enthält der Ordner `player` die Datei `OniMoono.exe`
   und die zugehörigen Dateien. Kopiere ihn nach `%LOCALAPPDATA%\oni-moono\player`, den Ort, den
   `setup.ps1` verwendet (füge `%LOCALAPPDATA%` in die Adressleiste des Explorers ein, um ihn zu öffnen). Du kannst
   einen anderen Ordner wählen, aber mit diesem bleiben die Startoptionen gleich, wenn du das Setup später
   ausführst. Falls du aktualisierst, entferne zuerst den vorherigen Ordner `player`.

2. **Setze die Startoptionen in Steam.** Klicke in Steam mit der rechten Maustaste auf Oxygen Not Included → Eigenschaften →
   Startoptionen. Gib eine Zeile ein und ersetze den Beispielpfad durch den vollständigen Pfad zu deinem Player:

   ```text
   "C:\Users\your-username\AppData\Local\oni-moono\player\OniMoono.exe" -- %command%
   ```

   Ersetze `C:\Users\your-username` durch den tatsächlichen Pfad deines Benutzerordners. Verwende
   `%LOCALAPPDATA%` nicht in den Startoptionen. Lass die Anführungszeichen um den Pfad zur Programmdatei stehen.

Klicke in Steam auf „Spielen“. Startet das Spiel nicht, prüfe, ob der Pfad in den Startoptionen zum tatsächlichen
Ort des Players passt.

Für Updates lädst du das neue Release-Archiv herunter und wiederholst die Schritte, wobei du den Ordner `player` ersetzt.

Um Moono zu entfernen und zum originalen Spiel zurückzukehren, lösche den Ordner `player` und leere die
Startoptionen in Steam.

</details>

## Leistung

Moono führt denselben Spielcode schon ohne Optimierungen 3–4,5× schneller aus, mit ihnen bis zu 13× schneller.
Drei Dinge machen das möglich:

- **Eine Engine, die darauf gebaut ist, wie ONI sie nutzt.** Das Spiel macht in jedem Frame über eine Million kleine
  Engine-Aufrufe: Es fragt die Position eines Objekts ab, seine Komponenten oder ob es noch existiert.
  Moono beantwortet diese Aufrufe etwa 15× schneller als Unity.
- **CoreCLR statt der wirklich miesen Mono-Runtime, die Unity mitliefert.** Speicherverwaltung und die
  eingebauten Bibliotheken brauchen etwa ein Fünftel der Zeit.
- **Über 40 Optimierungen**, die langsame Teile des Spielcodes ersetzen. Die meisten liefern exakt dieselben
  Ergebnisse; einige wenige weichen auf eine Art ab, die du nicht siehst.

In einer Spaced Out!-Kolonie im späten Spiel mit allen DLCs (Zyklus 17.000+), unter Windows, auf demselben Rechner, direkt nacheinander, mit allen Optimierungen von Moono an:

| | Original | Moono | |
|---|---|---|---|
| Bildrate bei Geschwindigkeit&nbsp;3 | etwa 11&nbsp;FPS | etwa 144&nbsp;FPS | etwa 13× |
| Laden des Spielstands | 2&nbsp;min&nbsp;22&nbsp;s | etwa 25&nbsp;s | etwa 5,5× schneller |
| Standbild beim Autosave | etwa 26&nbsp;s | etwa 2,2&nbsp;s | etwa 12× kürzer |
| Spielstart bis zum Hauptmenü (alle DLCs, zweiter Start) | etwa 17,4&nbsp;s | etwa 10,3&nbsp;s | etwa 1,7× schneller |

Wie viel schneller es läuft, hängt von deiner Hardware ab. Moono entfernt den Overhead der Runtime, also gilt: Je
schneller deine CPU, desto mehr vom Gewinn siehst du. Auf langsameren Rechnern bremsen dich andere Dinge
früher aus: zu wenig Arbeitsspeicher oder die C++-Simulation des Spiels selbst, die Moono nicht
beschleunigt (besonders auf sehr großen benutzerdefinierten Karten).

Ruckler durch die Garbage Collection sind größtenteils weg: Die Collections laufen jetzt im Hintergrund, verteilt
auf alle Kerne, und ihre Pausen sind etwa ein Viertel so lang.

Die Kolonie im späten Spiel bei Geschwindigkeit 3: etwa 11 FPS im Original, etwa 136 in Moono.

https://github.com/user-attachments/assets/5775cbda-42b6-49cb-b178-669fdbeb9f0a

Spielstart bis zum Hauptmenü, alle DLCs, zweiter Start: 17,5 s im Original, 9,8 s in
Moono.

https://github.com/user-attachments/assets/e5293dda-2aa1-4dd9-9ef8-eeaa8808e7dd

Ein Autosave in der Kolonie im späten Spiel: Das Original friert etwa 25 s ein, Moono etwa 2,1 s.

https://github.com/user-attachments/assets/99767c1f-8600-467c-94c3-f92398aa833d

Das Temperatur-Overlay in der Kolonie im späten Spiel, beim Verschieben der Ansicht: etwa 7 FPS im Original, etwa 57 in Moono.

https://github.com/user-attachments/assets/02076cf7-15ec-406a-889d-254ceb7a3e61

Eine Kolonie im mittleren Spiel bei Geschwindigkeit 3: etwa 28 FPS im Original, etwa 126 in Moono.

https://github.com/user-attachments/assets/f73ebf1a-8440-4579-ab2a-0b2eaa2a6853

Eine genauere Aufschlüsselung findest du in [docs/PERFORMANCE.md](docs/PERFORMANCE.md).

### Optimierungen

Moono beschleunigt auch Teile des Spielcodes. Die meisten Optimierungen ändern das Gameplay nicht und sind standardmäßig
an; fünf ändern es und sind aus. Schalte sie in **Moono Tweaks** im Hauptmenü um. Vollständige Liste:
[docs/TWEAKS.md](docs/TWEAKS.md).

![Das Hauptmenü mit dem Knopf Moono Tweaks unter Mods](docs/images/main-menu.png)

<p align="center"><img src="docs/images/moono-tweaks.png" alt="Der Bildschirm Moono Tweaks, eine Liste von Optimierungen mit Kontrollkästchen"></p>

## Kompatibilität der Spielstände

Spielstände aus dem originalen Spiel sollten laden, und hier erstellte Spielstände sollten weiterhin im
originalen Spiel laden (auch solche, die mit der Optimierung `fast-save-compression` geschrieben wurden).

Spielstände werden etwa 14 % größer: Die Optimierung `fast-save-compression` komprimiert sie schneller, aber
etwas weniger stark, was jedes Speichern um Sekunden verkürzt.

## Kompatibilität mit Mods

Die meisten Mods sollten funktionieren, da der Spielcode und sein Harmony so geladen werden, wie sie ausgeliefert werden. In
[docs/MOD_COMPATIBILITY.md](docs/MOD_COMPATIBILITY.md) steht, was getestet wurde. Wenn ein Mod kaputtgeht,
[melde ein Problem](#probleme-melden) mit deinem Log.

## Könnte Klei das auch?

Möglicherweise. Im Zeitalter der Agents hat der erste Prototyp etwa 5 Tage gedauert, es ist also nicht die
unüberwindbare Aufgabe, nach der es früher vielleicht aussah.

Allerdings kommt der Großteil der Gewinne von CoreCLR selbst, und der Umstieg von Unity 7 auf CoreCLR sollte das
irgendwann auch ins originale Spiel bringen (das ist seit Jahren im Soon™-Bereich).

Außerdem baut das hier nur nach, was das Spiel zum Laufen braucht. Alles, was Kleis Entwicklungsablauf
von Unity braucht, ginge verloren:
- der Editor
- Unitys Shader-Werkzeuge
- die Build-Pipeline für Asset Bundles
- Profiling- und Debugging-Werkzeuge
- das allgemeine, angesammelte Wissen darüber, wie sich Unity verhält

Ernsthaft würde ich mir so etwas also nur ansehen, wenn die CoreCLR-Runtime von Unity 7 nicht
annähernd an dieselben Zahlen herankommt.

Bei den optionalen Optimierungen sieht es anders aus. Das sind mögliche Optimierungen, die wahrscheinlich auch
für das originale Spiel gelten. Gemessen habe ich sie dort allerdings nicht, und ihre Gewinne könnten auf
Mono anders ausfallen. Die Gewinne auf Engine-Seite lassen sich wahrscheinlich nicht auf das originale Spiel übertragen, da
man dafür Unity aus dem Quellcode bauen müsste.

## Mitmachen

Slop gerne drauflos. Siehe [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

## Probleme melden

[Melde ein Problem](https://github.com/tigin-backwards/oni-moono/issues) und häng bitte dein Log und den Spielstand an, den du gespielt hast.

Das Log ist `Player.log` in:
- Windows: `%USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\`
- Linux: `~/.config/unity3d/Klei/Oxygen Not Included/`
- macOS: `~/Library/Logs/Klei/Oxygen Not Included/`

Spielstände sind `.sav`-Dateien in einem Ordner, der nach der Kolonie benannt ist, unter:
- Windows: `Documents\Klei\OxygenNotIncluded\cloud_save_files\<your Steam ID>\` (oder
  `save_files\` für Spielstände außerhalb der Steam Cloud)
- Linux: `~/.config/unity3d/Klei/Oxygen Not Included/cloud_save_files/<your Steam ID>/` (oder
  `save_files/`)
- macOS: `~/Library/Application Support/unity.Klei.Oxygen Not Included/cloud_save_files/<your Steam ID>/`
  (oder `save_files/`)

Mit Steam als Snap unter Linux liegen beide Ordner unter `~/snap/steam/common/` statt
unter `~`. Mit Flatpak-Steam wird `~/.config/` zu `~/.var/app/com.valvesoftware.Steam/config/`.

## Lizenz

Alle Rechte vorbehalten.

Aufgebaut auf [BRUTAL](https://github.com/ahwootech/BRUTAL), Copyright (c) 2024 Ahwoo Limited.
Oxygen Not Included ist © Klei Entertainment. Moono ist inoffiziell und weder mit Klei Entertainment,
Unity Technologies oder dem Mono-Projekt verbunden noch von ihnen unterstützt.

Moono wurde ohne den Quellcode von Unity geschrieben: Es werden weder Unitys C#-Referenzquellcode noch dekompilierte
Unity-Assemblies oder disassemblierte Engine-Binärdateien verwendet. Unitys UI-Pakete (uGUI, TextMeshPro,
Timeline) sind im Clean-Room-Verfahren neu implementiert: Ihr Verhalten wird von außen gemessen, als
Spezifikationen in [docs/cleanroom](docs/cleanroom) festgehalten und nach diesen Spezifikationen implementiert. Code aus
Open-Source-Projekten (Mono, Mesa, SGIs GLU) wird unter deren Lizenzen verwendet; siehe
[NOTICE.txt](NOTICE.txt) und [docs/LICENSING.md](docs/LICENSING.md).

## Unsignierte Releases

Die Releases sind nicht signiert, daher ist jedes neue für Windows ein unbekanntes Programm aus dem
Internet. Das Entpacken oder das Setup kann sich durch einen Cloud-Virenscan verzögern, oder es erscheint
„Der Computer wurde durch Windows geschützt“ („Windows protected your PC“; klicke auf Weitere Informationen → Trotzdem ausführen). Das ist okay und bei so sussy
Software wie dieser zu erwarten. Um das meiste davon zu überspringen, klicke vor dem Entpacken mit der rechten Maustaste auf die heruntergeladene ZIP-Datei → Eigenschaften → setze den Haken bei
„Zulassen“ (Unblock).
