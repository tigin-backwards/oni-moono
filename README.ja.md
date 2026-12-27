<!-- translated from README.md blob e81c20ad55b2d98cb6b642e410de9471faa0131f -->
# Moono

[English](README.md) | [简体中文](README.zh-CN.md) | [한국어](README.ko.md) | [Русский](README.ru.md) | [Deutsch](README.de.md) | [Português (Brasil)](README.pt-BR.md) | 日本語 | [Français](README.fr.md) | [Español](README.es.md) | [Tiếng Việt](README.vi.md)

Oxygen Not IncludedのUnityレイヤーを置き換える、非公式で、めちゃくちゃ速くて、めちゃくちゃ怪しい（sus）代物です。Claudeが職人の手作業で仕上げました。終盤のコロニーでは、オリジナルの最大13倍のフレームレートで動きます（[パフォーマンス](#パフォーマンス)）。

<p align="center"><img src="docs/images/moo-comet.webp" alt="彗星になって落ちてくるぷすぷす モー" height="240"></p>

これは主に遊びで作りました。Oxygen Not Includedのパフォーマンスが、最新の.NETランタイム（CoreCLR）でどこまで伸びるのかを見てみたかったんです。

MoonoはKleiのオリジナルのDLLをそのまま動かし、Monoと.NETの[違い](docs/ARCHITECTURE.md)がある部分はロード時にパッチを当てます。DLLがUnityに求めるものは、すべてここで作り直しています。

パフォーマンスだけでなく、Moonoはオリジナルにはないプラットフォーム機能も備えています。MODがアクセスできるファイル、プログラム、ウェブサイトを制限するセキュリティサンドボックス（任意）、専用ランチャー、統合されたMODマネージャーです。

## セットアップ

Steam版のゲームを自分で持っている必要があり、Windows、Linux、またはApple Silicon搭載MacのmacOS（macOS 15以降。Intel搭載Macは非対応）で動きます。直接対応しているのはSteam版だけです。Epic Games StoreやWeGame（中国）など、ほかで入手した版は、`--game "<ゲームのフォルダー>"` を付けてMoonoを起動すれば動く場合がありますが、テストはしていません（[詳細](docs/INSTALL-MODES.md#direct-launch---game)）。

Moonoはゲームにパッチを当てるのではなくエンジンを置き換えるので、普通のHarmony MODとしては配布できません。ワークショップのアイテムかセットアップスクリプトがMoonoをゲームのSteam起動オプションに組み込み、ゲームはいつも通りSteamから起動します。

### Steamワークショップから（方法A）

[SteamワークショップのMoono](https://steamcommunity.com/sharedfiles/filedetails/?id=3837112063)をサブスクライブして、Steamからゲームを起動します。Moonoに聞かれたら **インストールして起動オプションをコピー** をクリックし、その行をSteamのOxygen Not Includedの **起動オプション** に貼り付けてから、ゲームを終了してプレイを押します。以後、Moonoはワークショップのアイテムと一緒に自動で更新されます。

### GitHubのリリースから（方法B）

1. [リリースページ](https://github.com/tigin-backwards/oni-moono/releases/latest)から最新のリリース（`oni-moono-…-windows-x64.zip`、`oni-moono-…-linux-x64.zip` または `oni-moono-…-osx-arm64.zip`）をダウンロードし、好きな場所に展開します。このリポジトリをクローンして `build.cmd`（Windows）または `./build.sh`（Linux、macOS）を実行してもかまいません。プレイヤーをビルドしてからセットアップを実行します。リリースはゲームの現行アップデートU60向けです。U59では [2026.11.19.03](https://github.com/tigin-backwards/oni-moono/releases/tag/v2026.11.19.03)を使ってください。
2. 展開した `oni-moono` フォルダーでセットアップスクリプトを実行します：
   - Windows：`setup.cmd` をダブルクリック（`setup.ps1` を実行し、ウィンドウを開いたままにします）
   - Linux：`./setup.sh`
   - macOS：ターミナルで `bash setup.sh`

   SteamからOxygen Not Includedのインストール先を見つけ、ゲームの起動オプション用の行を1行表示し、可能ならクリップボードにコピーします。
3. SteamでOxygen Not Includedを右クリック → プロパティ → 起動オプションに、その行を貼り付けます。あとはいつも通りSteamでプレイを押すだけです。

   ![起動オプション欄があるSteamのプロパティ画面](docs/images/steam-launch-options.png)

   - **更新：** 新しいバージョンを入手して、もう一度セットアップを実行します。起動オプションと調整項目の選択はそのまま残ります。
   - **元に戻す：** 起動オプションを空にすれば、オリジナルのゲームに戻ります。

**セットアップを省くこともできます（WindowsとLinux）。** 展開した `oni-moono` フォルダーから直接Moonoを起動します：
- Windows：`player\OniMoono.exe` をダブルクリック
- Linux：`oni-moono.desktop` をダブルクリック

MoonoはSteamからゲームを見つけ、Steamが起動していなければSteamも起動します。ショートカットを作っておくこともできます。使えなくなるのはSteamオーバーレイ（Shift+Tab）だけです。Steamは自分で起動したゲームにしかオーバーレイを追加しないためです。更新するには、ゲームのメインメニューにある更新のお知らせで **Update** を押すか、新しいバージョンを古いフォルダーの代わりに展開します。Steamのプレイボタンは引き続きオリジナルのゲームを起動します。

どちらの方法でも、オプションの調整項目（下記）は、ゲーム内のメインメニューのMODの下にある **Moono Tweaks** で選べます。

Linuxでは、FlatpakやSnapでインストールしたSteamはサンドボックス内でゲームを動かすため、ホームフォルダーの大部分が見えません。セットアップはそれを検出し、プレイヤーをサンドボックスのフォルダー内にインストールします。Snapはテスト済みですが、Flatpakはまだです。

Macでは、セットアップが展開したフォルダーからダウンロード時の隔離属性（quarantine）も取り除き、macOSがプレイヤーを起動できるようにします（[詳細](docs/INSTALL-MODES.md#macos)）。

Vulkan 1.3のグラフィックドライバー、またはフォールバックとしてOpenGL 4.5が必要です（MacではMetalを使います）。ゲームはいつものSteamアカウント、DLC、セーブ、設定、MODを使います。

### Linux：Flatpak版・Snap版Steam向けの手動セットアップ

`setup.sh` は、Flatpak版やSnap版のSteamでもプレイヤーをサンドボックス内にインストールします。サンドボックスの外でスクリプトを実行したくない場合は、代わりに以下の手順に従ってください。プレイヤーを一からビルドする方法は扱いません。ビルド手順はビルドスクリプトか[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)を参照してください。

<details>
<summary>手順を表示</summary>

例のパスは `setup.sh` が使うものと同じで、ダウンロードして展開したファイルの場所は `~/Downloads/oni-moono/` としています。別のパスを選んでもかまいませんが、その場合は以下のコマンドとSteamの起動オプションで一貫して書き換えてください。

1. **ゲームフォルダーを探す。** `OxygenNotIncluded` と `OxygenNotIncluded_Data/Managed` が入っている必要があります。よくあるSteamライブラリの場所：

   - 通常のSteam：`~/.steam/steam/steamapps/common/OxygenNotIncluded` または `~/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Snap版Steam：`~/snap/steam/common/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Flatpak版Steam：`~/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/common/OxygenNotIncluded`

   ゲームが別のSteamライブラリにある場合は、そのライブラリの `steamapps/common/OxygenNotIncluded` フォルダーを使ってください。`OxygenNotIncluded` がLinux版の実行ファイルであることを確認してください。互換ツール（Proton）経由でインストールしたWindows版では動きません。

2. **Steamがアクセスできる場所にプレイヤーを置く。** ダウンロードしたアーカイブの `player` フォルダーには、`OniMoono` 実行ファイルとその付属ファイルが入っているはずです。

   （以下の例の `rm -rf` コマンドは、更新の場合に備えて以前の `player` フォルダーを削除します。実行前にパスを確認するか、代わりにファイルマネージャーを使ってください。）

   通常のSteamなら、`player` フォルダーはアーカイブを展開した場所に置いたままでもかまいません（`setup.sh` はそうします）。好きな場所にコピーしてもOKです：

   ```bash
   # Default Steam
   mkdir -p "$HOME/.local/bin/oni-moono"
   rm -rf "$HOME/.local/bin/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" "$HOME/.local/bin/oni-moono/player"
   ```

   Snap版とFlatpak版のSteamはサンドボックス内で動くため、ホームフォルダーの他の場所にあるファイルにアクセスできないことがあります。プレイヤーを、Steamのサンドボックスから見える場所にコピーしてください：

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

3. **実行権限を確認する。** プレイヤーのバイナリ `OniMoono` には実行権限が必要です。必要なら、プレイヤーを置いたパスを使って設定してください：

   ```bash
   chmod +x "$HOME/.local/bin/oni-moono/player/OniMoono"
   ```

   Snap版やFlatpak版では、上の対応するパスを使ってください。ファイルが存在し実行可能かどうかは `ls -l` で確認できます。

4. **Steamの起動オプションを設定する。** SteamでOxygen Not Includedを右クリック → プロパティ → 起動オプションを開きます。例のパスをプレイヤーのフルパスに置き換えて、1行入力します：

   ```text
   "/home/your-username/.local/bin/oni-moono/player/OniMoono" -- %command%
   ```

   Snap版では、実行ファイルのパスは通常こうなります：

   ```text
   "/home/your-username/snap/steam/common/oni-moono/player/OniMoono" -- %command%
   ```

   Flatpak版では、通常こうなります：

   ```text
   "/home/your-username/.var/app/com.valvesoftware.Steam/data/oni-moono/player/OniMoono" -- %command%
   ```

   `/home/your-username` は実際のホームフォルダーのパスに置き換えてください。起動オプションに `~` や `$HOME` をそのまま書かないでください。実行ファイルのパスを囲む引用符は残してください。特にパスにスペースが含まれる場合は必須です。

Steamでプレイを押します。ゲームが起動しない場合は、起動オプションのパスがプレイヤーの実際の場所と一致しているか、`OniMoono` に実行権限があるか、ゲームフォルダーにLinux版が入っているかを確認してください。それでもだめなら、ターミナルからSteamを起動し、プレイをクリックしたあとの出力にヒントがないか見てください。

更新するときは、ゲームのメインメニューにある更新のお知らせで **Update** を押すか、新しいリリースのアーカイブをダウンロードし、`player` フォルダーを置き換えて同じ手順を繰り返します。

Moonoを削除してオリジナルのゲームに戻すには、置いた場所から `player` フォルダーを削除し、Steamの起動オプションを空にします。

</details>

## パフォーマンス

Moonoは同じゲームコードを、調整項目なしでも3〜4.5倍速く、調整項目ありなら最大13倍速く動かします。理由は3つです：

- **ONIの使い方に合わせて作ったエンジン。** ゲームは毎フレーム100万回を超える細かいエンジン呼び出しを行います。オブジェクトの位置、コンポーネント、まだ存在しているかどうか、といった問い合わせです。Moonoはこれらの呼び出しにUnityの約15倍の速さで応えます。
- **Unityが同梱しているクソみたいなMonoランタイムの代わりにCoreCLR。** メモリ管理と組み込みライブラリにかかる時間は約5分の1になります。
- **50以上の調整項目**で、ゲームコードの遅い部分を置き換えます。ほとんどはまったく同じ結果になり、いくつかは目に見えない形で違いが出ます。

すべてのDLCを入れたSpaced Out!の終盤コロニー（サイクル17,000以上）で、Windows上、同じマシンで続けて計測、Moonoの調整項目はすべてオン：

| | オリジナル | Moono | |
|---|---|---|---|
| 速度&nbsp;3でのフレームレート | 約11&nbsp;fps | 約144&nbsp;fps | 約13倍 |
| セーブのロード | 2&nbsp;分&nbsp;22&nbsp;秒 | 約25&nbsp;秒 | 約5.5倍速い |
| オートセーブ中の停止 | 約26&nbsp;秒 | 約2.2&nbsp;秒 | 約12分の1 |
| ゲーム起動からメインメニューまで（全DLC、2回目の起動）| 約17.4&nbsp;秒 | 約10.3&nbsp;秒 | 約1.7倍速い |

どれだけ速くなるかはハードウェア次第です。Moonoはランタイムのオーバーヘッドを取り除くので、CPUが速いほど効果も大きくなります。遅いマシンでは、もっと早く他の部分がボトルネックになります。メモリ不足や、MoonoではどうにもならないゲームのC++シミュレーションそのもの（特にとても大きいカスタムマップ）です。

ガベージコレクションによるカクつきはほぼなくなりました。コレクションはバックグラウンドで全コアに分散して動き、停止時間は約4分の1になっています。

速度3の終盤コロニー：オリジナルは約11 fps、Moonoは約136 fps。

https://github.com/user-attachments/assets/5775cbda-42b6-49cb-b178-669fdbeb9f0a

ゲーム起動からメインメニューまで、全DLC、2回目の起動：オリジナルは17.5秒、Moonoは9.8秒。

https://github.com/user-attachments/assets/e5293dda-2aa1-4dd9-9ef8-eeaa8808e7dd

終盤コロニーでのオートセーブ：オリジナルは約25秒、Moonoは約2.1秒止まります。

https://github.com/user-attachments/assets/99767c1f-8600-467c-94c3-f92398aa833d

終盤コロニーで温度レイヤーを表示してスクロール：オリジナルは約7 fps、Moonoは約57 fps。

https://github.com/user-attachments/assets/02076cf7-15ec-406a-889d-254ceb7a3e61

速度3の中盤コロニー：オリジナルは約28 fps、Moonoは約126 fps。

https://github.com/user-attachments/assets/f73ebf1a-8440-4579-ab2a-0b2eaa2a6853

詳しい内訳は[docs/PERFORMANCE.md](docs/PERFORMANCE.md)を参照してください。

### 調整項目

Moonoはゲームコードの一部も高速化します。ほとんどの調整項目はゲームプレイを変えず、既定でオンです。ゲームプレイを変える5つはオフになっています。メインメニューの **Moono Tweaks** で切り替えられます。全リスト：[docs/TWEAKS.md](docs/TWEAKS.md)。

![MODの下にMoono Tweaksボタンがあるメインメニュー](docs/images/main-menu.webp)

<p align="center"><img src="docs/images/moono-tweaks.webp" alt="Moono Tweaks画面。チェックボックス付きの調整項目の一覧"></p>

## ランチャー

Moonoには、ゲームの前に開くウィンドウ、ランチャーがあります（任意）。ランチャーでは次のことができます。

- ゲームを始める、最後のコロニーの続きから遊ぶ、別のセーブを読み込む
- MODのオン・オフを切り替え、設定を変え、更新のあるMODを確認する
- MODをいつ更新するかを選ぶ（いつも通りゲーム内で、ゲームの開始前に、または手動で）
- ワークショップやGitHubからMODを追加し、ランチャーが残しておいた以前のバージョンに戻す
- ワークショップのMODについて、[onimaxxing](https://onimaxxing.com)のセキュリティ分析を読む
- グラフィック設定と調整項目を変える

既定ではオフです。オンにするには、メインメニューの **Moono Tweaks** を開き、「システム」の **Moono ランチャーを使う** をオンにします。詳しくは [docs/LAUNCHER.md](docs/LAUNCHER.md) をご覧ください。

![ランチャーのPlayページ。最後のコロニーとPlay、Continue、Loadのボタン、2件のMOD更新、拒否されたウェブサイト1件](docs/images/launcher-play.webp)

![ランチャーのModsページ。MODと更新の一覧、選んだMODの詳細とセキュリティ分析](docs/images/launcher-mods.webp)

![ランチャーのSimulationページ。スイッチ付きの調整項目と、それぞれの内容と効果](docs/images/launcher-tweaks.webp)

## セキュリティサンドボックス

Oxygen Not IncludedのMODは、ゲームにできることならパソコン上で何でもできるため、本質的に安全ではありません。つまり、悪意のあるMODは、リモートのサーバーからコードをダウンロードして実行し、ログイントークンを盗んであなたになりすましたり、個人ファイルを暗号化したり（ランサムウェア）と、あらゆる悪さができます。セキュリティ上の欠陥があるMODも、あなたのシステムをネット上の見知らぬ人にさらすおそれがあります。

セキュリティサンドボックス（任意）は、ゲームがほかのプログラムを起動したり、ゲームのフォルダーの外にあるファイルにアクセスしたりするのを防ぎ、インターネットへのアクセスを制限します。ゲームがアクセスできるウェブサイトはレベルで決まります。

- **Relaxed**：すべてのウェブサイト
- **Standard**：ゲームのサイト、MODがよく使うサイト、自分で許可したサイト
- **Strict**：ゲームのサイトと、自分で許可したサイト

ランチャーのSandboxページには、この1週間に拒否されたものがMODごとに表示され、ボタンで許可できます。

![ランチャーのSandboxページ。4つのレベル、最近拒否されたもの、許可したURLとフォルダー](docs/images/launcher-sandbox.webp)

## セーブの互換性

オリジナルのゲームのセーブは読み込めるはずで、ここで作ったセーブもオリジナルのゲームで読み込めるはずです（`fast-save-compression` の調整項目で書き込んだものも含みます）。

セーブは約14%大きくなります。`fast-save-compression` の調整項目は圧縮を速くする代わりに少しだけ圧縮率が下がり、そのぶんセーブのたびに数秒短縮されます。

## MODの互換性

ゲームのコードとそのHarmonyは配布されたままの形でロードされるので、ほとんどのMODは動くはずです。テスト済みのものは[docs/MOD_COMPATIBILITY.md](docs/MOD_COMPATIBILITY.md)を参照してください。MODが壊れたら、ログを添えて[Issueを立ててください](#不具合の報告)。

## Kleiにもできる？

たぶん。エージェントの時代では最初のプロトタイプに5日ほどしかかからなかったので、かつてそう見えたような乗り越えられない難題ではありません。

ただ、効果の一部はCoreCLRそのものから来ていて、Unity 7のCoreCLR移行でいずれオリジナルのゲームにももたらされるはずです（もう何年も「Soon™」状態ですが）。

それに、これはゲームを動かすのに必要なものしか作り直していません。Kleiの開発ワークフローがUnityに求めるものはすべて失われます：
- エディター
- Unityのシェーダーツール
- アセットバンドルのビルドパイプライン
- プロファイリングとデバッグのツール
- Unityの挙動について積み重ねられてきた一般的な知識

オプションの調整項目は話が別です。これらはオリジナルのゲームにもおそらく当てはまる最適化候補です。ただ、向こうでは計測していないので、Monoでは効果が違うかもしれません。エンジン側の改善は、Unityをソースからビルドする必要があるので、オリジナルのゲームに移植するのはおそらく無理です。

## コントリビュート

AIでスロップ上等。[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)を参照してください。

## 不具合の報告

[Issueを立てて](https://github.com/tigin-backwards/oni-moono/issues)、ログとプレイしていたセーブを添付してください。

ログは次の場所にある `Player.log` です：
- Windows：`%USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\`
- Linux：`~/.config/unity3d/Klei/Oxygen Not Included/`
- macOS：`~/Library/Logs/Klei/Oxygen Not Included/`

セーブは、次の場所の下にあるコロニー名のフォルダー内の `.sav` ファイルです：
- Windows：`Documents\Klei\OxygenNotIncluded\cloud_save_files\<your Steam ID>\`（Steamクラウドを使わないセーブは `save_files\`）
- Linux：`~/.config/unity3d/Klei/Oxygen Not Included/cloud_save_files/<your Steam ID>/`（または `save_files/`）
- macOS：`~/Library/Application Support/unity.Klei.Oxygen Not Included/cloud_save_files/<your Steam ID>/`（または `save_files/`）

LinuxでSteamをSnapでインストールしている場合、どちらのフォルダーも `~` ではなく `~/snap/steam/common/` の下にあります。Flatpak版Steamでは、`~/.config/` が `~/.var/app/com.valvesoftware.Steam/config/` になります。

## ライセンス

All rights reserved.

[BRUTAL](https://github.com/ahwootech/BRUTAL)をベースにしています。Copyright (c) 2024 Ahwoo Limited. Oxygen Not Included is © Klei Entertainment. Moonoは非公式であり、Klei Entertainment、Unity Technologies、Monoプロジェクトとは提携しておらず、承認も受けていません。

MoonoはUnityのソースコードを使わずに書かれています。UnityのC#リファレンスソース、逆コンパイルしたUnityのアセンブリ、逆アセンブルしたエンジンのバイナリは一切使っていません。UnityのUIパッケージ（uGUI、TextMeshPro、Timeline）はクリーンルームで再実装しています。挙動を外側から計測し、[docs/cleanroom](docs/cleanroom)に仕様としてまとめ、その仕様から実装しています。オープンソースプロジェクト（Mono、Mesa、SGIのGLU）のコードはそれぞれのライセンスに従って使用しています。[NOTICE.txt](NOTICE.txt)と[docs/LICENSING.md](docs/LICENSING.md)を参照してください。

## 署名なしのリリース

リリースには署名がないので、Windowsから見れば新しいリリースはどれもインターネットから来た得体の知れないプログラムです。展開やセットアップの実行が、クラウドのウイルス対策スキャンで足止めされたり、「WindowsによってPCが保護されました」（Windows protected your PC）と表示されたりすることがあります（「詳細情報」→「実行」をクリック）。こういうsusなソフトウェアなら当然のことなので問題ありません。ほとんどを回避するには、ダウンロードしたzipを右クリック → プロパティ → 「許可する」（Unblock）にチェックを入れてから展開してください。
