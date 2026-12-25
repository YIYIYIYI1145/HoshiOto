# Sunshine 一键部署 / 配置：方案与可行性记录

> 更新：**星音·逸 v0.1.0 公开发布版** 合并「显示与声音」页、新增 4 个音画效果与 2 个视觉主题、窗口固定 1600×1000，并完成字体/WOFF2 体积优化。内部迭代版本 v0.1.1–v0.1.6 的历史记录保留在下方。

## v0.1.0 启动修复（2026-12-25）

- **复现**：卸载/关闭后，用注册表自启动的 `--minimized` 参数启动 v0.1.0，等待约 1 秒即出现「界面初始化失败：已中止操作 (0x80004004 (E_ABORT))」。本机 `%LOCALAPPDATA%\HoshiOto\hoshioto.log` 中 12-24 05:59、08:46、21:21 及 12-25 11:44 均有同一调用栈：`CoreWebView2Environment.CreateCoreWebView2ControllerAsync(IntPtr ParentWindow)` → `WebView2.InitCoreWebView2Async` → `MainForm.InitWebViewAsync`。手动启动（无 `--minimized`）则成功。
- **根因**：`MainForm` 构造函数的 `Shown` 事件里，当 `_startMinimized` 时立刻 `HideToTray(false)`；`OnLoad` 才刚启动异步 `InitWebViewAsync()`，`Hide()` 导致父窗口在 WebView2 创建控制器期间被隐藏，触发 `E_ABORT`。初始化失败后没有重试或退出，失败实例仍隐藏在托盘并占用单实例 mutex，之后手动启动只是 SignalExisting→ShowFromTray，UI 仍是空的，必须退出重开。
- **修复**：删除 `Shown` 中的立即隐藏；把 `HideToTray(false)` 移到首次 `NavigationCompleted` 成功分支（先 `_webReady=true`、更新缩放、发送状态）。失败时显示窗口与错误框，关闭错误框后设置 `_reallyExit=true; Close()` 释放失败实例。`ShowFromTray` 清 `_startMinimized` 防止与延迟隐藏冲突。保留 `--minimized` 的静默自启动语义。
- **验证**：Debug build 以 `--minimized` 启动后约 8 秒主窗口句柄为 0（已收起到托盘），日志无 ERROR，经 CDP 读得 `readyState=complete`、版本 v0.1.0、当前页 `page-overview`；再运行一次无参数实例，原进程主窗口句柄恢复非 0，说明第二次点击可唤出已启动界面。未改变默认配置与系统自启动注册。

## v0.1.6 更新与实测

- **显示与声音合并页**：原 `#page-audio` 移除，侧栏只保留「显示与声音」（页面 id `page-screen`），音频设置卡片并排到右侧，底部保留锁屏与分辨率切换。`PAGE_META` 移除 `audio`；`goPage('audio')` 兼容跳转到合并页。新增 `AV_PRESETS`（桌面 / 静音串流 / 沉浸游戏 / 客厅共享）。实测点击「桌面模式」后 `config.json` 写入 `autoScreenOff=false, audioMode=both`；点「沉浸游戏」恢复用户原先的 `true, stream`。
- **固定窗口**：`SetupInitialBounds` 固定 1600×1000 并居中，`MinimumSize=MaximumSize=1600×1000`；去除 `WS_THICKFRAME` 附加样式、禁用最大化按钮与 JS 边缘缩放、`ToggleMaximize`/`BeginNativeResize` 置空。实测 WebView `innerWidth=1600`、`innerHeight=1000`，导航 5 项，窗口无最大化按钮；用户所在 125% 缩放下物理窗口约 1600×1000（DPI 虚拟化读数 1280×800）。
- **新增视觉主题**：奶油粉 / 简约白 / 简约黑 / **暖阳** / **森绿**（5 选 1，`uiTheme` 接受 `warm` 与 `forest`）。暖阳基于白色主题加 `hue-rotate(-155deg)` 暖化；森绿基于粉色主题加 `hue-rotate(125deg)`。实测切换后 body class 分别为 `theme-white theme-warm` / `theme-forest`、滤镜生效并写入配置，最后切回粉色。
- **体积优化**：用 fontTools 以 HTML/JS/CSS 中实际使用字符为子集并转 WOFF2：LXGW WenKai 25.49MB→0.11MB、Noto Sans SC 17.77MB→0.16MB、Cormorant Garamond 1.92MB→0.07MB，Outfit 未被引用已移除；`wwwroot` 43.5MB→0.6MB。实际发布主程序 91.84MB→67.14MB，安装包 104.4MB→62.7MB，绿色 zip 111.1MB→62.1MB。实测浏览器四个字体 `loaded`、中文显示正常。
- **图标/白边历史**：v0.1.5 用 WM_NCCALCSIZE 修复白边；v0.1.6 去掉 thick frame 后窗口彻底固定，仍保留该处理。

