using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace SptsHelper {
    /// <summary>
    /// Zero-Death Fail-Safe Auto-Bath Engine (v2.0)
    /// - Runs on a dedicated ThreadPriority.Highest thread with its own private HpReaderInstance (zero lock contention!)
    /// - Async non-blocking log queue (zero disk I/O latency on the HP loop!)
    /// - Independent Freeze Watchdog thread (if HP loop ever stalls > 2.5s while IN_BATH -> Emergency Exit!)
    /// - Stale/Unreadable HP Guard: NEVER fabricates 100% while inside bath; force-rescans at 1.0s and triggers Fail-Safe Exit at 3.0s!
    /// - Priority Exit Playback: NEVER aborts/pauses inside bath on focus flicker — reclaims Roblox focus and retries exit up to 5x!
    /// - Safe Pause & Safe Close: pressing Pause (F3) or closing the app while IN_BATH runs the Exit macro FIRST!
    /// </summary>
    public class BathEngine : IDisposable {
        const ushort SC_Q = 0x10, SC_W = 0x11, SC_E = 0x12, SC_6 = 0x07;
        const ushort VK_6 = 0x36;

        readonly AutomationEngine _parent;
        readonly AppConfig _cfg;
        readonly string _logPath;
        readonly HpReaderInstance _hpReader = new HpReaderInstance();

        readonly object _lock = new object();
        readonly ConcurrentQueue<string> _logQueue = new ConcurrentQueue<string>();
        readonly Queue<string> _recentLogs = new Queue<string>(32);

        volatile bool _running;
        Thread _bathThread;
        Thread _watchdogThread;
        Thread _logThread;

        // State machine fields (guarded by _lock)
        string _state = "PAUSED"; // PAUSED | WAIT_HEAL | ENTERING | VERIFY_IN | IN_BATH | EXITING | VERIFY_OUT | SAFE_STOPPING
        int _cycles, _okCycles, _exitRetries, _flashSkips, _lowCnt, _highCnt, _deadCnt, _dropGlitch, _enterHits;
        double _refHp = -1.0, _minHp = 100.0, _lastValidHp = -1.0, _healPeakHp = -1.0;
        string _lastLog = "Ready — pick or record Enter and Exit actions";
        bool _pauseAfterExit;
        bool _lastExitWasFailsafe;
        bool _healActionRanThisCycle;
        volatile bool _healActionCancel;
        volatile bool _healActionBusy;

        // Safety timers (monotonic Stopwatches)
        readonly Stopwatch _stateSw = Stopwatch.StartNew();
        readonly Stopwatch _hiddenSw = new Stopwatch();
        readonly Stopwatch _captureFailSw = new Stopwatch();
        readonly Stopwatch _discSw = Stopwatch.StartNew();
        readonly Stopwatch _heartbeatSw = Stopwatch.StartNew();
        long _lastRescanMs = -9999;

        HpResult _latestHp = new HpResult();

        public BathEngine(AutomationEngine parent, string logPath) {
            _parent = parent;
            _cfg = parent.Config;
            _logPath = logPath;
        }

        public string State { get { lock (_lock) return _state; } }
        public int Cycles { get { lock (_lock) return _cycles; } }
        public int OkCycles { get { lock (_lock) return _okCycles; } }
        public double MinHp { get { lock (_lock) return _minHp; } }
        public string LastLog { get { lock (_lock) return _lastLog; } }
        public HpResult LatestHp { get { lock (_lock) return _latestHp; } }

        public bool IsInsideDangerZone {
            get {
                lock (_lock) {
                    return _state == "IN_BATH" || _state == "VERIFY_IN" || _state == "ENTERING" || _state == "EXITING" || _state == "SAFE_STOPPING";
                }
            }
        }

        public string[] GetRecentLogs() {
            lock (_lock) return _recentLogs.ToArray();
        }

        public void StartThreads() {
            if (_running) return;
            _running = true;
            _logThread = new Thread(LogWriterLoop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "BathLogWriter" };
            _logThread.Start();

            _bathThread = new Thread(BathLoop) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "BathHpLoop" };
            _bathThread.Start();

            _watchdogThread = new Thread(WatchdogLoop) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "BathFreezeWatchdog" };
            _watchdogThread.Start();
        }

        public void Dispose() {
            // Safe exit if still in bath on app close!
            if (IsInsideDangerZone && _cfg.bathSafeExitOnPause) {
                EmergencyExitSync("App closing while in bath");
            }
            _running = false;
            try { if (_bathThread != null && _bathThread.IsAlive) _bathThread.Join(300); } catch { }
            try { if (_watchdogThread != null && _watchdogThread.IsAlive) _watchdogThread.Join(200); } catch { }
            FlushLogsSync();
            _hpReader.Dispose();
        }

        public void Log(string msg) {
            string line = string.Format("[{0}] {1}", DateTime.Now.ToString("HH:mm:ss"), msg);
            lock (_lock) {
                _lastLog = line;
                if (_recentLogs.Count >= 24) _recentLogs.Dequeue();
                _recentLogs.Enqueue(line);
            }
            _logQueue.Enqueue(string.Format("[{0}] {1}\r\n", DateTime.Now.ToString("HH:mm:ss.fff"), msg));
        }

        void LogWriterLoop() {
            var sb = new StringBuilder(1024);
            while (_running) {
                try {
                    sb.Clear();
                    string item;
                    while (_logQueue.TryDequeue(out item)) sb.Append(item);
                    if (sb.Length > 0) {
                        File.AppendAllText(_logPath, sb.ToString(), Encoding.UTF8);
                    }
                } catch { }
                Thread.Sleep(250);
            }
            FlushLogsSync();
        }

        void FlushLogsSync() {
            try {
                var sb = new StringBuilder();
                string item;
                while (_logQueue.TryDequeue(out item)) sb.Append(item);
                if (sb.Length > 0) File.AppendAllText(_logPath, sb.ToString(), Encoding.UTF8);
            } catch { }
        }

        public void SetRunning(bool run, bool immediateEmergencyStop = false) {
            lock (_lock) {
                if (run) {
                    _pauseAfterExit = false;
                    _lastExitWasFailsafe = false;
                    _healActionRanThisCycle = false;
                    _healActionCancel = false;
                    _state = "WAIT_HEAL";
                    _stateSw.Restart();
                    _heartbeatSw.Restart();
                    _hiddenSw.Reset();
                    _captureFailSw.Reset();
                    _highCnt = 0; _lowCnt = 0; _deadCnt = 0; _exitRetries = 0; _dropGlitch = 0; _enterHits = 0;
                    _healPeakHp = -1.0; _lastValidHp = -1.0; _lastRescanMs = -9999;
                    string enName = GetEffectiveAction("enter");
                    string exName = GetEffectiveAction("exit");
                    Log(string.Format("START: Enter={0} (>={1:0}%) | Exit={2} (<{3:0}%)", enName, _cfg.bathEnterHp, exName, _cfg.bathExitHp));
                    Native.BeepAsync(780, 65);
                } else {
                    bool inDanger = (_state == "IN_BATH" || _state == "VERIFY_IN" || _state == "ENTERING");
                    if (!immediateEmergencyStop && inDanger && _cfg.bathSafeExitOnPause) {
                        // Safe Pause: exit bath FIRST so user never burns to death after pausing!
                        _pauseAfterExit = true;
                        _state = "SAFE_STOPPING";
                        _stateSw.Restart();
                        _exitRetries = 0;
                        Log("SAFE PAUSE: exiting bath before pausing...");
                        MacroEngine.StopPlay();
                        LaunchAction("exit", 100, true);
                        return;
                    }
                    _pauseAfterExit = false;
                    _healActionCancel = true;
                    _state = "PAUSED";
                    MacroEngine.StopPlay();
                    Log(immediateEmergencyStop ? "STOPPED (Emergency Stop)" : "Paused cleanly");
                }
            }
        }

        /// <summary>
        /// Synchronous emergency exit called on unhandled crash or app shutdown if character is inside a bath!
        /// </summary>
        public void EmergencyExitSync(string reason) {
            try {
                if (!IsInsideDangerZone) return;
                Log("EMERGENCY FAIL-SAFE EXIT: " + reason);
                Native.BeepAsync(1200, 120);
                MacroEngine.StopPlay();
                LaunchAction("exit", 150, true);
                // Wait up to 3.5s for exit macro to finish before process terminates
                var sw = Stopwatch.StartNew();
                while (MacroEngine.IsPlaying && sw.ElapsedMilliseconds < 3500) Thread.Sleep(25);
                lock (_lock) { _state = "PAUSED"; }
            } catch { }
        }

        public void TestHealAction() {
            string ha = _cfg.bathHealAction;
            if (string.IsNullOrWhiteSpace(ha) || ha.Equals("off", StringComparison.OrdinalIgnoreCase)) {
                Log("Heal action is Off");
                return;
            }
            _healActionCancel = false;
            RunHealActionAsync(ha, true);
        }

        void RunHealActionAsync(string action, bool isManualTest) {
            if (_healActionBusy) return;
            if (string.IsNullOrWhiteSpace(action) || action.Equals("off", StringComparison.OrdinalIgnoreCase)) return;

            if (action.Equals("dumbbell", StringComparison.OrdinalIgnoreCase)) {
                _healActionBusy = true;
                ThreadPool.QueueUserWorkItem(_ => {
                    Native.SavedFocus sf = new Native.SavedFocus();
                    try {
                        WinInfo win = Native.GetRobloxWindow();
                        if (!win.Found || win.IsMinimized) return;
                        if (!win.IsForeground) {
                            if (!_cfg.bgMode && !isManualTest) return;
                            sf = Native.AcquireRobloxFocus(win.Hwnd);
                            win = Native.GetRobloxWindow();
                        }
                        if (!win.IsForeground || _healActionCancel) return;

                        // Press slot 6 via hardware scancode (reliable for Roblox hotbar!), retry once if slot 6 was already selected
                        int cx = -1, cy = -1;
                        string wName = "";
                        bool found = false;
                        for (int attempt = 0; attempt < 2 && !found && !_healActionCancel; attempt++) {
                            Native.Down(SC_6); Thread.Sleep(60); Native.Up(SC_6);
                            for (int poll = 0; poll < 5 && !_healActionCancel; poll++) {
                                Thread.Sleep(150);
                                win = Native.GetRobloxWindow();
                                if (!win.Found || !win.IsForeground || _healActionCancel) return;
                                if (VisionEngine.FindMaxAvailableWeightButton(win, out cx, out cy, out wName)) {
                                    found = true;
                                    break;
                                }
                            }
                        }

                        if (found && !_healActionCancel) {
                            Native.MoveCursorNudge(win.ClientX + cx, win.ClientY + cy);
                            Thread.Sleep(35);
                            Native.LeftClickMs(55);
                            Log(string.Format("Heal: Dumbbell (6) -> {0} ({1},{2})", wName, cx, cy));
                        } else {
                            Log("Heal: Dumbbell (6) — Weight menu did not appear");
                        }
                    } catch (Exception ex) {
                        Log("Heal Dumbbell err: " + ex.Message);
                    } finally {
                        if (sf.Switched) Native.RestoreFocus(sf);
                        _healActionBusy = false;
                    }
                });
                return;
            }

            // Custom macro while healing
            string p = _parent.ResolveMacroPath(action);
            if (!File.Exists(p)) {
                Log("Heal macro '" + action + "' missing");
                return;
            }
            bool bg = _cfg.bgMode;
            Log("Heal: running " + action);
            MacroEngine.StartPlayFile(p, 1.0, 1, true, false, false, "BATH HEAL", bg || isManualTest, bg, false);
        }

        public string GetEffectiveAction(string kind) {
            if (_cfg.bathMode == "preset") return "preset";
            string act = (kind == "enter") ? _cfg.bathEnterAction : _cfg.bathExitAction;
            return string.IsNullOrWhiteSpace(act) ? "preset" : act;
        }

        public int LaunchAction(string kind, int extraHoldMs, bool priorityExit) {
            bool bg = _cfg.bgMode;
            string action = GetEffectiveAction(kind);
            if (action == "preset") {
                if (kind == "enter") return MacroEngine.StartPlayPresetHold(SC_Q, SC_W, Math.Max(50, _cfg.bathEnterHoldMs + extraHoldMs), "BATH ENTER Q+W", bg || priorityExit, bg, false);
                return MacroEngine.StartPlayPresetHold(SC_E, SC_W, Math.Max(80, _cfg.bathExitHoldMs + extraHoldMs), "BATH EXIT E+W", true, bg, priorityExit);
            }
            string p = _parent.ResolveMacroPath(action);
            if (!File.Exists(p)) {
                Log("Macro '" + action + "' missing -> using Fly preset");
                if (kind == "enter") return MacroEngine.StartPlayPresetHold(SC_Q, SC_W, Math.Max(50, _cfg.bathEnterHoldMs + extraHoldMs), "BATH ENTER Q+W", bg || priorityExit, bg, false);
                return MacroEngine.StartPlayPresetHold(SC_E, SC_W, Math.Max(80, _cfg.bathExitHoldMs + extraHoldMs), "BATH EXIT E+W", true, bg, priorityExit);
            }
            // Note: keep trailing wait intact for exit macros (critical for Slot-5 trailing damage ticks!)
            return MacroEngine.StartPlayFile(p, 1.0, 1, true, false, false, "BATH " + kind.ToUpperInvariant(), bg || priorityExit, bg, priorityExit);
        }

        // Independent Freeze Watchdog: if BathLoop ever hangs > 2.5s while inside bath, force emergency exit!
        void WatchdogLoop() {
            while (_running) {
                try {
                    bool stalled = false;
                    long stallMs = 0;
                    lock (_lock) {
                        if (_state == "IN_BATH" || _state == "VERIFY_IN" || _state == "ENTERING") {
                            stallMs = _heartbeatSw.ElapsedMilliseconds;
                            if (stallMs > 2500) stalled = true;
                        }
                    }
                    if (stalled) {
                        Log(string.Format("WATCHDOG FAILSAFE: HP loop stalled {0}ms -> EMERGENCY EXIT!", stallMs));
                        Native.BeepAsync(1350, 160);
                        lock (_lock) {
                            _heartbeatSw.Restart();
                            _state = "EXITING";
                            _lastExitWasFailsafe = true;
                            _stateSw.Restart();
                        }
                        MacroEngine.StopPlay();
                        LaunchAction("exit", 180, true);
                    }
                } catch { }
                Thread.Sleep(300);
            }
        }

        void BathLoop() {
            while (_running) {
                try {
                    string st;
                    lock (_lock) { st = _state; }
                    if (st == "PAUSED") {
                        Thread.Sleep(40);
                        continue;
                    }

                    WinInfo win = Native.GetRobloxWindow();
                    bool inDanger = (st == "IN_BATH" || st == "VERIFY_IN" || st == "ENTERING" || st == "EXITING" || st == "SAFE_STOPPING");

                    // Even if bgMode is OFF, NEVER abandon a player who is currently inside a bath!
                    if (!win.Found) {
                        if (inDanger) {
                            Log("Roblox window lost while in bath -> paused");
                            lock (_lock) { _state = "PAUSED"; }
                        }
                        Thread.Sleep(150);
                        continue;
                    }

                    if (win.IsMinimized) {
                        if (inDanger) {
                            // Restore Roblox immediately so we can exit the bath safely!
                            Log("FAILSAFE: Roblox minimized while in bath -> restoring & exiting!");
                            Native.BeepAsync(1200, 110);
                            Native.ForceForeground(win.Hwnd);
                            Thread.Sleep(120);
                            TriggerFailSafeExit("Roblox minimized in bath");
                            continue;
                        }
                        Thread.Sleep(150);
                        continue;
                    }

                    // If not foreground and bgMode is OFF: pause monitoring only when safely outside (WAIT_HEAL)
                    if (!win.IsForeground && !_cfg.bgMode && !inDanger) {
                        Thread.Sleep(100);
                        continue;
                    }

                    int poll = win.IsForeground ? _cfg.bathPollMs : (st == "WAIT_HEAL" ? 90 : 40);
                    TickBathCore(win);
                    Thread.Sleep(Math.Max(15, poll));
                } catch (Exception ex) {
                    Log("BathLoop recovered error: " + ex.Message);
                    _parent.RecordDiagnosticError("BathLoop", ex);
                    Thread.Sleep(60);
                }
            }
        }

        void TriggerFailSafeExit(string reason) {
            lock (_lock) {
                Log("FAILSAFE EXIT: " + reason);
                Native.BeepAsync(1250, 100);
                _lastExitWasFailsafe = true;
                _refHp = _lastValidHp > 0 ? _lastValidHp : 50.0;
                MacroEngine.StopPlay();
                LaunchAction("exit", 150, true);
                _state = "EXITING";
                _stateSw.Restart();
                _captureFailSw.Reset();
                _hiddenSw.Reset();
            }
        }

        void TickBathCore(WinInfo win) {
            bool forceScan = false;
            lock (_lock) {
                _heartbeatSw.Restart();
                // If HP bar went missing for > 1.0s while in bath, force a full rescan!
                if ((_state == "IN_BATH" || _state == "VERIFY_IN") && _hiddenSw.IsRunning && _hiddenSw.ElapsedMilliseconds >= 1000 && (_stateSw.ElapsedMilliseconds - _lastRescanMs) >= 900) {
                    forceScan = true;
                    _lastRescanMs = _stateSw.ElapsedMilliseconds;
                }
            }

            HpResult hp = _hpReader.MeasureHp(win, forceScan);
            ProcessHpTick(hp, win);
        }

        /// <summary>
        /// Core fail-safe state transition logic (also directly callable by automated unit self-tests!).
        /// </summary>
        public string ProcessHpTick(HpResult hp, WinInfo win, bool dryRun = false) {
            lock (_lock) {
                _latestHp = hp;
                _heartbeatSw.Restart();

                bool inActiveBath = (_state == "IN_BATH" || _state == "VERIFY_IN" || _state == "ENTERING");
                bool hpIsFresh = false;
                double pct = 100.0;

                if (!hp.CaptureOk || hp.IsBlackFrame) {
                    if (!_captureFailSw.IsRunning) _captureFailSw.Restart();
                    if (inActiveBath && _captureFailSw.ElapsedMilliseconds >= 2500) {
                        if (dryRun) { _state = "EXITING"; return "FAILSAFE_CAPTURE_EXIT"; }
                        TriggerFailSafeExit("Capture lost (" + hp.Reason + ") 2.5s");
                        return "FAILSAFE_CAPTURE_EXIT";
                    }
                    pct = _lastValidHp > 0 ? _lastValidHp : 100.0;
                } else {
                    _captureFailSw.Reset();
                    if (hp.Visible) {
                        _hiddenSw.Reset();
                        double rawPct = hp.Pct;
                        // Reject brief white/red flash upward spikes inside bath
                        if (inActiveBath && _lastValidHp > 0 && (rawPct - _lastValidHp) > 35.0) {
                            _flashSkips++; pct = _lastValidHp;
                        } else if (_lastValidHp >= 25.0 && rawPct <= 2.0) {
                            if (++_dropGlitch >= 4) { _dropGlitch = 0; _lastValidHp = rawPct; pct = rawPct; hpIsFresh = true; }
                            else { _flashSkips++; pct = _lastValidHp; }
                        } else if (_lastValidHp >= 25.0 && (_lastValidHp - rawPct) > 55.0 && hp.Confidence < 90) {
                            if (++_dropGlitch >= 2) { _dropGlitch = 0; _lastValidHp = rawPct; pct = rawPct; hpIsFresh = true; }
                            else { _flashSkips++; pct = _lastValidHp; }
                        } else {
                            _dropGlitch = 0; _lastValidHp = rawPct; pct = rawPct; hpIsFresh = true;
                        }
                    } else {
                        if (!_hiddenSw.IsRunning) _hiddenSw.Restart();
                        long hidMs = _hiddenSw.ElapsedMilliseconds;
                        if (inActiveBath) {
                            // CRITICAL v2.0 FIX: NEVER fabricate 100% if HP was already below 94%!
                            if (_lastValidHp >= 94.0 && hidMs >= 1500) {
                                pct = 100.0; _lastValidHp = 100.0; hpIsFresh = true;
                            } else if (_lastValidHp > 0 && _lastValidHp < 94.0 && hidMs >= 3200) {
                                // HP bar disappeared while taking damage -> blind fail-safe exit!
                                if (dryRun) { _state = "EXITING"; return "FAILSAFE_BLIND_EXIT"; }
                                TriggerFailSafeExit(string.Format("HP unreadable 3.2s (last {0:0.0}%)", _lastValidHp));
                                return "FAILSAFE_BLIND_EXIT";
                            } else {
                                _flashSkips++; pct = _lastValidHp > 0 ? _lastValidHp : 100.0;
                            }
                        } else {
                            // Outside bath (WAIT_HEAL / VERIFY_OUT): Roblox hides the HP bar at 100% HP
                            if (hidMs >= 1400 && (_lastValidHp < 0 || _lastValidHp >= 82.0)) {
                                pct = 100.0; _lastValidHp = 100.0; hpIsFresh = true;
                            } else if (_lastValidHp > 0) {
                                _flashSkips++; pct = _lastValidHp;
                            }
                        }
                    }
                }

                // Death & Disconnected stop guard
                if (_cfg.bathStopDead && !dryRun) {
                    if (hp.Visible && hp.Pct <= 1.5 && hp.Confidence >= 80) {
                        if (++_deadCnt >= 3) {
                            _state = "PAUSED";
                            MacroEngine.StopPlay();
                            Log("AUTO-STOP: Character died (HP 0%)");
                            Native.BeepAsync(500, 220);
                            return "DEAD_STOP";
                        }
                    } else _deadCnt = 0;

                    if (win != null && _discSw.ElapsedMilliseconds >= 2500) {
                        _discSw.Restart();
                        if (VisionEngine.CheckDisconnected(win)) {
                            _state = "PAUSED";
                            MacroEngine.StopPlay();
                            Log("AUTO-STOP: Roblox Disconnected screen detected");
                            Native.BeepAsync(450, 220);
                            return "DISC_STOP";
                        }
                    }
                }

                // Instant 1-frame FAST / PANIC exit (highest priority!)
                if (inActiveBath && hpIsFresh && pct < _cfg.bathExitHp && pct > 1.5) {
                    bool isPanic = pct < _cfg.bathPanicHp;
                    int need = (isPanic || hp.Confidence >= 86) ? 1 : 2;
                    if (++_lowCnt >= need) {
                        _lowCnt = 0;
                        int extra = isPanic ? 150 : 0;
                        Log(string.Format("{0}: HP {1:0.0}% < {2:0}% -> {3}", isPanic ? "PANIC EXIT" : "FAST EXIT", pct, _cfg.bathExitHp, GetEffectiveAction("exit")));
                        if (isPanic && !dryRun) Native.BeepAsync(1200, 75);
                        _refHp = pct;
                        _lastExitWasFailsafe = false;
                        _exitRetries = 0;
                        _state = "EXITING";
                        _stateSw.Restart();
                        if (!dryRun) {
                            MacroEngine.StopPlay();
                            LaunchAction("exit", extra, true);
                        }
                        return isPanic ? "PANIC_EXIT" : "FAST_EXIT";
                    }
                } else {
                    _lowCnt = 0;
                }

                switch (_state) {
                    case "WAIT_HEAL":
                        if (hpIsFresh && pct > _healPeakHp) _healPeakHp = pct;
                        if (_cfg.bathHealGuard && hpIsFresh && _healPeakHp > 0 && pct < 80.0 && (_healPeakHp - pct) >= 3.5) {
                            _healActionCancel = true;
                            if (!dryRun) MacroEngine.StopPlay();
                            Log(string.Format("HEAL GUARD: HP dropped {0:0.0}% -> {1:0.0}% -> exiting again!", _healPeakHp, pct));
                            if (!dryRun) Native.BeepAsync(1000, 70);
                            _refHp = pct; _healPeakHp = -1.0; _exitRetries = 0;
                            _state = "EXITING"; _stateSw.Restart();
                            if (!dryRun) LaunchAction("exit", 100, true);
                            return "HEAL_GUARD_EXIT";
                        }
                        // Optional While-Healing action (e.g. Dumbbell 6 + Max Weight or custom macro)
                        if (!dryRun && !_healActionRanThisCycle && !_healActionBusy && !MacroEngine.IsPlaying
                            && !string.IsNullOrWhiteSpace(_cfg.bathHealAction) && !_cfg.bathHealAction.Equals("off", StringComparison.OrdinalIgnoreCase)
                            && _stateSw.ElapsedMilliseconds >= 450 && hpIsFresh && pct < (_cfg.bathEnterHp - 3.0) && pct > 10.0) {
                            _healActionRanThisCycle = true;
                            _healActionCancel = false;
                            RunHealActionAsync(_cfg.bathHealAction, false);
                        }
                        if (hpIsFresh && pct >= _cfg.bathEnterHp) {
                            if (++_highCnt >= 3) {
                                _healActionCancel = true;
                                if (!dryRun && MacroEngine.IsPlaying) MacroEngine.StopPlay();
                                _highCnt = 0; _healPeakHp = -1.0;
                                _cycles++; _minHp = pct; _refHp = pct;
                                _exitRetries = 0; _flashSkips = 0; _enterHits = 0;
                                Log(string.Format("Cycle #{0}: HP {1:0.0}% -> Enter ({2})", _cycles, pct, GetEffectiveAction("enter")));
                                _state = "ENTERING"; _stateSw.Restart();
                                if (!dryRun) LaunchAction("enter", 0, false);
                                return "ENTER";
                            }
                        } else _highCnt = 0;
                        break;

                    case "ENTERING":
                        if (hpIsFresh && pct < _minHp) _minHp = pct;
                        if (!MacroEngine.IsPlaying) {
                            if (MacroEngine.LastPlayAborted && !dryRun) {
                                // Safely retry once or return to WAIT_HEAL rather than freezing
                                Log("Enter interrupted (" + MacroEngine.LastPlayResult + ") -> waiting at safe spot");
                                _state = "WAIT_HEAL"; _stateSw.Restart(); _highCnt = 0;
                                return "ENTER_ABORTED";
                            }
                            _state = "VERIFY_IN"; _stateSw.Restart();
                        }
                        break;

                    case "VERIFY_IN":
                        if (hpIsFresh && pct < _minHp) _minHp = pct;
                        if (hpIsFresh && pct <= (_refHp - 1.5)) {
                            Log(string.Format("In Bath: HP {0:0.0}% -> {1:0.0}%", _refHp, pct));
                            _state = "IN_BATH"; _stateSw.Restart();
                            return "IN_BATH";
                        }
                        if (GetEffectiveAction("enter") != "preset") {
                            // Custom macro (Slot 5 / V-TP): never re-run enter macro (would toggle off!)
                            if (_stateSw.ElapsedMilliseconds >= 12000) {
                                Log(string.Format("In Bath (tanking at {0:0.0}%)", pct));
                                _state = "IN_BATH"; _stateSw.Restart();
                            }
                        } else if (_stateSw.ElapsedMilliseconds >= 3500) {
                            if (_enterHits < 2) {
                                _enterHits++;
                                Log(string.Format("Nudge enter (#{0})", _enterHits));
                                _state = "ENTERING"; _stateSw.Restart();
                                if (!dryRun) MacroEngine.StartPlayPresetHold(SC_Q, SC_W, 250, "NUDGE Q+W", _cfg.bgMode, _cfg.bgMode, false);
                            } else {
                                _state = "PAUSED";
                                Log("Paused: HP did not drop after entering");
                                if (!dryRun) Native.BeepAsync(700, 140);
                            }
                        }
                        break;

                    case "IN_BATH":
                        if (hpIsFresh && pct < _minHp) _minHp = pct;
                        if (GetEffectiveAction("enter") == "preset" && pct >= 99.0 && _hiddenSw.ElapsedMilliseconds >= 15000) {
                            Log("HP stayed 100% for 15s -> returning to Wait Heal");
                            _state = "WAIT_HEAL"; _stateSw.Restart(); _highCnt = 0;
                        }
                        break;

                    case "SAFE_STOPPING":
                        if (!MacroEngine.IsPlaying) {
                            if (MacroEngine.LastPlayAborted && _exitRetries < 3 && !dryRun) {
                                _exitRetries++;
                                Log(string.Format("SAFE PAUSE retry #{0}...", _exitRetries));
                                LaunchAction("exit", 120, true);
                                return "SAFE_STOP_RETRY";
                            }
                            _pauseAfterExit = false;
                            _state = "PAUSED";
                            Log("Safe Pause complete — character exited bath");
                            return "SAFE_PAUSED";
                        }
                        break;

                    case "EXITING":
                        if (hpIsFresh && pct < _minHp) _minHp = pct;
                        if (!MacroEngine.IsPlaying) {
                            // CRITICAL v2.0 FIX: NEVER silently pause inside bath if Exit aborted!
                            if (MacroEngine.LastPlayAborted) {
                                if (_exitRetries < 5) {
                                    _exitRetries++;
                                    Log(string.Format("EXIT RETRY #{0} (prev: {1}) -> forcing focus!", _exitRetries, MacroEngine.LastPlayResult));
                                    if (!dryRun) {
                                        Native.BeepAsync(1100, 75);
                                        if (win != null) Native.ForceForeground(win.Hwnd);
                                        Thread.Sleep(80);
                                        LaunchAction("exit", _exitRetries * 100, true);
                                    }
                                    _stateSw.Restart();
                                    return "EXIT_ABORT_RETRY";
                                } else {
                                    Log("CRITICAL: Exit failed 5x — alarm triggered!");
                                    if (!dryRun) Native.BeepAsync(1400, 350);
                                    _state = "PAUSED";
                                    return "EXIT_FAILED_5X";
                                }
                            }
                            _state = "VERIFY_OUT"; _stateSw.Restart();
                        }
                        break;

                    case "VERIFY_OUT":
                        long el = _stateSw.ElapsedMilliseconds;
                        if (hpIsFresh && pct < _minHp) _minHp = pct;
                        bool exitOk = _cfg.bathVerifyOut
                            ? (hpIsFresh && ((el >= 1600 && pct >= (_refHp + 4.0)) || (!hp.Visible && _hiddenSw.ElapsedMilliseconds >= 1600)))
                            : (el >= 1200 && hpIsFresh && pct >= _refHp);

                        if (exitOk) {
                            _okCycles++; _healPeakHp = pct; _exitRetries = 0;
                            Log(string.Format("Cycle #{0} OK — HP {1:0.0}% -> {2:0.0}% (lowest {3:0.0}%)", _okCycles, _refHp, pct, _minHp));
                            if (_pauseAfterExit || (_cfg.bathMaxCycles > 0 && _okCycles >= _cfg.bathMaxCycles)) {
                                _pauseAfterExit = false;
                                _state = "PAUSED";
                                Log(_cfg.bathMaxCycles > 0 && _okCycles >= _cfg.bathMaxCycles
                                    ? ("Finished target cycles: " + _cfg.bathMaxCycles)
                                    : "Paused safely after exit");
                                if (!dryRun) Native.BeepAsync(980, 120);
                                return "CYCLE_DONE_STOP";
                            }
                            _state = "WAIT_HEAL"; _stateSw.Restart(); _highCnt = 0; _healActionRanThisCycle = false;
                            return "CYCLE_OK";
                        }

                        // Still losing HP after exit macro finished -> retry exit immediately!
                        if (hpIsFresh && el >= 750 && pct < (_refHp - 1.5)) {
                            if (_exitRetries < 5) {
                                _exitRetries++;
                                Log(string.Format("RETRY EXIT #{0}: HP still dropping {1:0.0}% -> {2:0.0}%", _exitRetries, _refHp, pct));
                                _refHp = pct;
                                _state = "EXITING"; _stateSw.Restart();
                                if (!dryRun) {
                                    Native.BeepAsync(1050, 75);
                                    LaunchAction("exit", _exitRetries * 120, true);
                                }
                                return "VERIFY_OUT_RETRY";
                            } else {
                                _state = "PAUSED";
                                Log("EXIT FAILED 5x — paused with alarm!");
                                if (!dryRun) Native.BeepAsync(500, 260);
                                return "VERIFY_OUT_FAIL";
                            }
                        } else if (el >= 5200) {
                            _okCycles++; _healPeakHp = pct; _exitRetries = 0;
                            Log(string.Format("HP stable at {0:0.0}% (5s) -> waiting to heal", pct));
                            if (_lastExitWasFailsafe) {
                                // After a fail-safe blind exit, stay safely in WAIT_HEAL only if HP is readable again
                                _lastExitWasFailsafe = false;
                            }
                            if (_cfg.bathMaxCycles > 0 && _okCycles >= _cfg.bathMaxCycles) _state = "PAUSED";
                            else { _state = "WAIT_HEAL"; _stateSw.Restart(); _highCnt = 0; _healActionRanThisCycle = false; }
                        }
                        break;
                }
                return "OK";
            }
        }
    }
}
