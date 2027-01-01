# IME Switch Popup for WinRust

A WinRust mod plus a tiny helper (`winrust-ime-osd.exe`) that brings back the Windows input-method switch popup. WinRust replaces the taskbar, so the stock "中 / 英 / ENG" flyout that Windows shows when you press `Win+Space`, `Ctrl+Shift` or `Shift` is gone. This mod shows a small rounded card above the WinRust taskbar whenever the input method or its 中/英 mode changes.

- Designed for Microsoft IMEs (Pinyin, Wubi, Bopomofo) and third-party IMEs such as Sogou (搜狗拼音), QQ Pinyin, Baidu Pinyin, WeChat Pinyin and Rime. Tested with Sogou Pinyin and the Microsoft IMEs; other installed TSF / IMM32 input methods use the same generic path.
- Shows the real IME name (read from the Windows TSF registry, e.g. "搜狗拼音输入法") plus 中文模式 / 英文模式.
- Layouts such as English (US), Japanese, Korean and other keyboard layouts show a language badge (`ENG`, `あ`, `한`, ...).
- Follows the WinRust taskbar: top, bottom, left or right, with a glass-like card matching the WinRust look.
- No admin rights, no installer, no dependencies (uses the .NET Framework 4.x that ships with Windows).

## Screenshots

![Sogou Pinyin popup](screenshots/sogou.png)

_Switching to Sogou Pinyin on a WinRust taskbar - the card sits right above the bar._

| English (US) | Traditional Chinese |
|---|---|
| ![English](screenshots/english.png) | ![Traditional Chinese](screenshots/traditional-chinese.png) |

## Install

1. Download this repository (Code -> Download ZIP) and unpack it anywhere.
2. Double-click `install.cmd` (or run `powershell -ExecutionPolicy Bypass -File install.ps1`).
   It compiles `winrust-ime-osd.exe` locally with the C# compiler that comes with Windows, copies it to `%LOCALAPPDATA%\WinRust\ime-osd\`, installs the mod to `%APPDATA%\WinRust\mods\ime-switch-osd.txt` and starts it.
3. WinRust loads the mod at the next start (or right away if you enable **IME Switch Popup** in the mod store / search card). On every logon the mod starts the helper automatically.

## Commands in WinRust search / mod store

- `IME Switch Popup: test` - show the card once with the current input method
- `IME Switch Popup: settings` - open the settings file
- `IME Switch Popup: stop` - stop the background helper

## Settings

`%APPDATA%\WinRust\mods\settings\ime-switch-osd.ini`

| Key | Default | Meaning |
|---|---|---|
| `enabled` | `on` | Turn the popup on or off |
| `duration_ms` | `1600` | How long the card stays (400 - 10000) |
| `size` | `100` | Card size in percent (60 - 220) |
| `position` | `auto` | `auto` (follows the WinRust bar), `bottom`, `top`, `center` |
| `offset` | `0` | Extra pixel offset towards the screen center |
| `show_window_switch` | `off` | Also pop when switching to a window that uses another input method |
| `show_ime_name` | `on` | Show the IME name on the card (off = only the language) |

## How it works

- Polls the foreground window's keyboard layout (`GetKeyboardLayout`) and the IME 中/英 state (`WM_IME_CONTROL` -> `IMC_GETOPENSTATUS` / `IMC_GETCONVERSIONMODE`, which third-party IMEs answer through their IMM32-compatible IME window).
- Reads the input method name from the current user's enabled input list (`HKCU\Control Panel\International\User Profile`) and the TSF registration (`HKLM\SOFTWARE\Microsoft\CTF\TIP\...\LanguageProfile`), so Sogou, QQ, Baidu, WeChat, Microsoft Pinyin and others are all named automatically, without hard-coding.
- Draws a per-pixel transparent layered window (`UpdateLayeredWindow`) with fade in/out, placed inside the WinRust topbar.
- Log: `%LOCALAPPDATA%\WinRust\ime-osd\osd.log`

## Build from source

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Uses `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`; no SDK required.

## Files

- `src/ImeOsd.cs` - the whole helper (C# 5, WinForms + GDI+)
- `mod/ime-switch-osd.txt` - WinRust command mod (startup + commands)
- `mod/settings/ime-switch-osd.ini` - settings template
- `build.ps1`, `install.ps1`, `install.cmd`, `selftest.ps1`

