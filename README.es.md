<!-- translated from README.md blob e81c20ad55b2d98cb6b642e410de9471faa0131f -->
# Moono

[English](README.md) | [简体中文](README.zh-CN.md) | [한국어](README.ko.md) | [Русский](README.ru.md) | [Deutsch](README.de.md) | [Português (Brasil)](README.pt-BR.md) | [日本語](README.ja.md) | [Français](README.fr.md) | Español | [Tiếng Việt](README.vi.md)

Un reemplazo no oficial, súper rápido y súper sus de la capa de Unity de Oxygen Not Included,
elaborado artesanalmente por Claude. En una colonia avanzada, el juego va hasta 13× más fluido
que el original ([Rendimiento](#rendimiento)).

<p align="center"><img src="docs/images/moo-comet.webp" alt="Un Gassy Muu cayendo como un cometa" height="240"></p>

Lo hice sobre todo por diversión, para ver hasta dónde puede llegar el rendimiento de Oxygen Not
Included en un runtime moderno de .NET (CoreCLR).

Moono ejecuta las DLL originales de Klei, parcheadas al cargar allí donde Mono y .NET
[difieren](docs/ARCHITECTURE.md). Todo lo que necesitan de Unity está reimplementado aquí.

Más allá del rendimiento, Moono añade funciones de plataforma que el original no tiene: un sandbox
de seguridad opcional que limita a qué archivos, programas y sitios web pueden acceder los mods, un
launcher propio y un gestor de mods integrado.

## Instalación

Necesitas tu propia copia del juego en Steam, en Windows, Linux o macOS en Apple Silicon
(macOS 15 o posterior; los Mac con Intel no son compatibles). Solo las copias de
Steam son compatibles directamente. Las copias de otras tiendas, como Epic Games Store o WeGame
(China), pueden funcionar si inicias Moono con `--game "<carpeta del juego>"`
([detalles](docs/INSTALL-MODES.md#direct-launch---game)), pero no están probadas.

Moono reemplaza el motor en lugar de parchear el juego, así que no puede distribuirse como un mod
de Harmony normal. El objeto del Workshop o un script de instalación lo engancha a las opciones de
lanzamiento del juego en Steam, y sigues iniciando el juego desde Steam como siempre.

### Desde el Steam Workshop (opción A)

Suscríbete a [Moono en el Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3837112063)
e inicia el juego desde Steam. Haz clic en **Instalar y copiar opción de lanzamiento** cuando Moono
te lo pida, pega la línea en las **Opciones de lanzamiento** de Oxygen Not Included en Steam, y
luego sal del juego y pulsa Jugar. A partir de ahí, Moono se actualiza solo con el objeto del Workshop.

### Desde GitHub Releases (opción B)

1. Descarga la última versión desde la
   [página de versiones](https://github.com/tigin-backwards/oni-moono/releases/latest):
   `oni-moono-…-windows-x64.zip`, `oni-moono-…-linux-x64.zip` u `oni-moono-…-osx-arm64.zip`,
   y extráela donde quieras.
   O clona este repositorio y ejecuta `build.cmd` (Windows) o `./build.sh` (Linux, macOS), que
   compila el reproductor y luego ejecuta la instalación. Las versiones son para la
   actualización actual del juego, U60; para U59, usa
   [2026.11.19.03](https://github.com/tigin-backwards/oni-moono/releases/tag/v2026.11.19.03).
2. Ejecuta el script de instalación en la carpeta `oni-moono` extraída:
   - Windows: haz doble clic en `setup.cmd` (ejecuta `setup.ps1` y mantiene la ventana abierta)
   - Linux: `./setup.sh`
   - macOS: `bash setup.sh` en Terminal

   Encuentra tu instalación de Oxygen Not Included a través de Steam, muestra una línea para las
   opciones de lanzamiento del juego y la copia al portapapeles cuando puede.
3. En Steam, haz clic derecho en Oxygen Not Included → Propiedades → Opciones de lanzamiento, y
   pega esa línea. Luego pulsa Jugar en Steam como siempre.

   ![El diálogo de Propiedades de Steam con el cuadro de Opciones de lanzamiento](docs/images/steam-launch-options.png)

   - **Actualizar:** descarga la nueva versión y vuelve a ejecutar la instalación. Las opciones de
     lanzamiento y los ajustes que elegiste se mantienen.
   - **Volver atrás:** borra las opciones de lanzamiento para volver al juego original.

**O sáltate la instalación (Windows y Linux).** Abre Moono directamente desde la carpeta
`oni-moono` extraída:
- Windows: haz doble clic en `player\OniMoono.exe`
- Linux: haz doble clic en `oni-moono.desktop`

Encuentra tu juego a través de Steam, y abre Steam si no está abierto. Puedes crearle un acceso
directo. Lo único que pierdes es la superposición de Steam (Shift+Tab), porque Steam solo la añade
a los juegos que inicia él mismo. Para actualizar, pulsa **Update** en el aviso de actualización del
menú principal del juego, o extrae la nueva versión en lugar de la carpeta anterior; el botón Jugar de Steam sigue abriendo el juego original.

En ambos casos, elige los ajustes opcionales (más abajo) dentro del juego, en **Moono Tweaks** en
el menú principal, debajo de Mods.

En Linux, Steam instalado como Flatpak o snap ejecuta los juegos en un sandbox que no ve la mayor
parte de tu carpeta personal. La instalación lo detecta e instala el reproductor dentro de la
carpeta del sandbox. Snap está probado; Flatpak, todavía no.

En un Mac, la instalación además quita la cuarentena de la descarga de la carpeta extraída, para que
macOS deje arrancar el reproductor ([detalles](docs/INSTALL-MODES.md#macos)).

Necesitas un controlador gráfico con Vulkan 1.3, u OpenGL 4.5 como alternativa (en un Mac, Moono usa
Metal). El juego usa tu
cuenta de Steam, tus DLC, partidas guardadas, configuración y mods de siempre.

### Linux: instalación manual para Steam en Flatpak o snap

`setup.sh` ya instala el reproductor dentro del sandbox de Steam en Flatpak o snap. Sigue estos
pasos en su lugar si prefieres no ejecutar un script fuera del sandbox. No cubren compilar el
reproductor desde cero. Para los pasos de compilación, mira los scripts de compilación o
[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

<details>
<summary>Ver los pasos</summary>

Las rutas de ejemplo coinciden con las que usa `setup.sh`, con `~/Downloads/oni-moono/` como
ubicación de los archivos descargados y extraídos. Puedes elegir otras rutas, pero cámbialas de
forma coherente en los comandos y en las opciones de lanzamiento de Steam de abajo.

1. **Localiza la carpeta del juego.** Debe contener `OxygenNotIncluded` y
   `OxygenNotIncluded_Data/Managed`. Ubicaciones habituales de bibliotecas de Steam:

   - Steam normal: `~/.steam/steam/steamapps/common/OxygenNotIncluded` o
     `~/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Steam en snap: `~/snap/steam/common/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Steam en Flatpak:
     `~/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/common/OxygenNotIncluded`

   Si el juego está en otra biblioteca de Steam, usa la carpeta `steamapps/common/OxygenNotIncluded`
   de esa biblioteca. Comprueba que `OxygenNotIncluded` es el ejecutable de Linux; una instalación
   de Windows a través de herramientas de compatibilidad (Proton) no funcionará.

2. **Pon el reproductor donde Steam pueda acceder a él.** En el archivo descargado, la carpeta
   `player` debe contener el ejecutable `OniMoono` y los archivos que lo acompañan.

   (Los comandos `rm -rf` de los ejemplos siguientes borran una carpeta `player` anterior, por si
   estás actualizando. Revisa la ruta antes de ejecutarlos, o usa tu gestor de archivos).

   Con una instalación normal de Steam, puedes dejar la carpeta `player` donde extrajiste el
   archivo (`setup.sh` lo hace así), o copiarla a donde te venga bien:

   ```bash
   # Default Steam
   mkdir -p "$HOME/.local/bin/oni-moono"
   rm -rf "$HOME/.local/bin/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" "$HOME/.local/bin/oni-moono/player"
   ```

   Steam en snap y en Flatpak se ejecutan en sandboxes y puede que no accedan a archivos de otras
   partes de tu carpeta personal. Copia el reproductor a la ubicación que el sandbox de Steam ve:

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

3. **Comprueba el permiso de ejecución.** El binario del reproductor, `OniMoono`, debe ser
   ejecutable. Dale el permiso si hace falta, con la ruta donde pusiste el reproductor:

   ```bash
   chmod +x "$HOME/.local/bin/oni-moono/player/OniMoono"
   ```

   Para snap o Flatpak, usa las rutas correspondientes de arriba. Comprueba con `ls -l` que el
   archivo existe y es ejecutable.

4. **Configura las opciones de lanzamiento de Steam.** En Steam, haz clic derecho en Oxygen Not
   Included → Propiedades → Opciones de lanzamiento. Escribe una línea, cambiando la ruta de
   ejemplo por la ruta completa a tu reproductor:

   ```text
   "/home/your-username/.local/bin/oni-moono/player/OniMoono" -- %command%
   ```

   Para snap, la ruta del ejecutable suele ser:

   ```text
   "/home/your-username/snap/steam/common/oni-moono/player/OniMoono" -- %command%
   ```

   Para Flatpak, suele ser:

   ```text
   "/home/your-username/.var/app/com.valvesoftware.Steam/data/oni-moono/player/OniMoono" -- %command%
   ```

   Cambia `/home/your-username` por la ruta real de tu carpeta personal. No uses un `~` ni un
   `$HOME` literal en las opciones de lanzamiento. Deja las comillas alrededor de la ruta del
   ejecutable, sobre todo si contiene espacios.

Pulsa Jugar en Steam. Si el juego no arranca, comprueba que la ruta de las opciones de lanzamiento
coincide con la ubicación real del reproductor, que `OniMoono` tiene el permiso de ejecución y que
la carpeta del juego contiene la versión de Linux. Si eso no ayuda, inicia Steam desde una terminal
y busca alguna pista en la salida después de pulsar Jugar.

Para actualizar, pulsa **Update** en el aviso de actualización del menú principal del juego, o
descarga el archivo de la nueva versión y repite los pasos, reemplazando la
carpeta `player`.

Para quitar Moono y volver al juego original, borra la carpeta `player` de donde la pusiste y
borra las opciones de lanzamiento en Steam.

</details>

## Rendimiento

Moono ejecuta el mismo código del juego de 3 a 4,5× más rápido sin ningún ajuste, y hasta 13× más
rápido con ellos. Lo consiguen tres cosas:

- **Un motor construido en torno a cómo lo usa ONI.** El juego hace más de un millón de pequeñas
  llamadas al motor en cada fotograma: consultar la posición de un objeto, sus componentes o si
  todavía existe. Moono responde a estas llamadas unas 15× más rápido que Unity.
- **CoreCLR en lugar del runtime de Mono, auténtica basura, que trae Unity.** La gestión de memoria
  y las bibliotecas integradas tardan alrededor de una quinta parte del tiempo.
- **Más de 50 ajustes** que reemplazan partes lentas del código del juego. La mayoría dan
  exactamente los mismos resultados; unos pocos difieren de formas que no vas a notar.

En una colonia avanzada de Spaced Out con todos los DLC (Ciclo 17.000+), en Windows, en la misma máquina, una prueba tras otra, con todos los ajustes de Moono activados:

| | Original | Moono | |
|---|---|---|---|
| Fotogramas por segundo a velocidad&nbsp;3 | unos 11&nbsp;fps | unos 144&nbsp;fps | unas 13× |
| Cargar la partida | 2&nbsp;min&nbsp;22&nbsp;s | unos 25&nbsp;s | unas 5,5× más rápido |
| Congelación del autoguardado | unos 26&nbsp;s | unos 2,2&nbsp;s | unas 12× más corta |
| Iniciar el juego hasta el menú principal (todos los DLC, segundo inicio) | unos 17,4&nbsp;s | unos 10,3&nbsp;s | unas 1,7× más rápido |

Cuánto más rápido va depende de tu hardware. Moono elimina la sobrecarga del runtime, así que
cuanto más rápida sea tu CPU, más ganancia notarás. En máquinas más lentas, otras cosas te harán
de cuello de botella antes: quedarte sin memoria, o la propia simulación en C++ del juego, que
Moono no acelera (sobre todo en mapas personalizados muy grandes).

Los tirones de la recolección de basura casi han desaparecido: las recolecciones ahora se hacen
en segundo plano, repartidas entre todos los núcleos, y sus pausas duran alrededor de una cuarta
parte.

La colonia avanzada a velocidad 3: unos 11 fps en el original, unos 136 en Moono.

https://github.com/user-attachments/assets/5775cbda-42b6-49cb-b178-669fdbeb9f0a

Iniciar el juego hasta el menú principal, con todos los DLC, segundo inicio: 17,5 s en el
original, 9,8 s en Moono.

https://github.com/user-attachments/assets/e5293dda-2aa1-4dd9-9ef8-eeaa8808e7dd

Un autoguardado en la colonia avanzada: el original se congela unos 25 s; Moono, unos 2,1 s.

https://github.com/user-attachments/assets/99767c1f-8600-467c-94c3-f92398aa833d

La Capa de Temperatura en la colonia avanzada, moviendo la cámara: unos 7 fps en el original, unos 57 en Moono.

https://github.com/user-attachments/assets/02076cf7-15ec-406a-889d-254ceb7a3e61

Una colonia a mitad de partida a velocidad 3: unos 28 fps en el original, unos 126 en Moono.

https://github.com/user-attachments/assets/f73ebf1a-8440-4579-ab2a-0b2eaa2a6853

Para un desglose más detallado, mira [docs/PERFORMANCE.md](docs/PERFORMANCE.md).

### Ajustes

Moono también acelera parte del código del juego. La mayoría de los ajustes no cambian la
jugabilidad y están activados por defecto; cinco sí la cambian, y están desactivados. Actívalos o
desactívalos en **Moono Tweaks** en el menú principal. Lista completa:
[docs/TWEAKS.md](docs/TWEAKS.md).

![El menú principal con el botón Moono Tweaks debajo de Mods](docs/images/main-menu.webp)

<p align="center"><img src="docs/images/moono-tweaks.webp" alt="La pantalla Moono Tweaks, una lista de ajustes con casillas"></p>

## Launcher

Moono tiene un launcher opcional, una ventana que se abre antes del juego. En ella puedes:

- iniciar el juego, continuar tu última colonia o cargar otra partida
- activar y desactivar mods, cambiar sus ajustes y ver cuáles tienen actualizaciones
- elegir cuándo se actualizan los mods: en el juego como siempre, antes de que empiece o a mano
- añadir mods desde Workshop o GitHub, y volver a una versión anterior de un mod que el
  launcher haya guardado
- leer el análisis de seguridad de [onimaxxing](https://onimaxxing.com) de un mod de Workshop
- cambiar la configuración gráfica y los ajustes opcionales

Está desactivado por defecto. Para activarlo, abre **Moono Tweaks** en el menú principal y
activa **Usar el lanzador de Moono** en Sistema. Más información en
[docs/LAUNCHER.md](docs/LAUNCHER.md).

![La página Play del launcher: la última colonia con Play, Continue y Load, dos actualizaciones de mods y un sitio web rechazado](docs/images/launcher-play.webp)

![La página Mods del launcher: una lista de mods con sus actualizaciones, y los detalles y el análisis de seguridad del mod elegido](docs/images/launcher-mods.webp)

![La página Simulation del launcher: ajustes con un interruptor cada uno, qué hacen y qué mejoran](docs/images/launcher-tweaks.webp)

## Sandbox de seguridad

Los mods de Oxygen Not Included son inseguros por naturaleza, ya que pueden hacer en tu equipo
todo lo que puede hacer el juego. Esto significa que un mod malicioso puede descargar y
ejecutar código de un servidor remoto y hacer todo tipo de maldades, como robar tokens de
inicio de sesión para hacerse pasar por ti o cifrar tus archivos personales (ransomware). Un
mod con fallos de seguridad también podría exponer tu sistema a desconocidos en internet.

El sandbox de seguridad opcional impide que el juego inicie otros programas y acceda a archivos
fuera de las carpetas del juego, y restringe su acceso a internet. Su nivel determina a qué
sitios web puede acceder el juego:

- **Relaxed**: cualquier sitio web
- **Standard**: los sitios del juego, los que suelen usar los mods y los que tú permitas
- **Strict**: los sitios del juego y los que tú permitas

La página Sandbox del launcher muestra, por mod, lo que se rechazó en la última semana, con un
botón para permitirlo.

![La página Sandbox del launcher: los cuatro niveles, lo rechazado recientemente y las URL y carpetas permitidas](docs/images/launcher-sandbox.webp)

## Compatibilidad de partidas guardadas

Las partidas guardadas del juego original deberían cargar, y las partidas guardadas aquí deberían
seguir cargando en el juego original (incluidas las escritas con el ajuste `fast-save-compression`).

Las partidas guardadas salen alrededor de un 14 % más grandes: el ajuste `fast-save-compression`
las comprime más rápido pero un poco menos, lo que quita segundos a cada guardado.

## Compatibilidad con mods

La mayoría de los mods deberían funcionar, ya que el código del juego y su Harmony se cargan tal
como vienen. Mira [docs/MOD_COMPATIBILITY.md](docs/MOD_COMPATIBILITY.md) para ver qué se ha
probado. Si un mod se rompe, [abre un issue](#problemas) con tu registro.

## ¿Podría Klei hacer esto?

Puede ser. En la era de los agentes, el prototipo inicial llevó unos 5 días, así que no es la
tarea insuperable que quizá habría parecido en otro tiempo.

Aun así, parte de las mejoras viene del propio CoreCLR, que el paso de Unity 7 a CoreCLR
debería traer también al juego original, algún día (lleva años en territorio Soon™).

Además, esto solo reconstruye lo que el juego necesita para funcionar. Se perdería todo lo que el
flujo de desarrollo de Klei necesita de Unity:
- el editor
- las herramientas de shaders de Unity
- el pipeline de compilación de asset bundles
- las herramientas de profiling y depuración
- el conocimiento general acumulado sobre cómo se comporta Unity

Los ajustes opcionales son otra historia. Son posibles optimizaciones que probablemente también se
apliquen al juego original. Pero no las he medido allí, y sus ganancias podrían ser distintas en
Mono. Las mejoras del lado del motor probablemente no se pueden portar al juego original, porque
haría falta compilar Unity desde el código fuente.

## Contribuir

Siéntete libre de meter slop. Mira [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

## Problemas

[Abre un issue](https://github.com/tigin-backwards/oni-moono/issues), y por favor adjunta tu registro y la partida guardada que estabas jugando.

El registro es `Player.log` en:
- Windows: `%USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\`
- Linux: `~/.config/unity3d/Klei/Oxygen Not Included/`
- macOS: `~/Library/Logs/Klei/Oxygen Not Included/`

Las partidas guardadas son archivos `.sav` en una carpeta con el nombre de la colonia, dentro de:
- Windows: `Documents\Klei\OxygenNotIncluded\cloud_save_files\<your Steam ID>\` (o
  `save_files\` para las partidas que no están en Steam Cloud)
- Linux: `~/.config/unity3d/Klei/Oxygen Not Included/cloud_save_files/<your Steam ID>/` (o
  `save_files/`)
- macOS: `~/Library/Application Support/unity.Klei.Oxygen Not Included/cloud_save_files/<your Steam ID>/`
  (o `save_files/`)

Con Steam instalado como snap en Linux, ambas carpetas están bajo `~/snap/steam/common/` en lugar
de `~`. Con Steam en Flatpak, `~/.config/` pasa a ser `~/.var/app/com.valvesoftware.Steam/config/`.

## Licencia

Todos los derechos reservados.

Basado en [BRUTAL](https://github.com/ahwootech/BRUTAL), Copyright (c) 2024 Ahwoo Limited.
Oxygen Not Included es © Klei Entertainment. Moono no es oficial, y no está afiliado a Klei
Entertainment, Unity Technologies ni al proyecto Mono, ni cuenta con su respaldo.

Moono está escrito sin el código fuente de Unity: no se usa el código fuente de referencia de C#
de Unity, ni ensamblados de Unity descompilados, ni binarios del motor desensamblados. Los paquetes
de interfaz de Unity (uGUI, TextMeshPro, Timeline) están reimplementados en sala limpia: su
comportamiento se mide desde fuera, se documenta como especificaciones en
[docs/cleanroom](docs/cleanroom) y se implementa a partir de ellas. El código de proyectos de
código abierto (Mono, Mesa, GLU de SGI) se usa bajo sus licencias; mira
[NOTICE.txt](NOTICE.txt) y [docs/LICENSING.md](docs/LICENSING.md).

## Versiones sin firmar

Las versiones no están firmadas, así que para Windows cada una nueva es un programa desconocido
de internet. Extraerla o ejecutar la instalación puede quedarse esperando a un análisis antivirus
en la nube, o mostrar "Windows protegió su PC" ("Windows protected your PC"; haz clic en Más
información → Ejecutar de todas formas). Es normal y esperable con software tan sus como este.
Para saltarte casi todo esto, haz clic derecho en el zip descargado → Propiedades → marca
Desbloquear antes de extraerlo.
