# DouTube

基于 **WinUI 3 + Microsoft Edge WebView2** 构建的 Windows 10/11 原生 YouTube 桌面客户端（当前版本 `0.2.1`）。

YouTube 的网页与播放器由官方网站提供，DouTube 提供原生 WinUI 3 外壳、紧凑侧栏导航、内置 AdGuard MV3 广告拦截、网页版 SponsorBlock、纯视频专注模式、实时流媒体参数状态栏（分辨率/帧率/HDR/编码/码率/标题）及深浅主题四端同步。

## 界面预览

| 纯视频专注模式与实时媒体状态栏 | 清爽信息流与原生侧栏导航 |
| --- | --- |
| ![DouTube 纯视频专注模式与实时媒体状态栏](docs/screenshots/watch-dark.png) | ![DouTube 浏览与搜索界面](docs/screenshots/browse-dark.png) |

## 快速开始

### 从源码构建

需要 Windows 10 (19041+) / Windows 11 x64、Microsoft Edge WebView2 Runtime 与 **.NET 10 SDK**：

```powershell
# 1. 自动准备官方 AdGuard MV3 扩展并发布单文件便携 EXE
.\scripts\Build.ps1

# 2. 直接运行
.\Launch.ps1
```

构建完成后会在 `artifacts/portable/DouTube.exe` 生成单文件便携版（约 `95 MiB`），可单独复制该 EXE 到任意目录运行。首次启动时 .NET 会将原生组件解包到 `%TEMP%/.net/DouTube/` 缓存，应用数据与扩展目录位于 `%LOCALAPPDATA%\DouTube\`。

## 核心特性

- **WinUI 3 原生外壳**：扩展标题栏、Mica 云母背景、紧凑侧栏、中文设置弹窗；支持任务栏 `AppUserModelID` 稳定分组与 `PerMonitorV2` 高分屏感知。
- **完整侧栏与 SPA 无刷新导航**：隐藏网页顶栏与侧栏并收回占位，原生侧栏提供**首页、Shorts、订阅、历史、稍后（稍后观看）、喜欢（赞过的视频）、列表（播放列表）**及左下角账号/外部浏览器/设置入口，优先触发 YouTube 原生 SPA 路由实现无刷新切换。
- **内置 AdGuard MV3 广告拦截**：自动拉取并校验官方原版 AdGuard Edge MV3 扩展 `5.5.4`（`5.5.4.55`），默认启用；设置页支持开关与打开官方 AdGuard 设置窗口；仅首次安装/重新启用时等待过滤引擎初始化，正常启动直接复用。
- **网页版 SponsorBlock（零起播延迟）**：后台使用 SHA-256 前 4 位前缀隐私查询赞助、自我推广、片头、片尾与求关注片段，在 YouTube 原生进度条上绘制彩色区间并自动跳过；跳过后右上角弹出提示，支持点击或按 `Backspace` 撤销。
- **纯视频专注模式（Zen Mode）**：工具栏一键开启，让播放器铺满整个应用窗口并隐藏标题、评论与推荐区；支持 `Esc` 退出与离开视频页自动退出；设置页提供**“默认进入纯视频专注模式”**开关（仅对新视频生效，手动退出当前视频不反弹）。
- **实时媒体状态栏**：底部状态栏实时显示 `分辨率+帧率 · HDR10/HLG/Dolby Vision · 编码(AV1/VP9/H.264/HEVC) · 码率 · 当前视频标题`（悬停可看完整标题）。
- **视觉统一与清爽信息流**：Win11 风格 `8px` 细窄圆角滚动条（深浅主题自适应）；设置页提供“清爽信息流”开关（默认开启），隐藏首页/搜索流中的 Shorts 横条与推广横幅（侧栏 Shorts 入口正常可用）。
- **画质、影院与主题控制**：默认最高可用画质（支持指定 4K/1440p/1080p/720p/自动并向下回退）、默认影院模式、右上角信息按钮同步开关播放器“详细统计信息（Stats for nerds）”、深色/浅色/跟随系统四端同步、窗口置顶与多屏几何恢复。

**快捷键**：`Ctrl+L` / `Ctrl+K` 聚焦搜索，`Ctrl+R` 刷新，`Alt+←` / `Alt+→` 后退/前进，`Esc` 退出视频全屏或专注模式，`Backspace` 撤销 SponsorBlock 跳过。F11 窗口级全屏已禁用。

## 软件架构

```mermaid
flowchart TB
    subgraph Shell["1. 原生外壳与系统集成层 (WinUI 3 / .NET 10)"]
        App["App.xaml.cs\n全局异常 / 生命周期"]
        Id["AppIdentity.cs\nAppUserModelID 任务栏身份"]
        MW["MainWindow.xaml(.cs)\nMica / 标题栏 / 侧栏 / 工具栏 / 状态栏 / 设置弹窗"]
        AGW["AdGuardWindow.cs\n独立扩展设置窗"]
    end

    subgraph Services["2. 核心业务与安全服务层 (C#)"]
        UP["UrlPolicy.cs\nHTTPS 域名白名单 / 外链分流 / 视频 ID 解析"]
        AS["AppSettings.cs & AppPaths.cs\n原子配置持久化 / 损坏自愈 / 数据目录管理"]
        LOG["AppLog.cs\n脱敏运行与错误日志"]
        AGM["AdGuardExtensionManager.cs & AdGuardPackage.cs\n官方 MV3 扩展部署 / 注册复用 / 首次就绪轮询"]
        SB["SponsorBlockService.cs\nSHA-256 隐私前缀查询 / 区间解析"]
        YPS["YouTubePageStyle.cs\n嵌入式 JS 组装与消息序列化"]
    end

    subgraph Engine["3. 浏览器引擎与扩展层 (WebView2)"]
        WV["CoreWebView2\n独立 Profile / 权限拒绝 / 下载拦截"]
        EXT["AdGuard MV3 5.5.4\n静态网络过滤 + 外观过滤"]
    end

    subgraph WebLayer["4. 网页注入脚本层 (Embedded JS)"]
        SHELL["YouTubeShell.js\n去顶栏侧栏 / 主题同步 / 画质与流参数 / SponsorBlock / 专注模式 / Win11 滚动条 / 清爽信息流"]
        PP["PlaybackPreferences.js\n画质档位排序与向下回退纯函数"]
        SN["SiteNavigation.js\nYouTube SPA 无刷新站内路由触发"]
    end

    App --> Id
    App --> MW
    MW --> AGW
    MW --> UP & AS & LOG & AGM & SB & YPS
    MW <-->|"WebView2 API & WebMessage"| WV
    AGM --> EXT
    EXT --> WV
    YPS -->|"DocumentCreated 注入"| SHELL & PP & SN
    WV <-->|"DOM / Player API"| SHELL & SN