## v0.1.5 更新

- **自动息屏默认关闭**：`AppConfig.AutoScreenOff` 默认由 `true` 改为 `false`；当前用户配置也已设为 `false`（config.json 实测），总览状态显示「自动息屏 · 已关闭」。旧配置中显式写 `autoScreenOff:true` 的用户可继续在界面手动开启。
- **未安装 Sunshine 时总览置顶部署**：启动检测与刷新共用 `_sunshine.RefreshLocal()`；当 `sunshine.installed == false` 时，`#page-overview` 最顶部显示部署卡片（在串流性能信息之前），包含状态摘要、官方 MSI 一键安装、winget 一键安装、打开 Sunshine 页。安装进度/结果/自动建出的账号密码也在卡片内显示；安装成功后本次会话保留结果，下次启动已安装则隐藏。
- 实测：已安装状态下部署卡保持隐藏（`overviewDeployHidden=true`）；在预览参数 `installed=0` 下检查了置顶卡片的布局与状态摘要；当前配置 `autoScreenOff=false` 生效。
- 当前界面主题保持用户选择的「简约黑」。
- **修复所有主题上方白边**：原来自定义 `CreateParams` 添加 `WS_THICKFRAME` 让窗口可缩放，Windows 会保留约 7px 非客户区边框（PrintWindow/屏幕实测顶部为浅色 ~#EEF4F9）。在 MainForm 的 `WndProc` 中拦截 `WM_NCCALCSIZE` 并返回空结果，使客户区覆盖整个窗口；仍保留 thick frame，使 JS 边缘拖动/最大化/吸附继续走原生窗口逻辑。实测 `ClientToScreen` 相对 `GetWindowRect` 偏移由 (7,7) 变为 (0,0)，窗口顶部采样变成当前主题（黑色）背景。

## v0.1.4 新增与卸载重装验证

- **Moonlight 控制端推荐下载**（Sunshine 页底部）：PC v6.2.0（Windows 安装版 + x64 便携版）、Android v12.2（非 Root APK + Google Play）、iOS/tvOS v9.0.2（App Store）。PC/Android 为 GitHub 官方最新稳定版资产，iOS 为官方 App Store 页面。
- **总览结束串流**：总览 hero 右下在「待机中 / 本次串流」下方新增按钮，待机禁用、串流中可用；调用 `POST /api/apps/close`（Sunshine 官方关闭当前应用 API）；若 1.8 秒后本机仍在串流，则再调用 `POST /api/restart` 兜底断开。本次测试在待机状态对按钮和空闲 API 路径做了冒烟（toast 显示「已结束串流。」）；未在真实串流中验证断开效果。
- **右上角 Sunshine 菜单**：点击徽标显示「重启 Sunshine / 关闭 Sunshine」；服务停止时显示「启动 Sunshine」。使用管理员 PowerShell 的 `Restart-Service / Stop-Service / Start-Service SunshineService`（UAC），完成后刷新按钮状态并 toast 结果。实测：重启后服务 RUNNING；关闭后服务 STOPPED、徽标变为「未检测到 Sunshine」、菜单只剩「启动 Sunshine」；启动后恢复 RUNNING /「Sunshine 已连接」，配置仍可读、10 个字段仍显示。
- **简约黑**：设置 → 界面主题第 3 项；写入 `uiTheme: "black"`。用无头预览检查了总览、Sunshine、设置、输入页面的黑底对比度，并实测切换主题写入配置后可切回粉色。
- **卸载/重装实测（2026-12-24）**：
  1. 备份旧配置（含状态/凭据/日志）到本地备份目录（不随仓库发布）；同时备份旧 DPAPI 文件。
  2. 用 `msiexec /x {F4B3C08C-F867-4367-9465-6DAB091E5FB6} /qn /norestart` 卸载，退出码 0；发现安装器会留下 `C:\Program Files\Sunshine\config`，因此又在管理员权限下删除整个残留目录，模拟真正干净安装。
  3. 在星音·逸 v0.1.4 的 Sunshine 页触发「官方 MSI 一键安装」：GitHub 官方 MSI 下载 32 MB → `msiexec /i ... /qn /norestart` 静默安装 → 服务 Running → 版本 `2026.914.233613`。
  4. 首次安装自动调用 `POST /api/password` 成功（Sunshine 日志 06:33:34 `New credentials have been created`）；生成默认账号 **hoshi**、随机 8 位密码（页面显示并可复制；密码不写入文档），且因原来勾选了记住，DPAPI 已更新保存新账号。
  5. 自动连接成功：`已连接 Sunshine · 读取到 0 项可编辑配置`（sunshine.conf 为空是新装默认，10 个候选字段均正常显示）；配对记录只有空占位，无重复证书提示；服务仍正常。
  6. 之前 v0.1.3 修复重复证书后，旧安装已能成功配对并串流（06:01:41 连接 → 06:04:26 断开）。重装后旧的配对/账号已被清空，需要在 Moonlight 重新发起一次配对（输入 PIN）；这是新装状态的预期。
