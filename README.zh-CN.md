<!-- translated from README.md blob e81c20ad55b2d98cb6b642e410de9471faa0131f -->
# Moono

[English](README.md) | 简体中文 | [한국어](README.ko.md) | [Русский](README.ru.md) | [Deutsch](README.de.md) | [Português (Brasil)](README.pt-BR.md) | [日本語](README.ja.md) | [Français](README.fr.md) | [Español](README.es.md) | [Tiếng Việt](README.vi.md)

一个非官方、超快、超可疑（sus）的《缺氧》Unity 层替代品，由 Claude 纯手工匠心打造。在游戏后期的殖民地上，游戏帧率最高可达原版的 13 倍（见[性能表现](#性能表现)）。

<p align="center"><img src="docs/images/moo-comet.webp" alt="一只释气海牛像彗星一样坠落" height="240"></p>

我做这个主要是为了好玩，想看看《缺氧》在现代 .NET 运行时（CoreCLR）上的性能究竟能走多远。

Moono 运行 Klei 原版的 DLL，并在加载时针对 Mono 与 .NET 的[差异](docs/ARCHITECTURE.md)打补丁。这些 DLL 需要从 Unity 获得的一切，都在这里重新实现了。

除了性能之外，Moono 还增加了原版没有的平台功能：可选的安全沙盒（限制模组能访问的文件、程序和网站）、专属启动器，以及集成的模组管理器。

## 安装

你需要在 Steam 上拥有这款游戏，系统为 Windows、Linux，或搭载 Apple 芯片的 Mac 上的 macOS（macOS 15 或更高版本；不支持 Intel 芯片的 Mac）。只直接支持 Steam 版。其他来源的版本（如 Epic Games Store 或 WeGame（中国））用 `--game "<游戏文件夹>"` 启动 Moono 时可能可以运行，但未经测试（[详情](docs/INSTALL-MODES.md#direct-launch---game)）。

Moono 替换的是引擎而不是给游戏打补丁，所以它无法作为普通的 Harmony 模组发布。创意工坊物品或安装脚本会把它挂接到游戏的 Steam 启动选项中，你仍然像往常一样从 Steam 启动游戏。

### 通过 Steam 创意工坊安装（方式 A）

订阅 [Steam 创意工坊上的 Moono](https://steamcommunity.com/sharedfiles/filedetails/?id=3837112063)，然后从 Steam 启动游戏。Moono 询问时点击 **安装并复制启动选项**，把这一行粘贴到 Steam 中《缺氧》的“启动选项”里，然后退出游戏并点击“开始游戏”。之后 Moono 会随创意工坊物品自动更新。

### 通过 GitHub Releases 安装（方式 B）

1. 从[发布页面](https://github.com/tigin-backwards/oni-moono/releases/latest)下载最新版本：`oni-moono-…-windows-x64.zip`、`oni-moono-…-linux-x64.zip` 或 `oni-moono-…-osx-arm64.zip`，并解压到任意位置。也可以克隆本仓库，然后运行 `build.cmd`（Windows）或 `./build.sh`（Linux、macOS），它会构建 Moono 本体，然后运行安装脚本。发布版本适用于游戏当前的 U60 更新；U59 请使用 [2026.11.19.03](https://github.com/tigin-backwards/oni-moono/releases/tag/v2026.11.19.03)。
2. 在解压出的 `oni-moono` 文件夹中运行安装脚本：
   - Windows：双击 `setup.cmd`（它会运行 `setup.ps1` 并让窗口保持打开）
   - Linux：`./setup.sh`
   - macOS：在“终端”中运行 `bash setup.sh`

   脚本会通过 Steam 找到你的《缺氧》安装目录，打印出一行用于游戏启动选项的内容，并尽可能把它复制到剪贴板。
3. 在 Steam 中右键点击《缺氧》→ 属性 → 启动选项，然后粘贴这一行。之后像往常一样在 Steam 中点击“开始游戏”。

   ![Steam 的属性对话框，其中有启动选项输入框](docs/images/zh-CN/steam-launch-options.png)

   - **更新：** 获取新版本并再次运行安装脚本。启动选项和你的调整项选择都保持不变。
   - **回到原版：** 清空启动选项即可回到原版游戏。

**也可以跳过安装（Windows 和 Linux）。** 直接从解压出的 `oni-moono` 文件夹启动 Moono：
- Windows：双击 `player\OniMoono.exe`
- Linux：双击 `oni-moono.desktop`

Moono 会通过 Steam 找到你的游戏，Steam 没有运行时还会先启动 Steam。你可以为它创建快捷方式。唯一的代价是用不了 Steam 游戏内界面（Shift+Tab），因为 Steam 只会把它加到由 Steam 自己启动的游戏中。更新时，在游戏主菜单的更新提示上点击 **Update**，或把新版本解压到旧文件夹的位置；Steam 的“开始游戏”按钮仍会启动原版游戏。

无论哪种方式，可选的调整项（见下文）都在游戏内选择：主菜单“模组”下的 **Moono Tweaks**。

在 Linux 上，以 Flatpak 或 Snap 方式安装的 Steam 会在沙盒中运行游戏，而沙盒看不到你主目录的大部分内容。安装脚本会发现这一点，并把 Moono 本体安装到沙盒的文件夹里。Snap 已测试，Flatpak 尚未测试。

在 Mac 上，安装脚本还会移除解压文件夹上下载时附带的隔离属性（quarantine），让 macOS 允许启动 Moono 本体（[详情](docs/INSTALL-MODES.md#macos)）。

你需要支持 Vulkan 1.3 的显卡驱动，或以 OpenGL 4.5 作为后备（在 Mac 上，Moono 使用 Metal）。游戏会照常使用你的 Steam 账户、DLC、存档、设置和模组。

### Linux：Flatpak 或 Snap 版 Steam 的手动安装

`setup.sh` 已经能把 Moono 本体安装到 Flatpak 或 Snap 版 Steam 的沙盒中。如果你不想在沙盒外运行脚本，可以改为按照以下步骤操作。这些步骤不包括从零构建 Moono 本体。构建步骤请参阅构建脚本或 [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)。

<details>
<summary>显示步骤</summary>

示例路径与 `setup.sh` 使用的一致，并以 `~/Downloads/oni-moono/` 作为下载并解压的文件所在位置。你可以选择其他路径，但要在下面的命令和 Steam 启动选项中统一修改。

1. **找到游戏文件夹。** 它必须包含 `OxygenNotIncluded` 和 `OxygenNotIncluded_Data/Managed`。常见的 Steam 库位置有：

   - 默认 Steam：`~/.steam/steam/steamapps/common/OxygenNotIncluded` 或 `~/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Snap 版 Steam：`~/snap/steam/common/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Flatpak 版 Steam：`~/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/common/OxygenNotIncluded`

   如果游戏在其他 Steam 库中，请改用该库的 `steamapps/common/OxygenNotIncluded` 文件夹。确认 `OxygenNotIncluded` 是 Linux 可执行文件；通过兼容工具（Proton）安装的 Windows 版本无法使用。

2. **把 Moono 本体放到 Steam 能访问的位置。** 在下载的压缩包中，`player` 文件夹应包含 `OniMoono` 可执行文件及其附带文件。

   （以下示例中的 `rm -rf` 命令会删除之前的 `player` 文件夹，以防你是在更新。运行前请检查路径，或改用文件管理器操作。）

   对于普通安装的 Steam，你可以把 `player` 文件夹留在解压的位置（`setup.sh` 就是这么做的），也可以把它复制到方便的地方：

   ```bash
   # Default Steam
   mkdir -p "$HOME/.local/bin/oni-moono"
   rm -rf "$HOME/.local/bin/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" "$HOME/.local/bin/oni-moono/player"
   ```

   Snap 版和 Flatpak 版 Steam 在沙盒中运行，可能无法访问你主目录中其他位置的文件。请把 Moono 本体复制到 Steam 沙盒可见的位置：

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

3. **检查可执行权限。** Moono 本体的可执行文件 `OniMoono` 必须可执行。如有需要，用你放置 Moono 本体的路径设置它：

   ```bash
   chmod +x "$HOME/.local/bin/oni-moono/player/OniMoono"
   ```

   对于 Snap 或 Flatpak，请使用上面对应的路径。用 `ls -l` 检查文件是否存在且可执行。

4. **设置 Steam 启动选项。** 在 Steam 中右键点击《缺氧》→ 属性 → 启动选项。输入一行内容，把示例路径替换为你的 Moono 本体的完整路径：

   ```text
   "/home/your-username/.local/bin/oni-moono/player/OniMoono" -- %command%
   ```

   对于 Snap，可执行文件路径通常是：

   ```text
   "/home/your-username/snap/steam/common/oni-moono/player/OniMoono" -- %command%
   ```

   对于 Flatpak，通常是：

   ```text
   "/home/your-username/.var/app/com.valvesoftware.Steam/data/oni-moono/player/OniMoono" -- %command%
   ```

   把 `/home/your-username` 替换为你实际的主目录路径。不要在启动选项中直接写 `~` 或 `$HOME`。保留可执行文件路径两侧的引号，尤其是路径中有空格时。

在 Steam 中点击“开始游戏”。如果游戏没有启动，请检查启动选项中的路径是否与 Moono 本体的实际位置一致、`OniMoono` 是否有可执行权限，以及游戏文件夹中是否为 Linux 版本。如果还是不行，请从终端启动 Steam，点击“开始游戏”后留意输出中的线索。

如需更新，在游戏主菜单的更新提示上点击 **Update**，或下载新版本的压缩包并重复以上步骤，替换 `player` 文件夹。

若要移除 Moono 并回到原版游戏，删除你放置的 `player` 文件夹，并在 Steam 中清空启动选项。

</details>

## 性能表现

不开任何调整项时，Moono 运行同样的游戏代码就快 3–4.5 倍；开启调整项后最高可快 13 倍。功劳来自三方面：

- **围绕《缺氧》的用法打造的引擎。** 游戏每帧会发出一百多万次细小的引擎调用：查询某个对象的位置、它的组件，或者它是否还存在。Moono 响应这些调用的速度大约是 Unity 的 15 倍。
- **用 CoreCLR 取代 Unity 自带的那个垃圾到家的 Mono 运行时。** 内存管理和内置库所花的时间约为原来的五分之一。
- **50 多个调整项**，替换游戏代码中慢的部分。大多数的结果完全相同；少数有差别，但你看不出来。

在一个游戏后期、装有全部 DLC 的《眼冒金星！》殖民地（第 17,000+ 周期）上，在 Windows 上、同一台机器上背靠背对比，Moono 开启全部调整项：

| | 原版 | Moono | |
|---|---|---|---|
| 3 档速度下的帧率 | 约 11&nbsp;fps | 约 144&nbsp;fps | 约 13 倍 |
| 加载存档 | 2&nbsp;分&nbsp;22&nbsp;秒 | 约 25&nbsp;秒 | 快约 5.5 倍 |
| 自动存档卡顿 | 约 26&nbsp;秒 | 约 2.2&nbsp;秒 | 缩短约 12 倍 |
| 启动游戏到主菜单（全部 DLC，第二次启动） | 约 17.4&nbsp;秒 | 约 10.3&nbsp;秒 | 快约 1.7 倍 |

能快多少取决于你的硬件。Moono 去掉的是运行时的开销，所以 CPU 越快，你看到的提升就越多。在较慢的机器上，你会更早撞上其他瓶颈：内存不够用，或者游戏本身的 C++ 模拟，Moono 不会加速这部分（在非常大的自定义地图上尤其如此）。

垃圾回收造成的卡顿基本消失了：回收现在在后台进行，分摊到所有核心上，停顿时长约为原来的四分之一。

该后期殖民地，3 档速度：原版约 11 fps，Moono 约 136 fps。

https://github.com/user-attachments/assets/5775cbda-42b6-49cb-b178-669fdbeb9f0a

启动游戏到主菜单，全部 DLC，第二次启动：原版 17.5 秒，Moono 9.8 秒。

https://github.com/user-attachments/assets/e5293dda-2aa1-4dd9-9ef8-eeaa8808e7dd

该后期殖民地的一次自动存档：原版卡住约 25 秒，Moono 约 2.1 秒。

https://github.com/user-attachments/assets/99767c1f-8600-467c-94c3-f92398aa833d

在该后期殖民地上平移视角时的温度概览：原版约 7 fps，Moono 约 57 fps。

https://github.com/user-attachments/assets/02076cf7-15ec-406a-889d-254ceb7a3e61

一个游戏中期的殖民地，3 档速度：原版约 28 fps，Moono 约 126 fps。

https://github.com/user-attachments/assets/f73ebf1a-8440-4579-ab2a-0b2eaa2a6853

更详细的分析请参阅 [docs/PERFORMANCE.md](docs/PERFORMANCE.md)。

### 调整项

Moono 还会加速游戏自身的一些代码。大多数调整项不改变玩法，默认开启；有五项会改变玩法，默认关闭。可在主菜单的 **Moono Tweaks** 中切换。完整列表：[docs/TWEAKS.md](docs/TWEAKS.md)。

![主菜单，模组下方有 Moono Tweaks 按钮](docs/images/zh-CN/main-menu.webp)

<p align="center"><img src="docs/images/zh-CN/moono-tweaks.webp" alt="Moono Tweaks 界面，一列带复选框的调整项"></p>

## 启动器

Moono 有一个可选的启动器，它是在游戏之前打开的窗口。你可以在里面：

- 开始游戏、继续上一个殖民地或加载其他存档
- 开关模组、更改模组设置，并查看哪些模组有更新
- 选择模组何时更新：照常在游戏内、在游戏启动前，或手动更新
- 从创意工坊或 GitHub 添加模组，并将模组回退到启动器保留的旧版本
- 查看 [onimaxxing](https://onimaxxing.com) 对创意工坊模组的安全分析
- 更改图形设置和调整项

启动器默认关闭。要开启它，请在主菜单打开 **Moono Tweaks**，在“系统”下开启 **使用 Moono 启动器**。详见 [docs/LAUNCHER.md](docs/LAUNCHER.md)。

![启动器的 Play 页面：上一个殖民地和 Play、Continue、Load 按钮，两个模组更新和一个被拒绝的网站](docs/images/launcher-play.webp)

![启动器的 Mods 页面：模组及其更新的列表，以及所选模组的详情和安全分析](docs/images/launcher-mods.webp)

![启动器的 Simulation 页面：带开关的调整项，以及各自的作用和效果](docs/images/launcher-tweaks.webp)

## 安全沙盒

《缺氧》的模组本质上是不安全的，因为游戏能在你的电脑上做什么，模组就能做什么。这意味着恶意模组可以从远程服务器下载并执行代码，干出各种坏事，比如窃取登录令牌来冒充你，或加密你的个人文件（勒索软件）。存在安全漏洞的模组也可能让你的系统暴露给网上的陌生人。

可选的安全沙盒会阻止游戏启动其他程序，阻止它访问游戏文件夹之外的文件，并限制它访问互联网。沙盒的级别决定游戏能访问哪些网站：

- **Relaxed**：任何网站
- **Standard**：游戏的网站、模组常用的网站，以及你允许的网站
- **Strict**：游戏的网站，以及你允许的网站

启动器的 Sandbox 页面会按模组列出最近一周被拒绝的内容，并提供允许按钮。

![启动器的 Sandbox 页面：四个级别、最近被拒绝的内容，以及允许的 URL 和文件夹](docs/images/launcher-sandbox.webp)

## 存档兼容性

原版游戏的存档应该都能加载，在这里创建的存档也应该仍能在原版游戏中加载（包括使用 `fast-save-compression` 调整项写出的存档）。

存档会大约 14%：`fast-save-compression` 调整项压缩得更快，但压得稍松一点，每次存档都能省下好几秒。

## 模组兼容性

大多数模组应该都能用，因为游戏的代码及其 Harmony 都按原样加载。已测试过哪些，请参阅 [docs/MOD_COMPATIBILITY.md](docs/MOD_COMPATIBILITY.md)。如果某个模组坏了，请附上你的日志[提交 issue](#问题反馈)。

## Klei 能做到吗？

也许可以。在 AI 智能体时代，最初的原型大约只花了 5 天，所以这并不是它曾经看起来的那种不可逾越的任务。

不过，部分收益来自 CoreCLR 本身，而 Unity 7 转向 CoreCLR 后，这些收益终究也会来到原版游戏（它已经在 Soon™ 状态里待了好几年了）。

此外，这个项目只重建了游戏运行所需的部分。Klei 的开发流程需要从 Unity 获得的一切都会丢失：
- 编辑器
- Unity 的着色器工具
- 资源包（asset bundle）构建流水线
- 性能分析和调试工具
- 长期积累下来的、关于 Unity 行为方式的通用知识

可选的调整项则是另一回事。它们是很可能同样适用于原版游戏的潜在优化。不过我没在原版上测过，而且它们在 Mono 上的收益可能不同。引擎层面的收益大概没法移植到原版游戏，因为那需要从源码构建 Unity。

## 参与贡献

尽管用 AI 糊代码来贡献吧。请参阅 [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)。

## 问题反馈

请[提交 issue](https://github.com/tigin-backwards/oni-moono/issues)，并附上你的日志和当时在玩的存档。

日志是以下位置中的 `Player.log`：
- Windows：`%USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\`
- Linux：`~/.config/unity3d/Klei/Oxygen Not Included/`
- macOS：`~/Library/Logs/Klei/Oxygen Not Included/`

存档是 `.sav` 文件，位于以殖民地命名的文件夹中，在以下位置：
- Windows：`Documents\Klei\OxygenNotIncluded\cloud_save_files\<你的 Steam ID>\`（未保存在 Steam 云的存档则在 `save_files\`）
- Linux：`~/.config/unity3d/Klei/Oxygen Not Included/cloud_save_files/<你的 Steam ID>/`（或`save_files/`）
- macOS：`~/Library/Application Support/unity.Klei.Oxygen Not Included/cloud_save_files/<你的 Steam ID>/`（或`save_files/`）

在 Linux 上以 Snap 方式安装 Steam 时，这两个文件夹都在 `~/snap/steam/common/` 下，而不是 `~` 下。使用 Flatpak 版 Steam 时，`~/.config/` 会变成 `~/.var/app/com.valvesoftware.Steam/config/`。

## 许可协议

保留所有权利。

基于 [BRUTAL](https://github.com/ahwootech/BRUTAL) 构建，Copyright (c) 2024 Ahwoo Limited。《缺氧》© Klei Entertainment。Moono 是非官方项目，与 Klei Entertainment、Unity Technologies 或 Mono 项目均无关联，也未获得它们的认可。

Moono 的编写没有使用 Unity 的源代码：没有使用任何 Unity C# 参考源码、反编译的 Unity 程序集或反汇编的引擎二进制文件。Unity 的 UI 包（uGUI、TextMeshPro、Timeline）以净室方式重新实现：从外部测量它们的行为，写成 [docs/cleanroom](docs/cleanroom) 中的规范，再根据这些规范实现。来自开源项目（Mono、Mesa、SGI 的 GLU）的代码按其许可证使用；见 [NOTICE.txt](NOTICE.txt) 和 [docs/LICENSING.md](docs/LICENSING.md)。

## 未签名的发布版本

发布版本没有签名，所以在 Windows 看来，每个新版本都是来自互联网的未知程序。解压或运行安装脚本时，可能会因为云端杀毒扫描而卡一会儿，或者显示“Windows 已保护你的电脑”（点击“更多信息”→“仍要运行”）。对于这种可疑（sus）软件来说，这很正常，也在意料之中。想跳过大部分麻烦，可以在解压前右键点击下载的 zip → 属性 →勾选“解除锁定”。
