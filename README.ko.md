<!-- translated from README.md blob e81c20ad55b2d98cb6b642e410de9471faa0131f -->
# Moono

[English](README.md) | [简体中文](README.zh-CN.md) | 한국어 | [Русский](README.ru.md) | [Deutsch](README.de.md) | [Português (Brasil)](README.pt-BR.md) | [日本語](README.ja.md) | [Français](README.fr.md) | [Español](README.es.md) | [Tiếng Việt](README.vi.md)

Oxygen Not Included의 Unity 계층을 대체하는 비공식, 엄청 빠르고, 엄청 수상한(sus) 물건입니다.
Claude가 한 땀 한 땀 장인 정신으로 빚었습니다. 후반부 콜로니에서 게임이 원본보다 최대 13배 높은
프레임 속도로 돌아갑니다([성능](#성능)).

<p align="center"><img src="docs/images/moo-comet.webp" alt="혜성이 되어 떨어지는 가스질 음메" height="240"></p>

대부분 재미로 했습니다. 최신 .NET 런타임(CoreCLR)에서 Oxygen Not Included의 성능이 어디까지
갈 수 있는지 보고 싶었거든요.

Moono는 Klei의 원본 DLL을 그대로 실행하고, Mono와 .NET이 [다른](docs/ARCHITECTURE.md) 부분만
로드할 때 패치합니다. 이 DLL들이 Unity에 기대는 것은 모두 여기서 새로 구현했습니다.

성능 말고도 Moono는 원본에 없는 플랫폼 기능을 더합니다. 모드가 접근할 수 있는 파일, 프로그램,
웹사이트를 제한하는 보안 샌드박스(선택 사항), 전용 런처, 통합 모드 관리자입니다.

## 설치

Windows, Linux, 또는 Apple Silicon Mac의 macOS(macOS 15 이상, Intel Mac은 지원하지 않음)에서
Steam으로 산 게임이 있어야 합니다. 직접 지원하는 것은
Steam 판뿐입니다. Epic Games Store나 WeGame(중국) 등 다른 곳의 게임은 Moono를
`--game "<게임 폴더>"`로 실행하면 동작할 수도 있지만, 테스트하지는 않았습니다([자세히](docs/INSTALL-MODES.md#direct-launch---game)).

Moono는 게임을 패치하는 대신 엔진을 교체하기 때문에, 일반 Harmony 모드로 배포할 수 없습니다.
창작마당 아이템이나 설치 스크립트가 게임의 Steam 시작 옵션에 Moono를 연결하고, 게임은 평소처럼
Steam에서 시작합니다.

### Steam 창작마당에서 (방법 A)

[Steam 창작마당의 Moono](https://steamcommunity.com/sharedfiles/filedetails/?id=3837112063)를
구독하고 Steam에서 게임을 시작하세요. Moono가 물어보면 **설치 및 시작 옵션 복사**를 클릭하고,
그 줄을 Steam에서 Oxygen Not Included의 **시작 옵션**에 붙여 넣은 다음, 게임을 종료하고 플레이를
누르세요. 그 뒤로 Moono는 창작마당 아이템과 함께 스스로 업데이트됩니다.

### GitHub 릴리스에서 (방법 B)

1. [릴리스 페이지](https://github.com/tigin-backwards/oni-moono/releases/latest)에서 최신 릴리스를
   내려받으세요: `oni-moono-…-windows-x64.zip`, `oni-moono-…-linux-x64.zip` 또는
   `oni-moono-…-osx-arm64.zip`. 압축은 아무
   곳에나 풀면 됩니다.
   또는 이 저장소를 클론하고 `build.cmd`(Windows)나 `./build.sh`(Linux, macOS)를 실행하세요.
   플레이어를 빌드한 뒤 설치 스크립트를 실행합니다. 릴리스는 게임의 현재 업데이트인 U60용입니다. U59에서는
   [2026.11.19.03](https://github.com/tigin-backwards/oni-moono/releases/tag/v2026.11.19.03)을 쓰세요.
2. 압축을 푼 `oni-moono` 폴더에서 설치 스크립트를 실행하세요:
   - Windows: `setup.cmd`를 더블 클릭(`setup.ps1`을 실행하고 창을 열어 둡니다)
   - Linux: `./setup.sh`
   - macOS: 터미널에서 `bash setup.sh`

   스크립트는 Steam을 통해 Oxygen Not Included 설치 위치를 찾고, 게임의 시작 옵션에 넣을 한 줄을
   출력하며, 가능하면 클립보드에도 복사합니다.
3. Steam에서 Oxygen Not Included를 오른쪽 클릭 → 속성 → 시작 옵션에 그 줄을 붙여 넣으세요.
   그런 다음 평소처럼 Steam에서 플레이를 누르세요.

   ![시작 옵션 입력란이 있는 Steam 속성 창](docs/images/steam-launch-options.png)

   - **업데이트:** 새 버전을 받아서 설치를 다시 실행하세요. 시작 옵션과 조정 선택은 그대로 유지됩니다.
   - **되돌리기:** 시작 옵션을 비우면 원본 게임으로 돌아갑니다.

**또는 설치 없이 바로 실행하기 (Windows와 Linux).** 압축을 푼 `oni-moono` 폴더에서 Moono를 바로
실행하세요:
- Windows: `player\OniMoono.exe`를 더블 클릭
- Linux: `oni-moono.desktop`을 더블 클릭

Moono는 Steam을 통해 게임을 찾고, Steam이 실행 중이 아니면 Steam도 시작합니다. 바로 가기를 만들어
둘 수도 있습니다. 포기하는 것은 Steam 오버레이(Shift+Tab) 하나뿐입니다. Steam은 직접 시작한
게임에만 오버레이를 붙이기 때문입니다. 업데이트하려면 게임 메인 메뉴의 업데이트 알림에서 **Update**를 누르거나,
새 버전을 예전 폴더 자리에 압축을 푸세요.
Steam의 플레이 버튼은 계속 원본 게임을 시작합니다.

어느 쪽이든, 선택 사항인 조정(아래 참고)은 게임 안에서, 메인 메뉴의 모드 아래에 있는
**Moono Tweaks**에서 고르세요.

Linux에서 Flatpak이나 snap으로 설치한 Steam은 홈 폴더 대부분을 볼 수 없는 샌드박스에서 게임을
실행합니다. 설치 스크립트는 이를 감지하고 플레이어를 샌드박스 폴더 안에 설치합니다. Snap은
테스트했고, Flatpak은 아직입니다.

Mac에서는 설치 스크립트가 압축을 푼 폴더에서 다운로드의 격리(quarantine) 속성도 지워서, macOS가
플레이어 실행을 막지 않게 합니다([자세히](docs/INSTALL-MODES.md#macos)).

Vulkan 1.3 그래픽 드라이버가 필요하며, 대체 수단으로 OpenGL 4.5도 됩니다(Mac에서는 Metal을
씁니다). 게임은 평소 쓰던 Steam
계정, DLC, 저장 파일, 설정, 모드를 그대로 씁니다.

### Linux: Flatpak 또는 snap Steam용 수동 설정

`setup.sh`는 Flatpak이나 snap으로 설치한 Steam이라도 플레이어를 샌드박스 안에 설치합니다.
샌드박스 밖에서 스크립트를 실행하고 싶지 않다면 대신 아래 단계를 따르세요. 플레이어를 처음부터
빌드하는 방법은 다루지 않습니다. 빌드 단계는 빌드 스크립트나
[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)를 참고하세요.

<details>
<summary>단계 보기</summary>

예시 경로는 `setup.sh`가 쓰는 경로와 같으며, 내려받아 압축을 푼 파일의 위치는
`~/Downloads/oni-moono/`입니다. 다른 경로를 써도 되지만, 아래 명령과 Steam 시작 옵션에서 일관되게
바꿔 주세요.

1. **게임 폴더를 찾으세요.** 폴더에 `OxygenNotIncluded`와 `OxygenNotIncluded_Data/Managed`가
   있어야 합니다. 흔한 Steam 라이브러리 위치는 다음과 같습니다:

   - 기본 Steam: `~/.steam/steam/steamapps/common/OxygenNotIncluded` 또는
     `~/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Snap Steam: `~/snap/steam/common/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Flatpak Steam:
     `~/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/common/OxygenNotIncluded`

   게임이 다른 Steam 라이브러리에 있다면 그 라이브러리의 `steamapps/common/OxygenNotIncluded`
   폴더를 쓰세요. `OxygenNotIncluded`가 Linux 실행 파일인지 확인하세요. 호환성 도구(Proton)로
   설치한 Windows 버전은 작동하지 않습니다.

2. **Steam이 접근할 수 있는 곳에 플레이어를 두세요.** 내려받은 압축 파일의 `player` 폴더에는
   `OniMoono` 실행 파일과 딸린 파일들이 들어 있습니다.

   (아래 예시의 `rm -rf` 명령은 업데이트하는 경우를 위해 이전 `player` 폴더를 지웁니다. 실행하기
   전에 경로를 확인하거나, 대신 파일 관리자를 쓰세요.)

   일반 Steam 설치라면 `player` 폴더를 압축을 푼 자리에 그대로 두거나(`setup.sh`가 그렇게
   합니다), 편한 곳으로 복사해도 됩니다:

   ```bash
   # Default Steam
   mkdir -p "$HOME/.local/bin/oni-moono"
   rm -rf "$HOME/.local/bin/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" "$HOME/.local/bin/oni-moono/player"
   ```

   Snap과 Flatpak Steam은 샌드박스에서 실행되어 홈 폴더의 다른 곳에 있는 파일에 접근하지 못할 수
   있습니다. 플레이어를 Steam의 샌드박스에서 보이는 위치로 복사하세요:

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

3. **실행 권한을 확인하세요.** 플레이어 바이너리 `OniMoono`는 실행 가능해야 합니다. 필요하면
   플레이어를 둔 경로로 권한을 설정하세요:

   ```bash
   chmod +x "$HOME/.local/bin/oni-moono/player/OniMoono"
   ```

   Snap이나 Flatpak이라면 위의 해당 경로를 쓰세요. `ls -l`로 파일이 있고 실행 가능한지 확인하세요.

4. **Steam 시작 옵션을 설정하세요.** Steam에서 Oxygen Not Included를 오른쪽 클릭 → 속성 → 시작
   옵션으로 가세요. 예시 경로를 플레이어의 전체 경로로 바꿔 한 줄을 입력하세요:

   ```text
   "/home/your-username/.local/bin/oni-moono/player/OniMoono" -- %command%
   ```

   Snap에서는 실행 파일 경로가 보통 다음과 같습니다:

   ```text
   "/home/your-username/snap/steam/common/oni-moono/player/OniMoono" -- %command%
   ```

   Flatpak에서는 보통 다음과 같습니다:

   ```text
   "/home/your-username/.var/app/com.valvesoftware.Steam/data/oni-moono/player/OniMoono" -- %command%
   ```

   `/home/your-username`을 실제 홈 폴더 경로로 바꾸세요. 시작 옵션에 `~`나 `$HOME`을 그대로 쓰지
   마세요. 실행 파일 경로를 감싼 따옴표는 지우지 마세요. 경로에 공백이 있다면 특히 중요합니다.

Steam에서 플레이를 누르세요. 게임이 시작되지 않으면 시작 옵션의 경로가 플레이어의 실제 위치와
같은지, `OniMoono`에 실행 권한이 있는지, 게임 폴더에 Linux 빌드가 있는지 확인하세요. 그래도 안
되면 터미널에서 Steam을 실행하고, 플레이를 클릭한 뒤 출력에서 단서를 찾아보세요.

업데이트하려면 게임 메인 메뉴의 업데이트 알림에서 **Update**를 누르거나, 새 릴리스 압축 파일을 내려받아 `player` 폴더를 교체하며 단계를 반복하세요.

Moono를 제거하고 원본 게임으로 돌아가려면, 넣어 둔 곳에서 `player` 폴더를 지우고 Steam에서 시작
옵션을 비우세요.

</details>

## 성능

Moono는 같은 게임 코드를 조정 없이도 3–4.5배, 조정을 켜면 최대 13배 빠르게 실행합니다.
비결은 세 가지입니다:

- **ONI가 쓰는 방식에 맞춰 만든 엔진.** 게임은 매 프레임 백만 번 넘게 자잘한 엔진 호출을 합니다:
  객체의 위치, 컴포넌트, 아직 존재하는지 등을 묻는 호출입니다. Moono는 이 호출에 Unity보다 약 15배
  빠르게 답합니다.
- **Unity가 함께 내놓는 아주 구린 Mono 런타임 대신 CoreCLR.** 메모리 처리와 기본 라이브러리에
  드는 시간이 약 5분의 1로 줄어듭니다.
- **50개 이상의 조정**이 게임 코드의 느린 부분을 대체합니다. 대부분은 결과가 완전히 같고, 몇 개는
  눈에 띄지 않는 방식으로 다릅니다.

모든 DLC를 켠 후반부 Spaced Out 콜로니(17,000주기 이상)에서, Windows, 같은 컴퓨터, 연달아 측정, 모든 Moono 조정을 켠 상태:

| | 원본 | Moono | |
|---|---|---|---|
| 속도&nbsp;3에서 프레임 속도 | 약 11&nbsp;fps | 약 144&nbsp;fps | 약 13배 |
| 저장 파일 불러오기 | 2&nbsp;분&nbsp;22&nbsp;초 | 약 25&nbsp;초 | 약 5.5배 빠름 |
| 자동 저장 멈춤 | 약 26&nbsp;초 | 약 2.2&nbsp;초 | 약 12배 짧음 |
| 게임 시작부터 메인 메뉴까지(모든 DLC, 두 번째 실행) | 약 17.4&nbsp;초 | 약 10.3&nbsp;초 | 약 1.7배 빠름 |

얼마나 빨라지는지는 하드웨어에 달려 있습니다. Moono는 런타임의 오버헤드를 없애므로, CPU가 빠를수록
이득을 더 많이 봅니다. 느린 컴퓨터에서는 다른 병목에 더 빨리 걸립니다: 메모리가 모자라거나, Moono가
빠르게 하지 않는 게임의 C++ 시뮬레이션 자체가 병목이 됩니다(특히 아주 큰 커스텀 맵에서).

가비지 컬렉션으로 인한 끊김은 거의 사라졌습니다: 이제 컬렉션은 백그라운드에서 모든 코어에 나뉘어
돌고, 멈춤 시간은 약 4분의 1로 줄었습니다.

속도 3의 후반부 콜로니: 원본은 약 11 fps, Moono는 약 136 fps.

https://github.com/user-attachments/assets/5775cbda-42b6-49cb-b178-669fdbeb9f0a

게임 시작부터 메인 메뉴까지, 모든 DLC, 두 번째 실행: 원본은 17.5초, Moono는 9.8초.

https://github.com/user-attachments/assets/e5293dda-2aa1-4dd9-9ef8-eeaa8808e7dd

후반부 콜로니의 자동 저장: 원본은 약 25초, Moono는 약 2.1초 동안 멈춥니다.

https://github.com/user-attachments/assets/99767c1f-8600-467c-94c3-f92398aa833d

후반부 콜로니에서 화면을 움직이며 본 온도 오버레이: 원본은 약 7 fps, Moono는 약 57 fps.

https://github.com/user-attachments/assets/02076cf7-15ec-406a-889d-254ceb7a3e61

속도 3의 중반부 콜로니: 원본은 약 28 fps, Moono는 약 126 fps.

https://github.com/user-attachments/assets/f73ebf1a-8440-4579-ab2a-0b2eaa2a6853

더 자세한 분석은 [docs/PERFORMANCE.md](docs/PERFORMANCE.md)를 참고하세요.

### 조정

Moono는 게임 코드 일부도 빠르게 합니다. 대부분의 조정은 게임플레이를 바꾸지 않으며 기본적으로
켜져 있고, 게임플레이를 바꾸는 다섯 개는 꺼져 있습니다. 메인 메뉴의 **Moono Tweaks**에서 켜고 끌
수 있습니다. 전체 목록: [docs/TWEAKS.md](docs/TWEAKS.md).

![모드 아래에 Moono Tweaks 버튼이 있는 메인 메뉴](docs/images/main-menu.webp)

<p align="center"><img src="docs/images/moono-tweaks.webp" alt="체크박스가 달린 조정 목록이 있는 Moono Tweaks 화면"></p>

## 런처

Moono에는 게임 전에 열리는 창인 런처가 있습니다(선택 사항). 런처에서는 다음을 할 수 있습니다:

- 게임 시작, 마지막 콜로니 이어하기, 다른 저장 파일 불러오기
- 모드를 켜고 끄기, 모드 설정 바꾸기, 업데이트가 있는 모드 확인하기
- 모드를 언제 업데이트할지 고르기: 평소처럼 게임 안에서, 게임 시작 전에, 또는 직접
- 창작마당이나 GitHub에서 모드를 추가하고, 런처가 보관해 둔 이전 버전으로 되돌리기
- 창작마당 모드에 대한 [onimaxxing](https://onimaxxing.com)의 보안 분석 읽기
- 그래픽 설정과 조정 바꾸기

기본으로 꺼져 있습니다. 켜려면 메인 메뉴에서 **Moono Tweaks**를 열고 시스템 아래의 **Moono 런처 사용**을 켜세요. 자세한 내용은
[docs/LAUNCHER.md](docs/LAUNCHER.md)에 있습니다.

![런처의 Play 페이지: 마지막 콜로니와 Play, Continue, Load 버튼, 모드 업데이트 2개, 거부된 웹사이트 1개](docs/images/launcher-play.webp)

![런처의 Mods 페이지: 모드와 업데이트 목록, 선택한 모드의 세부 정보와 보안 분석](docs/images/launcher-mods.webp)

![런처의 Simulation 페이지: 스위치가 달린 조정 항목과 각각의 내용과 효과](docs/images/launcher-tweaks.webp)

## 보안 샌드박스

Oxygen Not Included의 모드는 게임이 할 수 있는 일이라면 컴퓨터에서 무엇이든 할 수 있으므로 본질적으로 안전하지 않습니다. 즉 악성 모드는 원격 서버에서
코드를 내려받아 실행하고, 로그인 토큰을 빼돌려 나를 사칭하거나 개인 파일을 암호화하는(랜섬웨어) 등 온갖 나쁜 짓을 할 수 있습니다. 보안 결함이 있는 모드도 시스템을
온라인의 낯선 사람에게 노출할 수 있습니다.

선택 사항인 보안 샌드박스는 게임이 다른 프로그램을 실행하거나 게임 폴더 밖의 파일에 접근하지 못하게 하고, 인터넷 접근을 제한합니다. 게임이 접근할 수 있는 웹사이트는
단계에 따라 정해집니다:

- **Relaxed**: 모든 웹사이트
- **Standard**: 게임의 사이트, 모드가 흔히 쓰는 사이트, 직접 허용한 사이트
- **Strict**: 게임의 사이트와 직접 허용한 사이트

런처의 Sandbox 페이지에는 지난 한 주 동안 거부된 것이 모드별로 표시되고, 버튼으로 허용할 수 있습니다.

![런처의 Sandbox 페이지: 네 가지 단계, 최근 거부된 것, 허용한 URL과 폴더](docs/images/launcher-sandbox.webp)

## 저장 파일 호환성

원본 게임의 저장 파일은 불러올 수 있어야 하고, 여기서 만든 저장 파일도 원본 게임에서 불러올 수
있어야 합니다(`fast-save-compression` 조정으로 쓴 파일 포함).

저장 파일은 약 14% 커집니다: `fast-save-compression` 조정이 파일을 더 빠르게 압축하는 대신 압축률이
조금 낮은데, 그 덕분에 저장할 때마다 몇 초씩 줄어듭니다.

## 모드 호환성

게임 코드와 게임의 Harmony가 배포된 그대로 로드되므로, 대부분의 모드는 작동할 것입니다. 무엇을
테스트했는지는 [docs/MOD_COMPATIBILITY.md](docs/MOD_COMPATIBILITY.md)를 참고하세요. 모드가 깨지면
로그와 함께 [이슈를 등록](#문제-신고)해 주세요.

## Klei도 이걸 할 수 있을까?

아마도요. 에이전트의 시대에 첫 프로토타입은 5일 정도 걸렸으니, 예전에 보였을 법한 넘을 수 없는
과제는 아닙니다.

하지만 이득의 일부는 CoreCLR 자체에서 나오고, Unity 7의 CoreCLR 전환이 언젠가는 원본 게임에도
이를 가져다줄 것입니다(몇 년째 Soon™ 상태이긴 하지만요).

게다가 이 프로젝트는 게임을 실행하는 데 필요한 것만 다시 만듭니다. Klei의 개발 작업 흐름이
Unity에 기대는 것은 모두 잃게 됩니다:
- 에디터
- Unity의 셰이더 도구
- 에셋 번들 빌드 파이프라인
- 프로파일링과 디버깅 도구
- Unity가 어떻게 동작하는지에 대해 쌓여 온 전반적인 지식

선택 사항인 조정은 이야기가 다릅니다. 이것들은 원본 게임에도 적용될 가능성이 높은 최적화
후보입니다. 다만 원본에서 측정해 보지는 않았고, Mono에서는 이득이 다를 수 있습니다. 엔진 쪽 이득은
Unity를 소스에서 빌드해야 하므로 원본 게임에 이식하기는 아마 불가능할 것입니다.

## 기여

AI로 마음껏 슬롭하세요(Feel free to slop). [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)를 참고하세요.

## 문제 신고

[이슈를 등록](https://github.com/tigin-backwards/oni-moono/issues)하고, 로그와 플레이하던 저장 파일을 꼭 첨부해 주세요.

로그는 다음 위치의 `Player.log`입니다:
- Windows: `%USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\`
- Linux: `~/.config/unity3d/Klei/Oxygen Not Included/`
- macOS: `~/Library/Logs/Klei/Oxygen Not Included/`

저장 파일은 콜로니 이름을 딴 폴더 안의 `.sav` 파일이며, 다음 위치 아래에 있습니다:
- Windows: `Documents\Klei\OxygenNotIncluded\cloud_save_files\<your Steam ID>\` (Steam 클라우드 밖에
  둔 저장 파일은 `save_files\`)
- Linux: `~/.config/unity3d/Klei/Oxygen Not Included/cloud_save_files/<your Steam ID>/` (또는
  `save_files/`)
- macOS: `~/Library/Application Support/unity.Klei.Oxygen Not Included/cloud_save_files/<your Steam ID>/`
  (또는 `save_files/`)

Linux에서 Steam을 snap으로 설치했다면 두 폴더 모두 `~` 대신 `~/snap/steam/common/` 아래에 있습니다.
Flatpak Steam에서는 `~/.config/`가 `~/.var/app/com.valvesoftware.Steam/config/`가 됩니다.

## 라이선스

모든 권리를 보유합니다.

[BRUTAL](https://github.com/ahwootech/BRUTAL)을 기반으로 만들었습니다. Copyright (c) 2024 Ahwoo Limited.
Oxygen Not Included는 © Klei Entertainment입니다. Moono는 비공식 프로젝트이며, Klei Entertainment,
Unity Technologies, Mono 프로젝트와 제휴하거나 그들의 보증을 받지 않았습니다.

Moono는 Unity의 소스 코드 없이 작성되었습니다: Unity C# 참조 소스, 디컴파일한 Unity 어셈블리,
디스어셈블한 엔진 바이너리는 쓰지 않습니다. Unity의 UI 패키지(uGUI, TextMeshPro, Timeline)는
클린룸 방식으로 다시 구현했습니다: 동작을 외부에서 측정해 [docs/cleanroom](docs/cleanroom)에 사양으로
정리하고, 그 사양으로 구현합니다. 오픈 소스 프로젝트(Mono, Mesa, SGI의 GLU)의 코드는 각 라이선스에
따라 사용합니다. [NOTICE.txt](NOTICE.txt)와 [docs/LICENSING.md](docs/LICENSING.md)를 참고하세요.

## 서명되지 않은 릴리스

릴리스는 서명되지 않았기 때문에, Windows에게는 새 릴리스마다 인터넷에서 온 정체불명의 프로그램입니다.
압축을 풀거나 설치를 실행할 때 클라우드 백신 검사 때문에 지연되거나, "Windows의 PC 보호"(Windows
protected your PC) 창이 뜰 수 있습니다(추가 정보(More info) → 실행(Run anyway)을 클릭하세요). 이런
수상한(sus) 소프트웨어라면 당연하고 정상입니다. 대부분을 건너뛰려면, 압축을 풀기 전에 내려받은 zip을
오른쪽 클릭 → 속성 → 차단 해제(Unblock)에 체크하세요.
