<#
    build.ps1 — 一键重建 McAssetExtractor 安装包（WiX Toolset v3.14）

    依赖：
      - .NET SDK 8 或更高（dotnet）
      - WiX Toolset v3.14（默认 C:\Program Files (x86)\WiX Toolset v3.14\bin）

    产物：
      installer\McAssetExtractor-Setup-1.0.0.msi

    注意：
      - 本机若设置了 Version 环境变量（如 Version=V7.26.22），restore 会静默失败，
        因此脚本第一步先清空 $env:Version。
      - publish 不加 -r（否则会去下载 runtime pack），走 framework-dependent，
        目标机需装 .NET 8 Desktop Runtime。
#>

$ErrorActionPreference = 'Stop'

$root    = Split-Path -Parent $PSScriptRoot          # …\BMAssets
$inst    = $PSScriptRoot                              # …\BMAssets\installer
$wix     = 'C:\Program Files (x86)\WiX Toolset v3.14\bin'
$config  = 'Release'
$msi     = Join-Path $inst 'McAssetExtractor-Setup-1.0.0.msi'

if (-not (Test-Path "$wix\candle.exe")) { throw "找不到 WiX v3.14：$wix" }

# 1) 清理可能占用的进程
Get-Process McAssetExtractor, McAssetExtractorEnglish -ErrorAction SilentlyContinue |
    Stop-Process -Force -ErrorAction SilentlyContinue

# 2) 发布两个语言版本
$env:Version = $null
$zhOut = Join-Path $inst 'payload\zh'
$enOut = Join-Path $inst 'payload\en'
Remove-Item $zhOut, $enOut -Recurse -Force -ErrorAction SilentlyContinue

dotnet publish (Join-Path $root 'McAssetExtractor\McAssetExtractor.csproj') `
    -c $config -o $zhOut --nologo -v:m
if ($LASTEXITCODE -ne 0) { throw "中文版 publish 失败（exit $LASTEXITCODE）" }

dotnet publish (Join-Path $root 'McAssetExtractor-English\McAssetExtractorEnglish.csproj') `
    -c $config -o $enOut --nologo -v:m
if ($LASTEXITCODE -ne 0) { throw "英文版 publish 失败（exit $LASTEXITCODE）" }

# 去掉调试符号，缩小安装包
Get-ChildItem $zhOut, $enOut -Filter *.pdb -ErrorAction SilentlyContinue |
    Remove-Item -Force

# 3) heat 收集文件清单
Push-Location $inst
& "$wix\heat.exe" dir $zhOut -cg ZhFiles -gg -g1 -arch x64 -scom -sreg -sfrag -srd `
    -dr ZH_DIR -var var.ZhPayload -out zh-files.wxs
& "$wix\heat.exe" dir $enOut -cg EnFiles -gg -g1 -arch x64 -scom -sreg -sfrag -srd `
    -dr EN_DIR -var var.EnPayload -out en-files.wxs

# 4) candle：-arch x64 让组件标记为 64 位，避免 ICE80（32 位组件装进 Program Files 64 位目录）
& "$wix\candle.exe" -nologo -arch x64 -ext WixUIExtension `
    "-dZhPayload=$zhOut" "-dEnPayload=$enOut" -out 'obj\' `
    Product.wxs zh-files.wxs en-files.wxs

# 5) light：先删旧 MSI，避免失败时旧文件被误当新产物
Remove-Item $msi -Force -ErrorAction SilentlyContinue
& "$wix\light.exe" -nologo -ext WixUIExtension -cultures:zh-CN -out $msi `
    'obj\Product.wixobj' 'obj\zh-files.wixobj' 'obj\en-files.wixobj' `
    -sice:ICE38 -sice:ICE43 -sice:ICE57 -sice:ICE64 -sice:ICE91
Pop-Location

if (-not (Test-Path $msi)) { throw 'light 未生成 MSI' }
$f = Get-Item $msi
"{0}  ({1:N1} KB)" -f $f.FullName, ($f.Length / 1KB)