```

### 目录结构

```text
DouTube/
├─ src/DouTube/
│  ├─ MainWindow.xaml(.cs)       # 主窗口外壳、工具栏、状态栏与设置弹窗
│  ├─ AdGuardWindow.cs           # 独立 AdGuard 扩展设置窗口
│  ├─ Services/                  # UrlPolicy、AppSettings、AdGuard、SponsorBlock、YouTubePageStyle 等
│  ├─ Web/                       # 嵌入式注入脚本（YouTubeShell.js、PlaybackPreferences.js、SiteNavigation.js）
│  ├─ Assets/                    # 应用图标资源
│  └─ Extensions/AdGuard/        # AdGuard 许可与来源校验信息（5.5.4 载荷由脚本按需下载，不入 Git）
├─ tests/
│  ├─ DouTube.Checks/            # 49 项 C# 核心逻辑与安全边界检查
│  ├─ playback-preferences.cjs   # 22 项播放器画质/主题/统计逻辑检查
│  ├─ site-navigation.cjs        # 8 项 SPA 站内导航检查
│  └─ ExtensionChecks.cs         # 可选扩展集成检查（-p:RunExtensionChecks=true）
├─ scripts/                      # Build / Package / Deploy-Portable / Prepare-AdGuard / Create-Shortcut 等
└─ packaging/AppxManifest.xml    # MSIX 打包清单
```

## 数据目录、账号登录与同步

默认数据目录为 `%LOCALAPPDATA%\DouTube`（可通过环境变量 `DOUTUBE_DATA_ROOT` 覆盖）：

- `settings.json`：外观、画质、影院/专注模式、SponsorBlock、清爽信息流、AdGuard 开关、窗口几何与上次页面（原子写入，损坏自动恢复，绝不持久化认证页 URL）。
- `WebView2/`：独立浏览器配置与登录态，与系统 Edge / Chrome 完全隔离（不复制外部浏览器 Cookies，不修改 User-Agent）；请勿公开分享该目录。
- `Extensions/AdGuard/` & `adguard-registration.json`：AdGuard 稳定安装目录与注册状态。
- `app.log`：脱敏运行与错误日志（不记录 Cookies、密码或 OAuth 凭据）。

**同步机制**：
- **YouTube 业务数据**（订阅、历史、续播进度、推荐、点赞/评论、Premium 权益）由 YouTube 官网云端实时双向同步。
- **本应用桌面配置**仅本地保存在 `settings.json`；`WebView2/` 绑定当前 Windows 账号的 DPAPI 加密密钥，跨电脑迁移需在新机器重新登录。

> 注：Google 可能在部分环境下限制嵌入式 WebView 登录；本应用拒绝网页请求的设备与通知权限，网页下载请在外部浏览器中进行。

## 开发、测试与打包命令

```powershell
# 构建单文件便携 EXE（自动下载校验 AdGuard 扩展）
.\scripts\Build.ps1
.\scripts\Build.ps1 -Run

# 松散目录构建（用于 MSIX 打包）
.\scripts\Build.ps1 -Folder
.\scripts\Package.ps1

# 部署单文件 EXE 到指定目录
.\scripts\Deploy-Portable.ps1 -Destination "D:\Apps\DouTube" -Run

# 运行自动化检查
dotnet run --project .\tests\DouTube.Checks -c Release
node .\tests\playback-preferences.cjs
node .\tests\site-navigation.cjs
```

## 免责声明与许可

- 本项目为个人桌面客户端原型，与 Google / YouTube 官方无任何关联。
- 内置 AdGuard 浏览器扩展为官方未修改原版，遵循 GPLv3 许可（见 `src/DouTube/Extensions/AdGuard/LICENSE.txt` 与 `SOURCE.txt`）。
