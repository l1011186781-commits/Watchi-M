# Watchi M

**Watchi M** 是一款基于 **C# WPF (.NET 8)** 构建的极简桌面悬浮黑胶音乐播放器。项目以无边框悬浮黑胶唱片为核心视觉交互，结合隐匿式控制栏、桌面同步歌词、**云璃 / 墨璃**双液态玻璃（Liquid Glass）主题、本地音乐库以及 10 段均衡器与 WASAPI 音频引擎，为桌面日常听歌提供轻量、高颜值的离线播放体验。

> **立即体验**：前往 [GitHub Releases](https://github.com/l1011186781-commits/Watchi-M/releases/latest) 下载 `Watchi-M-v1.0.0-win-x64.zip`（运行前需确认系统已安装 **.NET 8 Windows Desktop Runtime**）。

---

## 核心特性

### 1. 动态悬浮黑胶唱片（`VinylDiscControl`）
- **物理惯性旋转**：通过渲染帧回调驱动唱片启停与转速平滑过渡，支持自定义黑胶转速（`4s ~ 16s / 圈`），切换曲目时专辑封面支持双层交叉淡入淡出。
- **三种中心轴孔样式 + 智能避让**：
  - **静止小圆盖**（默认磨砂质感圆盖） / **极简小孔** / **隐藏轴孔**；
  - 支持**中心复杂画面智能避让**，当封面视觉焦点位于圆心区域时自动淡化或避让，避免遮挡封面主体。
- **桌面手势交互**：左键按住唱片任意拖拽桌面位置；滚轮缩放整体播放器尺寸（`0.65x ~ 1.60x`）；单击专辑封面一键切换至音乐库视图；支持直接将音频文件或文件夹拖入窗口立即导入并播放。

### 2. 隐匿式控制栏与可拖动进度条
- **悬停显隐交互**：常态下界面保持极简纯净（隐藏边框、标题控制按钮与控制台），鼠标悬停控制热区时平滑浮现播放控制按钮、模式切换、音效面板入口、音量弹框与进度条。
- **实时可拖动进度条（`ProgressScrubBar`）**：支持鼠标点击或连续拖拽控制播放进度，兼容正在播放与暂停状态下的精准 Seek 与歌词定位同步。
- **四种播放模式**：列表循环、单曲循环、顺序播放、随机播放。

### 3. 双模式桌面歌词与 LRC 解析
- **两种显示形态**：
  - **经典模式**：上 / 中 / 下 3 行歌词垂直排版，突出当前演唱行；
  - **超倾斜景深模式**：5 行立体倾角与景深渐隐层次（远 / 中 / 焦点行），点击任意歌词行可直接跳转至对应时间点播放。
- **固定歌词视口防抖动**：锁定歌词区高度并对超出范围裁剪，避免长句自动换行时导致底部播放按钮上下晃动。
- **同色背景字体优化**：开启后自动增强文字外轮廓阴影描边并提高非焦点行透明度对比（无黑底框遮挡），在浅色或相近色调桌面壁纸上依然清晰可读。
- **智能歌词匹配（`LrcParserService`）**：自动检测 UTF-8 / GB18030 编码，支持同目录 `.lrc` 文件匹配、音频内嵌歌词读取、手动加载 `.lrc`、`[offset:...]` 时间偏移与双语歌词合并；支持自由调节歌词字号（`16px ~ 32px`）与上下行距。

### 4. 高品质音频解码与 DSP 管线（`AudioEngine`）
- **支持格式**：`.mp3`、`.flac`、`.wav`、`.ogg`、`.m4a`、`.aac`、`.wma`（单声道音频自动规范化为立体声进入混音链路）。
- **实时 32-bit Float DSP 链路**：
  `Decoder -> 32-bit Float -> 10-Band BiQuad EQ -> Soft Limiter -> Volume -> Output Adapter -> WasapiOut`
- **10 段参数均衡器**：支持 `31Hz`、`62Hz`、`125Hz`、`250Hz`、`500Hz`、`1kHz`、`2kHz`、`4kHz`、`8kHz`、`16kHz`（`-12dB ~ +12dB`），内置 **原声 / 重低音 / 人声 / 清澈 / 影院** 5 组预设，并配备防削波软限幅器（`SoftLimiterSampleProvider`）。
- **WASAPI 共享 / 独占输出**：支持动态枚举并切换音频输出设备，一键在 **WASAPI 共享** 与 **WASAPI 独占** 模式间切换。

### 5. Liquid Glass 音乐库、双主题与快捷浮窗
- **双液态玻璃主题（`ThemeService`）**：支持一键切换 **云璃**（浅色）与 **墨璃**（深色）主题，所有背景、边框、胶囊按钮与高亮色均以 `0.3s` 色彩缓动过渡。
- **音乐库视图（`MusicLibraryView`）**：
  - 提供 **全部 / 歌单 / 歌手 / 专辑** 四段式滑动导航；
  - 支持实时关键词搜索、按添加时间 / 时长 / 文件大小排序（升序 / 降序）、自建自定义歌单、专辑封面网格展示、四边四角自由拖动缩放与字体自适应缩放。
- **多核并行扫描与流畅渲染优化**：音乐库初始化与大目录扫描采用 `Parallel.ForEachAsync` + `Channel<T>` + `50ms PeriodicTimer` 批量投递 UI，并通过 Win32 `WM_ENTERSIZEMOVE` / `WM_EXITSIZEMOVE` 钩子在缩放期间节流防抖，保护 UI 主线程零阻塞。
- **快捷浮窗（`PanelWindow`）与系统托盘（`TrayIconService`）**：无需切换全屏音乐库即可快速管理「当前队列」「音效与输出」「播放器设置」；支持图钉**固定并置顶浮窗**（失焦不收起且窗口置顶）及托盘常驻控制。

---

## 技术栈与主要依赖

- **运行平台**：Windows 10 / 11（`net8.0-windows`，WPF + WinForms 托盘支持，PerMonitorV2 高分屏感知）
- **核心依赖（`WatchiM.csproj`）**：
  - `CommunityToolkit.Mvvm` (`8.3.2`) — MVVM 架构、属性通知与命令绑定
  - `NAudio` (`2.2.1`) & `NAudio.Vorbis` (`1.5.0`) — 音频解码、BiQuad 均衡器、WASAPI 共享/独占输出
  - `TagLibSharp` (`2.3.0`) — 音频标签、采样率/位深、内嵌专辑封面与内嵌歌词读取
  - `System.Text.Encoding.CodePages` (`8.0.0`) — 本地 GB18030 / 多编码 `.lrc` 歌词兼容

---

## 目录结构

```text
Watch M/
├── Audio/          # 音频解码工厂、10 段 EQ、防削波限幅器、WASAPI 设备枚举与引擎
├── Converters/     # WPF 常用值转换器（布尔显隐、时间格式化等）
├── Models/         # 配置模型、曲目、歌曲库分组、歌单、EQ 预设与播放/歌词枚举
├── Services/       # 双主题管理、音乐库并行索引、LRC 解析、元信息缓存、托盘与设置持久化
├── ViewModels/     # MainViewModel、LibraryViewModel、PanelViewModel
├── Views/          # MainWindow、MusicLibraryView、PanelWindow、VinylDiscControl 与样式字典
├── App.xaml(.cs)   # 应用生命周期、单例互斥与全局设置加载/保存
├── WatchiM.csproj  # .NET 8 工程配置
├── build.bat       # Release 发布构建脚本（输出至 build/）
└── start.bat       # 快速启动构建产物脚本
```

---

## 构建与运行

### 环境要求
- 运行已发布的压缩包：Windows 系统安装 [.NET 8 Windows Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)
- 从源码自行构建：安装 **.NET 8 SDK**

### 源码构建命令

```bat
build.bat
start.bat
```

> **提示**：`WatchiM.csproj` 引用了 `Assets\watchi_m.ico` 作为应用与资源图标。如果直接从 GitHub 仓库克隆源码构建，请确认 `Assets/watchi_m.ico` 图标文件已就位。
