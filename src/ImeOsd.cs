// winrust-ime-osd —— 为 WinRust 找回「输入法切换提示弹窗」的本地小助手
// 由 WinRust 的命令型 Mod（ime-switch-osd.txt）在登录时拉起，普通用户权限运行。
// 原理：每 90ms 读取前台窗口线程的键盘布局（HKL）与中文输入法的中/英模式，
// 变化时在 WinRust 任务栏内侧弹出一张圆角提示卡片（与 WinRust 的玻璃风格接近）。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WinRustImeOsd
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int CX, CY; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter;
            public uint biClrUsed, biClrImportant;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct RGBQUAD { public byte Blue, Green, Red, Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public RGBQUAD bmiColors; }

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint idThread);
        [DllImport("imm32.dll")] public static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr hSection, uint offset);
        [DllImport("user32.dll")]
        public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string windowTitle);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int SHLoadIndirectString(string source, StringBuilder output, int cchOut, IntPtr reserved);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern uint ExtractIconExW(string lpszFile, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);
    }

    // ---------------- 配置 ----------------
    class Cfg
    {
        public bool Enabled = true;
        public int DurationMs = 1600;
        public int Size = 100;
        public string Position = "auto";   // auto | bottom | top | center
        public int Offset = 0;
        public bool ShowImeName = true;

        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"WinRust\mods\settings"); } }
        public static string FilePath { get { return Path.Combine(Dir, "ime-switch-osd.ini"); } }

        const string Template =
            "# IME Switch Popup（winrust-ime-osd）设置。改完保存即可，下一次弹出时生效，无需重启。\r\n" +
            "#\r\n" +
            "# 是否启用：on / off\r\n" +
            "enabled = on\r\n" +
            "\r\n" +
            "# 每次弹出停留多久，毫秒（400 - 10000）\r\n" +
            "duration_ms = 1600\r\n" +
            "\r\n" +
            "# 卡片大小百分比（60 - 220）\r\n" +
            "size = 100\r\n" +
            "\r\n" +
            "# 弹出位置：auto = 自动贴着 WinRust 任务栏；bottom = 屏幕底部；top = 屏幕顶部；center = 屏幕正中\r\n" +
            "position = auto\r\n" +
            "\r\n" +
            "# 在默认位置基础上额外偏移的像素，正数更靠屏幕中间，负数更靠边缘\r\n" +
            "offset = 0\r\n" +
            "\r\n" +
            "# 切换窗口（任务栏、Alt+Tab、点击其他窗口）始终不会弹出本提示\r\n" +
            "\r\n" +
            "# 在卡片上显示输入法名称（如 搜狗拼音输入法、微软拼音），关闭后只显示语言：on / off\r\n" +
            "show_ime_name = on\r\n";

        public static void EnsureFile()
        {
            if (File.Exists(FilePath)) return;
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, Template, new UTF8Encoding(false));
        }

        public static Cfg Load()
        {
            Cfg c = new Cfg();
            try
            {
                if (!File.Exists(FilePath)) return c;
                string[] lines = File.ReadAllLines(FilePath, Encoding.UTF8);
                foreach (string raw in lines)
                {
                    string line = raw.Trim().TrimStart('\uFEFF');
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    int n;
                    if (k == "enabled") c.Enabled = (v == "on" || v == "1" || v == "true" || v == "yes");
                    else if (k == "duration_ms") { if (int.TryParse(v, out n)) c.DurationMs = Math.Max(400, Math.Min(10000, n)); }
                    else if (k == "size") { if (int.TryParse(v, out n)) c.Size = Math.Max(60, Math.Min(220, n)); }
                    else if (k == "offset") { if (int.TryParse(v, out n)) c.Offset = Math.Max(-400, Math.Min(400, n)); }
                    else if (k == "position") c.Position = v.ToLowerInvariant();
                    else if (k == "show_ime_name") c.ShowImeName = (v == "on" || v == "1" || v == "true" || v == "yes");
                }
            }
            catch { }
            return c;
        }
    }

    // ---------------- 日志 ----------------
    static class Log
    {
        static readonly string DirPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"WinRust\ime-osd");
        static readonly string FilePath = Path.Combine(DirPath, "osd.log");
        static readonly object Gate = new object();

        public static void Init()
        {
            try { Directory.CreateDirectory(DirPath); File.WriteAllText(FilePath, "", new UTF8Encoding(false)); } catch { }
        }

        public static void Write(string line)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(DirPath);
                    FileInfo fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 131072) File.WriteAllText(FilePath, "", new UTF8Encoding(false));
                    File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + line + "\r\n", new UTF8Encoding(false));
                }
            }
            catch { }
        }
    }

    // ---------------- 输入法描述 ----------------
    class LayoutTexts
    {
        public string Glyph;
        public string Title;
        public string Sub;
        public Color ColorTop;
        public Color ColorBottom;
        public ImeProfile Ime;
    }

    // ---------------- 已启用的输入法档案（名称、图标、是否第三方） ----------------
    class ImeProfile
    {
        public string Name;
        public string Clsid;
        public string ProfileGuid;
        public int LangId;
        public string IconFile;
        public int IconIndex;
        public bool IsThirdParty;
    }

    // ---------------- 输入法名称（支持所有已安装的 TSF 输入法：微软拼音、搜狗、QQ、百度等） ----------------
    static class ImeCatalog
    {
        static readonly Dictionary<int, ImeProfile> Cache = new Dictionary<int, ImeProfile>();
        static readonly Dictionary<int, long> Stamp = new Dictionary<int, long>();

        // Windows 自带的 TSF 输入法 / 键盘布局的 CLSID；不在表里的都按第三方输入法处理
        static readonly HashSet<string> BuiltIn = new HashSet<string>(new string[]
        {
            "81d4e9c9-1d3b-41bc-9e6c-4b40bf79e35e", // Microsoft Pinyin
            "6a498709-e00b-4c45-a018-8f9e4081ae40", // Microsoft Wubi
            "531fdebf-9b4c-4a43-a2aa-960e8fcdc732", // Microsoft Changjie / Quick
            "b115690a-ea02-48d5-a231-e3578d2fdf80", // Microsoft Bopomofo
            "03b5835f-f03c-411b-9ce2-aa23e1171e36", // Microsoft Japanese IME
            "a028ae76-01b1-46c2-99c4-acd9858ae02f", // Microsoft Korean IME
            "a1e2b86b-924a-4d43-80f6-8a820df7190f", // Microsoft Old Hangul
            "e429b25a-e5d3-4d1f-9be3-0c608477e3a1", // TableTextService
            "8613e14c-d0c0-4161-ac0f-1dd2563286bc", // Tablet PC Correction
            "f25e9f57-2fc8-4eb3-a41a-cce5f08541e6", // Tablet PC Text Insertion
            "7c472071-36a7-4709-88cc-859513e583a9", // TableTextService (Amharic)
            "81ea0a17-aa39-455b-ba20-ea79a8f98966", // Indic phonetic IMEs
            "c2cb2cf0-af47-413e-9780-8bc3a3c16068", // Vietnamese IME
            "fa445657-9379-11d6-b41a-00065b83ee53", // Ink Correction
            "dcbd6fa8-032f-11d3-b5b1-00c04fc324a1", // Speech Recognition
            "0000897b-83df-4b96-be07-0fb58b01c4a4",
            "07eb03d6-b001-41df-9192-bf9b841ee71f",
            "78cb5b0e-26ed-4fcc-854c-77e8f3d1aa80",
            "ae6be008-07fb-400d-8beb-337a64f7051f",
            "c1ee01f2-b3b6-4a6a-9ddd-e988c088ec82",
            "cc43af26-60c3-4612-b58d-27a07a40e90b",
            "f89e9e58-bd2f-4008-9ac2-0f816c09f4ee"
        });

        /// <summary>返回该语言下当前唯一启用的输入法档案；未安装/同时启用多个导致无法确定时返回 null。</summary>
        public static ImeProfile Find(int langId)
        {
            long now = Environment.TickCount;
            lock (Cache)
            {
                long stamp;
                if (Stamp.TryGetValue(langId, out stamp))
                {
                    long age = unchecked(now - stamp);
                    if (age >= 0 && age < 30000)
                    {
                        ImeProfile hit;
                        return Cache.TryGetValue(langId, out hit) ? hit : null;
                    }
                }
            }
            ImeProfile profile = Resolve(langId);
            lock (Cache) { Cache[langId] = profile; Stamp[langId] = now; }
            return profile;
        }

        static ImeProfile Resolve(int langId)
        {
            try
            {
                string prefix = langId.ToString("X4") + ":";
                string clsid = null, profile = null;
                int count = 0;
                // 当前用户启用的输入法列表：<BCP-47 语言>\0804:{CLSID}{GUID} = 1
                using (RegistryKey up = Registry.CurrentUser.OpenSubKey(@"Control Panel\International\User Profile"))
                {
                    if (up == null) return null;
                    foreach (string sub in up.GetSubKeyNames())
                    {
                        using (RegistryKey k = up.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            foreach (string vn in k.GetValueNames())
                            {
                                if (vn.Length <= prefix.Length || string.Compare(vn, 0, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;
                                object val = k.GetValue(vn);
                                try { if (Convert.ToInt64(val) == 0) continue; } catch { }
                                string rest = vn.Substring(prefix.Length); // {CLSID}{GUID}，纯键盘布局没有花括号
                                int c1 = rest.IndexOf('}');
                                if (rest.Length < 3 || rest[0] != '{' || c1 < 0) continue;
                                string tail = rest.Substring(c1 + 1);
                                if (tail.Length < 3 || tail[0] != '{' || tail[tail.Length - 1] != '}') continue;
                                count++;
                                if (count > 1) break;
                                clsid = rest.Substring(1, c1 - 1);
                                profile = tail.Substring(1, tail.Length - 2);
                            }
                        }
                        if (count > 1) break;
                    }
                }
                if (count != 1 || clsid == null || profile == null) return null;
                return ReadProfile(clsid, langId, profile);
            }
            catch { return null; }
        }

        static ImeProfile ReadProfile(string clsid, int langId, string profile)
        {
            // TSF 注册表：HKLM（或 HKCU）\SOFTWARE\Microsoft\CTF\TIP\{CLSID}\LanguageProfile\0x00000804\{GUID}
            string regPath = string.Format(@"SOFTWARE\Microsoft\CTF\TIP\{{{0}}}\LanguageProfile\0x{1:X8}\{{{2}}}", clsid, langId, profile);
            RegistryKey[] roots = new RegistryKey[] { Registry.CurrentUser, Registry.LocalMachine };
            ImeProfile info = null;
            foreach (RegistryKey root in roots)
            {
                try
                {
                    using (RegistryKey k = root.OpenSubKey(regPath))
                    {
                        if (k == null) continue;
                        if (info == null)
                        {
                            info = new ImeProfile();
                            info.Clsid = NormalizeGuid(clsid);
                            info.ProfileGuid = NormalizeGuid(profile);
                            info.LangId = langId;
                            info.IsThirdParty = !BuiltIn.Contains(info.Clsid);
                        }
                        if (info.Name == null) info.Name = Normalize(k.GetValue("Description") as string);
                        if (string.IsNullOrEmpty(info.IconFile))
                        {
                            string icon = k.GetValue("IconFile") as string;
                            if (icon != null)
                            {
                                icon = Environment.ExpandEnvironmentVariables(icon.Trim().Trim('"'));
                                if (icon.StartsWith("@", StringComparison.Ordinal)) icon = icon.Substring(1);
                                if (icon.Length > 0 && icon.IndexOf('%') < 0) info.IconFile = icon;
                            }
                            object idx = k.GetValue("IconIndex");
                            int n;
                            if (idx != null && int.TryParse(Convert.ToString(idx), out n)) info.IconIndex = n;
                        }
                    }
                }
                catch { }
            }
            return info;
        }

        static string NormalizeGuid(string s)
        {
            return (s ?? "").Trim().Trim('{', '}').ToLowerInvariant();
        }

        static string Normalize(string desc)
        {
            if (string.IsNullOrEmpty(desc)) return null;
            desc = desc.Trim();
            if (desc.Length == 0) return null;
            if (desc[0] == '@') // MUI 间接字符串，如 @C:\Windows\system32\input.dll,-5111
            {
                try
                {
                    StringBuilder sb = new StringBuilder(256);
                    if (Native.SHLoadIndirectString(desc, sb, sb.Capacity, IntPtr.Zero) == 0)
                    {
                        string s = sb.ToString().Trim();
                        if (s.Length > 0) return s;
                    }
                }
                catch { }
                return null;
            }
            if (desc.IndexOf(".dll", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            return desc;
        }
    }

    // ---------------- 第三方输入法图标（从 TSF 注册的 IconFile / IconIndex 提取并缓存） ----------------
    static class ImeIcons
    {
        static readonly Dictionary<string, Bitmap> Cache = new Dictionary<string, Bitmap>();
        static readonly Dictionary<string, long> Failed = new Dictionary<string, long>();

        public static Bitmap Get(ImeProfile profile)
        {
            if (profile == null || !profile.IsThirdParty || string.IsNullOrEmpty(profile.IconFile)) return null;
            string key = profile.Clsid + "|" + profile.IconFile + "|" + profile.IconIndex;
            long now = Environment.TickCount;
            lock (Cache)
            {
                Bitmap hit;
                if (Cache.TryGetValue(key, out hit)) return hit;
                long stamp;
                if (Failed.TryGetValue(key, out stamp))
                {
                    long age = unchecked(now - stamp);
                    if (age >= 0 && age < 30000) return null;
                }
            }
            Bitmap bmp = Extract(profile.IconFile, profile.IconIndex);
            lock (Cache)
            {
                if (bmp != null) { Cache[key] = bmp; Failed.Remove(key); }
                else Failed[key] = now;
            }
            return bmp;
        }

        static Bitmap Extract(string file, int index)
        {
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return null;
                Bitmap bmp = ExtractAt(file, index);
                if (bmp == null && index != 0) bmp = ExtractAt(file, 0);
                return bmp;
            }
            catch { return null; }
        }

        static Bitmap ExtractAt(string file, int index)
        {
            IntPtr large = IntPtr.Zero, small = IntPtr.Zero;
            try
            {
                uint n = Native.ExtractIconExW(file, index, out large, out small, 1);
                if (large == IntPtr.Zero)
                {
                    if (small == IntPtr.Zero) return null;
                    large = small;
                    small = IntPtr.Zero;
                }
                using (Icon ic = Icon.FromHandle(large))
                    return ic.ToBitmap();
            }
            finally
            {
                if (large != IntPtr.Zero) Native.DestroyIcon(large);
                if (small != IntPtr.Zero) Native.DestroyIcon(small);
            }
        }
    }

    static class ImeInfo
    {
        static bool HasCjk(string s)
        {
            foreach (char ch in s) if ((ch >= 0x2E80 && ch <= 0x9FFF) || (ch >= 0xF900 && ch <= 0xFAFF)) return true;
            return false;
        }

        /// <summary>把键盘布局 HKL 与 IME 模式翻译成卡片上的文字。mode: 1=中文态, 0=英文态, -1=未知。</summary>
        public static LayoutTexts Describe(IntPtr hkl, int mode, bool showImeName)
        {
            long raw = hkl.ToInt64();
            ushort langId = (ushort)(raw & 0xFFFF);
            int primary = langId & 0x3FF;
            string cultureName = "";
            try { cultureName = new CultureInfo(langId).DisplayName; } catch { }
            if (string.IsNullOrEmpty(cultureName)) cultureName = "输入法";
            ImeProfile prof = ImeCatalog.Find(langId);

            if (primary == 0x04) // 中文
            {
                bool native = mode != 0; // 未知时按中文态显示
                string imeName = (prof != null && prof.Name != null && showImeName) ? prof.Name : null;
                string modeText = native ? "中文模式" : "英文模式";
                LayoutTexts t = new LayoutTexts();
                t.Glyph = native ? "中" : "英";
                t.Ime = prof;
                if (imeName != null && HasCjk(imeName))
                {
                    // 第三方或系统中文输入法：标题直接显示输入法名字（如 搜狗拼音输入法）
                    t.Title = imeName;
                    t.Sub = modeText;
                }
                else
                {
                    t.Title = cultureName;
                    t.Sub = imeName != null ? modeText + " · " + imeName : modeText;
                }
                t.ColorTop = native ? Color.FromArgb(255, 82, 150, 255) : Color.FromArgb(255, 110, 124, 146);
                t.ColorBottom = native ? Color.FromArgb(255, 42, 102, 228) : Color.FromArgb(255, 70, 83, 102);
                return t;
            }
            if (primary == 0x11) { LayoutTexts t = Other("あ", cultureName, "日文输入", Color.FromArgb(255, 141, 124, 255), Color.FromArgb(255, 92, 72, 220)); if (prof != null && prof.IsThirdParty) t.Ime = prof; return t; }
            if (primary == 0x12) { LayoutTexts t = Other("한", cultureName, "韩文输入", Color.FromArgb(255, 141, 124, 255), Color.FromArgb(255, 92, 72, 220)); if (prof != null && prof.IsThirdParty) t.Ime = prof; return t; }

            string code = "A";
            if (primary == 0x09) code = "ENG";
            else
            {
                try
                {
                    string two = new CultureInfo(langId).TwoLetterISOLanguageName;
                    if (!string.IsNullOrEmpty(two) && two != "iv") code = two.ToUpperInvariant();
                }
                catch { }
            }
            LayoutTexts other = Other(code, cultureName, "键盘布局", Color.FromArgb(255, 110, 124, 146), Color.FromArgb(255, 66, 79, 100));
            if (prof != null && prof.IsThirdParty) other.Ime = prof;
            return other;
        }

        static LayoutTexts Other(string glyph, string title, string sub, Color top, Color bottom)
        {
            LayoutTexts t = new LayoutTexts();
            t.Glyph = glyph; t.Title = title; t.Sub = sub; t.ColorTop = top; t.ColorBottom = bottom;
            return t;
        }

        static int QueryImeWindow(IntPtr hwnd)
        {
            try
            {
                IntPtr ime = Native.ImmGetDefaultIMEWnd(hwnd);
                if (ime == IntPtr.Zero) return -1;
                IntPtr open, conv;
                bool openOk = Native.SendMessageTimeoutW(ime, 0x0283, (IntPtr)0x005, IntPtr.Zero, 0x0002, 40, out open) != IntPtr.Zero;
                bool convOk = Native.SendMessageTimeoutW(ime, 0x0283, (IntPtr)0x001, IntPtr.Zero, 0x0002, 40, out conv) != IntPtr.Zero;
                if (!openOk && !convOk) return -1;
                if (openOk && open == IntPtr.Zero) return 0;          // IME 关闭 = 英文
                if (convOk) return ((conv.ToInt64() & 1) != 0) ? 1 : 0; // IME_CMODE_NATIVE
                return openOk ? 1 : -1;
            }
            catch { return -1; }
        }

        /// <summary>查询 IME 中/英状态：1 = 中文态，0 = 英文态，-1 = 查不到。</summary>
        public static int QueryMode(IntPtr fg, IntPtr hkl)
        {
            try
            {
                ushort langId = (ushort)(hkl.ToInt64() & 0xFFFF);
                int primary = langId & 0x3FF;
                if (primary != 0x04 && primary != 0x11 && primary != 0x12) return -1;
                int r = QueryImeWindow(fg);
                if (r != -1) return r;
                // UWP 应用的外层框架窗口本身没有 IME 窗口，退到内部 CoreWindow 再查
                IntPtr child = Native.FindWindowEx(fg, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                if (child != IntPtr.Zero) return QueryImeWindow(child);
                return -1;
            }
            catch { return -1; }
        }

        public static float DpiScaleFor(IntPtr window)
        {
            try
            {
                IntPtr mon = Native.MonitorFromWindow(window, 2);
                uint dx, dy;
                if (mon != IntPtr.Zero && Native.GetDpiForMonitor(mon, 0, out dx, out dy) == 0 && dx > 0) return dx / 96f;
            }
            catch { }
            return 1.0f;
        }
    }

    // ---------------- 卡片绘制 ----------------
    static class OsdRenderer
    {
        static int R(float v) { return (int)Math.Round(v); }

        static GraphicsPath RoundedRect(RectangleF r, float rad)
        {
            float d = rad * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static string PickFamily(params string[] names)
        {
            foreach (string n in names)
            {
                try { using (FontFamily f = new FontFamily(n)) { return n; } } catch { }
            }
            return "Segoe UI";
        }

        /// <summary>把一次切换渲染成带阴影的 ARGB 位图，shadowPad 为四周留给阴影的透明边。</summary>
        public static Bitmap Compose(LayoutTexts lt, int sizePercent, float dpiScale, out int shadowPad)
        {
            float s = dpiScale * (sizePercent / 100f);
            string family = PickFamily("Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI");
            int glyphLen = lt.Glyph == null ? 0 : lt.Glyph.Length;
            float glyphPx = glyphLen <= 1 ? 34f * s : (glyphLen == 2 ? 30f * s : 20f * s);

            int box = R(62f * s);
            int padX = R(24f * s), padY = R(15f * s), gapX = R(16f * s), gapY = R(3f * s);
            shadowPad = R(24f * s);

            int cardW, cardH;
            float titleH, subH, titleW, subW;
            using (Font fT = new Font(family, 17f * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font fS = new Font(family, 13f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (Bitmap tmp = new Bitmap(1, 1, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(tmp))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                using (StringFormat sf = StringFormat.GenericTypographic)
                {
                    sf.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
                    SizeF mt = g.MeasureString(lt.Title, fT, 4000, sf);
                    SizeF ms = g.MeasureString(lt.Sub, fS, 4000, sf);
                    titleW = mt.Width; titleH = mt.Height;
                    subW = ms.Width; subH = ms.Height;
                }
                int textW = R(Math.Max(titleW, subW)) + R(8f * s);
                float blockH = titleH + gapY + subH;
                cardW = Math.Max(padX * 2 + box + gapX + textW, R(204f * s));
                cardH = Math.Max(box + padY * 2, padY * 2 + (int)Math.Ceiling(blockH));
            }

            Bitmap bmp = new Bitmap(cardW + shadowPad * 2, cardH + shadowPad * 2, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;

                RectangleF card = new RectangleF(shadowPad, shadowPad, cardW, cardH);
                float radius = Math.Min(18f * s, card.Height / 2f);

                // 柔和阴影
                for (int i = 0; i < 8; i++)
                {
                    float grow = (i + 1) * 1.6f * s;
                    RectangleF rr = RectangleF.Inflate(card, grow * 0.7f, grow);
                    rr.Offset(0, 4f * s);
                    using (GraphicsPath sp = RoundedRect(rr, radius + grow))
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(9 - i, 0, 0, 0)))
                        g.FillPath(sb, sp);
                }

                // 卡片底
                using (GraphicsPath path = RoundedRect(card, radius))
                {
                    using (LinearGradientBrush bg = new LinearGradientBrush(
                        new RectangleF(card.X - 1, card.Y - 1, card.Width + 2, card.Height + 2),
                        Color.FromArgb(247, 37, 41, 51), Color.FromArgb(247, 22, 25, 32), 90f))
                        g.FillPath(bg, path);
                    using (Pen border = new Pen(Color.FromArgb(38, 255, 255, 255), Math.Max(1f, 1f * s)))
                        g.DrawPath(border, path);
                }

                // 左侧徽标
                RectangleF badge = new RectangleF(shadowPad + padX, shadowPad + (cardH - box) / 2f, box, box);
                using (GraphicsPath path = RoundedRect(badge, 15f * s))
                using (LinearGradientBrush bg = new LinearGradientBrush(
                    new RectangleF(badge.X - 1, badge.Y - 1, badge.Width + 2, badge.Height + 2),
                    lt.ColorTop, lt.ColorBottom, 90f))
                    g.FillPath(bg, path);

                // 第三方输入法：在语言图标右下角挂一个小圆，显示该输入法自己的图标
                Bitmap imeIcon = (lt.Ime != null && lt.Ime.IsThirdParty) ? ImeIcons.Get(lt.Ime) : null;
                RectangleF glyphRect = badge;
                if (imeIcon != null) glyphRect.Offset(-2f * s, -2f * s);

                using (Font fG = new Font(family, glyphPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush white = new SolidBrush(Color.FromArgb(255, 255, 255, 255)))
                using (StringFormat sfC = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(lt.Glyph, fG, white, glyphRect, sfC);

                if (imeIcon != null) DrawImeBadge(g, badge, imeIcon, s);

                // 右侧两行文字
                float textX = shadowPad + padX + box + gapX;
                float blockH = titleH + gapY + subH;
                float textY = shadowPad + (cardH - blockH) / 2f - 1f * s;
                using (Font fT = new Font(family, 17f * s, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fS = new Font(family, 13f * s, FontStyle.Regular, GraphicsUnit.Pixel))
                using (SolidBrush bT = new SolidBrush(Color.FromArgb(255, 245, 247, 251)))
                using (SolidBrush bS = new SolidBrush(Color.FromArgb(255, 158, 168, 184)))
                using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap })
                {
                    g.DrawString(lt.Title, fT, bT, new PointF(textX, textY), sf);
                    g.DrawString(lt.Sub, fS, bS, new PointF(textX, textY + titleH + gapY), sf);
                }
            }
            return bmp;
        }

        /// <summary>在语言徽标右下角画一个挂靠的小圆徽章，里面是第三方输入法自己的图标。</summary>
        static void DrawImeBadge(Graphics g, RectangleF badge, Bitmap icon, float s)
        {
            float d = 25f * s;
            float cx = badge.Right - 2.5f * s;
            float cy = badge.Bottom - 2.5f * s;
            RectangleF outer = new RectangleF(cx - d / 2f, cy - d / 2f, d, d);
            RectangleF ring = RectangleF.Inflate(outer, 2.2f * s, 2.2f * s);

            using (SolidBrush ringBrush = new SolidBrush(Color.FromArgb(255, 25, 28, 37)))
                g.FillEllipse(ringBrush, ring);
            using (SolidBrush back = new SolidBrush(Color.FromArgb(255, 247, 249, 253)))
                g.FillEllipse(back, outer);

            using (GraphicsPath clip = new GraphicsPath())
            {
                clip.AddEllipse(outer);
                GraphicsState state = g.Save();
                try
                {
                    g.SetClip(clip, CombineMode.Intersect);
                    float inset = 2.6f * s;
                    g.DrawImage(icon, RectangleF.Inflate(outer, -inset, -inset));
                }
                finally { g.Restore(state); }
            }

            using (Pen rim = new Pen(Color.FromArgb(150, 255, 255, 255), Math.Max(1f, 1f * s)))
                g.DrawEllipse(rim, outer);
        }
    }

    // ---------------- 分层窗口（逐像素透明 + 淡入淡出） ----------------
    class LayeredOsd : IDisposable
    {
        const int WS_POPUP = unchecked((int)0x80000000);
        const int WS_EX_LAYERED = 0x00080000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8;
        const uint ULW_ALPHA = 2;
        const byte AC_SRC_OVER = 0, AC_SRC_ALPHA = 1;
        const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;

        class Window : NativeWindow
        {
            public Window(CreateParams cp) { CreateHandle(cp); }
        }

        readonly Window _wnd;
        readonly IntPtr _hwnd;
        IntPtr _screenDc = IntPtr.Zero, _memDc = IntPtr.Zero, _hBmp = IntPtr.Zero, _oldBmp = IntPtr.Zero, _bits = IntPtr.Zero;
        int _dibW, _dibH;
        Bitmap _base;
        byte[] _src, _frame;
        int _w, _h, _left, _top;
        int _fadeIn, _hold, _fadeOut;
        readonly Stopwatch _anim = new Stopwatch();
        readonly System.Windows.Forms.Timer _timer;
        readonly bool _debugHold;

        public LayeredOsd(bool debugHold)
        {
            _debugHold = debugHold;
            CreateParams cp = new CreateParams();
            cp.ClassName = "STATIC";
            cp.Style = WS_POPUP;
            cp.ExStyle = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            cp.X = 0; cp.Y = 0; cp.Width = 1; cp.Height = 1;
            _wnd = new Window(cp);
            _hwnd = _wnd.Handle;
            _screenDc = Native.GetDC(IntPtr.Zero);
            _memDc = Native.CreateCompatibleDC(_screenDc);
            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 15;
            _timer.Tick += OnTick;
        }

        public void ShowOsd(Bitmap baseBmp, Point topLeft, int holdMs, int fadeInMs, int fadeOutMs)
        {
            if (_base != null) { _base.Dispose(); _base = null; }
            _base = baseBmp;
            _w = baseBmp.Width; _h = baseBmp.Height;
            _left = topLeft.X; _top = topLeft.Y;
            _fadeIn = _debugHold ? 0 : fadeInMs;
            _hold = holdMs;
            _fadeOut = _debugHold ? 0 : fadeOutMs;
            _src = new byte[_w * _h * 4];
            _frame = new byte[_w * _h * 4];
            EnsureDib();
            _anim.Restart();
            Render(_fadeIn <= 0 ? 1.0 : 0.0);
            Native.ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
            _timer.Start();
        }

        void OnTick(object sender, EventArgs e)
        {
            double t = _anim.Elapsed.TotalMilliseconds;
            double total = _fadeIn + _hold + _fadeOut;
            if (t >= total)
            {
                _timer.Stop();
                Native.ShowWindow(_hwnd, SW_HIDE);
                return;
            }
            double a;
            if (t < _fadeIn) a = _fadeIn <= 0 ? 1.0 : t / _fadeIn;
            else if (t < _fadeIn + _hold) a = 1.0;
            else a = _fadeOut <= 0 ? 0.0 : 1.0 - (t - _fadeIn - _hold) / _fadeOut;
            if (a < 0) a = 0; if (a > 1) a = 1;
            a = a * a * (3.0 - 2.0 * a); // smoothstep
            Render(a);
        }

        void EnsureDib()
        {
            if (_hBmp != IntPtr.Zero && (_dibW != _w || _dibH != _h))
            {
                Native.SelectObject(_memDc, _oldBmp);
                Native.DeleteObject(_hBmp);
                _hBmp = IntPtr.Zero; _oldBmp = IntPtr.Zero; _bits = IntPtr.Zero;
            }
            if (_hBmp == IntPtr.Zero)
            {
                Native.BITMAPINFO bmi = new Native.BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
                bmi.bmiHeader.biWidth = _w;
                bmi.bmiHeader.biHeight = -_h; // top-down
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = 0; // BI_RGB
                IntPtr bits;
                _hBmp = Native.CreateDIBSection(_memDc, ref bmi, 0, out bits, IntPtr.Zero, 0);
                _bits = bits;
                _oldBmp = Native.SelectObject(_memDc, _hBmp);
                _dibW = _w; _dibH = _h;
            }
        }

        void Render(double opacity)
        {
            if (_hBmp == IntPtr.Zero || _base == null) return;
            BitmapData bd = _base.LockBits(new Rectangle(0, 0, _w, _h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(bd.Scan0, _src, 0, _src.Length); }
            finally { _base.UnlockBits(bd); }

            if (opacity <= 0.001)
            {
                Array.Clear(_frame, 0, _frame.Length);
            }
            else
            {
                for (int i = 0; i < _src.Length; i += 4)
                {
                    int A = _src[i + 3];
                    if (A == 0) { _frame[i] = 0; _frame[i + 1] = 0; _frame[i + 2] = 0; _frame[i + 3] = 0; continue; }
                    double k = (A / 255.0) * opacity;
                    _frame[i] = (byte)(_src[i] * k);         // B
                    _frame[i + 1] = (byte)(_src[i + 1] * k); // G
                    _frame[i + 2] = (byte)(_src[i + 2] * k); // R
                    _frame[i + 3] = (byte)(A * opacity);     // A
                }
            }
            Marshal.Copy(_frame, 0, _bits, _frame.Length);

            Native.POINT dst; dst.X = _left; dst.Y = _top;
            Native.SIZE size; size.CX = _w; size.CY = _h;
            Native.POINT src; src.X = 0; src.Y = 0;
            Native.BLENDFUNCTION blend;
            blend.BlendOp = AC_SRC_OVER; blend.BlendFlags = 0; blend.SourceConstantAlpha = 255; blend.AlphaFormat = AC_SRC_ALPHA;
            Native.UpdateLayeredWindow(_hwnd, _screenDc, ref dst, ref size, _memDc, ref src, 0, ref blend, ULW_ALPHA);
        }

        public void Dispose()
        {
            try
            {
                _timer.Stop(); _timer.Dispose();
                if (_base != null) { _base.Dispose(); _base = null; }
                if (_hBmp != IntPtr.Zero) { Native.SelectObject(_memDc, _oldBmp); Native.DeleteObject(_hBmp); _hBmp = IntPtr.Zero; }
                if (_memDc != IntPtr.Zero) { Native.DeleteDC(_memDc); _memDc = IntPtr.Zero; }
                if (_screenDc != IntPtr.Zero) { Native.ReleaseDC(IntPtr.Zero, _screenDc); _screenDc = IntPtr.Zero; }
                if (_wnd != null) _wnd.DestroyHandle();
            }
            catch { }
        }
    }

    // ---------------- 只负责消息循环的隐藏窗口 ----------------
    class AnchorForm : Form
    {
        protected override void SetVisibleCore(bool value)
        {
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
        }
    }

    static class Names
    {
        public const string Instance = "Local\\WinRustImeOsd.Instance";
        public const string Show = "Local\\WinRustImeOsd.Show";
        public const string Quit = "Local\\WinRustImeOsd.Quit";
    }

    // ---------------- 主逻辑 ----------------
    class OsdContext : ApplicationContext
    {
        const string MutexName = Names.Instance;
        const string ShowEventName = Names.Show;
        const string QuitEventName = Names.Quit;

        readonly AnchorForm _anchor;
        readonly LayeredOsd _osd;
        readonly System.Windows.Forms.Timer _poll;
        readonly Stopwatch _sw = Stopwatch.StartNew();
        readonly bool _debugHold;
        readonly int _holdOverride;

        const long WindowSwitchQuietMs = 350;
        const long ImeSettleMs = 140;

        bool _inited;
        IntPtr _prevHkl, _prevFg;
        int _prevMode;
        long _lastFgChange;
        bool _pending;
        IntPtr _pendFg, _pendHkl;
        int _pendMode;
        long _pendSince;
        string _pendWhy;

        public OsdContext(bool testOnStart, bool debugHold, int holdOverride)
        {
            _debugHold = debugHold;
            _holdOverride = holdOverride;
            _anchor = new AnchorForm();
            MainForm = _anchor;
            IntPtr forced = _anchor.Handle; // 立刻创建隐藏窗口句柄，后台线程才能 BeginInvoke 回来
            _osd = new LayeredOsd(debugHold);
            _poll = new System.Windows.Forms.Timer();
            _poll.Interval = 90;
            _poll.Tick += OnPoll;
            _poll.Start();
            StartListeners();
            Log.Write("start pid=" + Process.GetCurrentProcess().Id + (testOnStart ? " (test on start)" : "") + (debugHold ? " (debug hold)" : ""));
            if (testOnStart)
            {
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                t.Interval = 650;
                t.Tick += delegate
                {
                    t.Stop(); t.Dispose();
                    ShowCurrent(true);
                };
                t.Start();
            }
        }

        void StartListeners()
        {
            Thread th = new Thread(delegate()
            {
                try
                {
                    using (EventWaitHandle showEv = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
                    using (EventWaitHandle quitEv = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName))
                    {
                        WaitHandle[] handles = new WaitHandle[] { showEv, quitEv };
                        while (true)
                        {
                            int i = WaitHandle.WaitAny(handles);
                            if (i == 1)
                            {
                                try { _anchor.BeginInvoke((MethodInvoker)delegate { Log.Write("quit requested"); ExitThread(); }); } catch { }
                                break;
                            }
                            if (i == 0)
                            {
                                try { _anchor.BeginInvoke((MethodInvoker)delegate { ShowCurrent(true); }); } catch { }
                            }
                        }
                    }
                }
                catch { }
            });
            th.IsBackground = true;
            th.Name = "ime-osd-events";
            th.Start();
        }

        void OnPoll(object sender, EventArgs e)
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return;
            uint pid;
            uint tid = Native.GetWindowThreadProcessId(fg, out pid);
            if (tid == 0) return;
            IntPtr hkl = Native.GetKeyboardLayout(tid);
            int mode = ImeInfo.QueryMode(fg, hkl);
            long now = _sw.ElapsedMilliseconds;

            if (!_inited)
            {
                _inited = true; _prevFg = fg; _prevHkl = hkl; _prevMode = mode; _lastFgChange = now;
                Log.Write("initial hkl=0x" + hkl.ToInt64().ToString("X8") + " mode=" + mode);
                return;
            }

            // 切换窗口：只更新基线，永远不弹提示（任务栏点击、Alt+Tab、点击其他窗口都走这里）
            if (fg != _prevFg)
            {
                bool layoutChanged = (hkl != _prevHkl) || (mode != _prevMode);
                _prevFg = fg; _prevHkl = hkl; _prevMode = mode; _lastFgChange = now;
                _pending = false;
                if (layoutChanged)
                    Log.Write("skip hkl=0x" + hkl.ToInt64().ToString("X8") + " mode=" + mode + " reason=window-switch");
                return;
            }

            // 切窗口后的静默期：给新窗口的输入法状态留出稳定时间，期间的变化同样不弹
            if (now - _lastFgChange < WindowSwitchQuietMs)
            {
                if (hkl != _prevHkl || mode != _prevMode)
                {
                    _prevHkl = hkl; _prevMode = mode;
                    _pending = false;
                    Log.Write("skip hkl=0x" + hkl.ToInt64().ToString("X8") + " mode=" + mode + " reason=window-switch-settle");
                }
                return;
            }

            // 输入法变化先挂起一个很短的确认窗口：如果马上就要切窗口，这次变化会被取消，不弹
            if (hkl != _prevHkl || mode != _prevMode)
            {
                IntPtr oldHkl = _prevHkl; int oldMode = _prevMode;
                _prevHkl = hkl; _prevMode = mode;
                _pending = true; _pendFg = fg; _pendHkl = hkl; _pendMode = mode; _pendSince = now;
                _pendWhy = "switch hkl 0x" + oldHkl.ToInt64().ToString("X8") + "->0x" + hkl.ToInt64().ToString("X8") + " mode " + oldMode + "->" + mode;
                return;
            }

            if (_pending)
            {
                if (fg != _pendFg || hkl != _pendHkl || mode != _pendMode)
                {
                    _pending = false;
                    return;
                }
                if (now - _pendSince >= ImeSettleMs)
                {
                    _pending = false;
                    ShowFor(fg, hkl, mode, _pendWhy);
                }
            }
        }

        void ShowCurrent(bool manual)
        {
            IntPtr fg = Native.GetForegroundWindow();
            uint pid = 0, tid = 0;
            if (fg != IntPtr.Zero) tid = Native.GetWindowThreadProcessId(fg, out pid);
            IntPtr hkl = tid != 0 ? Native.GetKeyboardLayout(tid) : IntPtr.Zero;
            int mode = hkl != IntPtr.Zero ? ImeInfo.QueryMode(fg, hkl) : -1;
            if (hkl == IntPtr.Zero)
            {
                // 没有前台窗口时退回当前线程的布局
                hkl = Native.GetKeyboardLayout(0);
                mode = -1;
            }
            _pending = false;
            ShowFor(fg, hkl, mode, manual ? "manual" : "poll");
            if (!manual)
            {
                _prevFg = fg; _prevHkl = hkl; _prevMode = mode; _lastFgChange = _sw.ElapsedMilliseconds; _inited = true;
            }
        }

        static string ProcName(uint pid)
        {
            try { using (Process p = Process.GetProcessById((int)pid)) return p.ProcessName; } catch { return "?"; }
        }

        void ShowFor(IntPtr fg, IntPtr hkl, int mode, string why)
        {
            try
            {
                Cfg cfg = Cfg.Load();
                if (!cfg.Enabled) { Log.Write("skip reason=disabled"); return; }
                float scale = ImeInfo.DpiScaleFor(fg != IntPtr.Zero ? fg : _anchor.Handle);
                LayoutTexts lt = ImeInfo.Describe(hkl, mode, cfg.ShowImeName);
                int shadow;
                Bitmap bmp = OsdRenderer.Compose(lt, cfg.Size, scale, out shadow);
                string posDesc;
                Point p = ComputePosition(bmp.Width, bmp.Height, shadow, fg, scale, cfg, out posDesc);
                int hold = _holdOverride > 0 ? _holdOverride : cfg.DurationMs;
                _osd.ShowOsd(bmp, p, hold, 130, 220);
                Log.Write("show hkl=0x" + hkl.ToInt64().ToString("X8") + " glyph=" + lt.Glyph + " title=" + lt.Title + " sub=" + lt.Sub + " pos=" + posDesc + " at=" + p.X + "," + p.Y + " fg=" + ProcName(fg == IntPtr.Zero ? 0u : GetPid(fg)) + " why=" + why);
            }
            catch (Exception ex)
            {
                Log.Write("error " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        static uint GetPid(IntPtr h)
        {
            uint pid; Native.GetWindowThreadProcessId(h, out pid); return pid;
        }

        static int R(float v) { return (int)Math.Round(v); }

        /// <summary>找到 WinRust 任务栏所在边缘和厚度（物理像素）。找不到时按底栏 72px 处理。</summary>
        static void DetectBar(Rectangle sb, float scale, out string edge, out int thickness)
        {
            edge = "bottom"; thickness = R(72f * scale);
            HashSet<uint> pids = new HashSet<uint>();
            try { foreach (Process p in Process.GetProcessesByName("topbar")) { pids.Add((uint)p.Id); p.Dispose(); } } catch { }
            if (pids.Count == 0) return;
            string bestEdge = null; int bestThick = 0; long bestArea = 0;
            Rectangle screen = sb;
            int reach = R(300f * scale);
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint pid; Native.GetWindowThreadProcessId(h, out pid);
                if (!pids.Contains(pid)) return true;
                Native.RECT r;
                if (!Native.GetWindowRect(h, out r)) return true;
                int w = r.Right - r.Left, ht = r.Bottom - r.Top;
                if (w <= 0 || ht <= 0) return true;
                long area = (long)w * ht;
                if (w >= screen.Width * 45 / 100 && ht >= 12 && ht <= reach)
                {
                    int cy = (r.Top + r.Bottom) / 2;
                    if (cy >= screen.Bottom - reach) { if (area > bestArea) { bestArea = area; bestEdge = "bottom"; bestThick = ht; } }
                    else if (cy <= screen.Top + reach) { if (area > bestArea) { bestArea = area; bestEdge = "top"; bestThick = ht; } }
                }
                else if (ht >= screen.Height * 45 / 100 && w >= 12 && w <= reach)
                {
                    int cx = (r.Left + r.Right) / 2;
                    if (cx <= screen.Left + reach) { if (area > bestArea) { bestArea = area; bestEdge = "left"; bestThick = w; } }
                    else if (cx >= screen.Right - reach) { if (area > bestArea) { bestArea = area; bestEdge = "right"; bestThick = w; } }
                }
                return true;
            }, IntPtr.Zero);
            if (bestEdge != null) { edge = bestEdge; thickness = bestThick; }
        }

        static Point ComputePosition(int winW, int winH, int shadowPad, IntPtr fg, float scale, Cfg cfg, out string posDesc)
        {
            Rectangle sb = Screen.FromHandle(fg).Bounds;
            int off = R(cfg.Offset * scale);
            string mode = cfg.Position;
            string edge = "bottom"; int thick = R(72f * scale);
            if (mode == "auto" || mode == "top" || mode == "bottom")
            {
                string e; int t;
                DetectBar(sb, scale, out e, out t);
                if (mode == "auto") { edge = e; thick = t; }
                else if (mode == "top") { edge = "top"; if (e == "top") thick = t; }
                else { edge = "bottom"; if (e == "bottom") thick = t; }
            }
            else if (mode == "center") edge = "center";

            int cx = sb.Left + sb.Width / 2;
            int x, y;
            if (edge == "center")
            {
                x = cx - winW / 2; y = sb.Top + sb.Height / 2 - winH / 2; posDesc = "center";
            }
            else if (edge == "top")
            {
                int top = sb.Top + thick + R(12f * scale) + off;
                x = cx - winW / 2; y = top - shadowPad; posDesc = "top(thick=" + thick + ")";
            }
            else // bottom / left / right 都放在任务栏内侧底部居中
            {
                int bottom = sb.Bottom - thick - R(12f * scale) - off;
                x = cx - winW / 2; y = bottom - (winH - shadowPad); posDesc = "bottom(" + edge + ",thick=" + thick + ")";
            }
            if (x < sb.Left + 8) x = sb.Left + 8;
            if (x + winW > sb.Right - 8) x = sb.Right - 8 - winW;
            if (y < sb.Top + 8) y = sb.Top + 8;
            if (y + winH > sb.Bottom - 8) y = sb.Bottom - 8 - winH;
            return new Point(x, y);
        }
    }

    static class Program
    {
        static Mutex _mutex;

        [STAThread]
        static int Main(string[] args)
        {
            bool test = false, quit = false, settings = false, debugHold = false, runPoll = false;
            int hold = 0;
            foreach (string a in args)
            {
                string s = a.ToLowerInvariant();
                if (s == "--test") test = true;
                else if (s == "--quit") quit = true;
                else if (s == "--settings") settings = true;
                else if (s == "--debug-hold") debugHold = true;
                else if (s == "--poll") runPoll = true;
                else if (s.StartsWith("--hold=")) int.TryParse(s.Substring(7), out hold);
            }

            if (settings)
            {
                try
                {
                    Cfg.EnsureFile();
                    Process.Start("notepad.exe", "\"" + Cfg.FilePath + "\"");
                }
                catch { }
                return 0;
            }
            if (quit)
            {
                try { using (EventWaitHandle ev = EventWaitHandle.OpenExisting(Names.Quit)) ev.Set(); return 0; }
                catch { return 0; }
            }
            if (test)
            {
                try { using (EventWaitHandle ev = EventWaitHandle.OpenExisting(Names.Show)) { ev.Set(); return 0; } }
                catch { test = true; /* 没有实例在跑：自己起来并弹一次 */ }
            }

            try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch { try { Native.SetProcessDPIAware(); } catch { } }

            bool created;
            _mutex = new Mutex(true, Names.Instance, out created);
            if (!created)
            {
                // 已有实例在跑：只有明确的 --test 才让它弹一次；普通重复启动保持安静（供守护任务轮询拉起）
                if (test)
                {
                    try { using (EventWaitHandle ev = EventWaitHandle.OpenExisting(Names.Show)) ev.Set(); } catch { }
                }
                return 0;
            }
            Log.Init();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
            {
                Log.Write("ui-exception " + e.Exception.GetType().Name + ": " + e.Exception.Message);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Exception ex = e.ExceptionObject as Exception;
                Log.Write("fatal " + (ex != null ? ex.GetType().Name + ": " + ex.Message : "unknown") + " terminating=" + e.IsTerminating);
            };
            using (OsdContext ctx = new OsdContext(test, debugHold, hold))
            {
                Application.Run(ctx);
            }
            GC.KeepAlive(_mutex);
            return 0;
        }
    }
}