- **备份/恢复**：旧账号 旧账号 与旧配对在备份目录中，仅作回滚资料；当前安装是干净状态 + 新账号 hoshi。备份中 `sunshine-credentials.dat.bak` 是旧账号的 DPAPI 文件，当前文件已被新账号覆盖。

## v0.1.3 修复与实测

- **启动自动连接**：记住账号后，应用启动即自动登录（v0.1.2 已有，v0.1.3 增加启动时服务未就绪的等待：最多 8 次、每 2 秒重试）。实测重启后自动连接 旧账号，显示 10 项配置、PIN 区可用。
- **PIN 401 根因**：Moonlight 报 `The client is not authorized. Certificate verification failed. (Error code: 401)`，Sunshine 日志出现 `SSL Verification error :: Client certificate identity is not enabled`。这是 Sunshine 稳定版 `v2026.914.233613` 的已知重复证书 bug：同一个客户端证书被追加了多条记录，授权检查要求该证书只出现一次。官方 issue #5696，PR #5737 已合并，但包含修复的 `v2026.1222.190142` 目前只是 prerelease（且只有 lite.zip，没有 MSI）。Sunshine 日志证据时间：2026-12-24 05:36:10、05:36:29、05:36:52、05:38:13。
- **本机定位**：读取 `C:\Program Files\Sunshine\config\sunshine_state.json`，发现 8 条配对记录中 1 组重复证书共有 5 条记录（名称 `2` / `roth`）。v0.1.3 的 Sunshine 页会显示「检测到 1 组重复证书（5 条记录），会导致控制端 401」并出现「修复重复配对」按钮。
- **修复动作**：`POST /api/clients/unpair` 逐条重置重复证书组（不保留，避免同一客户端再次配对时再次重复；其他不重复客户端不受影响），而不是使用 `unpair-all`。本机实测：重置 5 条后剩 `yi`、`2`、`3` 三条记录，证书各不相同，SunshineService 仍 Running。
- **需要你重试**：重置后请在 Moonlight 重新发起一次配对并输入 PIN（这次是全新配对，不会追加重复证书）。如控制端重试仍报错，请把新的 Sunshine 日志时间告诉我。
- **图标**：侧栏与 Sunshine 页标题改为「地平线上的日出」图标，与设置齿轮明显区分。
- **尚未做**：卸载 Sunshine 后重装的破坏性验证会清掉当前账号 旧账号 与配对记录，v0.1.3 暂未执行；如你确认需要，我再先备份配置再继续。

## 已实现内容（v0.1.2）

