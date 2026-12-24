using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SptsHelper {
    public class WinInfo {
        public bool Found;
        public IntPtr Hwnd;
        public int ClientX, ClientY, ClientW, ClientH;
        public double Scale = 1.0;
        public bool IsForeground;
        public bool IsMinimized;
        public string Title = "";
    }

    public static class Native {
        [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public InputUnion U; }
        [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }

        [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] p, int cb);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint uCode, uint uMapType);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint uPeriod);
        [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint uPeriod);
        [DllImport("kernel32.dll")] public static extern bool Beep(uint dwFreq, uint dwDuration);

        public const int GWL_EXSTYLE      = -20;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const int WS_EX_TOPMOST    = 0x00000008;
        public const int WS_EX_TOOLWINDOW = 0x00000080;

        static readonly int InputSize = Marshal.SizeOf(typeof(INPUT));

        public static void EnableDpiAwareness() {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch { try { SetProcessDPIAware(); } catch { } }
        }

        public static void ApplyNoActivateStyle(IntPtr hwnd) {
            if (hwnd == IntPtr.Zero) return;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TOOLWINDOW);
        }

        public static void SetNoActivate(IntPtr hwnd, bool noActivate) {
            if (hwnd == IntPtr.Zero) return;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            if (noActivate) ex |= WS_EX_NOACTIVATE;
            else ex &= ~WS_EX_NOACTIVATE;
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOPMOST | WS_EX_TOOLWINDOW);
        }

        public static void BeepAsync(uint freq, uint ms) {
            ThreadPool.QueueUserWorkItem(_ => { try { Beep(freq, ms); } catch { } });
        }

        public static bool IsKeyDown(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        public static bool IsBindPressed(KeyBind kb) {
            if (!kb.IsValid) return false;
            if (!IsKeyDown(kb.Vk)) return false;
            bool c = IsKeyDown(0x11); // VK_CONTROL
            bool a = IsKeyDown(0x12); // VK_MENU
            bool s = IsKeyDown(0x10); // VK_SHIFT
            return c == kb.Ctrl && a == kb.Alt && s == kb.Shift;
        }

        public static void WaitModifiersReleased(int maxMs) {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < maxMs) {
                if (!IsKeyDown(0x11) && !IsKeyDown(0x12) && !IsKeyDown(0x10)) break;
                Thread.Sleep(12);
            }
        }

        // Release any stuck modifier keys safely
        public static void ReleaseModifiers() {
            SendKeyVkExt(0xA2, 0x1D, true, false); // LCtrl
            SendKeyVkExt(0xA3, 0x1D, true, true);  // RCtrl
            SendKeyVkExt(0xA4, 0x38, true, false); // LAlt
            SendKeyVkExt(0xA5, 0x38, true, true);  // RAlt
            SendKeyVkExt(0xA0, 0x2A, true, false); // LShift
            SendKeyVkExt(0xA1, 0x36, true, false); // RShift
        }

        public static void Down(ushort sc) { SendKeyExt(sc, false, false); }
        public static void Up(ushort sc)   { SendKeyExt(sc, true, false); }

        public static void SendKeyExt(ushort sc, bool up, bool ext) {
            uint flags = 0x0008;
            if (up) flags |= 0x0002;
            if (ext) flags |= 0x0001;
            INPUT[] i = new INPUT[1];
            i[0].type = 1;
            i[0].U.ki = new KEYBDINPUT { wVk = 0, wScan = sc, dwFlags = flags, time = 0, dwExtraInfo = IntPtr.Zero };
            SendInput(1, i, InputSize);
        }

        // Sends BOTH wVk + wScan (works for BOTH Roblox 3D movement AND CoreGui menus like Esc, R, Enter, 1-5!)
        public static void SendKeyVkExt(ushort vk, ushort sc, bool up, bool ext) {
            uint flags = 0;
            if (up) flags |= 0x0002;
            if (ext) flags |= 0x0001;
            if (vk == 0) flags |= 0x0008;
            INPUT[] i = new INPUT[1];
            i[0].type = 1;
            i[0].U.ki = new KEYBDINPUT { wVk = vk, wScan = sc, dwFlags = flags, time = 0, dwExtraInfo = IntPtr.Zero };
            SendInput(1, i, InputSize);
        }

        public static void TapKeyVk(ushort vk, ushort sc, int holdMs = 55) {
            SendKeyVkExt(vk, sc, false, false);
            if (holdMs > 0) Thread.Sleep(holdMs);
            SendKeyVkExt(vk, sc, true, false);
        }

        public static void LeftDown()   { SendMouse(0x0002, 0, 0, 0); }
        public static void LeftUp()     { SendMouse(0x0004, 0, 0, 0); }
        public static void RightDown()  { SendMouse(0x0008, 0, 0, 0); }
        public static void RightUp()    { SendMouse(0x0010, 0, 0, 0); }
        public static void MiddleDown() { SendMouse(0x0020, 0, 0, 0); }
        public static void MiddleUp()   { SendMouse(0x0040, 0, 0, 0); }
        public static void XButton(uint flags, uint xData) { SendMouse(flags, xData, 0, 0); }
        public static void MouseWheel(int delta) { SendMouse(0x0800, unchecked((uint)delta), 0, 0); }
        public static void MouseMoveRel(int dx, int dy) { SendMouse(0x0001, 0, dx, dy); }

        public static void LeftClickMs(int holdMs = 45) {
            LeftDown();
            if (holdMs > 0) Thread.Sleep(holdMs);
            LeftUp();
        }

        public static void RightClickMs(int holdMs = 45) {
            RightDown();
            if (holdMs > 0) Thread.Sleep(holdMs);
            RightUp();
        }

        public static void MoveCursorNudge(int x, int y) {
            SetCursorPos(x, y);
            SendMouse(0x0001, 0, 1, 0);
        }

        public static void MoveCursorExact(int x, int y) {
            SetCursorPos(x, y);
            SendMouse(0x0001, 0, 0, 0);
        }

        static void SendMouse(uint flags, uint data, int dx, int dy) {
            INPUT[] i = new INPUT[1];
            i[0].type = 0;
            i[0].U.mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, time = 0, dwExtraInfo = IntPtr.Zero };
            SendInput(1, i, InputSize);
        }

        // Zero-lag cached Roblox HWND lookup
        static IntPtr _cachedRbxHwnd = IntPtr.Zero;
        static long _lastProcScanTick = -99999;
        static readonly Stopwatch _winSw = Stopwatch.StartNew();
        static readonly object _winLock = new object();

        public static IntPtr GetCachedRobloxHwnd() {
            lock (_winLock) {
                if (_cachedRbxHwnd != IntPtr.Zero && IsWindow(_cachedRbxHwnd)) {
                    return _cachedRbxHwnd;
                }
                long now = _winSw.ElapsedMilliseconds;
                if (now - _lastProcScanTick < 1200) return IntPtr.Zero;
                _lastProcScanTick = now;
                _cachedRbxHwnd = IntPtr.Zero;
                try {
                    IntPtr fg = GetForegroundWindow();
                    Process[] procs = Process.GetProcessesByName("RobloxPlayerBeta");
                    for (int i = 0; i < procs.Length; i++) {
                        try {
                            IntPtr h = procs[i].MainWindowHandle;
                            if (h != IntPtr.Zero) {
                                _cachedRbxHwnd = h;
                                if (h == fg) break;
                            }
                        } catch { }
                        finally { try { procs[i].Dispose(); } catch { } }
                    }
                } catch { }
                return _cachedRbxHwnd;
            }
        }

        public static WinInfo GetRobloxWindow() {
            WinInfo info = new WinInfo();
            IntPtr h = GetCachedRobloxHwnd();
            if (h == IntPtr.Zero) return info;

            bool iconic = IsIconic(h);
            info.IsMinimized = iconic;
            if (iconic) {
                info.Found = true;
                info.Hwnd = h;
                info.Title = "Roblox";
                return info;
            }

            RECT rc;
            if (!GetClientRect(h, out rc)) {
                lock (_winLock) { _cachedRbxHwnd = IntPtr.Zero; }
                return info;
            }
            POINT pt = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(h, ref pt)) return info;
            int cw = rc.Right - rc.Left;
            int ch = rc.Bottom - rc.Top;
            if (cw < 200 || ch < 150) return info;

            double scale = 1.0;
            try {
                uint dpi = GetDpiForWindow(h);
                if (dpi >= 72 && dpi <= 384) scale = dpi / 96.0;
            } catch { }

            info.Found = true;
            info.Hwnd = h;
            info.ClientX = pt.X;
            info.ClientY = pt.Y;
            info.ClientW = cw;
            info.ClientH = ch;
            info.Scale = scale;
            info.IsForeground = (GetForegroundWindow() == h);
            info.Title = "Roblox";
            return info;
        }

        public struct SavedFocus {
            public IntPtr PrevHwnd;
            public POINT PrevCursor;
            public bool Switched;
        }

        // Resilient foreground focus with Alt-key fallback (bypasses Windows SetForegroundWindow lock!)
        public static bool ForceForeground(IntPtr targetHwnd) {
            if (targetHwnd == IntPtr.Zero || !IsWindow(targetHwnd)) return false;
            if (IsIconic(targetHwnd)) {
                ShowWindow(targetHwnd, 9); // SW_RESTORE
                Thread.Sleep(45);
            }
            IntPtr fg = GetForegroundWindow();
            if (fg == targetHwnd) return true;

            for (int attempt = 0; attempt < 2; attempt++) {
                uint dummy;
                uint curTid = GetCurrentThreadId();
                uint fgTid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out dummy) : 0;
                uint tgtTid = GetWindowThreadProcessId(targetHwnd, out dummy);
                bool a1 = false, a2 = false;
                try {
                    if (fgTid != 0 && fgTid != curTid) a1 = AttachThreadInput(curTid, fgTid, true);
                    if (tgtTid != 0 && tgtTid != curTid) a2 = AttachThreadInput(curTid, tgtTid, true);
                    BringWindowToTop(targetHwnd);
                    SetForegroundWindow(targetHwnd);
                } finally {
                    if (a2) AttachThreadInput(curTid, tgtTid, false);
                    if (a1) AttachThreadInput(curTid, fgTid, false);
                }
                if (GetForegroundWindow() == targetHwnd) return true;
                if (attempt == 0) {
                    // Tap harmless virtual key (VK_MENU up) to release Windows foreground lock cleanly
                    SendKeyVkExt(0x12, 0x38, true, false);
                    Thread.Sleep(25);
                    fg = GetForegroundWindow();
                }
            }
            return GetForegroundWindow() == targetHwnd;
        }

        public static SavedFocus AcquireRobloxFocus(IntPtr rbxHwnd) {
            SavedFocus sf = new SavedFocus();
            IntPtr fg = GetForegroundWindow();
            if (fg == rbxHwnd && !IsIconic(rbxHwnd)) return sf;
            sf.PrevHwnd = fg;
            GetCursorPos(out sf.PrevCursor);
            if (ForceForeground(rbxHwnd)) {
                sf.Switched = true;
                Thread.Sleep(45);
            }
            return sf;
        }

        public static void RestoreFocus(SavedFocus sf) {
            if (!sf.Switched) return;
            Thread.Sleep(25);
            if (sf.PrevHwnd != IntPtr.Zero && IsWindow(sf.PrevHwnd)) {
                ForceForeground(sf.PrevHwnd);
            }
            SetCursorPos(sf.PrevCursor.X, sf.PrevCursor.Y);
        }

        public static string DoSmartAntiAfk(WinInfo win, Rectangle panelRect, string mode) {
            if (!win.Found || !win.IsForeground || win.IsMinimized) return "skip_not_fg";
            POINT cur;
            GetCursorPos(out cur);
            bool overPanel = !panelRect.IsEmpty && panelRect.Contains(cur.X, cur.Y);
            bool outsideSafe = (cur.X < win.ClientX + 24 || cur.X > win.ClientX + win.ClientW - 24 ||
                                cur.Y < win.ClientY + 64 || cur.Y > win.ClientY + win.ClientH - 85);
            bool needMove = overPanel || outsideSafe;
            int safeX = win.ClientX + (int)(win.ClientW * 0.50);
            int safeY = win.ClientY + (int)(win.ClientH * 0.35);

            string m = string.IsNullOrEmpty(mode) ? "rmb" : mode.ToLowerInvariant();
            if (m == "rmb") {
                if (needMove) { MoveCursorExact(safeX, safeY); Thread.Sleep(18); }
                RightDown();
                Thread.Sleep(30);
                MouseMoveRel(2, 0);
                Thread.Sleep(20);
                MouseMoveRel(-2, 0);
                Thread.Sleep(15);
                RightUp();
                if (needMove) { Thread.Sleep(15); SetCursorPos(cur.X, cur.Y); }
                return "rmb_nudge";
            } else if (m == "wheel") {
                if (needMove) { MoveCursorExact(safeX, safeY); Thread.Sleep(18); }
                MouseWheel(120);
                Thread.Sleep(60);
                MouseWheel(-120);
                if (needMove) { Thread.Sleep(15); SetCursorPos(cur.X, cur.Y); }
                return "wheel_zero";
            } else if (m == "lmb") {
                if (needMove) { MoveCursorExact(safeX, safeY); Thread.Sleep(18); }
                LeftClickMs(45);
                if (needMove) { Thread.Sleep(15); SetCursorPos(cur.X, cur.Y); }
                return "lmb_click";
            }
            RightClickMs(45);
            return "rmb_click";
        }
    }
}
