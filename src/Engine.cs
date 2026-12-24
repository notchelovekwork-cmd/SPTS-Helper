using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace SptsHelper {
    public class UiSnapshot {
        public bool RobloxFound, RobloxFg, RobloxMinimized;
        public int ClientW, ClientH;
        public double Scale;
        public bool BridgeRunning;
        public int BridgePort;
        public int SessionSec;

        public bool HpVisible;
        public double HpPct = 100.0;

        public int MoveMode; // 0=off, 1=ws, 2=ad
        public bool ClickerOn, NpcOn, AfkOn;
        public int RetreatPhase;
        public string FarmInfo = "";

        public string BathState = "PAUSED";
        public int BathCycles, BathOkCycles;
        public double BathMinHp = 100.0;
        public string BathLog = "";

        public bool IsRecording, IsPlaying;
        public string RecTarget = "library";
        public int RecElapsedSec, RecKeys, RecMouse;
        public int PlayLoopCur, PlayLoopTotal, PlayProgressPct;
        public string PlayFile = "";
        public string MacroStatus = "";

        public int AfkNextSec = -1;
        public int AfkPulseCount;
        public string AfkStatus = "";

        public int GfxLevel = 10;
        public bool TelegramRunning;
        public bool HasActiveWorkMode;
        public string LastPrimaryMode = "";
    }

    public class AutomationEngine : IDisposable {
        static readonly Dictionary<string, ushort> ScMap = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase) {
            {"1",0x02},{"2",0x03},{"3",0x04},{"4",0x05},{"5",0x06},{"6",0x07},{"7",0x08},{"8",0x09},{"9",0x0A},{"0",0x0B},
            {"Q",0x10},{"W",0x11},{"E",0x12},{"R",0x13},{"T",0x14},
            {"I",0x17},{"O",0x18},
            {"A",0x1E},{"S",0x1F},{"D",0x20},{"F",0x21},{"G",0x22},
            {"Z",0x2C},{"X",0x2D},{"C",0x2E},{"V",0x2F},{"B",0x30},
            {"M",0x32},{"SPACE",0x39}
        };
        const ushort SC_1 = 0x02, SC_2 = 0x03, SC_3 = 0x04;
        const ushort SC_W = 0x11, SC_R = 0x13, SC_A = 0x1E, SC_S = 0x1F, SC_D = 0x20, SC_B = 0x30, SC_SPACE = 0x39;
        const ushort SC_ESC = 0x01, SC_ENTER = 0x1C, SC_LSHIFT = 0x2A, SC_F10 = 0x44;
        const int VK_F10 = 0x79, VK_LSHIFT = 0xA0;
        volatile bool _actionCancel;

        public readonly string AppDir;
        public readonly string MacrosDir;
        public readonly string ConfigPath;
        public readonly string LinksPath;
        public readonly string TokenPath;
        public readonly string PortPath;
        public readonly string BathLogPath;
        public readonly string DiagLogPath;
        public readonly string TgTokenPath;
        public readonly string TgScriptPath;

        public readonly AppConfig Config;
        public readonly LinksConfig Links;
        public readonly BathEngine Bath;
        public readonly object StateLock = new object();

        public Action<Action> InvokeOnUi;
        public Func<Rectangle> GetPanelRect;
        public Action OnMacrosChanged;
        public Action OnToggleCompactRequested;
        public Action<string> OnToastRequested;

        public volatile bool SuppressHotkeys = false; // True while capturing a new keybinding!

        volatile bool _running;
        Thread _workerThread;

        // Bridge
        HttpListener _listener;
        Thread _bridgeThread;
        volatile bool _bridgeRunning;
        int _bridgePort = 8768;
        string _bridgeToken = "";
        static readonly JavaScriptSerializer Ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        // Optional local Telegram bot process
        Process _tgProcess;

        // Farm runtime
        int _moveMode;
        bool _clickerOn, _npcOn, _afkOn;
        int _retreatPhase, _phase, _rotSlot = 1;
        bool _flip;
        int _lowHpCount, _deadCount, _highHpCount;
        int _lastTargetX = -1, _lastTargetY = -1, _prevCandX = -1, _prevCandY = -1;
        long _prevCandMs;
        readonly HashSet<int> _heldKeys = new HashSet<int>();
        string _farmInfo = "Ready";

        // Anti-AFK runtime
        int _afkPulseCount;
        string _afkStatus = "Off";

        // Macro runtime
        string _recTarget = "library";
        string _recCustomName = "";
        string _macroStatus = "Ready";
        bool _wasPlaying;
        string _lastPrimaryMode = "bath"; // bath | macro | clicker | move1 | move2 | npc
        string _lastPlayedMacroPath = "";

        // Hotkey edge-detection state
        readonly Dictionary<string, bool> _prevBindDown = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, KeyBind> _parsedBinds = new Dictionary<string, KeyBind>(StringComparer.OrdinalIgnoreCase);

        // Timers & caches
        readonly Stopwatch _sessionSw = Stopwatch.StartNew();
        readonly Stopwatch _phaseSw = Stopwatch.StartNew();
        readonly Stopwatch _clickSw = Stopwatch.StartNew();
        readonly Stopwatch _hpSw = Stopwatch.StartNew();
        readonly Stopwatch _discSw = Stopwatch.StartNew();
        readonly Stopwatch _rotSw = Stopwatch.StartNew();
        readonly Stopwatch _afkSw = Stopwatch.StartNew();
        readonly Stopwatch _npcSw = Stopwatch.StartNew();
        readonly Stopwatch _retreatSw = Stopwatch.StartNew();

        HpResult _lastHp = new HpResult();
        WinInfo _lastWin = new WinInfo();
        int _gfxLevel = 10;
        volatile bool _gfxBusy;
        volatile bool _resetBusy;
        Timer _saveDebounceTimer;
        volatile bool _configDirty;
        readonly Queue<string> _diagErrors = new Queue<string>(16);

        public AutomationEngine(string appDir) {
            AppDir = appDir;
            MacrosDir = Path.Combine(appDir, "macros");
            ConfigPath = Path.Combine(appDir, "config.json");
            LinksPath = Path.Combine(appDir, "links.json");
            TokenPath = Path.Combine(appDir, ".bridge_token");
            PortPath = Path.Combine(appDir, ".bridge_port");
            BathLogPath = Path.Combine(appDir, "bath_log.txt");
            DiagLogPath = Path.Combine(appDir, "diagnostics.log");
            TgTokenPath = Path.Combine(appDir, ".tg_bot_token");
            TgScriptPath = Path.Combine(appDir, "spts_tg_bot.py");

            if (!Directory.Exists(MacrosDir)) Directory.CreateDirectory(MacrosDir);
            Config = AppConfig.Load(ConfigPath);
            Links = LinksConfig.Load(LinksPath);
            Bath = new BathEngine(this, BathLogPath);
            _gfxLevel = ReadRobloxSavedGfxLevel();
            _saveDebounceTimer = new Timer(_ => FlushConfigIfDirty(), null, Timeout.Infinite, Timeout.Infinite);
            RebuildParsedBinds();
        }

        public void RebuildParsedBinds() {
            lock (StateLock) {
                _parsedBinds.Clear();
                Config.EnsureDefaultBinds();
                foreach (var kv in Config.binds) {
                    _parsedBinds[kv.Key] = KeyBindHelper.Parse(kv.Value);
                }
                if (_parsedBinds.ContainsKey("rec")) MacroEngine.RecHotkey = _parsedBinds["rec"];
                if (_parsedBinds.ContainsKey("stop")) MacroEngine.StopHotkey = _parsedBinds["stop"];
            }
        }

        public void RecordDiagnosticError(string source, Exception ex) {
            string msg = string.Format("[{0}] {1}: {2}", DateTime.Now.ToString("HH:mm:ss"), source, ex != null ? ex.Message : "unknown");
            lock (StateLock) {
                if (_diagErrors.Count >= 12) _diagErrors.Dequeue();
                _diagErrors.Enqueue(msg);
            }
            try { File.AppendAllText(DiagLogPath, msg + "\r\n", Encoding.UTF8); } catch { }
        }

        void FlushConfigIfDirty() {
            if (!_configDirty) return;
            _configDirty = false;
            try { Config.Save(ConfigPath); } catch { }
        }

        static int ReadRobloxSavedGfxLevel() {
            try {
                string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "GlobalBasicSettings_13.xml");
                if (File.Exists(p)) {
                    string txt = File.ReadAllText(p, Encoding.UTF8);
                    var m = Regex.Match(txt, @"SavedQualityLevel""\s*>\s*(\d+)\s*<");
                    if (m.Success) {
                        int v;
                        if (int.TryParse(m.Groups[1].Value, out v) && v >= 1 && v <= 10) return v;
                    }
                }
            } catch { }
            return 10;
        }

        public void Start(bool startBridge) {
            if (_running) return;
            _running = true;
            Native.timeBeginPeriod(1);
            if (startBridge && Config.bridgeOn) StartBridge();
            Bath.StartThreads();
            _workerThread = new Thread(WorkerLoop) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "MainFarmWorker" };
            _workerThread.Start();
            if (Config.telegramOn && HasTelegramToken()) StartTelegramBot();
        }

        public void Dispose() {
            _running = false;
            Bath.Dispose(); // Runs Safe Exit first if currently inside a bath!
            StopBridge();
            StopTelegramBot();
            try { if (MacroEngine.IsRecording && InvokeOnUi != null) InvokeOnUi(() => MacroEngine.StopRecording()); } catch { }
            MacroEngine.StopPlay();
            ReleaseAll();
            try { if (_saveDebounceTimer != null) _saveDebounceTimer.Dispose(); } catch { }
            Config.Save(ConfigPath);
            Native.timeEndPeriod(1);
        }

        public void SaveConfig() {
            _configDirty = true;
            try { if (_saveDebounceTimer != null) _saveDebounceTimer.Change(220, Timeout.Infinite); else Config.Save(ConfigPath); }
            catch { Config.Save(ConfigPath); }
        }

        public UiSnapshot GetSnapshot() {
            lock (StateLock) {
                int afkRem = _afkOn ? Math.Max(0, (int)(Config.afkIntervalSec - _afkSw.Elapsed.TotalSeconds)) : -1;
                string bState = Bath.State;
                HpResult hp = (bState != "PAUSED") ? Bath.LatestHp : _lastHp;
                return new UiSnapshot {
                    RobloxFound = _lastWin.Found, RobloxFg = _lastWin.IsForeground, RobloxMinimized = _lastWin.IsMinimized,
                    ClientW = _lastWin.ClientW, ClientH = _lastWin.ClientH, Scale = _lastWin.Scale,
                    BridgeRunning = _bridgeRunning, BridgePort = _bridgePort, SessionSec = (int)_sessionSw.Elapsed.TotalSeconds,
                    HpVisible = hp != null && hp.Visible, HpPct = hp != null ? hp.Pct : 100.0,
                    MoveMode = _moveMode, ClickerOn = _clickerOn, NpcOn = _npcOn, AfkOn = _afkOn, RetreatPhase = _retreatPhase,
                    FarmInfo = _farmInfo,
                    BathState = bState, BathCycles = Bath.Cycles, BathOkCycles = Bath.OkCycles, BathMinHp = Bath.MinHp, BathLog = Bath.LastLog,
                    IsRecording = MacroEngine.IsRecording, IsPlaying = MacroEngine.IsPlaying,
                    RecTarget = _recTarget, RecElapsedSec = (int)MacroEngine.RecElapsedSec(),
                    RecKeys = MacroEngine.RecKeyCount, RecMouse = MacroEngine.RecMouseCount,
                    PlayLoopCur = MacroEngine.PlayLoopCur, PlayLoopTotal = MacroEngine.PlayLoopTotal, PlayProgressPct = MacroEngine.PlayProgressPct,
                    PlayFile = MacroEngine.PlayFile,
                    MacroStatus = _macroStatus,
                    AfkNextSec = afkRem, AfkPulseCount = _afkPulseCount, AfkStatus = _afkStatus,
                    GfxLevel = _gfxLevel,
                    TelegramRunning = IsTelegramRunning(),
                    HasActiveWorkMode = (bState != "PAUSED" || MacroEngine.IsPlaying || _clickerOn || _moveMode > 0 || _npcOn),
                    LastPrimaryMode = _lastPrimaryMode
                };
            }
        }

        void ReleaseAll() {
            Native.Up(SC_W); Native.Up(SC_A); Native.Up(SC_S); Native.Up(SC_D);
            Native.Up(SC_R); Native.Up(SC_B); Native.Up(SC_SPACE);
            Native.LeftUp(); Native.RightUp(); Native.MiddleUp();
            _heldKeys.Clear();
        }

        void PressOnce(ushort sc) { if (_heldKeys.Add(sc)) Native.Down(sc); }
        void ReleaseOnce(ushort sc) { if (_heldKeys.Remove(sc)) Native.Up(sc); }

        Rectangle SafePanelRect() {
            try { return GetPanelRect != null ? GetPanelRect() : Rectangle.Empty; } catch { return Rectangle.Empty; }
        }

        public string ResolveMacroPath(string name) {
            if (string.IsNullOrWhiteSpace(name)) return "";
            if (File.Exists(name)) return name;
            string fn = name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? name : (name + ".json");
            return Path.Combine(MacrosDir, fn);
        }

        // ---------- Public Controls ----------
        public void SetMoveMode(int mode, bool toggleIfSame = true) {
            lock (StateLock) {
                if (Bath.State != "PAUSED" && mode > 0) Bath.SetRunning(false, false);
                ReleaseAll(); _retreatPhase = 0;
                _moveMode = (toggleIfSame && _moveMode == mode) ? 0 : mode;
                if (_moveMode == 1) _lastPrimaryMode = "move1";
                else if (_moveMode == 2) _lastPrimaryMode = "move2";
                _phase = 0; _phaseSw.Restart();
            }
        }

        public void SetClicker(bool on) { lock (StateLock) { _clickerOn = on; if (on) _lastPrimaryMode = "clicker"; _clickSw.Restart(); } }
        public void ToggleClicker() { lock (StateLock) { _clickerOn = !_clickerOn; if (_clickerOn) _lastPrimaryMode = "clicker"; _clickSw.Restart(); } }

        public void SetNpc(bool on) { lock (StateLock) { _npcOn = on; if (on) _lastPrimaryMode = "npc"; _npcSw.Restart(); _prevCandX = -1; } }
        public void ToggleNpc() { lock (StateLock) { _npcOn = !_npcOn; if (_npcOn) _lastPrimaryMode = "npc"; _npcSw.Restart(); _prevCandX = -1; } }

        public void SetAfk(bool on) {
            bool doNow = false;
            lock (StateLock) {
                _afkOn = on;
                _afkSw.Restart();
                if (!_afkOn) _afkStatus = "Off";
                else doNow = true;
            }
            if (doNow) ThreadPool.QueueUserWorkItem(_ => DoSmartAntiAfkNow());
        }

        public void ToggleAfk() {
            bool cur;
            lock (StateLock) cur = _afkOn;
            SetAfk(!cur);
        }

        public void SetBathRunning(bool run) {
            if (run) {
                if (MacroEngine.IsRecording) StopRecordingFlow(true);
                lock (StateLock) { _moveMode = 0; _retreatPhase = 0; _lastPrimaryMode = "bath"; ReleaseAll(); }
                Bath.SetRunning(true, false);
            } else {
                Bath.SetRunning(false, false);
            }
        }

        public void RememberPlayedMacro(string path) {
            lock (StateLock) {
                _lastPlayedMacroPath = path ?? "";
                _lastPrimaryMode = "macro";
            }
        }

        // Smart Compact Bar button: pauses ONLY the active work mode (Bath / Macro / Clicker / Move / NPC) WITHOUT disabling Anti-AFK!
        // Clicking again resumes that exact mode!
        public string TogglePauseCurrentMode(string fallbackMacroPath) {
            if (Bath.State != "PAUSED") {
                lock (StateLock) { _lastPrimaryMode = "bath"; }
                Bath.SetRunning(false, false); // Safe Pause (exits bath first, keeps AFK untouched!)
                return "Paused Bath";
            }
            if (MacroEngine.IsPlaying) {
                MacroEngine.StopPlay();
                return "Paused Macro";
            }
            bool hadFarm = false;
            lock (StateLock) {
                if (_clickerOn) { _clickerOn = false; _lastPrimaryMode = "clicker"; hadFarm = true; }
                if (_moveMode > 0) { _lastPrimaryMode = (_moveMode == 1 ? "move1" : "move2"); _moveMode = 0; ReleaseAll(); hadFarm = true; }
                if (_npcOn) { _npcOn = false; _lastPrimaryMode = "npc"; hadFarm = true; }
            }
            if (hadFarm) return "Paused Farm";

            // Nothing active -> Resume last primary mode!
            string lastMode, lastMac;
            lock (StateLock) { lastMode = _lastPrimaryMode; lastMac = _lastPlayedMacroPath; }
            if (lastMode == "macro") {
                string p = !string.IsNullOrEmpty(lastMac) && File.Exists(lastMac) ? lastMac : fallbackMacroPath;
                if (!string.IsNullOrEmpty(p) && File.Exists(p)) {
                    MacroEngine.StartPlayFile(p, Config.macSpeed, Config.macLoops, Config.macTrimStart, Config.macKeysOnly, false, Path.GetFileName(p), true, false, false);
                    return "Resumed " + Path.GetFileNameWithoutExtension(p);
                }
            } else if (lastMode == "clicker") {
                SetClicker(true); return "Resumed Clicker";
            } else if (lastMode == "move1") {
                SetMoveMode(1, false); return "Resumed W+Space";
            } else if (lastMode == "move2") {
                SetMoveMode(2, false); return "Resumed A/D+Jump";
            } else if (lastMode == "npc") {
                SetNpc(true); return "Resumed Auto-NPC";
            }
            SetBathRunning(true);
            return "Started Bath";
        }

        public void TestHealAction() { Bath.TestHealAction(); }

        public void ToggleBath() { SetBathRunning(Bath.State == "PAUSED"); }

        public void StopAll(string reason = "Stopped") {
            _actionCancel = true;
            if (MacroEngine.IsRecording) StopRecordingFlow(true);
            Bath.SetRunning(false, true); // Immediate emergency stop!
            MacroEngine.StopPlay();
            lock (StateLock) {
                _moveMode = 0; _clickerOn = false; _npcOn = false; _afkOn = false; _retreatPhase = 0;
                _prevCandX = -1; _prevCandY = -1;
                ReleaseAll();
                Native.ReleaseModifiers();
                if (!string.IsNullOrEmpty(reason)) _farmInfo = reason;
            }
        }

        public void TestBathAction(string kind) {
            Bath.LaunchAction(kind, 0, kind == "exit");
        }

        public void DoQuickRespawn() {
            if (_resetBusy) return;
            _resetBusy = true;
            ThreadPool.QueueUserWorkItem(_ => {
                try {
                    Native.WaitModifiersReleased(400);
                    var win = Native.GetRobloxWindow();
                    if (!win.Found || win.IsMinimized) return;
                    if (!win.IsForeground) { Native.ForceForeground(win.Hwnd); Thread.Sleep(100); win = Native.GetRobloxWindow(); }
                    if (!win.IsForeground) return;
                    Thread.Sleep(90);
                    Native.TapKeyVk(0x1B, SC_ESC, 60);
                    Thread.Sleep(400);
                    Native.TapKeyVk(0x52, SC_R, 60);
                    Thread.Sleep(400);
                    Native.TapKeyVk(0x0D, SC_ENTER, 65);
                    Thread.Sleep(240);
                    Native.TapKeyVk(0x0D, SC_ENTER, 65);
                    Native.BeepAsync(620, 60);
                } catch (Exception ex) {
                    RecordDiagnosticError("QuickRespawn", ex);
                } finally {
                    _resetBusy = false;
                }
            });
        }

        static void SendF10Burst(int count, bool withShift) {
            if (count <= 0) return;
            if (withShift) {
                Native.SendKeyVkExt(VK_LSHIFT, SC_LSHIFT, false, false);
                Thread.Sleep(22);
            }
            try {
                for (int i = 0; i < count; i++) {
                    Native.SendKeyVkExt(VK_F10, SC_F10, false, false);
                    Thread.Sleep(18);
                    Native.SendKeyVkExt(VK_F10, SC_F10, true, false);
                    Thread.Sleep(18);
                }
            } finally {
                if (withShift) {
                    Thread.Sleep(14);
                    Native.SendKeyVkExt(VK_LSHIFT, SC_LSHIFT, true, false);
                }
            }
        }

        public void SetGraphicsLevel(int level, bool waitModRelease = false) {
            int tgt = Math.Max(1, Math.Min(10, level));
            if (_gfxBusy) return;
            _gfxBusy = true;
            ThreadPool.QueueUserWorkItem(_ => {
                try {
                    if (waitModRelease) Native.WaitModifiersReleased(500);
                    var win = Native.GetRobloxWindow();
                    if (!win.Found || win.IsMinimized) {
                        lock (StateLock) { _gfxLevel = tgt; }
                        return;
                    }
                    Native.SavedFocus sf = new Native.SavedFocus();
                    if (!win.IsForeground) sf = Native.AcquireRobloxFocus(win.Hwnd);
                    try {
                        if (tgt == 1) SendF10Burst(10, true);
                        else if (tgt == 10) SendF10Burst(10, false);
                        else { SendF10Burst(10, true); Thread.Sleep(30); SendF10Burst(tgt - 1, false); }
                        lock (StateLock) { _gfxLevel = tgt; }
                    } finally {
                        if (sf.Switched) Native.RestoreFocus(sf);
                    }
                } finally { _gfxBusy = false; }
            });
        }

        public void ToggleGraphicsMinMax() {
            int cur;
            lock (StateLock) cur = _gfxLevel;
            SetGraphicsLevel(cur > 3 ? 1 : 10, false);
        }

        public bool StartRecordingFlow(string target = "library", string customName = "", double maxSec = 600.0) {
            if (MacroEngine.IsRecording) return false;
            Bath.SetRunning(false, false);
            lock (StateLock) {
                _moveMode = 0; _clickerOn = false; _npcOn = false;
                ReleaseAll();
                _recTarget = target;
                _recCustomName = customName ?? "";
                _macroStatus = "Recording Roblox input...";
            }
            if (InvokeOnUi != null) InvokeOnUi(() => MacroEngine.StartRecording(maxSec));
            else MacroEngine.StartRecording(maxSec);
            Native.BeepAsync(880, 75);
            return true;
        }

        public string StopRecordingFlow(bool discard = false) {
            if (!MacroEngine.IsRecording) return null;
            int cnt = 0;
            if (InvokeOnUi != null) InvokeOnUi(() => { cnt = MacroEngine.StopRecording(); });
            else cnt = MacroEngine.StopRecording();

            if (discard || cnt == 0) {
                lock (StateLock) { _macroStatus = discard ? "Recording cancelled" : "Empty recording (no Roblox input)"; }
                Native.BeepAsync(420, 90);
                return null;
            }

            string ts = DateTime.Now.ToString("HHmmss");
            string baseName;
            if (!string.IsNullOrWhiteSpace(_recCustomName)) baseName = Regex.Replace(_recCustomName, @"[^a-zA-Z0-9_\-]", "_");
            else if (_recTarget == "bath_enter") baseName = "bath_enter_" + ts;
            else if (_recTarget == "bath_exit")  baseName = "bath_exit_" + ts;
            else if (_recTarget == "bath_heal")  baseName = "bath_heal_" + ts;
            else baseName = "macro_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");

            string fileName = baseName + ".json";
            string outPath = Path.Combine(MacrosDir, fileName);
            bool isBath = _recTarget.StartsWith("bath_");
            bool trim = isBath || Config.macTrimStart;
            // Always keep end wait for exit macros (Slot 5 trailing hit!) or when user checked Keep end wait
            bool keepTail = (_recTarget == "bath_exit") || (!isBath && Config.macKeepEndWait);
            string summary = MacroEngine.SaveRecording(outPath, baseName, trim, keepTail);

            lock (StateLock) {
                if (_recTarget == "bath_enter") { Config.bathMode = "macro"; Config.bathEnterAction = fileName; Bath.Log("Recorded Enter: " + fileName); }
                else if (_recTarget == "bath_exit") { Config.bathMode = "macro"; Config.bathExitAction = fileName; Bath.Log("Recorded Exit: " + fileName); }
                else if (_recTarget == "bath_heal") { Config.bathHealAction = fileName; Bath.Log("Recorded Heal: " + fileName); }
                _macroStatus = "Saved " + fileName + " (" + summary + ")";
            }
            SaveConfig();
            if (OnMacrosChanged != null) OnMacrosChanged();
            Native.BeepAsync(660, 70);
            return fileName;
        }

        public string DoSmartAntiAfkNow() {
            if (MacroEngine.IsRecording || MacroEngine.IsPlaying) return "deferred_macro";
            string bState = Bath.State;
            if (bState == "ENTERING" || bState == "EXITING" || bState == "SAFE_STOPPING") return "deferred_bath";

            WinInfo win = Native.GetRobloxWindow();
            Native.SavedFocus sf = new Native.SavedFocus();
            if (win.Found && !win.IsForeground && Config.bgMode && !win.IsMinimized) {
                sf = Native.AcquireRobloxFocus(win.Hwnd);
                win = Native.GetRobloxWindow();
            }
            string res;
            try {
                res = Native.DoSmartAntiAfk(win, SafePanelRect(), Config.afkMethod);
            } finally {
                if (sf.Switched) Native.RestoreFocus(sf);
            }
            lock (StateLock) {
                if (res != "skip_not_fg") {
                    _afkPulseCount++;
                    _afkStatus = string.Format("Pulse ({0}) at {1}", res, DateTime.Now.ToString("HH:mm:ss"));
                } else {
                    _afkStatus = "Waiting for Roblox focus";
                }
            }
            return res;
        }

        // ---------- Optional Local Telegram Bot Manager ----------
        public bool HasTelegramToken() {
            try { return File.Exists(TgTokenPath) && File.ReadAllText(TgTokenPath, Encoding.UTF8).Trim().Length >= 20; }
            catch { return false; }
        }

        public bool IsTelegramRunning() {
            try { return _tgProcess != null && !_tgProcess.HasExited; }
            catch { return false; }
        }

        public void SaveTelegramToken(string token) {
            string clean = (token ?? "").Trim();
            if (clean.Length < 10) return;
            File.WriteAllText(TgTokenPath, clean, new UTF8Encoding(false));
        }

        public bool StartTelegramBot() {
            if (IsTelegramRunning()) return true;
            if (!File.Exists(TgScriptPath) || !HasTelegramToken()) return false;
            try {
                var psi = new ProcessStartInfo {
                    FileName = "pythonw.exe",
                    Arguments = "\"" + TgScriptPath + "\"",
                    WorkingDirectory = AppDir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                try { _tgProcess = Process.Start(psi); }
                catch {
                    psi.FileName = "python.exe";
                    _tgProcess = Process.Start(psi);
                }
                return _tgProcess != null;
            } catch (Exception ex) {
                RecordDiagnosticError("TelegramStart", ex);
                return false;
            }
        }

        public void StopTelegramBot() {
            try {
                if (_tgProcess != null && !_tgProcess.HasExited) _tgProcess.Kill();
            } catch { }
            _tgProcess = null;
        }

        // ---------- Sanitized Diagnostics Report (Zero Secrets / Tokens / Paths PII) ----------
        public string BuildSafeDiagnosticsReport(HealthCheckResult hc) {
            if (hc == null) hc = VisionEngine.RunHealthCheck();
            var sb = new StringBuilder();
            sb.AppendLine("### SPTS Helper Diagnostics");
            sb.AppendLine("- **App Version:** v" + AppConfig.Version);
            sb.AppendLine("- **OS:** " + Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " (x64)" : " (x86)"));
            sb.AppendLine("- **Roblox Window:** " + (hc.RobloxFound ? (hc.RobloxMinimized ? "Minimized" : string.Format("{0}x{1} (Scale {2:0}%)", hc.ClientW, hc.ClientH, hc.Scale * 100.0)) : "Not found"));
            sb.AppendLine("- **HP Bar Reader:** " + (hc.HpBarWorking ? "Working — " + hc.HpDetail : "Unavailable — " + hc.HpDetail));
            sb.AppendLine("- **Controls / Hooks:** " + (hc.ControlsReady ? "Ready" : "Unavailable"));
            sb.AppendLine(string.Format("- **Auto-Bath Config:** Mode={0}, Panic={1:0}%, Exit={2:0}%, Enter={3:0}%, HealGuard={4}, VerifyOut={5}, BgMode={6}",
                Config.bathMode, Config.bathPanicHp, Config.bathExitHp, Config.bathEnterHp, Config.bathHealGuard, Config.bathVerifyOut, Config.bgMode));
            sb.AppendLine(string.Format("- **Bath Status:** State={0}, Cycles={1}, Ok={2}, MinHP={3:0.0}%",
                Bath.State, Bath.Cycles, Bath.OkCycles, Bath.MinHp));
            sb.AppendLine("- **Hotkeys:** Bath=" + Config.GetBind("bath") + ", Stop=" + Config.GetBind("stop") + ", Rec=" + Config.GetBind("rec") + ", AFK=" + Config.GetBind("afk"));
            var logs = Bath.GetRecentLogs();
            if (logs.Length > 0) {
                sb.AppendLine("\n**Recent Bath Events:**");
                int start = Math.Max(0, logs.Length - 8);
                for (int i = start; i < logs.Length; i++) sb.AppendLine("  " + logs[i]);
            }
            lock (StateLock) {
                if (_diagErrors.Count > 0) {
                    sb.AppendLine("\n**Recent Internal Errors:**");
                    foreach (var err in _diagErrors) sb.AppendLine("  " + err);
                }
            }
            return sb.ToString();
        }

        // ---------- Main Low-CPU Farm & Hotkey Worker Loop ----------
        void WorkerLoop() {
            while (_running) {
                bool fast = false;
                try {
                    TickOnce();
                    fast = (_moveMode > 0 || _clickerOn || _npcOn);
                } catch (Exception ex) {
                    RecordDiagnosticError("WorkerLoop", ex);
                }
                Thread.Sleep(fast ? 8 : 16);
            }
        }

        bool PollBindEdge(string id) {
            KeyBind kb;
            lock (StateLock) {
                if (!_parsedBinds.TryGetValue(id, out kb) || !kb.IsValid) return false;
            }
            bool now = Native.IsBindPressed(kb);
            bool prev = false;
            _prevBindDown.TryGetValue(id, out prev);
            _prevBindDown[id] = now;
            return now && !prev;
        }

        void TickOnce() {
            // 1. Dynamic Hotkeys (disabled while capturing a new keybind)
            if (!SuppressHotkeys) {
                if (PollBindEdge("stop")) {
                    StopAll("Emergency Stop (" + Config.GetBind("stop") + ")");
                    Native.BeepAsync(450, 110);
                } else if (PollBindEdge("rec")) {
                    if (MacroEngine.IsRecording) StopRecordingFlow(false);
                    else StartRecordingFlow("library", "", 600.0);
                } else if (PollBindEdge("bath")) {
                    ToggleBath();
                } else if (PollBindEdge("afk")) {
                    ToggleAfk();
                } else if (PollBindEdge("clicker")) {
                    ToggleClicker();
                } else if (PollBindEdge("npc")) {
                    ToggleNpc();
                } else if (PollBindEdge("moveWS")) {
                    SetMoveMode(1, true);
                } else if (PollBindEdge("moveAD")) {
                    SetMoveMode(2, true);
                } else if (PollBindEdge("toggleUi")) {
                    if (OnToggleCompactRequested != null) OnToggleCompactRequested();
                } else if (PollBindEdge("respawn")) {
                    if (Config.quickRespawnOn && !MacroEngine.IsRecording && !MacroEngine.IsPlaying && _lastWin.Found && _lastWin.IsForeground) {
                        DoQuickRespawn();
                    }
                }
            }

            if (MacroEngine.IsRecording && MacroEngine.RecElapsedSec() >= MacroEngine.RecMaxSec) {
                StopRecordingFlow(false);
            }

            bool nowPlay = MacroEngine.IsPlaying;
            if (_wasPlaying && !nowPlay) {
                lock (StateLock) {
                    if (Bath.State == "PAUSED") _macroStatus = "Done: " + MacroEngine.LastPlayResult;
                }
            }
            _wasPlaying = nowPlay;

            WinInfo win = Native.GetRobloxWindow();
            lock (StateLock) { _lastWin = win; }

            bool canRunBg = win.Found && Config.bgMode && !win.IsMinimized;
            if (!win.Found || win.IsMinimized || (!win.IsForeground && !canRunBg)) {
                if (_heldKeys.Count > 0) ReleaseAll();
                return;
            }

            // Smart Anti-AFK (works even while Auto-Bath is running, deferred during enter/exit transitions)
            bool afkDue = false;
            lock (StateLock) {
                if (_afkOn && _afkSw.Elapsed.TotalSeconds >= Config.afkIntervalSec) {
                    _afkSw.Restart();
                    afkDue = true;
                }
            }
            if (afkDue) DoSmartAntiAfkNow();

            // When Bath is active, BathEngine runs on its own dedicated Highest-priority thread!
            if (Bath.State != "PAUSED") return;

            if (!win.IsForeground || MacroEngine.IsRecording || MacroEngine.IsPlaying) {
                if (_heldKeys.Count > 0) ReleaseAll();
                return;
            }

            bool combatActive, anyActive;
            lock (StateLock) {
                combatActive = (_moveMode > 0 || _clickerOn || _npcOn);
                anyActive = (combatActive || _afkOn);
            }

            // Adaptive HP polling for Farm mode (zero capture when collapsed & idle)
            int hpInterval = (combatActive && (Config.chkDead || Config.chkHP)) ? 300 : (!Config.collapsed ? 900 : (Config.chkDead && anyActive ? 1500 : 0));
            if (hpInterval > 0 && _hpSw.ElapsedMilliseconds >= hpInterval) {
                _hpSw.Restart();
                HpResult hp = VisionEngine.MeasureHpShared(win, false);
                lock (StateLock) {
                    _lastHp = hp;
                    if (Config.chkDead && anyActive && hp.Visible && hp.Pct <= 1.5 && hp.Confidence >= 80) {
                        if (++_deadCount >= 3) {
                            _deadCount = 0;
                            StopAll("Auto-Stop: Died (HP 0%)");
                            Native.BeepAsync(500, 200);
                            return;
                        }
                    } else _deadCount = 0;

                    if (Config.chkHP && anyActive && _retreatPhase == 0) {
                        if (hp.Visible && hp.Pct < 30.0 && hp.Pct > 1.5) {
                            if (++_lowHpCount >= 2) {
                                _lowHpCount = 0; Native.BeepAsync(1000, 100);
                                ReleaseAll(); _retreatPhase = 1; _retreatSw.Restart();
                                _farmInfo = string.Format("HP {0:0.0}% < 30% -> stepping back...", hp.Pct);
                            }
                        } else _lowHpCount = 0;
                    }

                    if (_retreatPhase == 2) {
                        if (!hp.Visible || hp.Pct >= 50.0) {
                            if (++_highHpCount >= 2) {
                                _highHpCount = 0; Native.BeepAsync(650, 90);
                                _retreatPhase = 3; _retreatSw.Restart();
                                _farmInfo = "HP >= 50% -> returning...";
                            }
                        } else _highHpCount = 0;
                    }
                }
                if (Config.chkDead && anyActive && _discSw.ElapsedMilliseconds >= 2200) {
                    _discSw.Restart();
                    if (VisionEngine.CheckDisconnected(win)) {
                        StopAll("Auto-Stop: Disconnected");
                        Native.BeepAsync(500, 220);
                        return;
                    }
                }
            }

            if (_retreatPhase == 1) { PressOnce(SC_S); if (_retreatSw.ElapsedMilliseconds >= 900) { ReleaseOnce(SC_S); _retreatPhase = 2; _farmInfo = "Healing to 50%..."; } return; }
            if (_retreatPhase == 2) return;
            if (_retreatPhase == 3) { PressOnce(SC_W); if (_retreatSw.ElapsedMilliseconds >= 900) { ReleaseOnce(SC_W); _retreatPhase = 0; _farmInfo = "Returned"; } return; }

            // Auto-NPC Targeter
            if (_npcOn && _npcSw.ElapsedMilliseconds >= 140) {
                _npcSw.Restart();
                var scan = VisionEngine.ScanNpcLive(win, SafePanelRect(), Config.npcOffsetY, Config.npcMinScore, _lastTargetX, _lastTargetY);
                if (scan.Target != null) {
                    var t = scan.Target;
                    long nowMs = _sessionSw.ElapsedMilliseconds;
                    bool confirmed = t.Score >= (Config.npcMinScore + 18);
                    if (!confirmed && _prevCandX >= 0 && (nowMs - _prevCandMs) <= 650 && (Math.Abs(t.AimX - _prevCandX) + Math.Abs(t.AimY - _prevCandY)) <= 65) confirmed = true;
                    _prevCandX = t.AimX; _prevCandY = t.AimY; _prevCandMs = nowMs;
                    if (confirmed) {
                        _lastTargetX = t.AimX; _lastTargetY = t.AimY;
                        Native.MoveCursorNudge(win.ClientX + t.AimX, win.ClientY + t.AimY);
                        if (Config.useR) { Native.Down(SC_R); Thread.Sleep(18); Native.Up(SC_R); }
                        if (Config.useB) { Native.Down(SC_B); Thread.Sleep(18); Native.Up(SC_B); }
                        if (Config.chkNpcClk) Native.LeftClickMs(30);
                        _farmInfo = string.Format("NPC locked (score {0})", t.Score);
                    }
                } else {
                    _prevCandX = -1; _prevCandY = -1;
                }
            }

            // Slot Rotation 1 -> 2 -> 3
            if (Config.chkRot && anyActive && _rotSw.Elapsed.TotalSeconds >= 120.0) {
                _rotSw.Restart();
                _rotSlot = (_rotSlot % 3) + 1;
                ushort sc = _rotSlot == 1 ? SC_1 : (_rotSlot == 2 ? SC_2 : SC_3);
                Native.Down(sc); Thread.Sleep(35); Native.Up(sc);
            }

            // Auto-Clicker (never clicks when cursor is over Helper panel!)
            if (_clickerOn && _clickSw.Elapsed.TotalMilliseconds >= Config.clickMs) {
                _clickSw.Restart();
                Native.POINT cur; Native.GetCursorPos(out cur);
                if (!SafePanelRect().Contains(cur.X, cur.Y)) {
                    int hold = Config.clickMs <= 80 ? 16 : 36;
                    if (string.Equals(Config.clickButton, "right", StringComparison.OrdinalIgnoreCase)) Native.RightClickMs(hold);
                    else Native.LeftClickMs(hold);
                }
            }

            // Movement Training
            if (_moveMode == 1) {
                PressOnce(SC_W); PressOnce(SC_SPACE);
            } else if (_moveMode == 2) {
                double ms = _phaseSw.Elapsed.TotalMilliseconds;
                ushort first = !_flip ? SC_D : SC_A, second = !_flip ? SC_A : SC_D;
                if (Config.chkJump && !Config.chkSync) PressOnce(SC_SPACE);
                switch (_phase) {
                    case 0: PressOnce(first);  if (ms >= Config.stepMs) { ReleaseOnce(first); _phase = 1; _phaseSw.Restart(); } break;
                    case 1: if (ms >= 20) { _phase = 2; _phaseSw.Restart(); } break;
                    case 2: PressOnce(second); if (ms >= Config.stepMs) { ReleaseOnce(second); _phase = (Config.chkJump && Config.chkSync) ? 3 : 4; _phaseSw.Restart(); } break;
                    case 3: PressOnce(SC_SPACE); if (ms >= 60) { ReleaseOnce(SC_SPACE); _phase = 4; _phaseSw.Restart(); } break;
                    case 4: int w = (Config.chkJump && Config.chkSync) ? 150 : 20; if (ms >= w) { _flip = !_flip; _phase = 0; _phaseSw.Restart(); } break;
                }
            }
        }

        // ---------- Localhost HTTP Bridge (auto-picks 8768 or 8769 if 8768 occupied) ----------
        public bool StartBridge() {
            if (_bridgeRunning) return true;
            byte[] tb = new byte[16]; new Random().NextBytes(tb);
            _bridgeToken = BitConverter.ToString(tb).Replace("-", "").ToLowerInvariant();
            int[] candidates = new int[] { 8768, 8769, 8770 };
            for (int i = 0; i < candidates.Length; i++) {
                try {
                    var l = new HttpListener();
                    l.Prefixes.Add("http://127.0.0.1:" + candidates[i] + "/");
                    l.Start();
                    _listener = l;
                    _bridgePort = candidates[i];
                    _bridgeRunning = true;
                    try { File.WriteAllText(TokenPath, _bridgeToken, Encoding.ASCII); } catch { }
                    try { File.WriteAllText(PortPath, _bridgePort.ToString(), Encoding.ASCII); } catch { }
                    _bridgeThread = new Thread(BridgeLoop) { IsBackground = true, Name = "LocalBridge" };
                    _bridgeThread.Start();
                    return true;
                } catch { }
            }
            _bridgeRunning = false;
            return false;
        }

        public void StopBridge() {
            _bridgeRunning = false;
            try { if (_listener != null) { _listener.Stop(); _listener.Close(); } } catch { }
            _listener = null;
        }

        void BridgeLoop() {
            while (_bridgeRunning && _listener != null) {
                HttpListenerContext ctx = null;
                try {
                    ctx = _listener.GetContext();
                    if (!string.IsNullOrEmpty(ctx.Request.Headers["Origin"])) { SendJson(ctx, 403, "{\"error\":\"origin_forbidden\"}"); continue; }
                    if ((ctx.Request.Headers["X-SPTS-Token"] ?? "") != _bridgeToken) { SendJson(ctx, 401, "{\"error\":\"unauthorized\"}"); continue; }
                    string body = "";
                    if (ctx.Request.HasEntityBody) using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8)) body = sr.ReadToEnd();
                    HandleBridge(ctx, ctx.Request.HttpMethod, ctx.Request.Url.AbsolutePath.ToLowerInvariant(), body);
                } catch { if (!_bridgeRunning) break; }
            }
        }

        static void SendJson(HttpListenerContext ctx, int code, string json) {
            try {
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                ctx.Response.StatusCode = code;
                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.OutputStream.Close();
            } catch { }
        }

        static void SendPng(HttpListenerContext ctx, byte[] png) {
            try {
                ctx.Response.StatusCode = 200; ctx.Response.ContentType = "image/png";
                ctx.Response.ContentLength64 = png.Length;
                ctx.Response.OutputStream.Write(png, 0, png.Length);
                ctx.Response.OutputStream.Close();
            } catch { }
        }

        void HandleBridge(HttpListenerContext ctx, string method, string path, string body) {
            try {
                if (path == "/status") {
                    var s = GetSnapshot();
                    var obj = new Dictionary<string, object> {
                        {"version", AppConfig.Version}, {"bridgePort", _bridgePort}, {"sessionSec", s.SessionSec},
                        {"roblox", new Dictionary<string, object> { {"found", s.RobloxFound}, {"isForeground", s.RobloxFg}, {"clientW", s.ClientW}, {"clientH", s.ClientH}, {"scale", Math.Round(s.Scale, 2)} }},
                        {"modes", new Dictionary<string, object> { {"moveMode", s.MoveMode}, {"clicker", s.ClickerOn}, {"npc", s.NpcOn}, {"afk", s.AfkOn}, {"retreatPhase", s.RetreatPhase} }},
                        {"afk", new Dictionary<string, object> { {"enabled", s.AfkOn}, {"mode", Config.afkMethod}, {"intervalSec", Config.afkIntervalSec}, {"nextPulseSec", s.AfkNextSec}, {"pulseCount", s.AfkPulseCount} }},
                        {"bath", new Dictionary<string, object> {
                            {"state", s.BathState}, {"cycles", s.BathCycles}, {"okCycles", s.BathOkCycles}, {"minHp", s.BathMinHp < 100.0 ? (object)s.BathMinHp : null}, {"lastLog", s.BathLog},
                            {"enterHp", Config.bathEnterHp}, {"exitHp", Config.bathExitHp}, {"panicHp", Config.bathPanicHp},
                            {"enterAction", Config.bathEnterAction}, {"exitAction", Config.bathExitAction},
                            {"enterHoldMs", Config.bathEnterHoldMs}, {"exitHoldMs", Config.bathExitHoldMs}, {"bgMode", Config.bgMode}
                        }},
                        {"macro", new Dictionary<string, object> { {"isRecording", s.IsRecording}, {"isPlaying", s.IsPlaying}, {"playLabel", MacroEngine.PlayLabel}, {"playProgressPct", s.PlayProgressPct}, {"lastResult", MacroEngine.LastPlayResult} }},
                        {"hp", new Dictionary<string, object> { {"visible", s.HpVisible}, {"pct", s.HpPct} }},
                        {"gfxLevel", s.GfxLevel},
                        {"autoReturn", new Dictionary<string, object> { {"state", "IDLE"}, {"equippedSlot", 0} }}
                    };
                    SendJson(ctx, 200, Ser.Serialize(obj));
                    return;
                }
                if (path == "/macros") {
                    var list = MacroEngine.ListMacros(MacrosDir);
                    SendJson(ctx, 200, Ser.Serialize(new Dictionary<string, object> { {"count", list.Count}, {"macros", list} }));
                    return;
                }
                if (path == "/hp") {
                    var hp = VisionEngine.MeasureHpShared(Native.GetRobloxWindow(), false);
                    SendJson(ctx, 200, Ser.Serialize(hp));
                    return;
                }
                if (path == "/screenshot") {
                    var png = VisionEngine.CapturePng(Native.GetRobloxWindow());
                    if (png == null) { SendJson(ctx, 404, "{\"error\":\"no_roblox\"}"); return; }
                    SendPng(ctx, png);
                    return;
                }

                if (method == "POST") {
                    var d = Ser.DeserializeObject(string.IsNullOrWhiteSpace(body) ? "{}" : body) as Dictionary<string, object> ?? new Dictionary<string, object>();

                    if (path == "/stop") { StopAll("Stopped via Bridge"); SendJson(ctx, 200, "{\"ok\":true}"); return; }
                    if (path == "/bath/start") { SetBathRunning(true); SendJson(ctx, 200, "{\"ok\":true}"); return; }
                    if (path == "/bath/stop") { SetBathRunning(false); SendJson(ctx, 200, "{\"ok\":true}"); return; }
                    if (path == "/afk/toggle") { ToggleAfk(); SendJson(ctx, 200, "{\"ok\":true}"); return; }

                    if (path == "/gfx") {
                        if (d.ContainsKey("level")) SetGraphicsLevel(Convert.ToInt32(d["level"]), false);
                        else if (d.ContainsKey("action")) {
                            string ga = Convert.ToString(d["action"]).ToLowerInvariant();
                            if (ga == "toggle") ToggleGraphicsMinMax();
                            else if (ga == "min") SetGraphicsLevel(1, false);
                            else if (ga == "mid") SetGraphicsLevel(5, false);
                            else if (ga == "max") SetGraphicsLevel(10, false);
                        }
                        SendJson(ctx, 200, Ser.Serialize(new Dictionary<string, object> { {"ok", true}, {"gfxLevel", _gfxLevel} }));
                        return;
                    }

                    if (path == "/return") {
                        string ra = d.ContainsKey("action") ? Convert.ToString(d["action"]).ToLowerInvariant() : "";
                        if (ra == "reset_now") DoQuickRespawn();
                        SendJson(ctx, 200, "{\"ok\":true}");
                        return;
                    }

                    if (path == "/afk") {
                        string pulse = "";
                        lock (StateLock) {
                            if (d.ContainsKey("mode")) { string m = Convert.ToString(d["mode"]).ToLowerInvariant(); if (m == "rmb" || m == "wheel" || m == "lmb") Config.afkMethod = m; }
                            if (d.ContainsKey("intervalSec")) Config.afkIntervalSec = Math.Max(30, Math.Min(900, Convert.ToInt32(d["intervalSec"])));
                            if (d.ContainsKey("enabled")) { _afkOn = Convert.ToBoolean(d["enabled"]); _afkSw.Restart(); }
                            if (d.ContainsKey("bgMode")) Config.bgMode = Convert.ToBoolean(d["bgMode"]);
                        }
                        if (d.ContainsKey("pulseNow") && Convert.ToBoolean(d["pulseNow"])) { pulse = DoSmartAntiAfkNow(); _afkSw.Restart(); }
                        SaveConfig();
                        SendJson(ctx, 200, Ser.Serialize(new Dictionary<string, object> { {"ok", true}, {"enabled", _afkOn}, {"mode", Config.afkMethod}, {"intervalSec", Config.afkIntervalSec}, {"pulse", pulse} }));
                        return;
                    }

                    if (path == "/bath") {
                        if (d.ContainsKey("enterHp"))     Config.bathEnterHp     = Math.Max(20, Math.Min(100, Convert.ToDouble(d["enterHp"], CultureInfo.InvariantCulture)));
                        if (d.ContainsKey("exitHp"))      Config.bathExitHp      = Math.Max(5,  Math.Min(95,  Convert.ToDouble(d["exitHp"], CultureInfo.InvariantCulture)));
                        if (d.ContainsKey("panicHp"))     Config.bathPanicHp     = Math.Max(5,  Math.Min(80,  Convert.ToDouble(d["panicHp"], CultureInfo.InvariantCulture)));
                        if (d.ContainsKey("enterAction")) { Config.bathEnterAction = Convert.ToString(d["enterAction"]); Config.bathMode = Config.bathEnterAction == "preset" ? "preset" : "macro"; }
                        if (d.ContainsKey("exitAction"))  Config.bathExitAction  = Convert.ToString(d["exitAction"]);
                        if (d.ContainsKey("enterHoldMs")) Config.bathEnterHoldMs = Math.Max(50, Math.Min(5000, Convert.ToInt32(d["enterHoldMs"])));
                        if (d.ContainsKey("exitHoldMs"))  Config.bathExitHoldMs  = Math.Max(50, Math.Min(5000, Convert.ToInt32(d["exitHoldMs"])));
                        if (d.ContainsKey("bgMode"))      Config.bgMode          = Convert.ToBoolean(d["bgMode"]);
                        if (d.ContainsKey("action")) {
                            string ba = Convert.ToString(d["action"]).ToLowerInvariant();
                            if (ba == "start") SetBathRunning(true);
                            else if (ba == "pause" || ba == "stop") SetBathRunning(false);
                            else if (ba == "park") { SetBathRunning(false); TestBathAction("exit"); }
                            else if (ba == "test_enter") TestBathAction("enter");
                            else if (ba == "test_exit")  TestBathAction("exit");
                        }
                        SaveConfig();
                        SendJson(ctx, 200, Ser.Serialize(new Dictionary<string, object> { {"ok", true}, {"state", Bath.State}, {"enterHp", Config.bathEnterHp}, {"exitHp", Config.bathExitHp} }));
                        return;
                    }

                    if (path == "/mode") {
                        if (d.ContainsKey("stop") && Convert.ToBoolean(d["stop"])) StopAll("Stopped via Bridge");
                        if (d.ContainsKey("moveMode")) SetMoveMode(Convert.ToInt32(d["moveMode"]), false);
                        if (d.ContainsKey("clicker"))  SetClicker(Convert.ToBoolean(d["clicker"]));
                        if (d.ContainsKey("npc"))      SetNpc(Convert.ToBoolean(d["npc"]));
                        if (d.ContainsKey("afk"))      SetAfk(Convert.ToBoolean(d["afk"]));
                        SaveConfig();
                        SendJson(ctx, 200, "{\"ok\":true}");
                        return;
                    }

                    if (path == "/macro") {
                        string ma = d.ContainsKey("action") ? Convert.ToString(d["action"]).ToLowerInvariant() : "";
                        if (ma == "play") {
                            string name = d.ContainsKey("name") ? Convert.ToString(d["name"]) : "";
                            string p = ResolveMacroPath(name);
                            if (!File.Exists(p)) { SendJson(ctx, 404, "{\"error\":\"macro_not_found\"}"); return; }
                            double spd = d.ContainsKey("speed") ? Convert.ToDouble(d["speed"], CultureInfo.InvariantCulture) : 1.0;
                            int lps = d.ContainsKey("loops") ? Convert.ToInt32(d["loops"]) : 0;
                            bool trim = d.ContainsKey("trimStart") && Convert.ToBoolean(d["trimStart"]);
                            bool kOnly = d.ContainsKey("keysOnly") && Convert.ToBoolean(d["keysOnly"]);
                            int seq = MacroEngine.StartPlayFile(p, spd, lps, trim, kOnly, false, name, true, false, false);
                            if (seq > 0) RememberPlayedMacro(p);
                            SendJson(ctx, 200, Ser.Serialize(new Dictionary<string, object> { {"ok", seq > 0}, {"seq", seq}, {"playing", name} }));
                            return;
                        }
                        if (ma == "stop") { MacroEngine.StopPlay(); SendJson(ctx, 200, "{\"ok\":true}"); return; }
                        SendJson(ctx, 400, "{\"error\":\"unknown_macro_action\"}");
                        return;
                    }

                    if (path == "/action") {
                        string atype = d.ContainsKey("type") ? Convert.ToString(d["type"]).ToLowerInvariant() : "";
                        if (atype == "stop") { StopAll("Stopped via Bridge"); SendJson(ctx, 200, "{\"ok\":true}"); return; }
                        if (atype == "focus_roblox") {
                            var rw = Native.GetRobloxWindow();
                            bool ok = rw.Found && Native.ForceForeground(rw.Hwnd);
                            SendJson(ctx, 200, "{\"ok\":" + ok.ToString().ToLowerInvariant() + "}");
                            return;
                        }
                        var win = Native.GetRobloxWindow();
                        if (!win.Found || win.IsMinimized) { SendJson(ctx, 409, "{\"error\":\"roblox_not_found\"}"); return; }
                        if (!win.IsForeground) { Native.ForceForeground(win.Hwnd); Thread.Sleep(60); win = Native.GetRobloxWindow(); }
                        if (!win.IsForeground) { SendJson(ctx, 409, "{\"error\":\"roblox_not_foreground\"}"); return; }
                        _actionCancel = false;

                        if (atype == "anti_afk") { SendJson(ctx, 200, Ser.Serialize(new Dictionary<string, object> { {"ok", true}, {"mode", DoSmartAntiAfkNow()} })); return; }
                        if (atype == "move") {
                            int tx = d.ContainsKey("rx") ? win.ClientX + (int)(win.ClientW * Convert.ToDouble(d["rx"], CultureInfo.InvariantCulture)) : win.ClientX + Convert.ToInt32(d["x"]);
                            int ty = d.ContainsKey("ry") ? win.ClientY + (int)(win.ClientH * Convert.ToDouble(d["ry"], CultureInfo.InvariantCulture)) : win.ClientY + Convert.ToInt32(d["y"]);
                            Native.MoveCursorNudge(tx, ty);
                            SendJson(ctx, 200, string.Format("{{\"ok\":true,\"x\":{0},\"y\":{1}}}", tx, ty)); return;
                        }
                        if (atype == "click") {
                            int tx = d.ContainsKey("rx") ? win.ClientX + (int)(win.ClientW * Convert.ToDouble(d["rx"], CultureInfo.InvariantCulture)) : (d.ContainsKey("x") ? win.ClientX + Convert.ToInt32(d["x"]) : -1);
                            int ty = d.ContainsKey("ry") ? win.ClientY + (int)(win.ClientH * Convert.ToDouble(d["ry"], CultureInfo.InvariantCulture)) : (d.ContainsKey("y") ? win.ClientY + Convert.ToInt32(d["y"]) : -1);
                            int hMs = d.ContainsKey("holdMs") ? Math.Max(15, Math.Min(300, Convert.ToInt32(d["holdMs"]))) : 50;
                            if (tx >= 0 && ty >= 0) { Native.MoveCursorNudge(tx, ty); Thread.Sleep(20); }
                            string btn = d.ContainsKey("button") ? Convert.ToString(d["button"]).ToLowerInvariant() : "left";
                            if (btn == "right") Native.RightClickMs(hMs); else Native.LeftClickMs(hMs);
                            SendJson(ctx, 200, "{\"ok\":true}"); return;
                        }
                        if (atype == "click_seq") {
                            var steps = d.ContainsKey("steps") ? d["steps"] as object[] : null;
                            if (steps == null) { SendJson(ctx, 400, "{\"error\":\"missing_steps\"}"); return; }
                            int done = 0;
                            foreach (var objSt in steps) {
                                var st = objSt as Dictionary<string, object>; if (st == null) continue;
                                if (_actionCancel || Native.IsBindPressed(MacroEngine.StopHotkey)) break;
                                int tx = st.ContainsKey("rx") ? win.ClientX + (int)(win.ClientW * Convert.ToDouble(st["rx"], CultureInfo.InvariantCulture)) : (st.ContainsKey("x") ? win.ClientX + Convert.ToInt32(st["x"]) : -1);
                                int ty = st.ContainsKey("ry") ? win.ClientY + (int)(win.ClientH * Convert.ToDouble(st["ry"], CultureInfo.InvariantCulture)) : (st.ContainsKey("y") ? win.ClientY + Convert.ToInt32(st["y"]) : -1);
                                int hMs = st.ContainsKey("holdMs") ? Math.Max(15, Math.Min(300, Convert.ToInt32(st["holdMs"]))) : 50;
                                int dMs = st.ContainsKey("delayMs") ? Math.Max(0, Math.Min(3000, Convert.ToInt32(st["delayMs"]))) : 180;
                                string btn = st.ContainsKey("button") ? Convert.ToString(st["button"]).ToLowerInvariant() : "left";
                                if (tx >= 0 && ty >= 0) { Native.MoveCursorNudge(tx, ty); Thread.Sleep(20); }
                                if (btn == "right") Native.RightClickMs(hMs); else Native.LeftClickMs(hMs);
                                done++; if (dMs > 0) Thread.Sleep(dMs);
                            }
                            SendJson(ctx, 200, string.Format("{{\"ok\":true,\"executed\":{0}}}", done)); return;
                        }
                        if (atype == "wheel") { Native.MouseWheel(d.ContainsKey("delta") ? Convert.ToInt32(d["delta"]) : 120); SendJson(ctx, 200, "{\"ok\":true}"); return; }
                        if (atype == "tap" && d.ContainsKey("keys")) {
                            int hMs = d.ContainsKey("holdMs") ? Math.Max(10, Math.Min(500, Convert.ToInt32(d["holdMs"]))) : 30;
                            int gMs = d.ContainsKey("gapMs") ? Math.Max(10, Math.Min(500, Convert.ToInt32(d["gapMs"]))) : 30;
                            var ks = d["keys"] as object[];
                            if (ks != null) foreach (var k in ks) { ushort sc; if (ScMap.TryGetValue(Convert.ToString(k), out sc)) { Native.Down(sc); Thread.Sleep(hMs); Native.Up(sc); Thread.Sleep(gMs); } }
                            SendJson(ctx, 200, "{\"ok\":true}"); return;
                        }
                        if (atype == "hold" && d.ContainsKey("keys")) {
                            int ms = d.ContainsKey("ms") ? Math.Max(10, Math.Min(5000, Convert.ToInt32(d["ms"]))) : 300;
                            var pressed = new List<ushort>();
                            var ks = d["keys"] as object[];
                            if (ks != null) foreach (var k in ks) { ushort sc; if (ScMap.TryGetValue(Convert.ToString(k), out sc)) { Native.Down(sc); pressed.Add(sc); } }
                            Stopwatch hsw = Stopwatch.StartNew();
                            while (hsw.ElapsedMilliseconds < ms && !_actionCancel && !Native.IsBindPressed(MacroEngine.StopHotkey)) Thread.Sleep(10);
                            foreach (ushort sc in pressed) Native.Up(sc);
                            SendJson(ctx, 200, "{\"ok\":true}"); return;
                        }
                        if (atype == "drag_cam") {
                            int dx = d.ContainsKey("dx") ? Convert.ToInt32(d["dx"]) : 0;
                            int dy = d.ContainsKey("dy") ? Convert.ToInt32(d["dy"]) : 0;
                            int steps = d.ContainsKey("steps") ? Math.Max(1, Math.Min(40, Convert.ToInt32(d["steps"]))) : 10;
                            int sMs = d.ContainsKey("stepMs") ? Math.Max(5, Math.Min(50, Convert.ToInt32(d["stepMs"]))) : 12;
                            Native.MoveCursorNudge(win.ClientX + win.ClientW / 2, win.ClientY + win.ClientH / 2); Thread.Sleep(15);
                            Native.RightDown(); Thread.Sleep(20);
                            for (int i = 0; i < steps; i++) { if (_actionCancel || Native.IsBindPressed(MacroEngine.StopHotkey)) break; Native.MouseMoveRel(dx / steps, dy / steps); Thread.Sleep(sMs); }
                            Native.RightUp();
                            SendJson(ctx, 200, "{\"ok\":true}"); return;
                        }
                        SendJson(ctx, 400, "{\"error\":\"unknown_action\"}"); return;
                    }
                }
                SendJson(ctx, 404, "{\"error\":\"not_found\"}");
            } catch (Exception ex) {
                SendJson(ctx, 500, Ser.Serialize(new Dictionary<string, object> { {"error", ex.Message} }));
            }
        }
    }
}
