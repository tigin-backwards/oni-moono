<!-- translated from README.md blob e81c20ad55b2d98cb6b642e410de9471faa0131f -->
# Moono

[English](README.md) | [简体中文](README.zh-CN.md) | [한국어](README.ko.md) | [Русский](README.ru.md) | [Deutsch](README.de.md) | [Português (Brasil)](README.pt-BR.md) | [日本語](README.ja.md) | Français | [Español](README.es.md) | [Tiếng Việt](README.vi.md)

Un remplaçant non officiel, super rapide et super louche (sus) de la couche Unity d'Oxygen Not Included,
fabriqué artisanalement par Claude. Sur une colonie avancée, le jeu tourne jusqu'à 13× plus vite que
l'original en images par seconde ([Performances](#performances)).

<p align="center"><img src="docs/images/moo-comet.webp" alt="Un Meumeuh qui tombe comme une comète" height="240"></p>

J'ai fait ça surtout pour m'amuser, pour voir jusqu'où les performances d'Oxygen Not Included peuvent
aller sur un runtime .NET moderne (CoreCLR).

Moono fait tourner les DLL originales de Klei, patchées au chargement là où Mono et .NET
[diffèrent](docs/ARCHITECTURE.md). Tout ce dont elles ont besoin de Unity est réimplémenté ici.

Au-delà des performances, Moono ajoute des fonctionnalités de plateforme que l'original n'a pas : un
bac à sable de sécurité facultatif qui limite les fichiers, les programmes et les sites web auxquels
les mods ont accès, un lanceur dédié et un gestionnaire de mods intégré.

## Installation

