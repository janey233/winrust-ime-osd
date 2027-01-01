# 编译 winrust-ime-osd.exe（使用 Windows 自带的 .NET Framework 4.x C# 编译器，无需安装 SDK）
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "找不到 csc.exe: $csc" }
$outDir = Join-Path $root 'bin'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$out = Join-Path $outDir 'winrust-ime-osd.exe'
& $csc /nologo /target:winexe /optimize+ /platform:x64 /codepage:65001 "/out:$out" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    (Join-Path $root 'src\ImeOsd.cs')
if ($LASTEXITCODE -ne 0) { throw "csc 编译失败，退出码 $LASTEXITCODE" }
Write-Host "已生成 $out"
