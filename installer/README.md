# Installer (WiX Toolset v3.14)

Windows 安装包工程。产出 **McAssetExtractor-Setup-1.0.0.msi**（约 1.9 MB），一次装好中英两个版本。

## 安装结果

| 项目 | 位置 |
| --- | --- |
| 中文版 | `C:\Program Files\McAssetExtractor\zh\McAssetExtractor.exe` |
| 英文版 | `C:\Program Files\McAssetExtractor\en\McAssetExtractorEnglish.exe` |
| 桌面快捷方式 | `McAssetExtractor（中文）.lnk`、`McAssetExtractor (English).lnk`（公共桌面） |
| 开始菜单 | `McAssetExtractor（中文）`、`McAssetExtractor (English)` |
| 卸载入口 | 设置 → 应用 → 已安装的应用 → **McAssetExtractor 1.0.0** |

安装为**全机器（perMachine）**模式，需要一次 UAC 提权；装完所有用户可用；卸载会清理程序目录、快捷方式与注册表项。

## 运行时要求

framework-dependent 打包（MSI 不含 .NET），目标机需安装 **.NET 8 Desktop Runtime**（x64）。
缺失时程序启动会由 Windows 弹出"需要 .NET"的提示，安装包本身不做拦截——刻意为之：早期版本用 `DirectorySearch + LaunchCondition` 检查运行时，在本机把安装挡成 1603，已移除。

## 重建

```powershell
pwsh -NoProfile -File .\build.ps1
```

脚本流程：`dotnet publish` 两版 → 删 pdb → `heat dir` 生成 `zh-files.wxs` / `en-files.wxs` → `candle -arch x64` → `light` 输出 MSI。

## 文件说明

| 文件 | 作用 |
| --- | --- |
| `Product.wxs` | 主工程：Product/Package/目录树/快捷方式/清理组件/UI |
| `zh-files.wxs`、`en-files.wxs` | `heat` 生成的 payload 清单（每版 4 个组件），勿手改 |
| `License.rtf` | 安装向导中的许可页（MIT + 三条说明） |
| `build.ps1` | 一键重建脚本 |
| `payload\zh`、`payload\en` | `dotnet publish` 输出（构建产物，不入库） |

## 构建过程中踩到的坑（改工程前先读）

1. **ICE80**：`heat` 默认生成 32 位组件，放进 `ProgramFiles64Folder` 下的目录会被 light 拒绝。解法是 `candle -arch x64`（`heat -arch x64` 同步），**不是**抑制 ICE80。
2. **`light -arch x64` 不存在**：`-arch` 只属于 candle，传给 light 会被当成待打包文件，报 `LGHT0103 cannot find the file 'x64'`。
3. **ARPNOMODIFY 与 WixUI_InstallDir 冲突**：UI 库内部已定义该属性，重复声明报 `LGHT0091 Duplicate symbol`。
4. **ICE38 / ICE43 / ICE57 / ICE64 / ICE91 需要抑制**：perMachine 安装 + 指向 Program Files 的非广告快捷方式，这些 per-user/per-machine 混合校验必然报警；快捷方式的实际安装与卸载已实测正常。
5. **light 失败会保留旧 MSI**：脚本里先 `Remove-Item $msi` 再链接，否则会把上一次的产物误当新包发布（曾因此装出"只有快捷方式、没有程序文件"的假成功）。
6. **`$env:Version` 必须先清空**：本机全局 `Version=V7.26.22` 让 `dotnet restore` 静默失败。
7. **不要用 `MSIINSTALLPERUSER=1` / `ALLUSERS=2` 做 perUser**：UAC 合规包里前者被忽略、后者被引擎删除，结果是注册进了 HKCU\...\Installer\Products 但"应用和功能"里没有条目（装了却卸不掉）。

## 实测记录（Windows 11，管理员上下文）

- 安装 `msiexec /i ... /qn` → exit 0，落地 8 个文件（zh 4 + en 4）
- `HKLM\...\Uninstall` 出现 `McAssetExtractor 1.0.0.0 / xiaolizi2000`
- 公共桌面与开始菜单各 2 个快捷方式，目标分别指向两个 exe
- 冷启动 `zh\McAssetExtractor.exe` 正常，窗口标题「Minecraft 资源提取器 — 散列文件还原」
- 卸载 `msiexec /x {4834680B-…} /qn` → exit 0，程序目录、快捷方式、ARP 条目全部清除
