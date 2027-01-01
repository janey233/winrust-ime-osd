# 安装 WinRust Mod「IME Switch Popup」：复制程序与 Mod 文件到用户目录并启动（无需管理员权限）
# 如果 bin\winrust-ime-osd.exe 还不存在，会先用系统自带的 .NET Framework 编译器本地编译。
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exeSrc = Join-Path $root 'bin\winrust-ime-osd.exe'
if (-not (Test-Path -LiteralPath $exeSrc)) {
    & (Join-Path $root 'build.ps1')
}
if (-not (Test-Path -LiteralPath $exeSrc)) { throw "找不到 $exeSrc，编译失败" }

$appDir = Join-Path $env:LOCALAPPDATA 'WinRust\ime-osd'
$modDir = Join-Path $env:APPDATA 'WinRust\mods'
$setDir = Join-Path $modDir 'settings'
New-Item -ItemType Directory -Force -Path $appDir, $setDir | Out-Null

$exeDst = Join-Path $appDir 'winrust-ime-osd.exe'
if (Test-Path -LiteralPath $exeDst) {
    try { & $exeDst --quit | Out-Null } catch { }
    Start-Sleep -Milliseconds 400
}
Copy-Item -LiteralPath $exeSrc -Destination $exeDst -Force
Copy-Item -LiteralPath (Join-Path $root 'mod\ime-switch-osd.txt') -Destination (Join-Path $modDir 'ime-switch-osd.txt') -Force
$iniDst = Join-Path $setDir 'ime-switch-osd.ini'
if (-not (Test-Path -LiteralPath $iniDst)) {
    Copy-Item -LiteralPath (Join-Path $root 'mod\settings\ime-switch-osd.ini') -Destination $iniDst -Force
}
Start-Process -FilePath $exeDst
Write-Host "已安装：$exeDst"
Write-Host "Mod：$(Join-Path $modDir 'ime-switch-osd.txt')"
Write-Host "设置：$iniDst"
