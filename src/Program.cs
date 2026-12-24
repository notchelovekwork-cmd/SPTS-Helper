using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;

namespace SptsHelper {
    public static class Program {
        static AutomationEngine _activeEngine;

        [STAThread]
        public static int Main(string[] args) {
            Native.EnableDpiAwareness();
            string appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');

            // Automated unit / fail-safe self-test CLI mode
            if (args != null && args.Length > 0 && args[0].Equals("--self-test", StringComparison.OrdinalIgnoreCase)) {
                return RunSelfTests(appDir);
            }

            // Headless visual QA preview renderer CLI mode
            if (args != null && args.Length >= 2 && args[0].Equals("--render-preview", StringComparison.OrdinalIgnoreCase)) {
                return RunRenderPreview(appDir, args[1]);
            }

            bool createdNew;
            using (var mutex = new Mutex(true, "Global\\SPTS_Helper_v2_SingleInstance", out createdNew)) {
                if (!createdNew) {
                    MessageBox.Show("SPTS Helper v2.0 is already running.", "SPTS Helper", MessageBoxButton.OK, MessageBoxImage.Information);
                    return 0;
                }

                // Crash-safe protection: if an unhandled exception ever occurs while character is IN_BATH, trigger Emergency Bath Exit!
                AppDomain.CurrentDomain.UnhandledException += (s, e) => {
                    try {
                        if (_activeEngine != null) {
                            _activeEngine.RecordDiagnosticError("UnhandledException", e.ExceptionObject as Exception);
                            _activeEngine.Bath.EmergencyExitSync("Unhandled app exception");
                        }
                    } catch { }
                };

                var app = new Application();
                app.DispatcherUnhandledException += (s, e) => {
                    try {
                        if (_activeEngine != null) {
                            _activeEngine.RecordDiagnosticError("DispatcherUnhandledException", e.Exception);
                            _activeEngine.Bath.EmergencyExitSync("UI thread exception");
                        }
                    } catch { }
                    e.Handled = true;
                };

                _activeEngine = new AutomationEngine(appDir);
                var win = new MainWindow(_activeEngine, false);
                _activeEngine.Start(true);
                app.Run(win);
                _activeEngine.Dispose();
                return 0;
            }
        }

        static int RunRenderPreview(string appDir, string outDir) {
            try {
                if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);
                var app = new Application();
                var engine = new AutomationEngine(appDir);
                var win = new MainWindow(engine, true);
                win.RenderAllPreviewScreenshots(outDir);
                return 0;
            } catch (Exception ex) {
                File.WriteAllText(Path.Combine(outDir, "render_error.txt"), ex.ToString(), Encoding.UTF8);
                return 1;
            }
        }

        static int RunSelfTests(string appDir) {
            var log = new List<string>();
            int failures = 0;

            Action<string, bool, string> check = (name, ok, detail) => {
                log.Add(string.Format("[{0}] {1}: {2}", ok ? "PASS" : "FAIL", name, detail));
                if (!ok) failures++;
            };

            // 1. Keybinding protection & duplicate guard
            string err, conf;
            var binds = new Dictionary<string, string>(KeyBindHelper.DefaultBinds, StringComparer.OrdinalIgnoreCase);
            bool allowT = KeyBindHelper.ValidateRebind(binds, "bath", "T", out err, out conf);
            check("Protected Roblox key T blocked", !allowT && err == "protected_key", "err=" + err);

            bool allowO = KeyBindHelper.ValidateRebind(binds, "bath", "O", out err, out conf);
            check("Protected Roblox key O blocked", !allowO && err == "protected_key", "err=" + err);

            bool allowAltT = KeyBindHelper.ValidateRebind(binds, "bath", "Alt+T", out err, out conf);
            check("Alt+T allowed (modifier protects bare T)", allowAltT, "ok=" + allowAltT);

            bool allowDup = KeyBindHelper.ValidateRebind(binds, "bath", "F8", out err, out conf);
            check("Duplicate hotkey F8 blocked", !allowDup && err == "duplicate_key" && conf == "stop", "err=" + err + " conf=" + conf);

            bool allowNew = KeyBindHelper.ValidateRebind(binds, "bath", "Ctrl+F3", out err, out conf);
            check("Valid custom combo Ctrl+F3 accepted", allowNew, "ok=" + allowNew);

            // 2. Zero-Death BathEngine Fail-Safe Tests
            string tempDir = Path.Combine(Path.GetTempPath(), "spts_v2_selftest_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            try {
                var eng = new AutomationEngine(tempDir);
                eng.Config.bathExitHp = 45.0;
                eng.Config.bathPanicHp = 25.0;
                eng.Config.bathEnterHp = 96.0;
                eng.Config.bathStopDead = false;

                // Test 2A: Enter -> Drop HP -> Panic 1-frame Exit
                eng.Bath.SetRunning(true, false);
                for (int i = 0; i < 3; i++) eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = true, Pct = 99.0, Confidence = 95 }, null, true);
                check("Bath transitions WAIT_HEAL -> ENTERING on 99% HP", eng.Bath.State == "ENTERING", "state=" + eng.Bath.State);

