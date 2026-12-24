# 星音·逸 · Sunshine 串流助手

> 面向 **Sunshine + Moonlight** 的 Windows 桌面串流控制台：自动管理串流时的显示、声音、屏幕键盘，集成 Sunshine 一键部署、Web API 配置、PIN 配对与 Moonlight 官方下载入口。

**当前版本 v0.1.0** —— 显示与声音合并页 · 音画效果预设 · 固定 1600×1000 窗口 · 暖阳/森绿主题 · 体积优化

> 版本说明：公开发布版本号统一为 **v0.1.0**；下文 v0.1.1–v0.1.6 为内部迭代记录，仅作开发历史参考。

![显示与声音合并页](designs/shots/星音逸-v0.1.0-显示与声音.png)

## 功能一览

- **一键部署 Sunshine**：GitHub 官方 MSI 下载 + 静默安装、winget 安装；首次安装自动创建 `hoshi` + 随机 8 位密码；已安装后可启动 / 重启 / 关闭服务。
- **Moonlight 控制端下载**：PC（Windows 安装版 / x64 便携版）、Android（APK / Google Play）、iOS / tvOS 官方稳定版入口。
- **Sunshine 配置与配对**：打开 Web UI、本机 API 修改配置（DPAPI 可选记住账号密码）、PIN 配对、重复证书修复。
- **串流自动化**：自动息屏（默认关闭）、音频去向、分辨率切换、串流结束锁屏、屏幕键盘、剪贴板与长按语音输入等。
- **音画合并页**：显示与声音整合为同一页，4 个「音画效果」预设一键应用；原有的全部细项设置保留。
- **5 套主题**：奶油粉 / 简约白 / 简约黑 / 暖阳 / 森绿。
- **固定窗口**：1600×1000，不可缩放、不可最大化；无边框白边修复。
- **轻量**：UI 字体子集化并转为 WOFF2；`wwwroot` 从约 43.5 MB 降到约 0.6 MB，主程序从约 91.8 MB 降到约 67.1 MB；安装包从约 104.4 MB 降到约 62.7 MB，绿色 zip 从约 111.1 MB 降到约 62.1 MB。

## 运行