- **独立 Sunshine 页**：侧栏新增「Sunshine」页；原「输入与启动」里的 Sunshine 卡片已移除，页面精简为状态、一键部署、账号连接、配置、PIN 配对。
- **一键部署 A**：从 GitHub Releases API 取最新 `Sunshine-Windows-AMD64-installer.msi` → 下载到 `%LOCALAPPDATA%\HoshiOto\sunshine\`（百分比进度）→ `msiexec /i ... /qn /norestart` 静默安装（会弹一次 UAC），API 失败时用 `releases/latest/download` 兜底。
- **一键部署 B**：`winget install --id LizardByte.Sunshine -e --silent --accept-package-agreements --accept-source-agreements`，等待退出后自动检测服务。
- **自动创建首次账号**：安装后等待 `SunshineService` 运行 → 调用 `POST https://localhost:47990/api/password`（`currentUsername/currentPassword` 留空，Sunshine 源码在无账号时允许首次设置）→ 默认用户名 **hoshi** + 随机 **8 位**密码（大小写+数字）→ 页面显示并可复制。若已有账号（HTTP 401）则**不覆盖**、不重置，只提示输入现有密码。自动创建成功后自动登录并读取配置。
- **打开 Web UI**：默认浏览器打开 `https://localhost:47990`。
- **配置 S3**：Basic Auth 调用 `GET /api/config` → 只显示/编辑白名单字段 → 只把改动字段 `POST /api/config` → GET 回读。10 个字段全部改为候选（文本/数字项保持输入框）：
  - 编码器：自动 / nvenc / quicksync / amdvce / software
  - 屏幕采集：自动 / ddx（按你的要求不要 wgc）
  - 网络协议：ipv4 / ipv4+ipv6；Web UI 来源：仅本机 / 局域网 / 任意
  - 托盘图标、UPnP：enabled / disabled
  - 输出显示器：自动 + `GET /api/displays` 的候选；音频回环设备：自动 + 本机播放设备候选
  - 主机显示名：文本；端口：数字（1029–65514）
- **PIN 配对**：`GET /api/pin` 获取待配对列表（自动刷新）→ 选中设备 → 输入 Moonlight 显示的 4 位 PIN → `POST /api/pin`（`pairing_id/pin/name`）→ 显示成功/失败；`DELETE /api/pin` 可取消请求。使用已连接的 Sunshine 管理员 Basic Auth。
- **记住账号密码**：可选复选框。勾选并成功登录（或自动创建账号）后，用 **Windows DPAPI（CurrentUser）** 加密保存到 `%APPDATA%\HoshiOto\sunshine-credentials.dat`；下次启动自动登录。取消勾选会删除文件。不会写入 `config.json`、日志或公开状态。
- 本机实测（v0.1.2）：本地状态 `已安装 2026.914.233613 · 服务 RUNNING · 最新 2026.914.233613 · winget v1.30.320`；错误账号密码显示「用户名或密码错误（HTTP 401）」；DPAPI 写入/还原/删除 roundtrip 通过（密文不含明文账号）。
- 仍未用真实 Sunshine 凭据实测：登录后候选加载、配置保存、PIN 配对成功路径；也未在已有 Sunshine 的机器上实际触发静默重装/自动建号。这些需要合适时点或你的实际凭据确认。
- 重要修复：本机系统代理（127.0.0.1:26561）会把 `localhost` 的 HttpClient 请求也送到代理导致 404；Sunshine 本地 API 的 HttpClient 已设 `UseProxy=false`。

## 本机现状（2026-12-24 实测）

- 已安装 Sunshine **v2026.914.233613**，Windows AMD64 版。
- 服务 `SunshineService`：状态 **Running**，启动类型 **Automatic**，登录身份 **LocalSystem**。
- 安装目录：`C:\Program Files\Sunshine`；配置目录 `C:\Program Files\Sunshine\config`（含 `sunshine.conf`、`apps.json`、`sunshine_state.json`、`credentials` 等）。
- 配置目录权限：`Administrators` / `SYSTEM` 完全控制；`Users` 只有 **ReadAndExecute**。星音·逸以普通用户运行时**不能直接写配置**。
- Web UI `https://localhost:47990/` 与 API `https://localhost:47990/api/config` 都能连上，但目前返回 **HTTP 401**（需要管理员账号密码登录）。
- 本机 `winget` 可查到 `LizardByte.Sunshine`，版本同为 `2026.914.233613`（msstore 源会报错，但主源可找到包）。
- GitHub 仓库：`LizardByte/Sunshine` 现重定向到 **`SunshineStream/Sunshine`**（GPL-3.0，约 4.5 万 star）。
- GitHub Release `v2026.914.233613` 的 Windows 官方资产：
  - `Sunshine-Windows-AMD64-installer.msi`（约 33.7 MB）
  - `Sunshine-Windows-AMD64-lite.zip`（约 38.1 MB，便携版）
  - 发布说明提到 Windows NSIS `.exe` 安装器已停用，改用 WiX **MSI**；旧 `Windows portable.zip` 改名为 `lite.zip`。

## 一、一键部署 Sunshine — 请你选方案

