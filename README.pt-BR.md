<!-- translated from README.md blob a7dc4c57a634aba53e579dbb9b4d6ea5061a93d5 -->
# Moono

[English](README.md) | [简体中文](README.zh-CN.md) | [한국어](README.ko.md) | [Русский](README.ru.md) | [Deutsch](README.de.md) | Português (Brasil) | [日本語](README.ja.md) | [Français](README.fr.md) | [Español](README.es.md) | [Tiếng Việt](README.vi.md)

Um substituto não oficial, super rápido e super sus para a camada Unity do Oxygen Not Included,
feito artesanalmente pelo Claude. Numa colônia de fim de jogo, o jogo roda com até 13× a taxa de
quadros do original ([Desempenho](#desempenho)).

<p align="center"><img src="docs/images/moo-comet.webp" alt="Um Muu Gasoso caindo como cometa" height="240"></p>

Fiz isto mais por diversão, para ver até onde o desempenho do Oxygen Not Included pode ir num
runtime .NET moderno (CoreCLR). Eu tinha essa ideia havia um tempo, mas nenhum dos renderizadores
em C# que existiam me trazia alegria. Quando o [BRUTAL](https://github.com/ahwootech/BRUTAL) virou
código aberto, pareceu uma boa desculpa para testar um brinquedo novo e sexy.

O Moono roda as DLLs originais da Klei, corrigidas no carregamento onde o Mono e o .NET
[diferem](docs/ARCHITECTURE.md). Tudo o que elas precisam da Unity foi reimplementado aqui.

## Instalação

Você precisa ter o jogo no Steam, no Windows, no Linux ou no macOS com Apple Silicon (macOS 15 ou
mais recente; Macs com Intel não são suportados). Só as cópias da
Steam são suportadas diretamente. Cópias de outras lojas, como a Epic Games Store ou o WeGame
(China), podem funcionar se você iniciar o Moono com `--game "<pasta do jogo>"`
([detalhes](docs/INSTALL-MODES.md#direct-launch---game)), mas não foram testadas.

O Moono substitui o motor em vez de modificar o jogo, então não dá para distribuí-lo como um mod
comum de Harmony. O item da Oficina ou um script de instalação o conecta às opções de inicialização
do jogo no Steam, e você continua iniciando o jogo pelo Steam como sempre.

### Pela Oficina Steam (Opção A)

Assine o [Moono na Oficina Steam](https://steamcommunity.com/sharedfiles/filedetails/?id=3837112063)
e inicie o jogo pelo Steam. Clique em **Instalar e copiar opção de inicialização** quando o Moono
pedir, cole a linha nas **Opções de inicialização** do Oxygen Not Included no Steam, depois saia e
clique em Jogar. A partir daí, o Moono se atualiza junto com o item da Oficina.

### Pelas versões do GitHub (Opção B)

1. Baixe a versão mais recente na
   [página de versões](https://github.com/tigin-backwards/oni-moono/releases/latest):
   `oni-moono-…-windows-x64.zip`, `oni-moono-…-linux-x64.tar.gz` ou `oni-moono-…-osx-arm64.tar.gz`,
   e extraia onde quiser.
   (Ou clone este repositório; a instalação então compila o player sozinha, instalando o .NET SDK
   para o seu usuário se você não o tiver.) As versões são para a atualização atual do jogo, U60;
   para a U59, use a [2026.11.19.03](https://github.com/tigin-backwards/oni-moono/releases/tag/v2026.11.19.03).
2. Rode o script de instalação na pasta `oni-moono` extraída:
   - Windows: clique duas vezes em `setup.cmd` (ele roda o `setup.ps1` e mantém a janela aberta)
   - Linux: `./setup.sh`
   - macOS: `bash setup.sh` no Terminal

   Ele encontra a sua instalação do Oxygen Not Included pelo Steam, mostra uma linha para as
   opções de inicialização do jogo e a coloca na área de transferência quando possível.
3. No Steam, clique com o botão direito em Oxygen Not Included → Propriedades → Opções de
   inicialização e cole essa linha.

   ![A janela de Propriedades do Steam com a caixa de Opções de inicialização](docs/images/steam-launch-options.png)

Depois clique em Jogar no Steam como sempre.

- **Ajustes:** escolha os ajustes opcionais (abaixo) dentro do jogo, em **Moono Tweaks** no menu
  principal, abaixo de Mods.
- **Atualizar:** baixe a nova versão e rode a instalação de novo. As opções de inicialização e as
  suas escolhas de ajustes continuam as mesmas.
- **Voltar atrás:** apague as opções de inicialização para voltar ao jogo original.

No Linux, o Steam instalado como Flatpak ou snap roda os jogos numa sandbox que não enxerga a
maior parte da sua pasta pessoal. A instalação percebe isso e coloca o player dentro da pasta da
sandbox. O snap foi testado; o Flatpak ainda não.

No Mac, a instalação também tira a quarentena do download da pasta extraída, para que o macOS deixe
o player abrir ([detalhes](docs/INSTALL-MODES.md#macos)).

Você vai precisar de um driver de vídeo com Vulkan 1.3, ou OpenGL 4.5 como alternativa (no Mac, o
Moono usa Metal). O jogo usa
a sua conta normal do Steam, DLCs, saves, configurações e mods.

### Instalação manual

O script de instalação acima é o jeito mais fácil de instalar na maioria dos sistemas. Siga estes
passos manuais se você quiser mais controle, precisar personalizar a instalação ou usar um ambiente
em sandbox e preferir não rodar um script fora dele. Eles não cobrem a compilação do player do
zero. Para os passos de compilação, veja os scripts de instalação ou o
[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

<details>
<summary>Linux</summary>

Os caminhos de exemplo são os mesmos usados pelo `setup.sh`, com `~/Downloads/oni-moono/` como o
local dos arquivos baixados e extraídos. Você pode escolher outros caminhos, mas atualize-os de
forma consistente nos comandos e nas opções de inicialização do Steam abaixo.

1. **Encontre a pasta do jogo.** Ela precisa conter `OxygenNotIncluded` e
   `OxygenNotIncluded_Data/Managed`. Locais comuns de bibliotecas do Steam incluem:

   - Steam padrão: `~/.steam/steam/steamapps/common/OxygenNotIncluded` ou
     `~/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Steam via snap: `~/snap/steam/common/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Steam via Flatpak:
     `~/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/common/OxygenNotIncluded`

   Se o jogo estiver em outra biblioteca do Steam, use a pasta `steamapps/common/OxygenNotIncluded`
   dessa biblioteca. Confirme que `OxygenNotIncluded` é o executável de Linux; uma instalação de
   Windows por ferramentas de compatibilidade (Proton) não vai funcionar.

2. **Coloque o player onde o Steam consiga acessá-lo.** No arquivo baixado, a pasta `player`
   deve conter o executável `OniMoono` e os arquivos que o acompanham.

   (Os comandos `rm -rf` nos exemplos a seguir removem uma pasta `player` anterior, caso você
   esteja atualizando. Confira o caminho antes de rodá-los, ou use o seu gerenciador de arquivos.)

   Para uma instalação normal do Steam, você pode deixar a pasta `player` onde extraiu o
   arquivo (o `setup.sh` faz isso) ou copiá-la para algum lugar conveniente:

   ```bash
   # Default Steam
   mkdir -p "$HOME/.local/bin/oni-moono"
   rm -rf "$HOME/.local/bin/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" "$HOME/.local/bin/oni-moono/player"
   ```

   O Steam via snap e via Flatpak roda em sandboxes e pode não conseguir acessar arquivos em
   outros lugares da sua pasta pessoal. Copie o player para o local visível pela sandbox do Steam:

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

3. **Confira a permissão de execução.** O binário do player, `OniMoono`, precisa ser executável.
   Defina a permissão se for preciso, usando o caminho onde você colocou o player:

   ```bash
   chmod +x "$HOME/.local/bin/oni-moono/player/OniMoono"
   ```

   Para snap ou Flatpak, use os caminhos correspondentes acima. Confira com `ls -l` se o arquivo
   existe e é executável.

4. **Defina as opções de inicialização do Steam.** No Steam, clique com o botão direito em Oxygen
   Not Included → Propriedades → Opções de inicialização. Digite uma linha, trocando o caminho de
   exemplo pelo caminho completo do seu player:

   ```text
   "/home/your-username/.local/bin/oni-moono/player/OniMoono" -- %command%
   ```

   Para snap, o caminho do executável costuma ser:

   ```text
   "/home/your-username/snap/steam/common/oni-moono/player/OniMoono" -- %command%
   ```

   Para Flatpak, costuma ser:

   ```text
   "/home/your-username/.var/app/com.valvesoftware.Steam/data/oni-moono/player/OniMoono" -- %command%
   ```

   Troque `/home/your-username` pelo caminho real da sua pasta pessoal. Não use um `~` literal nem
   `$HOME` nas opções de inicialização. Mantenha as aspas em volta do caminho do executável,
   principalmente se ele tiver espaços.

Clique em Jogar no Steam. Se o jogo não iniciar, confira se o caminho nas opções de inicialização
corresponde ao local real do player, se o `OniMoono` tem a permissão de execução e se a pasta do
jogo contém a versão de Linux. Se isso não ajudar, abra o Steam por um terminal e fique de olho na
saída em busca de uma pista depois de clicar em Jogar.

Para atualizar, baixe o novo arquivo da versão e repita os passos, substituindo a pasta `player`.

Para remover o Moono e voltar ao jogo original, apague a pasta `player` de onde você a colocou e
limpe as opções de inicialização no Steam.

</details>

<details>
<summary>Windows</summary>

1. **Coloque o player.** No arquivo baixado, a pasta `player` contém o `OniMoono.exe`
   e os arquivos que o acompanham. Copie-a para `%LOCALAPPDATA%\oni-moono\player`, o local que o
   `setup.ps1` usa (cole `%LOCALAPPDATA%` na barra de endereço do Explorador de Arquivos para
   abri-lo). Você pode escolher outra pasta, mas com esta, rodar a instalação depois mantém as
   mesmas opções de inicialização. Caso esteja atualizando, remova antes a pasta `player` anterior.

2. **Defina as opções de inicialização do Steam.** No Steam, clique com o botão direito em Oxygen
   Not Included → Propriedades → Opções de inicialização. Digite uma linha, trocando o caminho de
   exemplo pelo caminho completo do seu player:

   ```text
   "C:\Users\your-username\AppData\Local\oni-moono\player\OniMoono.exe" -- %command%
   ```

   Troque `C:\Users\your-username` pelo caminho real da sua pasta de usuário. Não use
   `%LOCALAPPDATA%` nas opções de inicialização. Mantenha as aspas em volta do caminho do
   executável.

Clique em Jogar no Steam. Se o jogo não iniciar, confira se o caminho nas opções de inicialização
corresponde ao local real do player.

Para atualizar, baixe o novo arquivo da versão e repita os passos, substituindo a pasta `player`.

Para remover o Moono e voltar ao jogo original, apague a pasta `player` e limpe as opções de
inicialização no Steam.

</details>

## Desempenho

O Moono roda o mesmo código do jogo 3–4,5× mais rápido antes de qualquer ajuste, e até 13× mais
rápido com eles. Três coisas fazem isso:

- **Um motor feito em torno de como o ONI o usa.** O jogo faz mais de um milhão de pequenas
  chamadas ao motor a cada quadro: consultar a posição de um objeto, seus componentes ou se ele
  ainda existe. O Moono responde a essas chamadas cerca de 15× mais rápido que a Unity.
- **CoreCLR em vez do runtime Mono, aquele lixo que vem com a Unity.** O gerenciamento de memória
  e as bibliotecas embutidas levam cerca de um quinto do tempo.
- **Mais de 40 ajustes** que substituem partes lentas do código do jogo. A maioria dá exatamente
  os mesmos resultados; alguns diferem de formas que você não vai notar.

Numa colônia de fim de jogo do Spaced Out com todas as DLCs (ciclo 17.000+), no Windows, na mesma máquina, uma rodada logo após a outra, com todos os ajustes do Moono ligados:

| | Original | Moono | |
|---|---|---|---|
| Taxa de quadros na velocidade&nbsp;3 | cerca de 11&nbsp;fps | cerca de 144&nbsp;fps | cerca de 13× |
| Carregar o save | 2&nbsp;min&nbsp;22&nbsp;s | cerca de 25&nbsp;s | cerca de 5,5× mais rápido |
| Travada do salvamento automático | cerca de 26&nbsp;s | cerca de 2,2&nbsp;s | cerca de 12× mais curta |
| Iniciar o jogo até o menu principal (todas as DLCs, segunda inicialização) | cerca de 17,4&nbsp;s | cerca de 10,3&nbsp;s | cerca de 1,7× mais rápido |

O quanto fica mais rápido depende do seu hardware. O Moono remove a sobrecarga do runtime, então
quanto mais rápida a sua CPU, mais do ganho você vê. Em máquinas mais lentas, outras coisas viram
gargalo antes: falta de memória, ou a própria simulação em C++ do jogo, que o Moono não acelera
(principalmente em mapas personalizados muito grandes).

As engasgadas da coleta de lixo quase sumiram: as coletas agora rodam em segundo plano,
espalhadas por todos os núcleos, e as pausas delas duram cerca de um quarto do tempo.

A colônia de fim de jogo na velocidade 3: cerca de 11 fps no original, cerca de 136 no Moono.

https://github.com/user-attachments/assets/5775cbda-42b6-49cb-b178-669fdbeb9f0a

Iniciando o jogo até o menu principal, todas as DLCs, segunda inicialização: 17,5 s no original,
9,8 s no Moono.

https://github.com/user-attachments/assets/e5293dda-2aa1-4dd9-9ef8-eeaa8808e7dd

Um salvamento automático na colônia de fim de jogo: o original trava por cerca de 25 s, o Moono
por cerca de 2,1 s.

https://github.com/user-attachments/assets/99767c1f-8600-467c-94c3-f92398aa833d

O painel de Temperatura na colônia de fim de jogo, movendo a câmera: cerca de 7 fps no original, cerca de 57 no Moono.

https://github.com/user-attachments/assets/02076cf7-15ec-406a-889d-254ceb7a3e61

Uma colônia de meio de jogo na velocidade 3: cerca de 28 fps no original, cerca de 126 no Moono.

https://github.com/user-attachments/assets/f73ebf1a-8440-4579-ab2a-0b2eaa2a6853

Para uma análise mais detalhada, veja o [docs/PERFORMANCE.md](docs/PERFORMANCE.md).

### Ajustes

O Moono também acelera parte do código do jogo. A maioria dos ajustes não muda a jogabilidade e
vem ligada por padrão; cinco mudam, e vêm desligados. Ative ou desative em **Moono Tweaks** no
menu principal. Lista completa: [docs/TWEAKS.md](docs/TWEAKS.md).

![O menu principal com o botão Moono Tweaks abaixo de Mods](docs/images/main-menu.png)

<p align="center"><img src="docs/images/moono-tweaks.png" alt="A tela do Moono Tweaks, uma lista de ajustes com caixas de seleção"></p>

## Compatibilidade de saves

Os saves do jogo original devem carregar, e os saves feitos aqui devem continuar carregando no
jogo original (inclusive os gravados com o ajuste `fast-save-compression`).

Os saves ficam cerca de 14% maiores: o ajuste `fast-save-compression` os comprime mais rápido, mas
um pouco menos, o que tira segundos de cada salvamento.

## Compatibilidade de mods

A maioria dos mods deve funcionar, já que o código do jogo e o Harmony dele carregam como vieram.
Veja o [docs/MOD_COMPATIBILITY.md](docs/MOD_COMPATIBILITY.md) para saber o que já foi testado. Se
um mod quebrar, [abra uma issue](#problemas) com o seu log.

## A Klei poderia fazer isso?

Talvez. Na era dos agentes, o protótipo inicial levou cerca de 5 dias, então não é a tarefa
impossível que talvez parecesse antes.

Mas a maior parte dos ganhos vem do próprio CoreCLR, que a mudança da Unity 7 para o CoreCLR
também deve trazer ao jogo original, algum dia (isso está no território do Soon™ há anos).

Além disso, isto reconstrói só o que o jogo precisa para rodar. Tudo o que o fluxo de
desenvolvimento da Klei precisa da Unity se perderia:
- o editor
- as ferramentas de shader da Unity
- o pipeline de compilação de asset bundles
- as ferramentas de profiling e depuração
- o conhecimento geral, acumulado, de como a Unity se comporta

Então eu só consideraria algo assim a sério se o runtime CoreCLR da Unity 7 não chegar perto
dos mesmos números.

Os ajustes opcionais são outra história. São otimizações em potencial que provavelmente também
valem para o jogo original. Mas eu não as medi lá, e os ganhos podem ser diferentes no Mono. Os
ganhos do lado do motor provavelmente não podem ser levados para o jogo original, já que isso
exigiria compilar a Unity a partir do código-fonte.

## Contribuindo

Pode mandar seu slop à vontade. Veja o [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

## Problemas

[Abra uma issue](https://github.com/tigin-backwards/oni-moono/issues) e, por favor, anexe o seu log e o save que você estava jogando.

O log é o `Player.log` em:
- Windows: `%USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\`
- Linux: `~/.config/unity3d/Klei/Oxygen Not Included/`
- macOS: `~/Library/Logs/Klei/Oxygen Not Included/`

Os saves são arquivos `.sav` numa pasta com o nome da colônia, dentro de:
- Windows: `Documents\Klei\OxygenNotIncluded\cloud_save_files\<your Steam ID>\` (ou
  `save_files\` para saves mantidos fora do Steam Cloud)
- Linux: `~/.config/unity3d/Klei/Oxygen Not Included/cloud_save_files/<your Steam ID>/` (ou
  `save_files/`)
- macOS: `~/Library/Application Support/unity.Klei.Oxygen Not Included/cloud_save_files/<your Steam ID>/`
  (ou `save_files/`)

Com o Steam instalado como snap no Linux, as duas pastas ficam em `~/snap/steam/common/` em vez
de `~`. Com o Steam via Flatpak, `~/.config/` vira `~/.var/app/com.valvesoftware.Steam/config/`.

## Licença

Todos os direitos reservados.

Feito sobre o [BRUTAL](https://github.com/ahwootech/BRUTAL), Copyright (c) 2024 Ahwoo Limited.
Oxygen Not Included é © Klei Entertainment. O Moono não é oficial e não tem afiliação com nem
endosso da Klei Entertainment, da Unity Technologies ou do projeto Mono.

O Moono é escrito sem o código-fonte da Unity: não são usados o código-fonte de referência em C#
da Unity, assemblies da Unity descompilados nem binários do motor desmontados. Os pacotes de
interface da Unity (uGUI, TextMeshPro, Timeline) são reimplementados em clean-room: o
comportamento deles é medido por fora, descrito como especificações em
[docs/cleanroom](docs/cleanroom) e implementado a partir dessas especificações. Código de projetos
de código aberto (Mono, Mesa, GLU da SGI) é usado sob as licenças deles; veja o
[NOTICE.txt](NOTICE.txt) e o [docs/LICENSING.md](docs/LICENSING.md).

## Versões sem assinatura

As versões não são assinadas, então para o Windows cada nova versão é um programa desconhecido da
internet. Extrair ou rodar a instalação pode demorar por causa de uma verificação de antivírus na
nuvem, ou mostrar "O Windows protegeu o computador" ("Windows protected your PC"; clique em Mais
informações → Executar assim mesmo). Isso é normal e esperado para um software sus como este. Para
pular a maior parte disso, clique com o botão direito no zip baixado → Propriedades → marque
Desbloquear antes de extrair.
