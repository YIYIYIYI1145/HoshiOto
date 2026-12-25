# 星音·逸 · Sunshine 串流助手

> 面向 **Sunshine + Moonlight** 的 Windows 桌面串流控制台：自动管理串流时的显示、声音、屏幕键盘，集成 Sunshine 一键部署、Web API 配置、PIN 配对与 Moonlight 官方下载入口。

**当前版本 v0.1.0** —— 显示与声音合并页 · 音画效果预设 · 固定 1600×1000 窗口 · 暖阳/森绿主题 · 体积优化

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

## 启动修复（2026-12-25，版本仍为 v0.1.0）

- 修复开机自启动（`--minimized`）时弹出「界面初始化失败：已中止操作 (0x80004004 E_ABORT)」：原逻辑在 WebView2 创建控制器前就隐藏窗口，导致创建被中止；现在首次页面导航完成后再收起到托盘。
- 初始化异常时，关闭错误提示后会释放失败实例并退出，不再留下空白窗口占用单实例、拦截下一次手动打开。

## 运行

- **安装包（推荐）**：[下载 HoshiOto-Setup-v0.1.0.exe](https://github.com/YIYIYIYI1145/HoshiOto/releases/download/v0.1.0/HoshiOto-Setup-v0.1.0.exe)。双击按向导下一步即可；安装到当前用户目录 `%LOCALAPPDATA%\Programs\星音·逸`（无需管理员权限），创建**桌面快捷方式**、**开始菜单项**及卸载项（设置 → 应用，或开始菜单「卸载 星音·逸」）。卸载不会删除 `%APPDATA%\HoshiOto` 里的个人设置。
- **绿色版**：[下载 HoshiOto-v0.1.0-win-x64.zip](https://github.com/YIYIYIYI1145/HoshiOto/releases/download/v0.1.0/HoshiOto-v0.1.0-win-x64.zip)，解压后直接双击 `星音·逸.exe`（自包含，无需安装 .NET）。
- 主界面侧栏标语已从「SUNSHINE 串流伴侣」改为 **「SUNSHINE 串流助手」**（窗口/托盘标题同步）。
- 设置页 →「文件与设备」新增 **关于作者**：`Bilibili · space.bilibili.com/496646974`，点「打开主页」在默认浏览器打开 `https://space.bilibili.com/496646974`。修复：前端命令白名单补上 `openAuthor`；已实测用默认 Edge 打开作者主页。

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
