<!-- translated from README.md blob e81c20ad55b2d98cb6b642e410de9471faa0131f -->
# Moono

[English](README.md) | [简体中文](README.zh-CN.md) | [한국어](README.ko.md) | [Русский](README.ru.md) | [Deutsch](README.de.md) | [Português (Brasil)](README.pt-BR.md) | [日本語](README.ja.md) | [Français](README.fr.md) | [Español](README.es.md) | Tiếng Việt

Bản thay thế không chính thức cho tầng Unity của *Oxygen Not Included* — siêu nhanh, hơi "tà đạo" một chút, được Claude "nặn" tỉ mỉ từng dòng. Với các colony late-game nặng máy, FPS có thể tăng tới **gấp 13×** bản gốc ([Hiệu năng](#hiệu-năng)).

<p align="center"><img src="docs/images/moo-comet.webp" alt="Một chú bò bay rơi xuống như sao chổi" height="240"></p>

Mình làm dự án này chủ yếu cho vui, để thử xem *Oxygen Not Included* có thể chạy mượt tới mức nào khi đưa lên .NET runtime hiện đại (CoreCLR).

Moono chạy thẳng các file DLL gốc của Klei, chỉ can thiệp patch lúc nạp vào bộ nhớ ở những điểm mà Mono và .NET [khác nhau](docs/ARCHITECTURE.md). Toàn bộ những gì các DLL này gọi từ Unity đều được viết lại trong dự án này.

Ngoài hiệu năng, Moono còn bổ sung những tính năng nền tảng mà bản gốc không có: một sandbox bảo mật tùy chọn để giới hạn những file, chương trình và trang web mà mod có thể truy cập, một launcher riêng và trình quản lý mod tích hợp.

## Cài đặt

Bạn cần có sẵn game bản quyền trên Steam, chạy trên Windows, Linux hoặc macOS trên máy Mac chip Apple Silicon (macOS 15 trở lên; không hỗ trợ Mac chip Intel). Chỉ bản Steam được hỗ trợ trực tiếp. Bản từ nơi khác, như Epic Games Store hay WeGame (Trung Quốc), có thể chạy được nếu bạn khởi động Moono với `--game "<thư mục game>"` ([chi tiết](docs/INSTALL-MODES.md#direct-launch---game)), nhưng chưa được kiểm thử.

Vì Moono thay thế hẳn engine chứ không phải mod game, nên không thể cài kiểu mod Harmony thông thường. Thay vào đó, mục Workshop hoặc script cài đặt sẽ gắn Moono vào Steam Launch Options, còn bạn vẫn bấm Play trên Steam như mọi khi.

### Cài qua Steam Workshop (Cách A)

Subscribe [Moono trên Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3837112063) rồi mở game từ Steam. Khi Moono hiện bảng hỏi, bấm **Install & copy launch option**, dán dòng lệnh vừa copy vào ô **Launch Options** của *Oxygen Not Included* trong Steam, sau đó thoát game và bấm Play lại. Từ đó trở đi Moono sẽ tự cập nhật theo Workshop.

### Cài từ GitHub Releases (Cách B)

1. Tải bản mới nhất tại [trang Releases](https://github.com/tigin-backwards/oni-moono/releases/latest): chọn `oni-moono-…-windows-x64.zip`, `oni-moono-…-linux-x64.zip` hoặc `oni-moono-…-osx-arm64.zip` rồi giải nén ra đâu cũng được.
   Hoặc clone repo này về rồi chạy `build.cmd` (Windows) hoặc `./build.sh` (Linux, macOS): script sẽ build player rồi chạy luôn phần cài đặt. Các bản release mới đang dành cho bản cập nhật U60; nếu bạn chơi bản U59 thì dùng bản [2026.11.19.03](https://github.com/tigin-backwards/oni-moono/releases/tag/v2026.11.19.03).
2. Chạy script cài đặt nằm trong thư mục `oni-moono` vừa giải nén:
   - **Windows:** nhấp đúp `setup.cmd` (nó sẽ gọi `setup.ps1` và giữ cửa sổ mở để bạn xem kết quả)
   - **Linux:** chạy `./setup.sh`
   - **macOS:** mở Terminal và chạy `bash setup.sh`

   Script sẽ tự dò thư mục *Oxygen Not Included* từ Steam, in ra dòng lệnh cần điền vào Launch Options và tự copy sẵn vào clipboard nếu hỗ trợ.
3. Trên Steam, chuột phải vào *Oxygen Not Included* → Properties → Launch Options, rồi dán dòng lệnh đó vào. Xong xuôi thì cứ bấm Play trên Steam như bình thường.

   ![Ô Launch Options trong Properties của Steam](docs/images/steam-launch-options.png)

   - **Cập nhật:** tải bản mới về rồi chạy lại script cài đặt; Launch Options và các tweak bạn đã chọn vẫn giữ nguyên.
   - **Quay về bản gốc:** xóa trắng ô Launch Options trong Steam là xong.

**Hoặc bỏ qua bước cài đặt (Windows và Linux).** Chạy Moono thẳng từ thư mục `oni-moono` đã giải nén:
- **Windows:** nhấp đúp `player\OniMoono.exe`
- **Linux:** nhấp đúp `oni-moono.desktop`

Moono sẽ tự tìm game qua Steam, và tự mở Steam nếu Steam chưa chạy. Bạn có thể tạo shortcut cho nó. Thứ duy nhất bạn mất là Steam overlay (Shift+Tab), vì Steam chỉ gắn overlay vào game do chính Steam khởi chạy. Muốn cập nhật thì bấm **Update** ở thông báo cập nhật trong menu chính của game, hoặc giải nén bản mới đè vào chỗ thư mục cũ; nút Play trên Steam vẫn mở game gốc như cũ.

Dù chọn cách nào, muốn bật/tắt các tối ưu thêm thì vào mục **Moono Tweaks** ngay trong game, ở menu chính (bên dưới Mods).

Trên Linux, nếu bạn cài Steam qua Flatpak hoặc Snap thì game chạy trong sandbox nên không đọc được phần lớn thư mục home. Script cài đặt sẽ tự phát hiện và chép player vào đúng chỗ mà sandbox của Steam nhìn thấy (Snap đã test kỹ, Flatpak thì chưa).

Trên Mac, script cài đặt còn gỡ cờ cách ly (quarantine) của file tải về khỏi thư mục đã giải nén, để macOS cho phép chạy player ([chi tiết](docs/INSTALL-MODES.md#macos)).

Máy bạn cần có driver hỗ trợ Vulkan 1.3, hoặc OpenGL 4.5 để chạy dự phòng (trên Mac, Moono dùng Metal). Tài khoản Steam, DLC, file save, cài đặt và mod của bạn vẫn dùng bình thường.

### Linux: cài thủ công cho Steam bản Flatpak hoặc Snap

`setup.sh` vốn đã cài player vào bên trong sandbox của Steam bản Flatpak hoặc Snap. Chỉ cần làm theo các bước dưới đây nếu bạn không muốn chạy script bên ngoài sandbox. Phần dưới đây chỉ hướng dẫn cài bản dựng sẵn; nếu muốn tự build từ source, xem thêm trong các script `build` hoặc [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

<details>
<summary>Xem các bước</summary>

Các đường dẫn ví dụ bên dưới khớp với cách `setup.sh` làm (giả sử bạn giải nén vào `~/Downloads/oni-moono/`). Bạn có thể để chỗ khác, miễn sửa đường dẫn tương ứng ở các lệnh và Launch Options.

1. **Tìm thư mục game.** Thư mục này phải có sẵn file `OxygenNotIncluded` và `OxygenNotIncluded_Data/Managed`. Một số đường dẫn Steam phổ biến:

   - Steam thường: `~/.steam/steam/steamapps/common/OxygenNotIncluded` hoặc `~/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Snap Steam: `~/snap/steam/common/.local/share/Steam/steamapps/common/OxygenNotIncluded`
   - Flatpak Steam: `~/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/common/OxygenNotIncluded`

   Nếu bạn cài game ở ổ/thư viện Steam khác thì trỏ vào `steamapps/common/OxygenNotIncluded` của thư viện đó. Lưu ý phải là bản Linux gốc (`OxygenNotIncluded`), bản Windows chạy qua Proton sẽ không chạy được.

2. **Chép thư mục `player` vào chỗ Steam đọc được.** Trong file nén tải về, thư mục `player` chứa file thực thi `OniMoono` và các file đi kèm.

   (Các lệnh `rm -rf` bên dưới dùng để xóa bản `player` cũ nếu bạn đang cập nhật — nhớ kiểm tra kỹ đường dẫn trước khi bấm Enter, hoặc thao tác bằng trình quản lý file cho chắc.)

   Với Steam thường, bạn để nguyên `player` ở chỗ vừa giải nén cũng được, hoặc chép gọn sang `~/.local/bin/oni-moono`:

   ```bash
   # Steam thường
   mkdir -p "$HOME/.local/bin/oni-moono"
   rm -rf "$HOME/.local/bin/oni-moono/player"
   cp -rp "$HOME/Downloads/oni-moono/player" "$HOME/.local/bin/oni-moono/player"
   ```

   Với Snap hoặc Flatpak Steam, phải chép vào bên trong vùng sandbox thì Steam mới thấy:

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

3. **Cấp quyền thực thi.** Đảm bảo file `OniMoono` có quyền chạy (`+x`):

   ```bash
   chmod +x "$HOME/.local/bin/oni-moono/player/OniMoono"
   ```

   (Với Snap/Flatpak thì thay bằng đường dẫn tương ứng ở bước 2; kiểm tra lại bằng `ls -l`.)

4. **Điền Launch Options trong Steam.** Chuột phải *Oxygen Not Included* → Properties → Launch Options, dán một dòng sau (nhớ đổi `/home/your-username` thành đường dẫn home thật của bạn):

   ```text
   "/home/your-username/.local/bin/oni-moono/player/OniMoono" -- %command%
   ```

   Với Snap:

   ```text
   "/home/your-username/snap/steam/common/oni-moono/player/OniMoono" -- %command%
   ```

   Với Flatpak:

   ```text
   "/home/your-username/.var/app/com.valvesoftware.Steam/data/oni-moono/player/OniMoono" -- %command%
   ```

   Không viết tắt `~` hay `$HOME` trong ô Launch Options, và giữ nguyên dấu ngoặc kép quanh đường dẫn (nhất là khi đường dẫn có dấu cách).

Bấm Play trên Steam. Nếu game không lên, kiểm tra lại xem đường dẫn trong Launch Options có đúng chỗ đặt `player` không, file `OniMoono` đã có quyền chạy chưa, và thư mục game có đúng là bản Linux không. Nếu vẫn tịt, hãy mở Steam từ terminal rồi bấm Play để xem log báo lỗi gì.

Khi có bản mới, bấm **Update** ở thông báo cập nhật trong menu chính của game, hoặc tải về và chép đè lại thư mục `player` là xong. Muốn gỡ bỏ thì xóa thư mục `player` và xóa sạch Launch Options trong Steam.

</details>

## Hiệu năng

Ngay cả khi chưa bật tinh chỉnh nào, Moono đã chạy cùng một đoạn code game nhanh hơn bản gốc **3–4.5×**, và lên tới **13×** khi bật đầy đủ các tweak. Tốc độ này đến từ 3 yếu tố chính:

- **Engine thiết kế riêng cho thói quen của ONI:** Mỗi frame, game gọi hơn một triệu hàm nhỏ tới engine (hỏi tọa độ vật thể, lấy component, kiểm tra đối tượng còn tồn tại không...). Moono xử lý các lệnh này nhanh gấp ~15× Unity.
- **CoreCLR thay cho Mono runtime ì ạch của Unity:** Quản lý bộ nhớ và các thư viện nền chỉ tốn khoảng 1/5 thời gian so với trước.
- **Hơn 50 tinh chỉnh (tweaks):** Viết lại những đoạn code chậm chạp trong game. Đa số cho kết quả y hệt bản gốc, một số ít có sai khác nhỏ nhưng không ảnh hưởng trải nghiệm.

Thử nghiệm đối chứng trực tiếp trên cùng một máy Windows, với một colony *Spaced Out* late-game bật đủ mọi DLC (hơn 17.000 cycle) và bật toàn bộ Moono tweaks:

|                                           | Bản gốc                       | Moono           |                 |
|-------------------------------------------|-------------------------------|-----------------|-----------------|
| FPS ở tốc độ&nbsp;X3                      | ~11&nbsp;fps                  | ~144&nbsp;fps   | nhanh hơn ~13×  |
| Load file save                            | 2&nbsp;phút&nbsp;22&nbsp;giây | ~25&nbsp;giây   | nhanh hơn ~5.5× |
| Khựng máy lúc autosave                    | ~26&nbsp;giây                 | ~2.2&nbsp;giây  | ngắn hơn ~12×   |
| Mở game tới menu chính (đủ DLC, từ lần 2) | ~17.4&nbsp;giây               | ~10.3&nbsp;giây | nhanh hơn ~1.7× |

Tăng được bao nhiêu còn tùy cấu hình máy. Moono triệt tiêu overhead của runtime, nên CPU càng khỏe thì mức nhảy vọt càng đã. Trên máy yếu hơn, bạn sẽ chạm nút thắt cổ chai ở chỗ khác sớm hơn: thiếu RAM, hoặc chính phần mô phỏng C++ của game — phần này Moono không tăng tốc được (nhất là trên các map custom siêu lớn).

Tình trạng khựng hình do garbage collection (dọn rác bộ nhớ) gần như biến mất: việc dọn rác giờ chạy ngầm, chia đều lên tất cả các nhân CPU, thời gian tạm dừng chỉ còn khoảng 1/4.

Colony late-game ở tốc độ 3: bản gốc chỉ được khoảng ~11 fps, Moono lên được ~136 fps.

https://github.com/user-attachments/assets/5775cbda-42b6-49cb-b178-669fdbeb9f0a

Mở game tới menu chính (đủ DLC, lần 2): bản gốc mất 17.5 giây, Moono mất 9.8 giây.

https://github.com/user-attachments/assets/e5293dda-2aa1-4dd9-9ef8-eeaa8808e7dd

Autosave trên colony late-game: bản gốc đứng hình ~25 giây, Moono chỉ mất ~2.1 giây.

https://github.com/user-attachments/assets/99767c1f-8600-467c-94c3-f92398aa833d

Kéo map khi bật so đồ nhiệt độ (temperature overlay) trên colony late-game: bản gốc ~7 fps, Moono ~57 fps.

https://github.com/user-attachments/assets/02076cf7-15ec-406a-889d-254ceb7a3e61

Colony mid-game ở tốc độ 3: bản gốc ~28 fps, Moono ~126 fps.

https://github.com/user-attachments/assets/f73ebf1a-8440-4579-ab2a-0b2eaa2a6853

Muốn xem số liệu chi tiết hơn, đọc thêm tại [docs/PERFORMANCE.md](docs/PERFORMANCE.md).

### Tweaks

Moono còn tối ưu thêm nhiều đoạn code của chính game. Phần lớn không đụng chạm gameplay nên được bật sẵn; có 5 tweak có thay đổi cơ chế game nên mặc định tắt. Bạn có thể bật/tắt tùy ý trong mục **Moono Tweaks** ở menu chính. Danh sách chi tiết xem tại [docs/TWEAKS.md](docs/TWEAKS.md).

![Menu chính với nút Moono Tweaks bên dưới Mods](docs/images/main-menu.webp)

<p align="center"><img src="docs/images/moono-tweaks.webp" alt="Màn hình Moono Tweaks với danh sách các tinh chỉnh" /></p>

## Launcher

Moono có một launcher tùy chọn, là cửa sổ mở ra trước khi vào game. Trong đó bạn có thể:

- vào game, chơi tiếp colony gần nhất hoặc load một save khác
- bật/tắt mod, đổi cài đặt của mod và xem mod nào có bản cập nhật
- chọn lúc cập nhật mod: trong game như bình thường, trước khi vào game, hoặc tự cập nhật bằng tay
- thêm mod từ Workshop hoặc GitHub, và đưa mod về phiên bản cũ mà launcher đã giữ lại
- đọc phân tích bảo mật của [onimaxxing](https://onimaxxing.com) cho mod trên Workshop
- đổi cài đặt đồ họa và các tweak

Mặc định launcher tắt. Để bật, mở **Moono Tweaks** ở menu chính rồi bật **Dùng trình khởi chạy Moono** trong mục Hệ thống. Xem thêm tại [docs/LAUNCHER.md](docs/LAUNCHER.md).

![Trang Play của launcher: colony gần nhất với các nút Play, Continue và Load, hai bản cập nhật mod và một trang web bị chặn](docs/images/launcher-play.webp)

![Trang Mods của launcher: danh sách mod kèm bản cập nhật, chi tiết và phân tích bảo mật của mod đang chọn](docs/images/launcher-mods.webp)

![Trang Simulation của launcher: các tweak kèm công tắc, tác dụng và mức cải thiện](docs/images/launcher-tweaks.webp)

## Sandbox bảo mật

Mod trong Oxygen Not Included vốn dĩ không an toàn, vì mod làm được mọi thứ trên máy bạn mà game làm được. Nghĩa là một mod độc hại có thể tải code từ máy chủ từ xa về chạy và làm đủ trò xấu, như đánh cắp token đăng nhập để mạo danh bạn hay mã hóa file cá nhân của bạn (ransomware). Mod có lỗ hổng bảo mật cũng có thể khiến máy bạn bị người lạ trên mạng xâm nhập.

Sandbox bảo mật tùy chọn không cho game khởi chạy chương trình khác hay truy cập file ngoài các thư mục của game, đồng thời hạn chế truy cập internet. Mức sandbox quyết định game truy cập được trang web nào:

- **Relaxed**: mọi trang web
- **Standard**: các trang của game, các trang mod hay dùng và những trang bạn cho phép
- **Strict**: các trang của game và những trang bạn cho phép

Trang Sandbox của launcher liệt kê những gì đã bị chặn trong tuần qua theo từng mod, kèm nút để cho phép.

![Trang Sandbox của launcher: bốn mức, những gì vừa bị chặn, các URL và thư mục được phép](docs/images/launcher-sandbox.webp)

## Tương thích file Save

Save cũ từ bản gốc load vào chạy bình thường, và save tạo từ Moono vẫn mang ngược về bản gốc mở lại được (kể cả khi bật tweak `fast-save-compression`).

File save có thể nặng hơn khoảng 14% vì `fast-save-compression` ưu tiên nén nhanh thay vì nén chặt, đổi lại tiết kiệm được cả vài giây mỗi lần save.

## Tương thích Mod

Đa số mod đều chạy ổn vì code game và Harmony vẫn được nạp nguyên bản. Xem danh sách các mod đã test tại [docs/MOD_COMPATIBILITY.md](docs/MOD_COMPATIBILITY.md). Nếu gặp mod bị lỗi, hãy [tạo issue](#báo-lỗi) và đính kèm file log.

## Klei có tự làm được thế này không?

Chắc là được. Thời đại AI agent bây giờ, bản prototype đầu tiên mình dựng chỉ mất khoảng 5 ngày, nên nó không còn là chuyện bất khả thi như ngày xưa nữa.

Tuy vậy, một phần mức tăng hiệu năng đến từ bản thân CoreCLR — thứ mà sớm muộn Unity 7 cũng sẽ mang lại cho bản gốc khi chuyển sang CoreCLR (dù vẫn đang ở trạng thái Soon™ nhiều năm nay).

Hơn nữa, dự án này chỉ dựng lại vừa đủ những gì game cần để chạy. Nếu bỏ Unity, Klei sẽ mất toàn bộ hệ sinh thái phục vụ phát triển game:
- Unity Editor
- Bộ công cụ viết/build shader của Unity
- Pipeline đóng gói asset bundle
- Các công cụ profile và debug
- Toàn bộ kinh nghiệm tích lũy nhiều năm của team về cách Unity vận hành

Còn các tweak tối ưu thì khác: về lý thuyết hoàn toàn có thể áp dụng cho bản gốc, dù mình chưa đo thử trên Mono nên chưa rõ mức cải thiện sẽ ra sao. Riêng phần tăng tốc từ phía engine thì chịu, vì muốn làm trên bản gốc phải build lại Unity từ mã nguồn.

## Đóng góp

Cứ thoải mái "slop" (gửi PR/đóng góp). Xem hướng dẫn cho dev tại [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

## Báo lỗi

Nếu gặp lỗi, hãy [tạo issue](https://github.com/tigin-backwards/oni-moono/issues) kèm theo file log và file save lúc bị lỗi.

File log là `Player.log` nằm ở:
- **Windows:** `%USERPROFILE%\AppData\LocalLow\Klei\Oxygen Not Included\`
- **Linux:** `~/.config/unity3d/Klei/Oxygen Not Included/`
- **macOS:** `~/Library/Logs/Klei/Oxygen Not Included/`

File save (`.sav`) nằm trong thư mục mang tên colony tại:
- **Windows:** `Documents\Klei\OxygenNotIncluded\cloud_save_files\<Steam ID của bạn>\` (hoặc `save_files\` nếu tắt Steam Cloud)
- **Linux:** `~/.config/unity3d/Klei/Oxygen Not Included/cloud_save_files/<Steam ID của bạn>/` (hoặc `save_files/`)
- **macOS:** `~/Library/Application Support/unity.Klei.Oxygen Not Included/cloud_save_files/<Steam ID của bạn>/` (hoặc `save_files/`)

Nếu dùng Steam bản Snap trên Linux, cả hai đường dẫn trên nằm dưới `~/snap/steam/common/` thay vì `~`. Còn với Flatpak Steam, `~/.config/` đổi thành `~/.var/app/com.valvesoftware.Steam/config/`.

## Giấy phép

All rights reserved.

Xây dựng trên nền [BRUTAL](https://github.com/ahwootech/BRUTAL), Copyright (c) 2024 Ahwoo Limited.
*Oxygen Not Included* thuộc bản quyền © Klei Entertainment. Moono là dự án không chính thức, không liên kết và không được bảo trợ bởi Klei Entertainment, Unity Technologies hay dự án Mono.

Moono được viết hoàn toàn không đụng tới mã nguồn của Unity: không dùng Unity C# reference source, không dịch ngược (decompile) DLL của Unity hay disassemble engine binary. Các gói UI của Unity (uGUI, TextMeshPro, Timeline) đều được cài đặt lại theo hướng clean-room: quan sát hành vi từ bên ngoài, viết đặc tả tại [docs/cleanroom](docs/cleanroom), rồi tự code lại từ đặc tả đó. Một số đoạn mã nguồn mở khác (Mono, Mesa, SGI's GLU) được dùng theo giấy phép riêng; chi tiết xem trong [NOTICE.txt](NOTICE.txt) và [docs/LICENSING.md](docs/LICENSING.md).

## Lưu ý về bản phát hành chưa ký số

Các bản release hiện chưa được ký số (code signing), nên Windows sẽ coi đây là phần mềm lạ tải từ internet. Lúc giải nén hoặc chạy setup, máy có thể khựng lại chút để quét antivirus đám mây, hoặc hiện bảng xanh *"Windows protected your PC"* (bấm **More info** → **Run anyway**). Chuyện này hoàn toàn bình thường với phần mềm "tà đạo" kiểu này. Để đỡ bị hỏi nhiều, bạn có thể chuột phải vào file `.zip` vừa tải → **Properties** → tích **Unblock** trước khi giải nén.