                // Move ENTERING -> VERIFY_IN -> IN_BATH
                eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = true, Pct = 98.0, Confidence = 95 }, null, true);
                eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = true, Pct = 85.0, Confidence = 95 }, null, true);
                check("Bath enters IN_BATH on HP drop", eng.Bath.State == "IN_BATH", "state=" + eng.Bath.State);

                // Sudden Panic HP 22% -> must trigger instant 1-frame PANIC_EXIT!
                string actPanic = eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = true, Pct = 22.0, Confidence = 95 }, null, true);
                check("Bath instant 1-frame PANIC_EXIT at 22% HP", actPanic == "PANIC_EXIT" && eng.Bath.State == "EXITING", "act=" + actPanic + " state=" + eng.Bath.State);

                // Test 2B: Aborted Exit MUST retry (NEVER silently pause inside bath!)
                MacroEngine.LastPlayAborted = true;
                MacroEngine.LastPlayResult = "NOT_FOREGROUND";
                string actRetry = eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = true, Pct = 21.0, Confidence = 95 }, null, true);
                check("Bath retries on aborted exit instead of pausing", actRetry == "EXIT_ABORT_RETRY" && eng.Bath.State == "EXITING", "act=" + actRetry + " state=" + eng.Bath.State);
                MacroEngine.LastPlayAborted = false;

                // Test 2C: Stale/Black Capture inside bath -> Fail-Safe Exit (NOT frozen at 100%!)
                eng.Bath.SetRunning(true, false);
                for (int i = 0; i < 3; i++) eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = true, Pct = 99.0, Confidence = 95 }, null, true);
                eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = true, Pct = 98.0, Confidence = 95 }, null, true);
                eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = true, Pct = 72.0, Confidence = 95 }, null, true);
                eng.Bath.ProcessHpTick(new HpResult { CaptureOk = false, IsBlackFrame = true, Visible = false, Reason = "black_frame" }, null, true);
                Thread.Sleep(2600);
                string actFs = eng.Bath.ProcessHpTick(new HpResult { CaptureOk = false, IsBlackFrame = true, Visible = false, Reason = "black_frame" }, null, true);
                check("Bath black-frame capture loss triggers FAILSAFE_CAPTURE_EXIT", actFs == "FAILSAFE_CAPTURE_EXIT" && eng.Bath.State == "EXITING", "act=" + actFs + " state=" + eng.Bath.State);

                // Test 2D: HP Bar disappears mid-bath at 72% -> MUST trigger FAILSAFE_BLIND_EXIT after 3.2s (NOT fabricate 100%!)
                eng.Bath.SetRunning(true, false);
                for (int i = 0; i < 3; i++) eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = true, Pct = 99.0, Confidence = 95 }, null, true);
                eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = true, Pct = 98.0, Confidence = 95 }, null, true);
                eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = true, Pct = 72.0, Confidence = 95 }, null, true);
                eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = false, Reason = "bar_hidden" }, null, true);
                Thread.Sleep(3300);
                string actBlind = eng.Bath.ProcessHpTick(new HpResult { CaptureOk = true, Visible = false, Reason = "bar_hidden" }, null, true);
                check("Bath hidden HP bar at 72% triggers FAILSAFE_BLIND_EXIT", actBlind == "FAILSAFE_BLIND_EXIT" && eng.Bath.State == "EXITING", "act=" + actBlind + " state=" + eng.Bath.State);

                // Test 3: Macro save/load preserves trailing wait when keepEndWait=true
                string macPath = Path.Combine(tempDir, "macros", "test_tail.json");
                var evs = new List<MacroEvent> {
                    new MacroEvent { t = 0.0, type = "kd", vk = 0x35, sc = 0x06, key = "D5" },
                    new MacroEvent { t = 60.0, type = "ku", vk = 0x35, sc = 0x06, key = "D5" },
                    new MacroEvent { t = 2200.0, type = "wait" }
                };
                MacroEngine.SaveEvents(macPath, "test_tail", evs, true, true, 0, 0, 1366, 705, 2, 0);
                var loaded = MacroEngine.LoadMacroFile(macPath);
                check("Macro preserves trailing wait (2200ms)", loaded.Length == 3 && loaded[2].type == "wait" && loaded[2].t >= 2190.0, "len=" + loaded.Length + " lastT=" + (loaded.Length > 0 ? loaded[loaded.Length - 1].t : 0));

                // Test 4: Sanitized Diagnostics Report leaks zero tokens
                eng.SaveTelegramToken("123456789:SECRET_TEST_TOKEN_DO_NOT_LEAK");
                string report = eng.BuildSafeDiagnosticsReport(new HealthCheckResult { RobloxFound = true, ClientW = 1366, ClientH = 705, Scale = 1.0, ScaleOk = true, HpBarWorking = true, HpDetail = "100%", ControlsReady = true });
                check("Diagnostics report contains version & zero leaked tokens",
                    report.Contains("v" + AppConfig.Version) && !report.Contains("SECRET_TEST_TOKEN"),
                    "len=" + report.Length);
            } finally {
                try { Directory.Delete(tempDir, true); } catch { }
            }

            string outText = string.Join("\r\n", log.ToArray()) + "\r\nSUMMARY: " + (failures == 0 ? "ALL PASSED" : (failures + " FAILED"));
            File.WriteAllText(Path.Combine(appDir, "selftest_result.txt"), outText, Encoding.UTF8);
            Console.WriteLine(outText);
            return failures == 0 ? 0 : 1;
        }
    }
}
