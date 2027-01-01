# 自测：开一个测试窗口并借 AttachThreadInput 把它切成前台，然后向它发送 WM_INPUTLANGCHANGEREQUEST
#（Win+Space 等切换输入法走的就是这条系统路径），验证 winrust-ime-osd 能检测到布局变化并弹出提示卡片。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public class SelftestNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr SetFocus(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
}
"@
[void][SelftestNative]::SetProcessDPIAware()
$shotDir = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'shots'
New-Item -ItemType Directory -Force -Path $shotDir | Out-Null
$log = Join-Path $env:LOCALAPPDATA 'WinRust\ime-osd\osd.log'

function Pump([int]$ms) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $ms) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 }
}

function Shot([string]$name) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $g.Dispose()
    $cw = 1400; $ch = 420
    $rect = New-Object System.Drawing.Rectangle ([int]($b.Width / 2 - $cw / 2)), ([int]($b.Height - $ch)), $cw, $ch
    $crop = $bmp.Clone($rect, $bmp.PixelFormat)
    $crop.Save((Join-Path $shotDir $name), [System.Drawing.Imaging.ImageFormat]::Png)
    $crop.Dispose(); $bmp.Dispose()
}

$form = New-Object System.Windows.Forms.Form
$form.Text = 'IME OSD Selftest'
$form.Size = New-Object System.Drawing.Size(900, 260)
$form.StartPosition = 'CenterScreen'
$form.TopMost = $true
$lbl = New-Object System.Windows.Forms.Label
$lbl.Text = 'IME OSD self-test window'
$lbl.Dock = 'Fill'
$lbl.TextAlign = 'MiddleCenter'
$form.Controls.Add($lbl)
$form.Show()
[System.Windows.Forms.Application]::DoEvents()
$h = $form.Handle
$my = [SelftestNative]::GetCurrentThreadId()
[uint32]$fp = 0
$fg = [SelftestNative]::GetForegroundWindow()
$ft = [SelftestNative]::GetWindowThreadProcessId($fg, [ref]$fp)
[void][SelftestNative]::AttachThreadInput($my, $ft, $true)
[void][SelftestNative]::ShowWindow($h, 9)
[void][SelftestNative]::BringWindowToTop($h)
[void][SelftestNative]::SetForegroundWindow($h)
[void][SelftestNative]::SetFocus($h)
[void][SelftestNative]::AttachThreadInput($my, $ft, $false)
Pump 500
[System.Windows.Forms.Application]::DoEvents()
Write-Output ("foreground is test form: {0}" -f ([SelftestNative]::GetForegroundWindow() -eq $h))

# 切到 ENG
[void][SelftestNative]::PostMessage($h, 0x0050, [IntPtr]::Zero, [IntPtr]0x04090409)
Pump 800
Shot 'live-eng.png'
Pump 1400

# 切回中文
[void][SelftestNative]::PostMessage($h, 0x0050, [IntPtr]::Zero, [IntPtr]0x08040804)
Pump 800
Shot 'live-zh.png'
Pump 1200

$form.Close()
$form.Dispose()
Write-Output '--- log ---'
Get-Content -LiteralPath $log -Encoding utf8 | Select-Object -Last 8

