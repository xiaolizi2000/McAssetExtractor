# McAssetExtractor

把 Minecraft: Java 版 `assets/objects` 里按 SHA-1 散列存放的资源文件，按 asset index 还原成可读的原始文件名和目录结构。C# + WPF、.NET 8、零第三方 NuGet 依赖，提供中文与英文两个独立版本。

![中文版主界面](docs/screenshot-zh-extract.png)

## 它解决什么问题

Minecraft 把游戏资源按内容寻址存成 `assets/objects/<哈希前2位>/<完整哈希>`，文件名就是哈希、没有扩展名。想知道"哪个文件是标题音乐、哪个是中文语言文件"，只能靠 `assets/indexes/*.json` 反查。这个工具把索引和散列文件对上，直接输出成 `sounds/music/menu/menu1.ogg`、`lang/zh_cn.json` 这样的正常路径。

## 功能

- **全量还原**：遍历 asset index 的全部条目，本地已有则复制、缺失则从 `resources.download.minecraft.net` 下载，可选 SHA-1 校验
- **点对点提取**：按分类（声音与音乐 / 语言 / 字体 / 贴图 / 其他）或关键词过滤，支持 `*` `?` 通配、分号分隔多条件，实时显示命中条数；双击结果行只提取那一条
- **本地化名称**：优先用游戏自带的 `sounds.json` 字幕与 `lang/*.json` 显示中文名称（如"中文语言（zh_cn.json）"），后面用灰色小字标出真实路径
- **多版本支持**：从 Mojang 版本清单获取版本并直接下载对应 asset index
- **版本隔离**：输出可选 `输出目录\<游戏版本>\` 分子文件夹，不同版本互不覆盖
- **多线程**：并发线程数用滑块调节（1–32），本地复制与网络下载同时多路
- **音频转换**：导出后一键把 `.ogg` 转 MP3 / WAV（调用 ffmpeg，缺失时可从 npmmirror 自动下载）
- **界面**：PCL 启动器风格无边框窗口、圆角、自定义标题栏与左侧导航，中英双版本同构

| 转换工具 | 关于页 |
| --- | --- |
| ![转换工具](docs/screenshot-zh-convert.png) | ![关于页](docs/screenshot-zh-about.png) |

英文版：

![English UI](docs/screenshot-en-extract.png)

## 目录结构

```
McAssetExtractor/            中文版（net8.0-windows / WPF）
├── App.xaml(.cs)
├── MainWindow.xaml(.cs)     主窗口：提取页 + 关于页
├── ConvertWindow.xaml(.cs)  音频转换窗口
├── Theme.xaml               PCL 风格样式资源字典
├── RoundedWindow.cs         圆角窗口（Win11 DWM / Win10 SetWindowRgn 双路径）
├── Assets/                  app-icon.png、app.ico
└── Core/                    索引解析、过滤、命名、下载、版本、音频转换等
McAssetExtractor-English/    英文版（同一套结构）
docs/                        截图
```

`Core/` 下各文件职责：`AssetIndex`（读索引）、`LocalAssetIndex`（扫描本地散列并建 HashSet）、`AssetFilter`（关键词/通配过滤）、`PathMapper`（逻辑路径 → 输出路径）、`AssetNaming` + `SoundNameTable`（本地化名称）、`AssetExtractor`（并发复制/下载主流程）、`VersionCatalog`（版本清单与索引下载）、`AudioConverter` + `FfmpegProvider`（ffmpeg 调用与获取）。

## 安装包

不想自己构建，直接装现成的：**[Releases → 下载 McAssetExtractor-Setup-1.0.0.msi](https://github.com/xiaolizi2000/McAssetExtractor/releases/latest)**（约 1.9 MB，仓库根目录也放了一份同名校验一致的副本）。

一次装好中英两个版本，装完即可从桌面或开始菜单启动：

| 项目 | 位置 |
| --- | --- |
| 程序 | `C:\Program Files\McAssetExtractor\`（`zh\`、`en\` 两个子目录） |
| 快捷方式 | 公共桌面 + 开始菜单：`McAssetExtractor（中文）`、`McAssetExtractor (English)` |
| 卸载 | 设置 → 应用 → 已安装的应用 → McAssetExtractor 1.0.0 |

安装为全机器模式（弹一次 UAC），装完所有用户可用。MSI 走 framework-dependent，**目标机需要 .NET 8 Desktop Runtime（x64）**；缺的时候 Windows 会在启动程序时提示。

安装包工程在 [`installer/`](installer/)，用 WiX Toolset v3.14，一条命令重建：

```powershell
pwsh -NoProfile -File .\installer\build.ps1
```

## 构建与运行

需要 .NET 8 SDK。

```powershell
cd McAssetExtractor
dotnet build -c Release -o dist
dist\McAssetExtractor.exe
```

英文版同理：

```powershell
cd McAssetExtractor-English
dotnet build -c Release
bin\Release\net8.0-windows\McAssetExtractorEnglish.exe
```

> 如果本机设了 `Version` 环境变量（某些机器会指向别的 SDK 版本），restore 可能静默失败，先 `$env:Version = $null` 再构建。

## 使用

1. 选 `objects` 目录（默认 `%AppData%\.minecraft\assets\objects`）与 asset index（默认取 `.minecraft\assets\indexes` 里最新的）
2. 选输出目录，按需勾选「保留目录结构 / 校验 SHA-1 / 覆盖已存在」
3. 用分类或搜索框缩小范围（先输入"中文"只看中文本地化文件）
4. 「开始提取」，进度条与日志实时更新，可随时取消
5. 结束后可选「音频转换」把 ogg 转成 MP3 / WAV

## 说明

- 只读取本地已有的游戏文件，或从 Mojang 官方资源服务器下载，不修改原 `.minecraft` 目录
- 图标与截图属于本项目；Minecraft 是 Mojang Studios 的商标，本项目与其无关联
- 音频转换依赖 ffmpeg（LGPL/GPL），由用户自行获取，仓库不包含其二进制

---

## English

McAssetExtractor restores the SHA-1 hashed files under `assets/objects` to their original names and folder structure using the asset index. C# + WPF, .NET 8, no third-party packages, Chinese and English builds with identical layout.

- Restores every index entry: copy when present locally, otherwise download from `resources.download.minecraft.net` with optional SHA-1 verification
- Point-and-pick filtering by category or keyword (`*` `?` wildcards, `;` separated), live hit count, double-click a row to extract just that file
- Readable names taken from the game's own `sounds.json` subtitles and `lang/*.json`, with the raw path shown in small grey text
- Pick any game version, per-version output folders so builds never overwrite each other
- Multi-threaded (1–32) local copy and download
- Optional OGG → MP3 / WAV conversion via ffmpeg

Build with `dotnet build -c Release -o dist` (.NET 8 SDK). Prebuilt setup: see [Releases](https://github.com/xiaolizi2000/McAssetExtractor/releases/latest). Minecraft is a trademark of Mojang Studios; this project is not affiliated with it.
