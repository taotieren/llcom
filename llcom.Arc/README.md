# llcom.Arc

`llcom.Arc` 是基于 [AwAUI](https://github.com/AwAUI/AwAUI) 与 [AwA.Arc](https://github.com/AwAUI/AwA.Arc) 的 llcom 跨平台迁移骨架。

当前状态：

- 目标框架：`net11.0`
- 桌面入口：`AwAUI.Desktop.App` / `AwAppBuilder`
- UI 组件：`AwAUI.Arc`
- 串口抽象：`System.IO.Ports`
- 已验证：Linux x64 下 `dotnet restore`、Debug/Release `dotnet build` 与短时启动测试成功
- 设计目标：Windows / macOS / Linux 共用同一套 UI 与核心服务代码
- CI：`.github/workflows/build-arc.yml` 覆盖 `linux-x64` / `linux-arm64` / `osx-arm64` / `osx-x64` / `win-x64` / `win-arm64` 六套 RID 矩阵

## 运行前置条件（.NET 11 运行时）

Windows / Linux 的默认发布为 framework-dependent 单文件，macOS（`osx-*`）为 framework-dependent 非单文件（均不打包 .NET 运行时），因此运行前必须安装 .NET 11 运行时（`Microsoft.NETCore.App 11.0`，可使用 Microsoft 官方 apt/yum/brew 源或 `dotnet-install.sh` 安装 `dotnet-runtime-11.0`）；`scripts/publish-arc.sh` 也会同时校验候选 dotnet 具备 .NET 11 运行库与 SDK。若目标机器无法安装 .NET 11 运行时，可自行改用自包含发布（例如 `dotnet publish -r <RID> --self-contained true`），但当前 CI 与打包脚本默认不包含运行时。

- **macOS 15+（Sequoia / Tahoe / 27，Arm64 与 x64）**：按微软官方 [.NET 11 支持矩阵](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md)，.NET 11 仅支持 macOS 15 / 26 / 27，不支持 macOS 11–14。`scripts/package-arc-macos.sh` 已将 `Info.plist` 的 `LSMinimumSystemVersion` 设为 `15.0`；运行前需在 macOS 15+ 上安装 .NET 11 运行时（例如通过 Microsoft 官方 macOS Arm64/x64 安装包）。
- **macOS 非单文件发布与 USB 原生库**：`RID=osx-arm64|osx-x64` 时 `scripts/publish-arc.sh` 使用 `-p:PublishSingleFile=false` 且不再设置 `IncludeNativeLibrariesForSelfExtract`，使 `liblua54.dylib` 与 `libusb-1.0.dylib` 作为显式 Mach-O 文件随发布目录输出，避免单文件自解压到 `$HOME/.net`（位于 `.app` 签名封印之外，Hardened Runtime 的 library validation 会拒绝加载且无法公证）。LibUsbDotNet 3.0.102-alpha 的 macOS resolver 请求 `libusb-1.0.0.dylib`，而 NuGet 携带 `libusb-1.0.dylib`；macOS 打包脚本在 `llcom.app/Contents/MacOS` 中同时放置 `libusb-1.0.dylib` 与 `libusb-1.0.0.dylib`，使 `AppContext.BaseDirectory` / `NATIVE_DLL_SEARCH_DIRECTORIES` 能解析到该库；使用便携 zip 运行时需自行提供 `libusb-1.0.0.dylib` 或对应系统库。
- **Linux**：deb 包依赖 `dotnet-runtime-11.0` 与 `libusb-1.0-0`（Debian/Ubuntu），rpm 包依赖 `dotnet-runtime-11.0`、`libusb1` 与 `hicolor-icon-theme`（RPM 系）；CI 在 ubuntu-latest 的 `--check` 前也会安装 `libusb-1.0-0`。实际串口/USB 设备访问权限仍需按平台配置用户组（如 `dialout` / `uucp`）。
- **许可与第三方声明**：项目自身采用 Apache-2.0 与 MPL-2.0（见根目录 `LICENSE`），并依赖 LGPL-3.0-or-later 的 LibUsbDotNet 与 MIT 等组件；AppStream 元数据与 RPM `License:` 使用 `Apache-2.0 AND LGPL-3.0-or-later AND MPL-2.0 AND MIT`。`scripts/publish-arc.sh` 基于本机 NuGet 缓存的 `.nuspec`（覆盖直接 `PackageReference` 与 `obj/project.assets.json` 中的传递依赖）生成 `THIRD-PARTY-NOTICES.txt`，随 zip/tar.gz/deb/rpm/dmg/pkg 分发；部分 AwAUI 0.3.3 包的 `.nuspec` 未声明 `<license>`，清单中标注为 `Unspecified in .nuspec` 并给出项目 URL 供查阅。

## 构建

本机若系统 dotnet 缺少 .NET 11 运行库，可使用用户级运行库：

```bash
DOTNET_ROOT="$HOME/.dotnet" /usr/share/dotnet/dotnet restore
DOTNET_ROOT="$HOME/.dotnet" /usr/share/dotnet/dotnet build --no-restore
```

正常运行环境：

```bash
dotnet run --project llcom.Arc
```

软件渲染模式：

```bash
dotnet run --project llcom.Arc -- --software
```

无 GUI 自检（CI 使用）：

```bash
dotnet run --project llcom.Arc -- --check
```

发布（Linux/Windows 单文件，macOS 非单文件）：

```bash
scripts/publish-arc.sh
```

脚本会生成：

```text
dist/llcom/llcom
```

由于仓库根目录已有 `llcom/` 旧版源码目录，脚本不再创建根目录入口链接，直接运行 `dist/llcom/llcom`（Windows 下为 `dist/llcom/llcom.exe`）。

发布目录中只集成托管 DLL 与原生运行库，Lua 脚本、语言资源、LICENSE 与 `THIRD-PARTY-NOTICES.txt` 仍按现有发行规则外置在同一目录。Windows 与 macOS 的原生 libusb 由 NuGet `LibUsbDotNet` 的 `runtimes/win-*/native/libusb-1.0.dll` 与 `runtimes/osx-*/native/libusb-1.0.dylib` 按目标 RID 提供；osx 非单文件发布额外输出 `liblua54.dylib` 并校验两者均存在；旧版外置的两个 libusb DLL 从未被 llcom.Arc 加载，已从仓库与发布清单中移除。

## 打包

打包流程对齐旧版 llcom（`.github/workflows/build.yml`）的发布目录整理与压缩包结构：

- 发布后清理输出目录根层中的 `*.xml`、`*.pdb`、`*.config`（对应旧版 `Clean build output`），不会删除外置资源目录与必需文件。
- 外置资源保持与旧版发行规则一致：`core_script/`、`user_script_*/`、`Languages/`、`LICENSE`、`THIRD-PARTY-NOTICES.txt`、`反馈网址.txt` 及打包图标/元数据，脚本按 `REQUIRED_ASSETS` 清单逐项校验，缺任一文件即报错退出（不再包含旧版遗留的两个 libusb DLL）。`THIRD-PARTY-NOTICES.txt` 由脚本读取本机 NuGet 缓存 `.nuspec` 生成，包含组件名、版本、SPDX 许可、版权与项目 URL。
- 校验通过后生成 `temp/llcom_arc.zip` 便携包（对应旧版 `temp/llcom.zip`），压缩包根目录直接是 `llcom` 可执行文件与上述外置资源，不额外嵌套 `dist/llcom/` 目录；使用独立文件名避免与旧版 ZIP 冲突。
- 目标平台支持 `RID=linux-x64|linux-arm64|osx-arm64|osx-x64|win-x64|win-arm64`（未设置时按 `uname -s`/`uname -m` 自动探测，Linux 下 `aarch64|arm64` 推导 `linux-arm64`，Windows Git Bash/MSYS/Cygwin 默认 `win-x64`，`win-arm64` 需由 RID 环境变量显式指定以支持交叉发布）；压缩包名支持 `ZIP_NAME=...` 覆盖（仅允许不含路径分隔符的简单文件名，默认 `llcom_arc.zip`），例如：

```bash
RID=linux-arm64 ZIP_NAME=llcom_arc_linux_arm64.zip bash scripts/publish-arc.sh
```

- 六套 RID 产物名约定：`llcom_arc_linux_x64.*`、`llcom_arc_linux_arm64.*`、`llcom_arc_osx_arm64.*`、`llcom_arc_osx_x64.*`、`llcom_arc_win_x64.*`、`llcom_arc_win_arm64.*`。Windows 可在 Git Bash 中运行 `bash scripts/publish-arc.sh`；Git Bash 下 zip 与 `python3` 可能不可用（或为 WindowsApps 占位符），因此 Windows 分支改用 `powershell -NoProfile -Command "Compress-Archive ..."` 打包，Linux/macOS 保留 zip 优先。CI 由 `.github/workflows/build-arc.yml` 按 RID 执行。
- 归档视图按 RID 过滤无关平台元数据与原生库：Windows zip 不含 `llcom.desktop`、`llcom.metainfo.xml`、`icons/llcom.icns`、跨平台误带入的无扩展名可执行文件及 macOS `.dylib`；Linux zip/tar.gz/deb/rpm 不含 Windows `llcom.exe`、`icons/llcom.icns` 与 macOS `.dylib`；macOS zip/dmg/pkg 不含 `llcom.desktop`、`llcom.metainfo.xml`、`icons/llcom.ico` 与 `llcom.exe`，并保留 `liblua54.dylib`、`libusb-1.0.dylib`。`dist/llcom` 仍保留完整的发布校验布局。
- `scripts/publish-arc.sh` 会显式校验发布目录不含 `settings.json*`；CI 在 `--check` 前通过 `LLCOM_PROFILE_PATH` 指向临时用户数据目录，避免运行期配置混入 zip/tar.gz/deb/rpm/dmg/pkg。
- CI（`.github/workflows/build-arc.yml`）按 RID 矩阵执行发布、打包与 Artifacts 上传；打 tag 时汇总各 RID 的 `*.zip`、`*.tar.gz`、`*.deb`、`*.rpm`、`*.dmg`、`*.pkg`、`*.exe` 作为 GitHub Release 附件。构建 job 仅保留 `contents: read`，release job 单独授予 `contents: write`。
- 旧版的 `changelog.html` 与 `autoUpdate.xml` 仅供 Windows WPF 自动更新使用；Arc 不自动下载安装更新包，因此不生成也不附带这两个文件，CI 也不上传旧版服务专用的 COS。

自检会输出：

```text
平台与运行时
可用串口列表
Lua 运行时可用性
网络通道可用性
```

### 桌面图标与系统安装包


桌面入口、图标与 AppStream 元数据随发布目录与 zip 一起分发：`llcom.Arc/Assets/Packaging/llcom.desktop`、`llcom.Arc/Assets/Packaging/llcom.metainfo.xml` 与 `llcom.Arc/Assets/Packaging/icons/`（`llcom.ico`、`llcom.icns`、`llcom.png` 及 16/32/48/64/128 像素 PNG），发布目录映射为 `llcom.desktop`、`llcom.metainfo.xml` 与 `icons/...`，并由 `scripts/publish-arc.sh` 的 `REQUIRED_ASSETS` 校验。

- 版本号以 `llcom.Arc/llcom.Arc.csproj` 的 `<Version>` 为单一来源（脚本支持 `VERSION` 环境变量覆盖），不在打包脚本中硬编码；`llcom.metainfo.xml` 的 `<release version>`、deb/rpm 版本、macOS `CFBundleVersion` 与 Windows 安装器版本均同步自该值。CI 在 `on.push.tags` 中监听 `v*` 与数字版本 tag，并在 tag 触发时校验 `GITHUB_REF_NAME`（去掉可选 `v` 前缀）与 `<Version>` 完全一致；由于 GitHub Actions 对 tag push 不评估 `paths` 过滤，新 tag 必须指向包含 Arc 源码的提交。
- Linux：`scripts/package-arc-linux.sh` 接受 `RID=linux-x64|linux-arm64`（默认按 `uname -m` 推导），推导 `amd64`/`arm64` 用于 deb `Architecture` 与 rpm `BuildArch`，产出 `temp/llcom_arc_linux_x64.{tar.gz,deb,rpm}` 或 `temp/llcom_arc_linux_arm64.{tar.gz,deb,rpm}`（便携包）；打包时同步注入 `llcom.metainfo.xml` 的 `<release version>`。deb/rpm 安装到 `/usr/lib/llcom`，提供 `/usr/bin/llcom` wrapper，按 FHS 安装图标到 `usr/share/icons/hicolor` 与 desktop 到 `usr/share/applications/llcom.desktop`，运行时依赖 `dotnet-runtime-11.0` 与 `libusb-1.0-0`（deb）/ `libusb1`（rpm）；rpm 额外依赖 `hicolor-icon-theme`，且 `%files` 仅逐文件声明 `%{_datadir}/icons/hicolor/*/apps/llcom.png` 而不占用共享 `hicolor` 目录，deb 使用 `dpkg-deb --build --root-owner-group`、rpm 使用 `%defattr(-,root,root,-)` 保证包内属主为 `root:root`。
- macOS：`scripts/package-arc-macos.sh` 接受 `RID=osx-arm64|osx-x64`（默认按 `uname -m` 推导），产出 `temp/llcom_arc_osx_arm64.{dmg,pkg}` 或 `temp/llcom_arc_osx_x64.{dmg,pkg}`（含 `llcom.app`，`.pkg` 安装到 `/Applications`），要求先以 `RID=<rid> bash scripts/publish-arc.sh` 做 osx 非单文件发布，严格按目标 RID 从 NuGet `runtimes/<RID>/native/libusb-1.0.dylib` 取对应架构原生库，使用 `llcom.icns` 作为应用图标；`Info.plist` 中 `CFBundleShortVersionString` 为 3 段 `Major.Minor.Patch`（如 `1.1.4`），`CFBundleVersion` 保留完整构建版本（如 `1.1.4.2`），`LSMinimumSystemVersion` 为 `15.0`（.NET 11 最低支持 macOS 15）；CI 校验 `plutil -lint` 与 `libusb-1.0.0.dylib` 存在。
  - **bundle 布局（Apple TN2206 签名前置）**：`Contents/MacOS` 仅保留 `llcom`、`liblua54.dylib`、`libSystem.IO.Ports.Native.dylib`（.NET 11 串口原生库）、`libusb-1.0.dylib`、`libusb-1.0.0.dylib` 五个已签名代码/原生库文件；`core_script/`、`user_script_*/`、`Languages/`、`icons/`、`LICENSE`、`THIRD-PARTY-NOTICES.txt`、`反馈网址.txt` 与 `llcom.icns` 全部放在 `Contents/Resources`。运行时 `Global.AppPath` 仍为 `AppContext.BaseDirectory`（`Contents/MacOS`，保证 `ProfilePathResolver` 与单实例锁语义不变），新增的 `Global.ContentRoot` 在 `.app` bundle 内解析为 `Contents/Resources`，所有只读资源读取均走 `ContentRoot`，运行期写入仍只走 `Global.ProfilePath`。`--check` 会输出 `ContentRoot` 便于核对 bundle 布局。
  - **签名与公证前置条件**：默认不执行代码签名与公证；仅当显式设置 `LLCOM_CODESIGN_IDENTITY`（如 Developer ID Application 证书名）且本机存在 `codesign` 时，脚本才对 5 个 Mach-O 文件与 `llcom.app` 执行 `codesign --force --options runtime --timestamp --sign ...` 封印 `Contents/Resources`。正式对外分发仍需 Developer ID 签名、Hardened Runtime 与 `notarytool` 公证，本脚本不引入真实签名/公证流程，也不做假签名。
- Windows：`scripts/package-arc-windows.ps1` 接受 `Rid=win-x64|win-arm64`（默认 `win-x64`），基于 NSIS 3（`makensis`，缺失时自动 `choco install nsis -y`）产出 `temp/llcom_arc_win_x64.exe` / `temp/llcom_arc_win_arm64.exe`。安装器校验 `llcom.exe` 与 NuGet `runtimes/<RID>/native/libusb-1.0.dll` 的 PE 架构与目标 RID 一致，默认每用户安装到 `%LOCALAPPDATA%\Programs\llcom`，创建开始菜单与桌面快捷方式，在 HKCU「应用和功能」登记卸载入口，并把安装目录设为只读（拒绝 Users 组写入）以触发 `ProfilePath` 用户数据分流；卸载时仅清理安装目录与快捷方式，**不删除** `%LOCALAPPDATA%\llcom` 中的用户设置、日志与用户脚本。与便携 zip 的区别：zip 解压到可写目录时沿用便携语义（配置与日志写入运行目录），安装器则保证程序目录只读、用户数据集中到 `%LOCALAPPDATA%\llcom`。安装器未做代码签名。

CI（`.github/workflows/build-arc.yml`）在六套 RID 矩阵上执行上述打包步骤，打 tag 时随 `*.zip`、`*.tar.gz`、`*.deb`、`*.rpm`、`*.dmg`、`*.pkg`、`*.exe` 一并作为 GitHub Release 附件。

## MCP (HTTP)

右侧「小工具」→「MCP」独立工具页提供内置 MCP Server 与 MCP Client，均基于 HTTP 传输（Streamable HTTP / JSON-RPC 2.0）：

- **内置 MCP Server**：无默认端口；默认监听地址 `127.0.0.1`，在右侧『小工具』→『MCP』中启用并填写监听地址与端口（1-65535）后服务才会启动（端点格式 `http://127.0.0.1:<port>/mcp`）；勾选「启用 MCP HTTP 服务端」可启用/停用服务并修改监听地址与端口；提供 `list_serial_ports`、`get_serial_status`、`open_serial_port`、`close_serial_port`、`send_serial_data`、`read_recent_traffic`、`clear_traffic`、`get_lua_logs`、`list_scripts` 等真实串口与日志工具，供外部 MCP 客户端调用。
- **内置 MCP Client**：在同一「MCP」工具页填写外部 HTTP MCP 端点 URL，点击「连接并列出工具」获取工具列表，再填写工具名与 JSON 参数后点击「调用工具」执行调用并查看返回结果。

安全提示：默认仅本机监听（`127.0.0.1`）；若改为 `0.0.0.0` 等对外监听地址，将暴露串口读写与控制能力，请仅在可信网络中使用。

### Linux/macOS PTY 桥接（替代旧版串口监听）

旧版 Windows/x86 的 `serial_monitor.dll` 注入方案（`MonitorComm` / `UnMonitorComm`）在 Linux 不可用，Windows 仍显示旧版监听能力状态。Linux/macOS 下「串口监听」页提供真实的 PTY 桥接：

- 由 llcom.Arc 创建 Unix PTY 对（需要 `/dev/ptmx` 与 `/dev/pts` / devpts），把 slave 路径（如 `/dev/pts/N`，macOS 为 `/dev/ttysNNN`）提供给目标程序作为串口使用。
- llcom.Arc 在真实串口与 PTY 之间双向转发字节，并把收发数据展示在数据页；串口参数沿用主设置中的波特率、校验位、数据位与停止位。
- 桥接无需 root，但目标进程需改用桥接 slave 路径，且用户需具备真实串口的访问权限（Arch 为 `uucp` 组，Debian/Ubuntu 为 `dialout` 组，或由 logind 的 `uaccess` 规则授权）。
- 桥接期间真实串口由桥接独占，需先关闭主串口页连接；退出 llcom.Arc 时会自动停止桥接并释放 PTY master fd 与真实串口。

## 迁移阶段

1. 已完成：AwAUI/AwA.Arc 桌面骨架、Arc 控件注册、主页面、平台信息、串口抽象。
2. 已迁移：Models、LuaEnv、Tools、默认脚本/语言资源。
3. 已实现：Home / Serial / Send / Data / Logs / Network / MQTT / Lua / Settings 页面骨架。
4. 已实现：TCP Client / TCP Server / UDP 基础网络通道。
5. 已实现：MQTT 连接、订阅、发布、WebSocket/TLS 基础支持。
6. 已加入 USB/LibUsb 服务与页面。
7. 已加入日志搜索/过滤。
8. 已加入 xUnit 自动化测试。
9. 核心层已按当前主项目 `llcom/Model`、`llcom/Tools`、`llcom/LuaEnv` 重新实现。
10. 已接入当前主项目的快速发送、数据展示和曲线事件。
11. 已加入 MQTT 客户端证书与 USB IN/OUT 端点选择。
12. 已加入 TCP/UDP 回环集成测试与 Lua send-convert 脚本测试。
13. 已加入页面构造烟雾测试。
14. 语言资源已统一为 JSON。
15. 已接入发送与接收 Lua 转换脚本。
16. 已修复应用入口，GUI 可正常启动。
17. 已支持单文件发布与外置资源校验（不再创建根目录入口链接）。
18. 单文件发布只集成 DLL，Lua/语言/License 等资源保持外置。
19. UI 已改为侧边导航 + 分区卡片 + 状态徽章 + Arc 按钮布局。
20. 已接入 ArcIcons 内置 SVG 图标。
21. 已接入现有语言 JSON 的界面语言切换。
22. UI 已改为老 UI 的“中央收发常驻 + 右侧工具面板 + 底部状态栏”工作区模式。
23. 新 UI 已迁移旧 UI 的快捷发送就地维护、显示模式、Ctrl+Enter、工具宽度记忆和日志保存。
24. 已按旧 UI 截图补齐完整设置、Lua 编辑器、快捷导入导出与工具页。
25. 已对齐连续模式跳过接收脚本、首次启动快捷发送示例与 settings.json 备份/损坏恢复提示。
26. 已修复左侧工作区交互：终端可打印字符发送、Ctrl+Enter 重复发送、RTS/DTR 静默失败反馈、状态栏计数与语言同步、锁定态曲线点刷新。
27. 已修复 Arc 主题下基础控件样式缺失（复选框不可见不可点），并把开关文字标签并入复选框点击区。
28. 布局按旧 UI 11:7 比例（左工作区 : 右工具区）用弹性布局实现，去掉拖动分隔条与宽度调节；右侧一级 5 项（快捷发送 / 运行脚本 / 在线脚本 / 小工具 / 关于），「小工具」内二级 10 项单选切换、多行换行显示，一次只显示当前选中工具（弹性填满右侧面板、独立纵向滚动，无横向滚动条）。
29. 下一步：补更多协议场景。

## 注意事项

- AwA.Arc 0.3.2 的控件 API 与 README 中的示例不完全一致；当前代码按 NuGet 0.3.2 实际 API 编写。
- USB 和串口能力通过可选服务提供，平台差异留在服务层。

### 安装目录与用户数据目录

- 将 `llcom_arc*.zip` 便携包解压到可写目录运行时，保持旧版行为：配置、日志与用户脚本都放在运行目录。
- 安装到 `Program Files`、`/usr`、`/Applications` 等只读目录，或使用 Windows NSIS 安装器（默认 `%LOCALAPPDATA%\Programs\llcom` 且安装后设为只读）时，程序资源（Lua 默认脚本、语言资源、`LICENSE`、原生 `libusb` 库）仍从安装目录只读读取；macOS `.app` 的只读资源根为 `Contents/Resources`（`Global.ContentRoot`），代码根仍为 `Contents/MacOS`（`Global.AppPath`），其余平台两者一致。首次启动会自动把默认脚本复制到用户可写目录，此后 `settings.json`、日志、用户脚本与单实例 `lock` 均写入用户可写目录，不依赖安装目录的写权限。
- 用户数据目录按平台区分：
  - Windows：`%LOCALAPPDATA%\llcom`
  - Linux：`$XDG_CONFIG_HOME/llcom`（未设置时为 `~/.config/llcom`）
  - macOS：`~/Library/Application Support/llcom`
- 可通过环境变量 `LLCOM_PROFILE_PATH` 显式指定用户数据目录，适用于便携部署或多实例隔离场景；该设置优先于自动探测结果。绝对路径覆盖保持原样；**相对路径以用户主目录为基准**（例如 `llcom-profile` 指向 `~/llcom-profile`），不再受启动时的当前工作目录影响（macOS Finder 与 Linux 桌面启动器的 CWD 常为 `/` 或安装目录）；相对路径若通过 `..` 越出主目录会直接报错，此时请改用绝对路径。
- **不要用 root 运行绕过串口/USB 权限**（如 `sudo llcom`）：Unix 下当有效用户为 root（`geteuid()==0`）或 `AppPath` 位于系统安装前缀（`/usr/`、`/opt/`、`/Applications/`），且未显式设置 `LLCOM_PROFILE_PATH` 时，程序会强制回退到用户数据目录（root 下通常为 `/root/.config/llcom`），不会把 `lock`、`settings.json`、日志与用户脚本写进系统安装目录，避免与普通用户数据分裂或破坏包内容/签名。Linux 串口/USB 权限应通过用户组（如 `dialout` / `uucp`）或 udev 规则配置，PTY 桥接同样无需 root。
- 为避免在已签名 `.app` bundle 或系统安装目录中短暂创建/删除探测文件，位于 `/usr/`、`/opt/`、`/Applications/` 的路径不执行可写性写探针，直接按只读安装目录处理；如需自定义配置位置，请显式设置 `LLCOM_PROFILE_PATH` 指向可写目录。
