<#
.SYNOPSIS
    LlamaLauncher 一键构建脚本：编译发布带版本号的单文件程序到 launcher\dist\，并在外层根目录更新快捷方式。
.EXAMPLE
    .\build.ps1
    .\build.ps1 -Version 1.0.1
    .\build.ps1 -SelfContained
    .\build.ps1 -Clean
#>
[CmdletBinding()]
param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$Version = "",
    [switch]$SelfContained,
    [switch]$Clean,
    [switch]$NoRestore,
    [switch]$NoShortcut
)

$ErrorActionPreference = "Stop"

$LauncherDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RootDir     = Split-Path -Parent $LauncherDir
$ProjectFile = Join-Path $LauncherDir "src\LlamaLauncher.csproj"
$DistDir     = Join-Path $LauncherDir "dist"
$BuildDir    = Join-Path $LauncherDir ".build"
$ShortcutPath = Join-Path $RootDir "LlamaLauncher.lnk"

if (-not (Test-Path $ProjectFile)) {
    throw "未找到项目文件：$ProjectFile"
}

# 读取版本号（优先使用 -Version 参数，否则从 .csproj 的 <Version> 读取）
if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$csprojXml = Get-Content -Raw -Encoding UTF8 $ProjectFile
    $Version = ($csprojXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($Version)) {
        $Version = "1.0.0"
    }
}
$Version = $Version.Trim().TrimStart("v", "V")

$ExeName      = "LlamaLauncher-v$Version-$Runtime.exe"
$RawExePath   = Join-Path $DistDir "LlamaLauncher.exe"
$FinalExePath = Join-Path $DistDir $ExeName

Write-Host "========================================" -ForegroundColor Cyan
Write-Host " LlamaLauncher 一键构建与发布" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan
Write-Host "项目文件 : $ProjectFile"
Write-Host "版本号   : v$Version ($Configuration / $Runtime, SelfContained=$($SelfContained.IsPresent))"
Write-Host "产物路径 : $FinalExePath"
Write-Host ""

$running = Get-Process | Where-Object { $_.ProcessName -like "LlamaLauncher*" }
if ($running) {
    Write-Warning "检测到正在运行的 LlamaLauncher 进程（PID: $($running.Id -join ', ')），请先退出后再重新构建以免文件被占用。"
}

if ($Clean) {
    Write-Host "[1/3] 清理旧构建缓存与产物..." -ForegroundColor Yellow
    if (Test-Path $BuildDir) { Remove-Item -Recurse -Force $BuildDir }
    if (Test-Path $DistDir) { Remove-Item -Recurse -Force $DistDir }
}

New-Item -ItemType Directory -Force -Path $DistDir | Out-Null

Write-Host "[2/3] 编译并发布单文件可执行程序..." -ForegroundColor Yellow
$scValue = if ($SelfContained) { "true" } else { "false" }
$publishArgs = @(
    "publish", $ProjectFile,
    "-c", $Configuration,
    "-r", $Runtime,
    "--self-contained", $scValue,
    "-p:Version=$Version",
    "-p:PublishSingleFile=true",
    "-p:DebugType=none",
    "-p:DebugSymbols=false",
    "-o", $DistDir
)
if ($NoRestore) {
    $publishArgs += "--no-restore"
}

& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish 失败（退出码 $LASTEXITCODE）。"
}

if (-not (Test-Path $RawExePath)) {
    throw "发布完成但未找到基础输出文件：$RawExePath"
}

if (Test-Path $FinalExePath) {
    Remove-Item -Force $FinalExePath
}
Move-Item -Path $RawExePath -Destination $FinalExePath -Force

# 清理根目录遗留的旧版直接发布 exe（避免与快捷方式混淆）
$legacyRootExe = Join-Path $RootDir "LlamaLauncher.exe"
if (Test-Path $legacyRootExe) {
    Remove-Item -Force $legacyRootExe
}

if (-not $NoShortcut) {
    Write-Host "[3/3] 创建/更新外层快捷方式..." -ForegroundColor Yellow
    $wsh = New-Object -ComObject WScript.Shell
    $shortcut = $wsh.CreateShortcut($ShortcutPath)
    $shortcut.TargetPath = $FinalExePath
    $shortcut.WorkingDirectory = $RootDir
    $shortcut.IconLocation = "$FinalExePath,0"
    $shortcut.Description = "LlamaLauncher v$Version — Windows 原生 llama.cpp 启动管理器"
    $shortcut.Save()
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($shortcut) | Out-Null
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($wsh) | Out-Null
}

$exeInfo = Get-Item $FinalExePath
$sizeDisplay = if ($exeInfo.Length -ge 1MB) {
    "{0:N2} MB" -f ($exeInfo.Length / 1MB)
} else {
    "{0:N1} KB" -f ($exeInfo.Length / 1KB)
}

Write-Host ""
Write-Host "构建成功！" -ForegroundColor Green
Write-Host "  发布产物: $FinalExePath ($sizeDisplay)"
if (-not $NoShortcut) {
    Write-Host "  快捷方式: $ShortcutPath"
}