| 方案 | 做法 | 权限 / 依赖 | 优点 | 风险 / 缺点 |
|---|---|---|---|---|
| **A. 官方 MSI 引导安装（推荐）** | 点「一键部署」→ 通过 GitHub Releases API 取最新 Windows AMD64 `installer.msi` → 下载到临时目录 → 显示版本/大小供确认 → 调起 `msiexec` 安装（会弹 UAC）→ 等 `SunshineService` 运行 → 引导打开 Web UI | 需要联网、需要点一次 UAC | 官方安装器、自带服务与驱动；可校验数字签名 | 首次装可能弹驱动/防火墙确认；每次升级要重新跑 |
| **B. winget 一键安装** | 调用 `winget install --id LizardByte.Sunshine -e --accept-package-agreements --accept-source-agreements` | 需系统有 winget；可能弹 UAC | 命令最短；以后可 `winget upgrade` | 依赖 winget/源；本机 msstore 源会报错；版本以源为准 |
| **C. lite 便携版** | 下载 `Sunshine-Windows-AMD64-lite.zip` → 解压到用户目录 → 启动 `sunshine.exe` | 无需管理员安装 | 无 UAC，适合先试用 | 没有服务版安装；开机自启、锁屏/UAC 捕获等可能受限，不作为正式部署 |
| **D. 只检测 + 打开官方下载/文档** | 显示 Sunshine 是否已安装、服务是否 Running；按钮打开 GitHub 下载页 | 无额外权限 | 最安全、最快 | 不是自动部署，仍需你手动安装 |

**我的建议**：如果这台机器主要用 Sunshine，选 **A**（官方 MSI、可重复升级）；想改动最小选 **B**（本机 winget 已能查到包）。C 适合临时试用，D 适合只做状态助手。

## 二、配置 Sunshine 的可行性

| 方式 | 可行性 | 说明 |
|---|---|---|
| 只读显示（读 `sunshine.conf` / `apps.json` / 日志） | **可行，无需管理员** | 目录对 Users 是可读的；可显示当前配置、运行状态、最近日志 |
| 打开官方 Web UI（`https://localhost:47990`） | **可行，无需管理员** | 从星音·逸点按钮直接打开；账号密码只在官方 Web UI 输入，星音·逸不接触 |
| 通过官方 API 读写 `/api/config` | **技术可行，需要你授权凭据** | 本机 API 已可达（401）；使用 Sunshine Web UI 管理员账号做 HTTP Basic，HTTPS 自签名。可做应用内配置页，只暴露白名单字段；凭据可每次输入或 DPAPI 加密保存 |
| 直接改安装目录配置文件 | **需要管理员 UAC，风险较高** | 当前用户目录是只读的；需要提权辅助程序、先备份、改完重启 `SunshineService`。不建议作为首选 |

**可行性结论**：配置功能是可行的。推荐从「**只读状态 + 打开官方 Web UI 按钮**」起步（权限最低、零风险）；如果要在星音·逸里直接改配置，优先用 **API 方式**（需要你提供 Sunshine 管理员的用户名/密码，或每次让你输入），不建议直接改安装目录文件。

### 配置功能也请你选

- **S1 只读状态面板**：显示 Sunshine 版本、服务状态、当前 `sunshine.conf` 摘要 / 日志路径。
- **S2 打开 Web UI 快捷按钮**（推荐先做，最安全）。
- **S3 应用内 API 配置**：用管理员账号通过 `/api/config` 读写白名单设置；需要你确认愿意提供凭据 + 想开放哪些字段。
- **S4 管理员直接改文件 / 重启服务**：需要 UAC，可以做但不推荐。

回报格式示例：**「部署 A + 配置 S2、S1」** 或 **「只要 B」**。选好后我再实现，并继续把版本号保持在 v0.1.1。

## 参考

- GitHub 仓库：<https://github.com/SunshineStream/Sunshine>（`LizardByte/Sunshine` 重定向）
- Release `v2026.914.233613`：<https://github.com/SunshineStream/Sunshine/releases/tag/v2026.914.233613>
  - Windows 安装包：`Sunshine-Windows-AMD64-installer.msi`；便携 `Sunshine-Windows-AMD64-lite.zip`
- Sunshine 文档：<https://docs.lizardbyte.dev/projects/sunshine/>
- 本机实测：`curl -k https://localhost:47990/` 与 `/api/config` 均返回 401；`C:\Program Files\Sunshine\config` 的 ACL 对 `Users` 只有 ReadAndExecute。