- **安装包（推荐）**：[下载 HoshiOto-Setup-v0.1.0.exe](https://github.com/YIYIYIYI1145/HoshiOto/releases/download/v0.1.0/HoshiOto-Setup-v0.1.0.exe)。双击按向导下一步即可；安装到当前用户目录 `%LOCALAPPDATA%\Programs\星音·逸`（无需管理员权限），创建**桌面快捷方式**、**开始菜单项**及卸载项（设置 → 应用，或开始菜单「卸载 星音·逸」）。卸载不会删除 `%APPDATA%\HoshiOto` 里的个人设置。
- **绿色版**：[下载 HoshiOto-v0.1.0-win-x64.zip](https://github.com/YIYIYIYI1145/HoshiOto/releases/download/v0.1.0/HoshiOto-v0.1.0-win-x64.zip)，解压后直接双击 `星音·逸.exe`（自包含，无需安装 .NET）。
- 主界面侧栏标语已从「SUNSHINE 串流伴侣」改为 **「SUNSHINE 串流助手」**（窗口/托盘标题同步）。
- 设置页 →「文件与设备」新增 **关于作者**：`Bilibili · space.bilibili.com/496646974`，点「打开主页」在默认浏览器打开 `https://space.bilibili.com/496646974`。修复：前端命令白名单补上 `openAuthor`；已实测用默认 Edge 打开作者主页。

- `wwwroot/` 必须与 exe 放在同一目录。
- 关闭窗口默认最小化到托盘；真正退出：托盘右键 →「退出星音·逸」。
- 配置：`%APPDATA%\HoshiOto\config.json`；日志：`%LOCALAPPDATA%\HoshiOto\hoshioto.log`
- 浏览器预览：`src/HoshiOto/wwwroot/index.html?preview=1`；屏幕键盘 `src/HoshiOto/wwwroot/keyboard.html?theme=white|cream|mint|glass`（可加 `&layout=numbers|symbols|letters`）。

## 最终版新增

### 屏幕键盘：开 / 关 / 自动

- 总览的屏幕键盘快捷行与「输入与启动」页都改成三段按钮：**关 / 开 / 自动**。
- **关**：不自动呼出；**开**：点击任意可编辑输入框就呼出；**自动**：只在串流时启用，串流结束自动关闭并收起。
- 三种模式下仍可用「显示屏幕键盘」按钮手动呼出。
- 切换后立即保存；旧配置的布尔开关会自动迁移（true → 开，false → 自动）。新配置默认「自动」；当前值以应用内三段按钮为准。
- 已验证：点击「自动」→ 配置写入 `screenKeyboardMode: "auto"`；串流中切换三段按钮状态正确。

### 屏幕键盘：参考图片重设计

![中文符号键盘](designs/shots/星音逸-v0.1.1-屏幕键盘-中文符号.png)

![数字布局](designs/shots/星音逸-v0.1.1-屏幕键盘-数字.png)

- 默认 **简约白** 主题：白色键帽、灰色功能键；上方工具栏**只保留「剪贴板」「收起」两个文字按钮并向右靠齐**。独立的圆形拖动按钮已删除，改为**按住顶栏的空白处拖动**（顶栏右侧两个按钮不触发拖动）。
- 样式切换从键盘工具栏移到主界面「输入与启动 → 键盘样式」下拉：**简约白 / 奶油粉 / 薄荷 / 玻璃蓝**；选择会保存并即时推送给键盘页（C# `KeyboardTheme` → `theme` 消息）。
- **字母区**：QWERTY；第一排上方小字是 1–0；第二排上方是 `~ ! @ # % “ ” * ?`；第三排上方是 `( ) - _ : ; /`。按键正面显示大写字母（Shift 决定实际输入大小写）。
- **长按候选（两选）**：
  - 第一排（Q–P）：仅 **数字 / 大写**，如长按 Q → `1` 或 `Q`；
  - 第二、三排（A–L / Z–M）：仅 **符号 / 大写**，如长按 A → `~` 或 `A`；
  - 候选气泡显示在字母上方，默认选中「大写」；按住后左右拖动切换，松手输入。
- **数字布局**：参考图重做为左侧 `@ % / -` 竖列、中间 3×3 数字 1–9、右侧退格 / `.` / `@`、底部 `符 / 返回 / 0 / 空格 / 回车`。顶栏仍可切回。
- **中 / 英按键动画**：点击底部的「中 / 英」，有缩放翻转回弹动画并切换高亮半边；同时发送 Win+Space 切换系统输入语言。
- **中 / 英 对齐**：底部「中 / 英」按键改为 flex 居中对齐（原来的 `align-items: baseline` 让文字偏上）；已量测「中」「英」垂直中心与按键中心完全一致。
- **拖动（无独立按钮）**：按住顶栏空白处（`kb-bar`，鼠标显示抓手光标）拖动。**串流时也可用**。不跟手的优化：鼠标按下后页面立即发 `dragStart`，C# 启动 8ms 定时器直接读取真实光标位置并用「起始窗口位置 + 光标位移」绝对定位（不再逐条 pointermove 发消息，也不累积误差）；页面仍保留指针捕获的 `dragMove/dragEnd` 供触控/笔使用，鼠标松开时还检查左键状态作为保险。已在本机串流中模拟真实鼠标从顶栏空白处拖动：窗口从 (604,746) 移到 (652,722)（dx=+48, dy=−24），与光标位移完全一致。位置在本次运行内保留。
- 原有功能保留：点击输入框自动弹出（受开/关/自动控制）、物理键盘/鼠标操作收起、手动收起后同一输入框不再自动弹出、剪贴板历史（点一条粘贴）、长按空格语音（Win+H）、长按退格连续删除、中文拼音（微软拼音，输入字母进入系统组合）。
- 已用无头浏览器合成指针事件验证：四主题循环回简约白；Q 候选 `[1 数字, Q 大写]`，左拖输出 `1`；A 候选 `[~ 符号, A 大写]` 默认输出 `A`；Z 左拖输出 `(`；普通点击小写 `e`，Shift 后大写 `E`；长按退格 5 次；长按空格只发 `__voice__`、短按只发空格；语言键动画类添加/结束；数字布局 21 个键、点 5 输出 `5`、返回字母成功。

### 总览「串流性能信息」

- **移到总览页面最上方左上角**（在状态卡片之前），每秒在串流中刷新。
- 已删除主机拿不到的 4 项。保留并默认全选 **10 项**：**分辨率 / 帧率 / 编码 / 编码器 / 音频码率 / 音频规格 / 刷新率 / 累计流量 / 实时吞吐 / 网络状态**。
- 右上角「显示项」打开勾选面板，可逐项显示/隐藏，也可全选；结果写入配置 `perfVisible`（空 = 全部）。
- **真实数据（本机实测）**：分辨率 `2560 × 1440`、帧率 `180 fps`、编码 `HEVC (H.265)`、编码器 `NVIDIA NvEnc`、音频码率 `512 kbps`、音频规格 `Opus · 48 kHz · 2 声道`、刷新率 `179.999 Hz`、累计流量（本次会话从开始累计）、实时吞吐（每秒采样）、网络状态（已连接/未串流）。
- **来源与限制**：分辨率/帧率/编码器/刷新率/音频来自 Sunshine 日志（`Desktop resolution`、`Requested frame rate`、`Creating encoder`、`NvEnc`、`Opus initialized` 等）；累计流量与实时吞吐是本机带网关网卡的收发总字节/速率（近似值，含少量其他网络流量）。

## 仍然保留的限制

- 「仅电脑」音频模式仍为实验性（需管理员权限固定 Sunshine 的 `audio_sink` 才能彻底修复）。
- 「串流结束自动锁屏」「Steam 大屏模式」代码已完成，未实际触发验证。
- 顶栏空白处拖动已用模拟真实鼠标事件在串流中实测；人工手感、串流结束后的自动关闭/恢复：未在真实串流结束时实测（本次串流一直保持）。
- 语音输入依赖 Windows Win+H 听写，未实际弹出验证。
- 中文拼音由系统微软拼音提供候选窗（不在键盘内嵌），中文标点自动转换未做。
- 屏幕键盘位置只在本次运行内保留。

## 截图（v0.1.0 最终版）

- `designs/shots/星音逸-v0.1.1-总览.png`
- `designs/shots/星音逸-v0.1.1-总览-待机.png`
- `designs/shots/星音逸-v0.1.1-显示.png` / `-声音.png` / `-输入与启动.png` / `-设置.png`
- `designs/shots/星音逸-v0.1.1-屏幕键盘-中文符号.png` / `-英文符号.png` / `-数字.png`
- `designs/shots/星音逸-v0.1.1-总览-简约白.png` / `-设置-简约白.png`

## 构建

```powershell
# 需要 .NET 8 SDK
cd src\HoshiOto
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o ..\..\dist
# wwwroot 会随项目内容发布到 dist\wwwroot
```

运行环境：Windows 10/11 x64；WebView2 Runtime（Windows 11 自带）。发布包为自包含 .NET，不需要另装 .NET 运行时。

## 安装包制作（Inno Setup）

- 编译器：Inno Setup 7.x（`ISCC.exe`）。
- 脚本：`installer\HoshiOto.iss`；`PrivilegesRequired=lowest`（按用户安装），`DefaultDirName={localappdata}\Programs\星音·逸`。
- 生成：`iscc installer\HoshiOto.iss` → `installer\output\星音·逸-Setup-v0.1.0.exe`。
- 已做静默安装/卸载冒烟测试，并实际安装到默认目录后用桌面快捷方式对应的 exe 启动验证；自动启动注册表也已指向安装后的路径。