Il vous faut votre propre exemplaire du jeu sur Steam, sous Windows, Linux ou macOS sur Apple Silicon
(macOS 15 ou plus récent ; les Mac Intel ne sont pas pris en charge). Seules les copies
Steam sont prises en charge directement. Les copies venant d'ailleurs, comme celles de l'Epic Games
Store ou de WeGame (Chine), peuvent fonctionner si vous lancez Moono avec
`--game "<dossier du jeu>"` ([détails](docs/INSTALL-MODES.md#direct-launch---game)), mais elles ne sont pas testées.

Moono remplace le moteur au lieu de patcher le jeu, il ne peut donc pas être distribué comme un mod
Harmony ordinaire. L'objet du Workshop ou un script d'installation l'ajoute aux options de lancement
Steam du jeu, et vous lancez toujours le jeu depuis Steam comme d'habitude.

### Depuis le Steam Workshop (option A)

Abonnez-vous à [Moono sur le Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3837112063)
et lancez le jeu depuis Steam. Cliquez sur **Installer et copier l'option de lancement** quand Moono
vous le demande, collez la ligne dans les **Options de lancement** d'Oxygen Not Included dans Steam,
puis quittez et cliquez sur Jouer. Moono se met ensuite à jour avec l'objet du Workshop.

### Depuis les versions GitHub (option B)

1. Téléchargez la dernière version depuis la
   [page des versions](https://github.com/tigin-backwards/oni-moono/releases/latest) :
   `oni-moono-…-windows-x64.zip`, `oni-moono-…-linux-x64.zip` ou `oni-moono-…-osx-arm64.zip`,
   et extrayez-la où vous voulez.
   Ou clonez ce dépôt et lancez `build.cmd` (Windows) ou `./build.sh` (Linux, macOS), qui compile
   le player puis lance l'installation. Les versions visent la mise à jour actuelle du jeu,
   U60 ; pour U59, utilisez [2026.11.19.03](https://github.com/tigin-backwards/oni-moono/releases/tag/v2026.11.19.03).
2. Lancez le script d'installation dans le dossier `oni-moono` extrait :
   - Windows : double-cliquez sur `setup.cmd` (il lance `setup.ps1` et garde la fenêtre ouverte)
   - Linux : `./setup.sh`
   - macOS : `bash setup.sh` dans le Terminal

   Il trouve votre installation d'Oxygen Not Included via Steam, affiche une ligne pour les options
   de lancement du jeu, et la met dans votre presse-papiers quand c'est possible.
3. Dans Steam, faites un clic droit sur Oxygen Not Included → Propriétés → Options de lancement, et
   collez cette ligne. Cliquez ensuite sur Jouer dans Steam comme d'habitude.

   ![La fenêtre Propriétés de Steam avec le champ Options de lancement](docs/images/steam-launch-options.png)

   - **Mise à jour :** récupérez la nouvelle version et relancez l'installation. Les options de
     lancement et vos choix d'options restent les mêmes.
   - **Revenir en arrière :** effacez les options de lancement pour retrouver le jeu original.

**Ou passez l'installation (Windows et Linux).** Lancez Moono directement depuis le dossier
`oni-moono` extrait :
- Windows : double-cliquez sur `player\OniMoono.exe`
- Linux : double-cliquez sur `oni-moono.desktop`

Il trouve votre jeu via Steam, et lance Steam s'il n'est pas ouvert. Vous pouvez lui créer un
raccourci. La seule chose que vous perdez est l'overlay Steam (Maj+Tab), car Steam ne l'ajoute
qu'aux jeux qu'il lance lui-même. Pour mettre à jour, appuyez sur **Update** sur l'avis de mise à
jour du menu principal du jeu, ou extrayez la nouvelle version à la place de l'ancien dossier ; le bouton Jouer de Steam lance toujours le jeu original.

Dans les deux cas, choisissez les options facultatives (ci-dessous) dans le jeu, dans **Moono Tweaks**
au menu principal, sous Mods.

Sous Linux, Steam installé en Flatpak ou en snap lance les jeux dans un bac à sable qui ne voit pas
la plupart de votre dossier personnel. L'installation s'en rend compte et installe le player dans le
dossier du bac à sable. Snap est testé, Flatpak pas encore.

Sur Mac, l'installation retire aussi la quarantaine du téléchargement du dossier extrait, pour que
macOS laisse le player démarrer ([détails](docs/INSTALL-MODES.md#macos)).

Il vous faut un pilote graphique Vulkan 1.3, ou OpenGL 4.5 en solution de repli (sur Mac, Moono
utilise Metal). Le jeu utilise votre
compte Steam habituel, vos DLC, sauvegardes, réglages et mods.

### Linux : installation manuelle pour Steam en Flatpak ou snap

`setup.sh` installe déjà le player dans le bac à sable de Steam en Flatpak ou en snap. Suivez
plutôt ces étapes si vous préférez ne pas lancer de script en dehors du bac à sable. Elles ne
couvrent pas la compilation du player à partir des sources. Pour les étapes de compilation, voir
les scripts de compilation ou [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

<details>
<summary>Afficher les étapes</summary>

Les chemins d'exemple correspondent à ceux de `setup.sh`, avec `~/Downloads/oni-moono/` comme
emplacement des fichiers téléchargés et extraits. Vous pouvez choisir d'autres chemins, mais
modifiez-les de façon cohérente dans les commandes et les options de lancement Steam ci-dessous.

1. **Trouvez le dossier du jeu.** Il doit contenir `OxygenNotIncluded` et
   `OxygenNotIncluded_Data/Managed`. Emplacements de bibliothèque Steam courants :

   - Steam par défaut : `~/.steam/steam/steamapps/common/OxygenNotIncluded` ou
     `~/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Steam en snap : `~/snap/steam/common/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Steam en Flatpak :
     `~/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/common/OxygenNotIncluded`

   Si le jeu est dans une autre bibliothèque Steam, utilisez plutôt le dossier
   `steamapps/common/OxygenNotIncluded` de cette bibliothèque. Vérifiez que `OxygenNotIncluded` est
   l'exécutable Linux ; une installation Windows via un outil de compatibilité (Proton) ne
   fonctionnera pas.

2. **Placez le player là où Steam peut y accéder.** Dans l'archive téléchargée, le dossier `player`
   doit contenir l'exécutable `OniMoono` et les fichiers qui l'accompagnent.

   (Les commandes `rm -rf` des exemples suivants suppriment un ancien dossier `player`, au cas où vous
   feriez une mise à jour. Vérifiez le chemin avant de les lancer, ou utilisez plutôt votre
   gestionnaire de fichiers.)

   Pour une installation Steam classique, vous pouvez laisser le dossier `player` là où vous avez
   extrait l'archive (c'est ce que fait `setup.sh`), ou le copier à un endroit pratique :

   ```bash
   # Default Steam
   mkdir -p "$HOME/.local/bin/oni-moono"
   rm -rf "$HOME/.local/bin/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" "$HOME/.local/bin/oni-moono/player"
   ```

   Steam en snap et en Flatpak tournent dans des bacs à sable et peuvent ne pas avoir accès aux
   fichiers situés ailleurs dans votre dossier personnel. Copiez le player à l'emplacement visible
   depuis le bac à sable de Steam :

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

3. **Vérifiez le bit d'exécution.** Le binaire du player `OniMoono` doit être exécutable. Rendez-le
   exécutable si besoin, avec le chemin où vous avez placé le player :

   ```bash
   chmod +x "$HOME/.local/bin/oni-moono/player/OniMoono"
   ```

   Pour snap ou Flatpak, utilisez les chemins correspondants ci-dessus. Vérifiez que le fichier existe
   et qu'il est exécutable avec `ls -l`.

4. **Définissez les options de lancement de Steam.** Dans Steam, faites un clic droit sur Oxygen Not
   Included → Propriétés → Options de lancement. Saisissez une ligne, en remplaçant le chemin
   d'exemple par le chemin complet de votre player :

   ```text
   "/home/your-username/.local/bin/oni-moono/player/OniMoono" -- %command%
   ```

   Pour snap, le chemin de l'exécutable est généralement :

   ```text
   "/home/your-username/snap/steam/common/oni-moono/player/OniMoono" -- %command%
   ```

   Pour Flatpak, c'est généralement :

   ```text
   "/home/your-username/.var/app/com.valvesoftware.Steam/data/oni-moono/player/OniMoono" -- %command%
   ```

   Remplacez `/home/your-username` par le vrai chemin de votre dossier personnel. N'utilisez pas de
   `~` ou de `$HOME` littéral dans les options de lancement. Gardez les guillemets autour du chemin de
   l'exécutable, surtout s'il contient des espaces.

Cliquez sur Jouer dans Steam. Si le jeu ne démarre pas, vérifiez que le chemin des options de
lancement correspond bien à l'emplacement du player, que `OniMoono` a son bit d'exécution, et que le
dossier du jeu contient la version Linux. Si ça ne suffit pas, lancez Steam depuis un terminal et
cherchez un indice dans la sortie après avoir cliqué sur Jouer.

Pour les mises à jour, appuyez sur **Update** sur l'avis de mise à jour du menu principal du jeu,
ou téléchargez la nouvelle archive et refaites les étapes, en remplaçant le
dossier `player`.

Pour retirer Moono et revenir au jeu original, supprimez le dossier `player` de l'endroit où vous
l'avez mis, et effacez les options de lancement dans Steam.

</details>

## Performances

Moono fait tourner le même code de jeu 3–4,5× plus vite sans aucune option, et jusqu'à 13× plus vite
avec. Trois choses y contribuent :

- **Un moteur construit autour de la façon dont ONI s'en sert.** Le jeu fait plus d'un million de
  petits appels au moteur à chaque image : chercher la position d'un objet, ses composants, ou s'il
  existe encore. Moono répond à ces appels environ 15× plus vite que Unity.
- **CoreCLR au lieu du runtime Mono bien pourri que Unity embarque.** La gestion de la mémoire et les
  bibliothèques intégrées prennent environ un cinquième du temps.
- **Plus de 50 options** qui remplacent des parties lentes du code du jeu. La plupart donnent
  exactement les mêmes résultats ; quelques-unes diffèrent d'une façon que vous ne verrez pas.

Sur une colonie Spaced Out avancée avec tous les DLC (cycle 17 000+), sous Windows, sur la même
machine, l'un après l'autre, avec toutes les options de Moono activées :

| | Original | Moono | |
|---|---|---|---|
| Images par seconde en vitesse&nbsp;3 | environ 11&nbsp;fps | environ 144&nbsp;fps | environ 13× |
| Chargement de la sauvegarde | 2&nbsp;min&nbsp;22&nbsp;s | environ 25&nbsp;s | environ 5,5× plus rapide |
| Gel de la sauvegarde automatique | environ 26&nbsp;s | environ 2,2&nbsp;s | environ 12× plus court |
| Démarrage du jeu jusqu'au menu principal (tous les DLC, second lancement) | environ 17,4&nbsp;s | environ 10,3&nbsp;s | environ 1,7× plus rapide |

Le gain de vitesse dépend de votre matériel. Moono supprime le surcoût du runtime, donc plus votre
processeur est rapide, plus vous voyez le gain. Sur les machines plus lentes, d'autres choses vous
limiteront plus tôt : le manque de mémoire, ou la simulation C++ du jeu elle-même, que Moono
n'accélère pas (surtout sur les très grandes cartes personnalisées).

Les saccades du ramasse-miettes ont quasiment disparu : les collectes tournent maintenant en
arrière-plan, réparties sur tous les cœurs, et leurs pauses sont environ quatre fois plus courtes.

La colonie avancée en vitesse 3 : environ 11 fps dans l'original, environ 136 dans Moono.

https://github.com/user-attachments/assets/5775cbda-42b6-49cb-b178-669fdbeb9f0a

Démarrage du jeu jusqu'au menu principal, tous les DLC, second lancement : 17,5 s dans l'original,
9,8 s dans Moono.

https://github.com/user-attachments/assets/e5293dda-2aa1-4dd9-9ef8-eeaa8808e7dd

Une sauvegarde automatique sur la colonie avancée : l'original gèle environ 25 s, Moono environ 2,1 s.

https://github.com/user-attachments/assets/99767c1f-8600-467c-94c3-f92398aa833d

Le calque Température sur la colonie avancée, en faisant défiler la vue : environ 7 fps dans
l'original, environ 57 dans Moono.

https://github.com/user-attachments/assets/02076cf7-15ec-406a-889d-254ceb7a3e61

Une colonie en milieu de partie en vitesse 3 : environ 28 fps dans l'original, environ 126 dans Moono.

https://github.com/user-attachments/assets/f73ebf1a-8440-4579-ab2a-0b2eaa2a6853

Pour un détail plus complet, voir [docs/PERFORMANCE.md](docs/PERFORMANCE.md).

### Options

Moono accélère aussi une partie du code du jeu. La plupart des options ne changent pas le gameplay et
sont activées par défaut ; cinq le changent, et sont désactivées. Activez-les ou désactivez-les dans
**Moono Tweaks** au menu principal. Liste complète : [docs/TWEAKS.md](docs/TWEAKS.md).

![Le menu principal avec le bouton Moono Tweaks sous Mods](docs/images/main-menu.webp)

<p align="center"><img src="docs/images/moono-tweaks.webp" alt="L'écran Moono Tweaks, une liste d'options avec des cases à cocher"></p>

## Lanceur

Moono propose un lanceur facultatif, une fenêtre qui s'ouvre avant le jeu. Il permet de :

- démarrer le jeu, continuer votre dernière colonie ou charger une autre sauvegarde
- activer et désactiver des mods, changer leurs réglages et voir lesquels ont des mises à jour
- choisir quand les mods se mettent à jour : dans le jeu comme d'habitude, avant son démarrage
  ou à la main
- ajouter des mods depuis le Workshop ou GitHub, et revenir à une version antérieure d'un mod
  que le lanceur a gardée
- lire l'analyse de sécurité d'[onimaxxing](https://onimaxxing.com) pour un mod du Workshop
- changer les réglages graphiques et les options

Il est désactivé par défaut. Pour l'activer, ouvrez **Moono Tweaks** au menu principal et
activez **Utiliser le lanceur Moono** sous Système. Plus de détails dans
[docs/LAUNCHER.md](docs/LAUNCHER.md).

![La page Play du lanceur : la dernière colonie avec Play, Continue et Load, deux mises à jour de mods et un site web refusé](docs/images/launcher-play.webp)

![La page Mods du lanceur : une liste de mods avec leurs mises à jour, et les détails et l'analyse de sécurité du mod choisi](docs/images/launcher-mods.webp)

![La page Simulation du lanceur : des options avec chacune un interrupteur, ce qu'elles font et ce qu'elles apportent](docs/images/launcher-tweaks.webp)

## Bac à sable de sécurité

Les mods d'Oxygen Not Included sont dangereux par nature, car ils peuvent faire sur votre
ordinateur tout ce que le jeu peut faire. Un mod malveillant peut donc télécharger et exécuter
du code depuis un serveur distant et faire toutes sortes de vilaines choses, comme voler des
jetons de connexion pour se faire passer pour vous ou chiffrer vos fichiers personnels
(rançongiciel). Un mod comportant des failles de sécurité pourrait aussi exposer votre système
à des inconnus en ligne.

Le bac à sable de sécurité facultatif empêche le jeu de lancer d'autres programmes et d'accéder
aux fichiers en dehors de ses dossiers, et restreint son accès à internet. Son niveau détermine
les sites web auxquels le jeu a accès :

- **Relaxed** : tous les sites web
- **Standard** : les sites du jeu, ceux que les mods utilisent couramment et ceux que vous
  autorisez
- **Strict** : les sites du jeu et ceux que vous autorisez

La page Sandbox du lanceur montre, par mod, ce qui a été refusé au cours de la dernière
semaine, avec un bouton pour l'autoriser.

![La page Sandbox du lanceur : les quatre niveaux, ce qui a été refusé récemment, et les URL et dossiers autorisés](docs/images/launcher-sandbox.webp)

## Compatibilité des sauvegardes

Les sauvegardes du jeu original devraient se charger, et les sauvegardes faites ici devraient
toujours se charger dans le jeu original (y compris celles écrites avec l'option
`fast-save-compression`).

Les sauvegardes sont environ 14 % plus grosses : l'option `fast-save-compression` les compresse plus
vite mais un peu moins fort, ce qui fait gagner des secondes à chaque sauvegarde.

## Compatibilité des mods

La plupart des mods devraient fonctionner, puisque le code du jeu et son Harmony se chargent tels
qu'ils sont livrés. Voir [docs/MOD_COMPATIBILITY.md](docs/MOD_COMPATIBILITY.md) pour ce qui a été
testé. Si un mod plante, [signalez un problème](#problèmes) avec votre journal.

## Klei pourrait-il le faire ?

Peut-être. À l'ère des agents, le premier prototype a pris environ 5 jours, ce n'est donc pas la
tâche insurmontable que ça aurait pu sembler autrefois.

Cela dit, une partie des gains vient de CoreCLR lui-même, que le passage de Unity 7 à CoreCLR
devrait aussi apporter au jeu original, un jour (c'est en mode Soon™ depuis des années).

Et ceci ne reconstruit que ce dont le jeu a besoin pour tourner. Tout ce dont le flux de
développement de Klei a besoin de Unity serait perdu :
- l'éditeur
- les outils de shaders de Unity
- la chaîne de compilation des asset bundles
- les outils de profilage et de débogage
- la connaissance générale, accumulée, du comportement de Unity

Les options facultatives, c'est une autre histoire. Ce sont des optimisations potentielles qui
s'appliquent probablement aussi au jeu original. Je ne les ai pas mesurées là-bas, cela dit, et leurs
gains pourraient être différents sous Mono. Les gains côté moteur ne sont probablement pas portables
vers le jeu original, puisqu'il faudrait compiler Unity à partir des sources.

## Contribuer

N'hésitez pas à envoyer votre slop. Voir [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

## Problèmes

[Signalez un problème](https://github.com/tigin-backwards/oni-moono/issues), et joignez s'il vous plaît votre journal et la sauvegarde sur laquelle vous jouiez.

Le journal est `Player.log` dans :
- Windows : `%USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\`
- Linux : `~/.config/unity3d/Klei/Oxygen Not Included/`
- macOS : `~/Library/Logs/Klei/Oxygen Not Included/`

Les sauvegardes sont des fichiers `.sav` dans un dossier au nom de la colonie, sous :
- Windows : `Documents\Klei\OxygenNotIncluded\cloud_save_files\<your Steam ID>\` (ou
  `save_files\` pour les sauvegardes gardées hors de Steam Cloud)
- Linux : `~/.config/unity3d/Klei/Oxygen Not Included/cloud_save_files/<your Steam ID>/` (ou
  `save_files/`)
- macOS : `~/Library/Application Support/unity.Klei.Oxygen Not Included/cloud_save_files/<your Steam ID>/`
  (ou `save_files/`)

Avec Steam installé en snap sous Linux, les deux dossiers sont sous `~/snap/steam/common/` au lieu
de `~`. Avec Steam en Flatpak, `~/.config/` devient `~/.var/app/com.valvesoftware.Steam/config/`.

## Licence

Tous droits réservés.

Construit sur [BRUTAL](https://github.com/ahwootech/BRUTAL), Copyright (c) 2024 Ahwoo Limited.
Oxygen Not Included est © Klei Entertainment. Moono est non officiel, et n'est ni affilié à Klei
Entertainment, Unity Technologies ou au projet Mono, ni approuvé par eux.

Moono est écrit sans le code source de Unity : aucun code source de référence C# de Unity, aucun
assembly Unity décompilé ni aucun binaire du moteur désassemblé n'est utilisé. Les paquets d'interface
de Unity (uGUI, TextMeshPro, Timeline) sont réimplémentés en salle blanche : leur comportement est
mesuré de l'extérieur, décrit dans des spécifications dans [docs/cleanroom](docs/cleanroom), et
implémenté à partir de ces spécifications. Le code de projets open source (Mono, Mesa, GLU de SGI) est
utilisé sous leurs licences ; voir [NOTICE.txt](NOTICE.txt) et [docs/LICENSING.md](docs/LICENSING.md).

## Versions non signées

Les versions ne sont pas signées : pour Windows, chaque nouvelle version est donc un programme inconnu
venu d'internet. L'extraire ou lancer l'installation peut prendre du temps à cause d'une analyse
antivirus dans le cloud, ou afficher « Windows a protégé votre ordinateur » (Windows protected your
PC ; cliquez sur Informations complémentaires → Exécuter quand même). C'est normal et attendu pour un
logiciel aussi louche que celui-ci. Pour éviter l'essentiel de tout ça, faites un clic droit sur le
zip téléchargé → Propriétés → cochez Débloquer avant d'extraire.
