using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace SptsHelper {
    public class MacroEvent {
        public double t;
        public string type; // kd, ku, md, mu, mm, mw, wait
        public int vk, sc, ext;
        public string btn;  // L, R, M, X1, X2
        public int x, y, dx, dy, rDown, delta;
        public double rx, ry;
        public string key;
    }

    public class MacroInfo {
        public string file;
        public string name;
        public long size;
        public string updated;
        public double durationMs;
        public int keyEvents;
        public int mouseEvents;
        public string summary;

        public string DurationLabel {
            get {
                if (durationMs >= 1000.0) return string.Format(CultureInfo.InvariantCulture, "{0:0.0}s", durationMs / 1000.0);
                return string.Format("{0}ms", (int)Math.Round(durationMs));
            }
        }
    }

    public static class MacroEngine {
        const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
        const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
        const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
        const int WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208;
        const int WM_MOUSEWHEEL = 0x020A, WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C;

        delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public Native.POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)] static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] static extern IntPtr GetModuleHandle(string lpModuleName);

        static IntPtr _kbHook = IntPtr.Zero, _msHook = IntPtr.Zero;
        static readonly LowLevelProc _kbProc = KbCallback;
        static readonly LowLevelProc _msProc = MsCallback;
        static readonly Stopwatch _recSw = new Stopwatch();
        static readonly object _recLock = new object();

        // Dynamic hotkey bindings ignored during recording / checked for emergency stop
        public static KeyBind RecHotkey = new KeyBind(0x71, false, false, false, "F2");
        public static KeyBind StopHotkey = new KeyBind(0x77, false, false, false, "F8");

        public static volatile bool IsRecording = false;
        public static List<MacroEvent> RecEvents = new List<MacroEvent>(8192);
        public static int RecKeyCount, RecMouseCount;
        public static int RecClientX, RecClientY, RecClientW = 1366, RecClientH = 705;
        public static double RecMaxSec = 600.0;

        static readonly HashSet<int> _heldKeys = new HashSet<int>();
        static bool _lDown, _rDown, _mDown;
        static double _lastMoveMs = -100.0;
        static int _accDx, _accDy;
        static int _cX, _cY, _cW = 1366, _cH = 705;
        static double _rectCachedAt = -200.0;

        static bool IsRobloxFgFast(double nowMs) {
            IntPtr rbx = Native.GetCachedRobloxHwnd();
            if (rbx == IntPtr.Zero || Native.GetForegroundWindow() != rbx) return false;
            if ((nowMs - _rectCachedAt) >= 250.0) {
                _rectCachedAt = nowMs;
                Native.RECT rc; Native.POINT pt = new Native.POINT { X = 0, Y = 0 };
                if (Native.GetClientRect(rbx, out rc) && Native.ClientToScreen(rbx, ref pt)) {
                    _cX = pt.X; _cY = pt.Y;
                    _cW = Math.Max(1, rc.Right - rc.Left);
                    _cH = Math.Max(1, rc.Bottom - rc.Top);
                }
            }
            return true;
        }

        public static double RecElapsedSec() { return IsRecording ? _recSw.Elapsed.TotalSeconds : 0.0; }

        // Must be called on UI/message-pump thread
        public static bool StartRecording(double maxSec) {
            if (IsRecording) return false;
            StopPlay();
            lock (_recLock) {
                RecEvents.Clear();
                _heldKeys.Clear();
                _lDown = _rDown = _mDown = false;
                _lastMoveMs = -100.0; _accDx = 0; _accDy = 0; _rectCachedAt = -200.0;
                RecKeyCount = 0; RecMouseCount = 0;
                RecMaxSec = maxSec > 2.0 ? maxSec : 600.0;
                _recSw.Restart();
                IsRobloxFgFast(0.0);
                RecClientX = _cX; RecClientY = _cY; RecClientW = _cW; RecClientH = _cH;
                IsRecording = true;
            }
            using (Process cur = Process.GetCurrentProcess())
            using (ProcessModule mod = cur.MainModule) {
                IntPtr hMod = GetModuleHandle(mod.ModuleName);
                _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, hMod, 0);
                _msHook = SetWindowsHookEx(WH_MOUSE_LL, _msProc, hMod, 0);
            }
            return true;
        }

        // Must be called on UI/message-pump thread
        public static int StopRecording() {
            IsRecording = false;
            if (_kbHook != IntPtr.Zero) { UnhookWindowsHookEx(_kbHook); _kbHook = IntPtr.Zero; }
            if (_msHook != IntPtr.Zero) { UnhookWindowsHookEx(_msHook); _msHook = IntPtr.Zero; }
            double tEnd = _recSw.Elapsed.TotalMilliseconds;
            lock (_recLock) {
                foreach (int vk in _heldKeys) {
                    RecEvents.Add(new MacroEvent { t = Math.Round(tEnd, 3), type = "ku", vk = vk, sc = (int)Native.MapVirtualKey((uint)vk, 0), ext = 0, key = ((Keys)vk).ToString() });
                }
                _heldKeys.Clear();
                if (RecEvents.Count > 0 && (tEnd - RecEvents[RecEvents.Count - 1].t) > 40.0) {
                    RecEvents.Add(new MacroEvent { t = Math.Round(tEnd, 3), type = "wait" });
                }
                return RecEvents.Count;
            }
        }

        static IntPtr KbCallback(int nCode, IntPtr wParam, IntPtr lParam) {
            if (nCode >= 0 && IsRecording) {
                int msg = wParam.ToInt32();
                bool isDown = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);
                bool isUp   = (msg == WM_KEYUP   || msg == WM_SYSKEYUP);
                if (isDown || isUp) {
                    var k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                    int vk = (int)k.vkCode;
                    bool isStopOrRec = (vk == RecHotkey.Vk && !RecHotkey.Ctrl && !RecHotkey.Alt && !RecHotkey.Shift)
                                    || (vk == StopHotkey.Vk && !StopHotkey.Ctrl && !StopHotkey.Alt && !StopHotkey.Shift);
                    if ((k.flags & 0x10) == 0 && !isStopOrRec) {
                        double t = _recSw.Elapsed.TotalMilliseconds;
                        if (IsRobloxFgFast(t)) {
                            int sc = (int)k.scanCode;
                            int ext = ((k.flags & 0x01) != 0) ? 1 : 0;
                            lock (_recLock) {
                                if (isDown) {
                                    if (!_heldKeys.Contains(vk)) {
                                        _heldKeys.Add(vk);
                                        RecEvents.Add(new MacroEvent { t = Math.Round(t, 3), type = "kd", vk = vk, sc = sc, ext = ext, key = ((Keys)vk).ToString() });
                                        RecKeyCount++;
                                    }
                                } else {
                                    _heldKeys.Remove(vk);
                                    RecEvents.Add(new MacroEvent { t = Math.Round(t, 3), type = "ku", vk = vk, sc = sc, ext = ext, key = ((Keys)vk).ToString() });
                                    RecKeyCount++;
                                }
                            }
                        }
                    }
                }
            }
            return CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        static IntPtr MsCallback(int nCode, IntPtr wParam, IntPtr lParam) {
            if (nCode >= 0 && IsRecording) {
                int msg = wParam.ToInt32();
                var m = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                if ((m.flags & 0x01) == 0) {
                    double t = _recSw.Elapsed.TotalMilliseconds;
                    if (IsRobloxFgFast(t)) {
                        Native.POINT cur; Native.GetCursorPos(out cur);
                        int dx = m.pt.X - cur.X, dy = m.pt.Y - cur.Y;
                        int cx = m.pt.X - _cX, cy = m.pt.Y - _cY;
                        double rx = Math.Round(cx / (double)_cW, 5), ry = Math.Round(cy / (double)_cH, 5);

                        if (msg == WM_MOUSEMOVE) {
                            _accDx += dx; _accDy += dy;
                            double minGap = (_lDown || _rDown || _mDown) ? 6.0 : 14.0;
                            if ((t - _lastMoveMs) >= minGap && (_accDx != 0 || _accDy != 0)) {
                                _lastMoveMs = t;
                                int sdx = _accDx, sdy = _accDy; _accDx = 0; _accDy = 0;
                                lock (_recLock) {
                                    RecEvents.Add(new MacroEvent { t = Math.Round(t, 3), type = "mm", x = cx, y = cy, rx = rx, ry = ry, dx = sdx, dy = sdy, rDown = _rDown ? 1 : 0 });
                                    RecMouseCount++;
                                }
                            }
                        } else if (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP || msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP ||
                                   msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP || msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP) {
                            string btn = "L"; bool down = false;
                            if (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP) { btn = "L"; down = (msg == WM_LBUTTONDOWN); _lDown = down; }
                            else if (msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP) { btn = "R"; down = (msg == WM_RBUTTONDOWN); _rDown = down; }
                            else if (msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP) { btn = "M"; down = (msg == WM_MBUTTONDOWN); _mDown = down; }
                            else { btn = (((m.mouseData >> 16) & 0xFFFF) == 1) ? "X1" : "X2"; down = (msg == WM_XBUTTONDOWN); }
                            lock (_recLock) {
                                RecEvents.Add(new MacroEvent { t = Math.Round(t, 3), type = down ? "md" : "mu", btn = btn, x = cx, y = cy, rx = rx, ry = ry, rDown = _rDown ? 1 : 0 });
                                RecMouseCount++;
                            }
                        } else if (msg == WM_MOUSEWHEEL) {
                            int delta = (short)((m.mouseData >> 16) & 0xFFFF);
                            lock (_recLock) {
                                RecEvents.Add(new MacroEvent { t = Math.Round(t, 3), type = "mw", delta = delta, x = cx, y = cy, rx = rx, ry = ry });
                                RecMouseCount++;
                            }
                        }
                    }
                }
            }
            return CallNextHookEx(_msHook, nCode, wParam, lParam);
        }

        static string Esc(string s) { return string.IsNullOrEmpty(s) ? "" : s.Replace("\\", "\\\\").Replace("\"", "\\\""); }

        public static string BuildSummary(List<MacroEvent> evs) {
            if (evs == null || evs.Count == 0) return "Empty";
            List<string> keys = new List<string>();
            bool hasClick = false, hasRmb = false, hasWheel = false;
            double durMs = Math.Max(0.0, evs[evs.Count - 1].t - evs[0].t);
            foreach (var e in evs) {
                if (e.type == "kd" && !string.IsNullOrEmpty(e.key)) {
                    string kn = e.key.Length == 2 && e.key[0] == 'D' && char.IsDigit(e.key[1]) ? e.key.Substring(1) : e.key;
                    if (!keys.Contains(kn) && keys.Count < 4) keys.Add(kn);
                }
                if (e.type == "md") { if (e.btn == "R") hasRmb = true; else hasClick = true; }
                if (e.type == "mw") hasWheel = true;
            }
            List<string> parts = new List<string>();
            if (keys.Count > 0) parts.Add(string.Join(" + ", keys.ToArray()));
            if (hasClick) parts.Add("Click");
            if (hasRmb) parts.Add("RMB");
            if (hasWheel) parts.Add("Wheel");
            if (parts.Count == 0) parts.Add("Mouse");
            return string.Join(" · ", parts.ToArray());
        }

        public static string SaveRecording(string path, string name, bool trimStart, bool keepEndWait) {
            List<MacroEvent> copy;
            lock (_recLock) { copy = new List<MacroEvent>(RecEvents); }
            return SaveEvents(path, name, copy, trimStart, keepEndWait, RecClientX, RecClientY, RecClientW, RecClientH, RecKeyCount, RecMouseCount);
        }

        public static string SaveEvents(string path, string name, List<MacroEvent> copy, bool trimStart, bool keepEndWait, int cx, int cy, int cw, int ch, int kCnt, int mCnt) {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            if (!keepEndWait) {
                while (copy.Count > 0 && copy[copy.Count - 1].type == "wait") copy.RemoveAt(copy.Count - 1);
            }

            if (trimStart && copy.Count > 0) {
                int firstAct = -1;
                for (int i = 0; i < copy.Count; i++) {
                    if (copy[i].type == "kd" || copy[i].type == "md" || copy[i].type == "mw") { firstAct = i; break; }
                }
                if (firstAct > 0) {
                    double cutT = Math.Max(0.0, copy[firstAct].t - 120.0);
                    int keepFrom = firstAct;
                    for (int i = firstAct - 1; i >= 0; i--) {
                        if (copy[i].t >= cutT) keepFrom = i; else break;
                    }
                    if (keepFrom > 0) copy.RemoveRange(0, keepFrom);
                }
            }

            double shift = (trimStart && copy.Count > 0) ? copy[0].t : 0.0;
            double durMs = copy.Count > 0 ? Math.Max(0.0, copy[copy.Count - 1].t - shift) : 0.0;
            string summary = BuildSummary(copy);

            StringBuilder sb = new StringBuilder(Math.Max(1024, copy.Count * 96));
            sb.Append("{\"version\":2,\"name\":\"").Append(Esc(name)).Append("\"");
            sb.Append(",\"recordedAt\":\"").Append(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff")).Append("\"");
            sb.Append(",\"durationMs\":").Append(Math.Round(durMs, 1).ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"summary\":\"").Append(Esc(summary)).Append("\"");
            sb.Append(",\"clientX\":").Append(cx).Append(",\"clientY\":").Append(cy);
            sb.Append(",\"clientW\":").Append(cw).Append(",\"clientH\":").Append(ch);
            sb.Append(",\"keyEvents\":").Append(kCnt).Append(",\"mouseEvents\":").Append(mCnt);
            sb.Append(",\"events\":[\n");
            for (int i = 0; i < copy.Count; i++) {
                var e = copy[i];
                double tt = Math.Max(0.0, Math.Round(e.t - shift, 3));
                sb.Append("{\"t\":").Append(tt.ToString(CultureInfo.InvariantCulture)).Append(",\"type\":\"").Append(e.type).Append("\"");
                if (e.type == "kd" || e.type == "ku") {
                    sb.Append(",\"vk\":").Append(e.vk).Append(",\"sc\":").Append(e.sc).Append(",\"ext\":").Append(e.ext).Append(",\"key\":\"").Append(Esc(e.key)).Append("\"");
                } else if (e.type == "md" || e.type == "mu") {
                    sb.Append(",\"btn\":\"").Append(e.btn).Append("\",\"x\":").Append(e.x).Append(",\"y\":").Append(e.y)
                      .Append(",\"rx\":").Append(e.rx.ToString(CultureInfo.InvariantCulture)).Append(",\"ry\":").Append(e.ry.ToString(CultureInfo.InvariantCulture));
                    if (e.rDown != 0) sb.Append(",\"rDown\":1");
                } else if (e.type == "mm") {
                    sb.Append(",\"x\":").Append(e.x).Append(",\"y\":").Append(e.y)
                      .Append(",\"rx\":").Append(e.rx.ToString(CultureInfo.InvariantCulture)).Append(",\"ry\":").Append(e.ry.ToString(CultureInfo.InvariantCulture));
                    if (e.dx != 0 || e.dy != 0) sb.Append(",\"dx\":").Append(e.dx).Append(",\"dy\":").Append(e.dy);
                    if (e.rDown != 0) sb.Append(",\"rDown\":1");
                } else if (e.type == "mw") {
                    sb.Append(",\"delta\":").Append(e.delta);
                }
                sb.Append("}"); if (i < copy.Count - 1) sb.Append(","); sb.Append("\n");
            }
            sb.Append("]}\n");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return summary;
        }

        public static List<MacroInfo> ListMacros(string macrosDir) {
            var res = new List<MacroInfo>();
            if (!Directory.Exists(macrosDir)) return res;
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var files = new DirectoryInfo(macrosDir).GetFiles("*.json");
            Array.Sort(files, (a, b) => b.LastWriteTime.CompareTo(a.LastWriteTime));
            foreach (var f in files) {
                var info = new MacroInfo {
                    file = f.Name, name = Path.GetFileNameWithoutExtension(f.Name),
                    size = f.Length, updated = f.LastWriteTime.ToString("dd.MM HH:mm"), summary = ""
                };
                try {
                    var obj = ser.DeserializeObject(File.ReadAllText(f.FullName, Encoding.UTF8)) as Dictionary<string, object>;
                    if (obj != null) {
                        if (obj.ContainsKey("keyEvents"))   info.keyEvents   = Convert.ToInt32(obj["keyEvents"]);
                        if (obj.ContainsKey("mouseEvents")) info.mouseEvents = Convert.ToInt32(obj["mouseEvents"]);
                        if (obj.ContainsKey("durationMs"))  info.durationMs  = Convert.ToDouble(obj["durationMs"], CultureInfo.InvariantCulture);
                        if (obj.ContainsKey("summary") && obj["summary"] != null && !string.IsNullOrEmpty(Convert.ToString(obj["summary"]))) {
                            info.summary = Convert.ToString(obj["summary"]);
                        }
                        if (info.durationMs <= 0 && obj.ContainsKey("events")) {
                            var arr = obj["events"] as object[];
                            if (arr != null && arr.Length > 0) {
                                var e0 = arr[0] as Dictionary<string, object>;
                                var e1 = arr[arr.Length - 1] as Dictionary<string, object>;
                                if (e0 != null && e1 != null) {
                                    info.durationMs = Math.Round(Math.Max(0, Convert.ToDouble(e1["t"], CultureInfo.InvariantCulture) - Convert.ToDouble(e0["t"], CultureInfo.InvariantCulture)), 0);
                                }
                            }
                        }
                        if (string.IsNullOrEmpty(info.summary)) {
                            info.summary = string.Format("{0} keys · {1} mouse", info.keyEvents, info.mouseEvents);
                        }
                    }
                } catch { }
                res.Add(info);
            }
            return res;
        }

        public static MacroEvent[] LoadMacroFile(string path) {
            if (!File.Exists(path)) return new MacroEvent[0];
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var obj = ser.DeserializeObject(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
            if (obj == null || !obj.ContainsKey("events")) return new MacroEvent[0];
            var arr = obj["events"] as object[];
            if (arr == null) return new MacroEvent[0];
            var list = new List<MacroEvent>(arr.Length);
            for (int i = 0; i < arr.Length; i++) {
                var d = arr[i] as Dictionary<string, object>;
                if (d == null) continue;
                var e = new MacroEvent();
                if (d.ContainsKey("t"))     e.t     = Convert.ToDouble(d["t"], CultureInfo.InvariantCulture);
                if (d.ContainsKey("type"))  e.type  = Convert.ToString(d["type"]);
                if (d.ContainsKey("vk"))    e.vk    = Convert.ToInt32(d["vk"]);
                if (d.ContainsKey("sc"))    e.sc    = Convert.ToInt32(d["sc"]);
                if (d.ContainsKey("ext"))   e.ext   = Convert.ToInt32(d["ext"]);
                if (d.ContainsKey("btn"))   e.btn   = Convert.ToString(d["btn"]);
                if (d.ContainsKey("x"))     e.x     = Convert.ToInt32(d["x"]);
                if (d.ContainsKey("y"))     e.y     = Convert.ToInt32(d["y"]);
                if (d.ContainsKey("rx"))    e.rx    = Convert.ToDouble(d["rx"], CultureInfo.InvariantCulture);
                if (d.ContainsKey("ry"))    e.ry    = Convert.ToDouble(d["ry"], CultureInfo.InvariantCulture);
                if (d.ContainsKey("dx"))    e.dx    = Convert.ToInt32(d["dx"]);
                if (d.ContainsKey("dy"))    e.dy    = Convert.ToInt32(d["dy"]);
                if (d.ContainsKey("rDown")) e.rDown = Convert.ToInt32(d["rDown"]);
                if (d.ContainsKey("delta")) e.delta = Convert.ToInt32(d["delta"]);
                if (d.ContainsKey("key"))   e.key   = Convert.ToString(d["key"]);
                list.Add(e);
            }
            return list.ToArray();
        }

        // ---------- High-Precision Background Playback with Priority-Exit Protection ----------
        static Thread _playThread;
        static volatile bool _stopPlay = false;
        public static volatile bool IsPlaying = false;
        public static volatile bool IsPriorityExit = false;
        public static int PlaySeqId = 0;
        public static volatile bool LastPlayAborted = false;
        public static volatile int PlayLoopCur = 0;
        public static volatile int PlayLoopTotal = 1;
        public static volatile int PlayProgressPct = 0;
        public static volatile bool LiveKeysOnly = false;
        public static volatile int LiveLoops = 1;
        public static double LiveSpeed = 1.0;
        static bool _liveOverrideEnabled = false;
        public static string PlayFile = "";
        public static string PlayLabel = "";
        public static string LastPlayResult = "";

        public static void StopPlay() {
            _stopPlay = true;
            Thread t = _playThread;
            if (t != null && t.IsAlive && t != Thread.CurrentThread) t.Join(350);
        }

        public static int StartPlayPresetHold(ushort sc1, ushort sc2, int holdMs, string label, bool autoFocus, bool restoreFocus, bool priorityExit) {
            var evs = new List<MacroEvent>(4) { new MacroEvent { t = 0.0, type = "kd", sc = sc1 } };
            if (sc2 > 0) evs.Add(new MacroEvent { t = 0.0, type = "kd", sc = sc2 });
            if (sc2 > 0) evs.Add(new MacroEvent { t = (double)holdMs, type = "ku", sc = sc2 });
            evs.Add(new MacroEvent { t = (double)holdMs, type = "ku", sc = sc1 });
            return StartPlayEvents(evs.ToArray(), 1.0, 1, false, true, true, label, "", autoFocus, restoreFocus, priorityExit);
        }

        public static int StartPlayFile(string path, double speed, int loops, bool trimStart, bool keysOnly, bool noMouseMove, string label, bool autoFocus, bool restoreFocus, bool priorityExit) {
            return StartPlayEvents(LoadMacroFile(path), speed, loops, trimStart, keysOnly, noMouseMove, label, Path.GetFileName(path), autoFocus, restoreFocus, priorityExit);
        }

        public static int StartPlayEvents(MacroEvent[] events, double speed, int loops, bool trimStart, bool keysOnly, bool noMouseMove, string label, string fileName, bool autoFocus, bool restoreFocus, bool priorityExit) {
            StopPlay();
            if (events == null || events.Length == 0) { LastPlayResult = "EMPTY"; LastPlayAborted = true; return -1; }
            if (speed <= 0.05) speed = 1.0;

            int seq = Interlocked.Increment(ref PlaySeqId);
            _stopPlay = false;
            IsPlaying = true;
            IsPriorityExit = priorityExit;
            LastPlayAborted = false;
            PlayLabel = label ?? "";
            PlayFile = fileName ?? "";
            PlayLoopCur = 0;
            PlayLoopTotal = loops;
            PlayProgressPct = 0;
            _liveOverrideEnabled = !priorityExit && !(label ?? "").StartsWith("BATH ");
            if (_liveOverrideEnabled) {
                LiveKeysOnly = keysOnly;
                LiveLoops = loops;
                LiveSpeed = speed;
            }

            _playThread = new Thread(() => RunPlayWorker(events, speed, loops, trimStart, keysOnly, noMouseMove, autoFocus, restoreFocus, priorityExit)) {
                IsBackground = true,
                Priority = priorityExit ? ThreadPriority.Highest : ThreadPriority.AboveNormal
            };
            _playThread.Start();
            return seq;
        }

        static void RunPlayWorker(MacroEvent[] events, double speed, int loops, bool trimStart, bool keysOnly, bool noMouseMove, bool autoFocus, bool restoreFocus, bool priorityExit) {
            var heldVk = new Dictionary<int, int>();
            var heldSc = new HashSet<int>();
            var heldExt = new Dictionary<int, bool>();
            bool lDown = false, rDown = false, mDown = false, x1Down = false, x2Down = false;
            int sent = 0, run = 0;
            bool aborted = false;
            Native.SavedFocus savedFocus = new Native.SavedFocus();

            try {
                WinInfo win = Native.GetRobloxWindow();
                if (!win.Found) { LastPlayResult = "NO_ROBLOX"; LastPlayAborted = true; return; }

                // If priorityExit and Roblox is minimized, restore it so the player doesn't die!
                if (win.IsMinimized) {
                    if (priorityExit || autoFocus) {
                        Native.ForceForeground(win.Hwnd);
                        Thread.Sleep(120);
                        win = Native.GetRobloxWindow();
                    }
                    if (win.IsMinimized || !win.Found) { LastPlayResult = "MINIMIZED"; LastPlayAborted = true; return; }
                }

                if ((autoFocus || priorityExit) && !win.IsForeground) {
                    if (restoreFocus && !priorityExit) {
                        savedFocus = Native.AcquireRobloxFocus(win.Hwnd);
                    } else if (restoreFocus && priorityExit) {
                        savedFocus = Native.AcquireRobloxFocus(win.Hwnd);
                    } else {
                        Native.ForceForeground(win.Hwnd);
                        Thread.Sleep(90);
                    }
                    win = Native.GetRobloxWindow();
                }

                // Second focus attempt if Windows resisted
                if (!win.IsForeground) {
                    Native.ForceForeground(win.Hwnd);
                    Thread.Sleep(110);
                    win = Native.GetRobloxWindow();
                }
                if (!win.IsForeground) { LastPlayResult = "NOT_FOREGROUND"; LastPlayAborted = true; return; }

                var list = new List<MacroEvent>(events.Length);
                for (int i = 0; i < events.Length; i++) {
                    var e = events[i];
                    if (noMouseMove && e.type == "mm") continue;
                    list.Add(e);
                }
                if (list.Count == 0) { LastPlayResult = "NO_EVENTS"; return; }

                if (trimStart && !keysOnly) {
                    int firstAct = -1;
                    for (int i = 0; i < list.Count; i++) {
                        if (list[i].type == "kd" || list[i].type == "md" || list[i].type == "mw") { firstAct = i; break; }
                    }
                    if (firstAct > 1 && (list[firstAct].t - list[0].t) > 400.0) {
                        double cutT = Math.Max(0.0, list[firstAct].t - 100.0);
                        int keepFrom = firstAct;
                        for (int i = firstAct - 1; i >= 0; i--) { if (list[i].t >= cutT) keepFrom = i; else break; }
                        if (keepFrom > 0) list.RemoveRange(0, keepFrom);
                    }
                }

                double baseT = trimStart ? list[0].t : 0.0;
                IntPtr rbx = win.Hwnd;
                int cx = win.ClientX, cy = win.ClientY, cw = win.ClientW, ch = win.ClientH;

                while (!aborted && !_stopPlay) {
                    int effLoops = _liveOverrideEnabled ? LiveLoops : loops;
                    PlayLoopTotal = effLoops;
                    if (effLoops > 0 && run >= effLoops) break;
                    double effSpeed = _liveOverrideEnabled ? Math.Max(0.2, Math.Min(4.0, LiveSpeed)) : speed;
                    double totalSpanMs = Math.Max(1.0, (list[list.Count - 1].t - baseT) / effSpeed);
                    run++; PlayLoopCur = run;
                    Stopwatch sw = Stopwatch.StartNew();
                    long lastChk = 0;
                    int fgMiss = 0;
                    for (int i = 0; i < list.Count; i++) {
                        var e = list[i];
                        bool effKeysOnly = _liveOverrideEnabled ? LiveKeysOnly : keysOnly;
                        if (effKeysOnly && e.type != "kd" && e.type != "ku" && e.type != "wait") {
                            if (lDown) { Native.LeftUp(); lDown = false; }
                            if (rDown) { Native.RightUp(); rDown = false; }
                            if (mDown) { Native.MiddleUp(); mDown = false; }
                            continue;
                        }
                        effSpeed = _liveOverrideEnabled ? Math.Max(0.2, Math.Min(4.0, LiveSpeed)) : speed;
                        double targetMs = Math.Max(0.0, (e.t - baseT) / effSpeed);
                        while (true) {
                            if (_stopPlay) { aborted = true; break; }
                            double elapsed = sw.Elapsed.TotalMilliseconds;
                            double rem = targetMs - elapsed;
                            PlayProgressPct = Math.Max(0, Math.Min(100, (int)Math.Round((elapsed / totalSpanMs) * 100.0)));
                            if (rem <= 0.0) break;
                            if (sw.ElapsedMilliseconds - lastChk >= 25) {
                                lastChk = sw.ElapsedMilliseconds;
                                if (Native.IsBindPressed(StopHotkey)) { aborted = true; break; }
                                if (Native.GetForegroundWindow() != rbx) {
                                    if (priorityExit) {
                                        // NEVER abort a bath exit on focus flicker — reclaim Roblox focus immediately!
                                        Native.ForceForeground(rbx);
                                    } else if (++fgMiss >= 4) {
                                        aborted = true; break;
                                    }
                                } else {
                                    fgMiss = 0;
                                }
                            }
                            if (rem > 2.5) Thread.Sleep(1); else Thread.SpinWait(20);
                        }
                        if (aborted || _stopPlay) { aborted = true; break; }

                        if (e.type == "kd" || e.type == "ku") {
                            ushort sc = (ushort)(e.sc > 0 ? e.sc : (int)Native.MapVirtualKey((uint)e.vk, 0));
                            ushort vk = (ushort)(e.vk > 0 ? e.vk : (int)Native.MapVirtualKey(sc, 1));
                            bool ext = (e.ext == 1), up = (e.type == "ku");
                            Native.SendKeyVkExt(vk, sc, up, ext);
                            if (up) { heldSc.Remove(sc); } else { heldSc.Add(sc); heldVk[sc] = vk; heldExt[sc] = ext; }
                            sent++;
                        } else if (e.type == "mm") {
                            if ((rDown || e.rDown == 1) && (e.dx != 0 || e.dy != 0)) {
                                Native.MouseMoveRel(e.dx, e.dy);
                            } else {
                                int tx = cx + (int)Math.Round(e.rx * cw);
                                int ty = cy + (int)Math.Round(e.ry * ch);
                                tx = Math.Max(cx + 2, Math.Min(cx + cw - 2, tx));
                                ty = Math.Max(cy + 2, Math.Min(cy + ch - 2, ty));
                                Native.MoveCursorNudge(tx, ty);
                            }
                            sent++;
                        } else if (e.type == "md" || e.type == "mu") {
                            bool down = (e.type == "md");
                            if (!rDown) {
                                int tx = cx + (int)Math.Round(e.rx * cw);
                                int ty = cy + (int)Math.Round(e.ry * ch);
                                tx = Math.Max(cx + 2, Math.Min(cx + cw - 2, tx));
                                ty = Math.Max(cy + 2, Math.Min(cy + ch - 2, ty));
                                Native.MoveCursorNudge(tx, ty);
                            }
                            if (e.btn == "L") { if (down) Native.LeftDown(); else Native.LeftUp(); lDown = down; }
                            else if (e.btn == "R") { if (down) Native.RightDown(); else Native.RightUp(); rDown = down; }
                            else if (e.btn == "M") { if (down) Native.MiddleDown(); else Native.MiddleUp(); mDown = down; }
                            else if (e.btn == "X1") { Native.XButton(down ? 0x0080u : 0x0100u, 1u); x1Down = down; }
                            else if (e.btn == "X2") { Native.XButton(down ? 0x0080u : 0x0100u, 2u); x2Down = down; }
                            sent++;
                        } else if (e.type == "mw") {
                            Native.MouseWheel(e.delta); sent++;
                        }
                    }
                    foreach (int sc in heldSc) Native.SendKeyVkExt((ushort)(heldVk.ContainsKey(sc) ? heldVk[sc] : 0), (ushort)sc, true, heldExt.ContainsKey(sc) && heldExt[sc]);
                    heldSc.Clear();
                    if (lDown) { Native.LeftUp(); lDown = false; }
                    if (rDown) { Native.RightUp(); rDown = false; }
                    if (mDown) { Native.MiddleUp(); mDown = false; }
                    if (x1Down) { Native.XButton(0x0100u, 1u); x1Down = false; }
                    if (x2Down) { Native.XButton(0x0100u, 2u); x2Down = false; }
                }
                PlayProgressPct = aborted ? PlayProgressPct : 100;
                LastPlayAborted = aborted;
                LastPlayResult = string.Format("DONE aborted={0} runs={1} sent={2}", aborted, run, sent);
            } catch (Exception ex) {
                LastPlayAborted = true; LastPlayResult = "ERR:" + ex.Message;
            } finally {
                foreach (int sc in heldSc) Native.SendKeyVkExt((ushort)(heldVk.ContainsKey(sc) ? heldVk[sc] : 0), (ushort)sc, true, heldExt.ContainsKey(sc) && heldExt[sc]);
                if (lDown) Native.LeftUp(); if (rDown) Native.RightUp(); if (mDown) Native.MiddleUp();
                if (x1Down) Native.XButton(0x0100u, 1u); if (x2Down) Native.XButton(0x0100u, 2u);
                if (restoreFocus && savedFocus.Switched) Native.RestoreFocus(savedFocus);
                IsPlaying = false;
                IsPriorityExit = false;
            }
        }
    }
}
