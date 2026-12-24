using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace SptsHelper {
    public struct KeyBind {
        public int Vk;
        public bool Ctrl;
        public bool Alt;
        public bool Shift;
        public string Label;

        public KeyBind(int vk, bool ctrl, bool alt, bool shift, string label) {
            Vk = vk; Ctrl = ctrl; Alt = alt; Shift = shift; Label = label;
        }

        public bool IsValid { get { return Vk > 0; } }
    }

    public static class KeyBindHelper {
        public static readonly Dictionary<string, string> DefaultBinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            {"bath",     "F3"},
            {"stop",     "F8"},
            {"rec",      "F2"},
            {"afk",      "F4"},
            {"clicker",  "F9"},
            {"npc",      "Alt+F9"},
            {"moveWS",   "F6"},
            {"moveAD",   "F7"},
            {"respawn",  "K"},
            {"toggleUi", "F1"}
        };

        // Roblox essential keys: never allow binding these without a modifier (Ctrl/Alt/Shift)
        static readonly HashSet<string> ProtectedBareKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "T", "O", "I", "W", "A", "S", "D", "E", "Q", "SPACE", "1", "2", "3", "4", "5", "ESC", "ESCAPE", "ENTER", "TAB"
        };

        static readonly Dictionary<string, int> NameToVk = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) {
            {"F1", 0x70}, {"F2", 0x71}, {"F3", 0x72}, {"F4", 0x73}, {"F5", 0x74}, {"F6", 0x75},
            {"F7", 0x76}, {"F8", 0x77}, {"F9", 0x78}, {"F10", 0x79}, {"F11", 0x7A}, {"F12", 0x7B},
            {"INS", 0x2D}, {"INSERT", 0x2D}, {"DEL", 0x2E}, {"DELETE", 0x2E},
            {"HOME", 0x24}, {"END", 0x23}, {"PGUP", 0x21}, {"PAGEUP", 0x21}, {"PGDN", 0x22}, {"PAGEDOWN", 0x22},
            {"PAUSE", 0x13}, {"SPACE", 0x20}, {"BACK", 0x08}, {"TAB", 0x09}, {"ENTER", 0x0D},
            {"UP", 0x26}, {"DOWN", 0x28}, {"LEFT", 0x25}, {"RIGHT", 0x27},
            {"NUM0", 0x60}, {"NUM1", 0x61}, {"NUM2", 0x62}, {"NUM3", 0x63}, {"NUM4", 0x64},
            {"NUM5", 0x65}, {"NUM6", 0x66}, {"NUM7", 0x67}, {"NUM8", 0x68}, {"NUM9", 0x69},
            {"[", 0xDB}, {"]", 0xDD}, {";", 0xBA}, {"'", 0xDE}, {",", 0xBC}, {".", 0xBE}, {"/", 0xBF}, {"-", 0xBD}, {"=", 0xBB}, {"`", 0xC0}
        };

        static readonly Dictionary<int, string> VkToName = new Dictionary<int, string> {
            {0x70, "F1"}, {0x71, "F2"}, {0x72, "F3"}, {0x73, "F4"}, {0x74, "F5"}, {0x75, "F6"},
            {0x76, "F7"}, {0x77, "F8"}, {0x78, "F9"}, {0x79, "F10"}, {0x7A, "F11"}, {0x7B, "F12"},
            {0x2D, "Ins"}, {0x2E, "Del"}, {0x24, "Home"}, {0x23, "End"}, {0x21, "PgUp"}, {0x22, "PgDn"},
            {0x13, "Pause"}, {0x20, "SPACE"}, {0x08, "Back"}, {0x09, "Tab"}, {0x0D, "Enter"},
            {0x26, "Up"}, {0x28, "Down"}, {0x25, "Left"}, {0x27, "Right"},
            {0x60, "Num0"}, {0x61, "Num1"}, {0x62, "Num2"}, {0x63, "Num3"}, {0x64, "Num4"},
            {0x65, "Num5"}, {0x66, "Num6"}, {0x67, "Num7"}, {0x68, "Num8"}, {0x69, "Num9"},
            {0xDB, "["}, {0xDD, "]"}, {0xBA, ";"}, {0xDE, "'"}, {0xBC, ","}, {0xBE, "."}, {0xBF, "/"}, {0xBD, "-"}, {0xBB, "="}, {0xC0, "`"}
        };

        public static string VkToKeyLabel(int vk) {
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            string name;
            if (VkToName.TryGetValue(vk, out name)) return name;
            return "";
        }

        public static string FormatCombo(int vk, bool ctrl, bool alt, bool shift) {
            string key = VkToKeyLabel(vk);
            if (string.IsNullOrEmpty(key)) return "";
            var parts = new List<string>(4);
            if (ctrl) parts.Add("Ctrl");
            if (alt) parts.Add("Alt");
            if (shift) parts.Add("Shift");
            parts.Add(key);
            return string.Join("+", parts.ToArray());
        }

        public static KeyBind Parse(string combo) {
            if (string.IsNullOrWhiteSpace(combo)) return new KeyBind(0, false, false, false, "");
            bool ctrl = false, alt = false, shift = false;
            int vk = 0;
            string[] parts = combo.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++) {
                string p = parts[i].Trim();
                if (p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || p.Equals("Control", StringComparison.OrdinalIgnoreCase)) ctrl = true;
                else if (p.Equals("Alt", StringComparison.OrdinalIgnoreCase)) alt = true;
                else if (p.Equals("Shift", StringComparison.OrdinalIgnoreCase)) shift = true;
                else {
                    if (p.Length == 1 && ((p[0] >= 'A' && p[0] <= 'Z') || (p[0] >= 'a' && p[0] <= 'z') || (p[0] >= '0' && p[0] <= '9'))) {
                        vk = char.ToUpperInvariant(p[0]);
                    } else {
                        int mapped;
                        if (NameToVk.TryGetValue(p, out mapped)) vk = mapped;
                    }
                }
            }
            if (vk <= 0) return new KeyBind(0, false, false, false, "");
            return new KeyBind(vk, ctrl, alt, shift, FormatCombo(vk, ctrl, alt, shift));
        }

        public static bool ValidateRebind(Dictionary<string, string> currentBinds, string targetId, string combo, out string errorCode, out string conflictTarget) {
            errorCode = "";
            conflictTarget = "";
            KeyBind kb = Parse(combo);
            if (!kb.IsValid) { errorCode = "invalid_key"; return false; }

            string keyName = VkToKeyLabel(kb.Vk);
            if (!kb.Ctrl && !kb.Alt && !kb.Shift && ProtectedBareKeys.Contains(keyName)) {
                errorCode = "protected_key";
                return false;
            }

            if (currentBinds != null) {
                foreach (var kv in currentBinds) {
                    if (kv.Key.Equals(targetId, StringComparison.OrdinalIgnoreCase)) continue;
                    KeyBind other = Parse(kv.Value);
                    if (other.IsValid && other.Vk == kb.Vk && other.Ctrl == kb.Ctrl && other.Alt == kb.Alt && other.Shift == kb.Shift) {
                        errorCode = "duplicate_key";
                        conflictTarget = kv.Key;
                        return false;
                    }
                }
            }
            return true;
        }
    }

    public class LinksConfig {
        public string githubRepo   = "https://github.com/notchelovekwork-cmd/SPTS-Helper";
        public string issuesUrl    = "https://github.com/notchelovekwork-cmd/SPTS-Helper/issues/new?template=bug_report.yml";
        public string releasesUrl  = "https://github.com/notchelovekwork-cmd/SPTS-Helper/releases";
        public string youtubeUrl   = "https://www.youtube.com/";
        public string communityUrl = "https://github.com/notchelovekwork-cmd/SPTS-Helper/discussions";

        static readonly JavaScriptSerializer Ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public static LinksConfig Load(string path) {
            var cfg = new LinksConfig();
            try {
                if (!File.Exists(path)) return cfg;
                var d = Ser.DeserializeObject(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                if (d == null) return cfg;
                if (d.ContainsKey("githubRepo") && d["githubRepo"] != null)     cfg.githubRepo   = Convert.ToString(d["githubRepo"]);
                if (d.ContainsKey("issuesUrl") && d["issuesUrl"] != null)       cfg.issuesUrl    = Convert.ToString(d["issuesUrl"]);
                if (d.ContainsKey("releasesUrl") && d["releasesUrl"] != null)   cfg.releasesUrl  = Convert.ToString(d["releasesUrl"]);
                if (d.ContainsKey("youtubeUrl") && d["youtubeUrl"] != null)     cfg.youtubeUrl   = Convert.ToString(d["youtubeUrl"]);
                if (d.ContainsKey("communityUrl") && d["communityUrl"] != null) cfg.communityUrl = Convert.ToString(d["communityUrl"]);
            } catch { }
            return cfg;
        }
    }

    public class AppConfig {
        public const string Version = "2.0.0";

        // UI & Preferences
        public string theme = "dark";          // dark | light
        public string lang = "en";             // en | ru
        public string activeTab = "bath";      // farm | bath | macros | keys | support
        public bool collapsed = false;
        public int winX = 36;
        public int winY = 64;

        // Keybindings
        public Dictionary<string, string> binds = new Dictionary<string, string>(KeyBindHelper.DefaultBinds, StringComparer.OrdinalIgnoreCase);

        // Farm — Anti-AFK
        public string afkMethod = "rmb";       // rmb | wheel | lmb
        public int afkIntervalSec = 180;

        // Farm — Auto-Clicker
        public string clickButton = "left";    // left | right
        public int clickMs = 250;

        // Farm — Movement
        public bool chkJump = true;
        public bool chkSync = true;
        public int stepMs = 80;

        // Farm — Auto-NPC
        public bool useR = true;
        public bool useB = false;
        public bool chkNpcClk = false;
        public int npcMinScore = 72;
        public int npcOffsetY = 10;

        // Farm — Global Safety
        public bool chkDead = true;
        public bool chkHP = false;
        public bool chkRot = false;

        // Auto-Bath (Fail-Safe Engine)
        public string bathMode = "macro";      // macro | preset
        public string bathEnterAction = "preset";
        public string bathExitAction = "preset";
        public string bathHealAction = "dumbbell"; // off | dumbbell | <macro.json>
        public int bathEnterHoldMs = 420;
        public int bathExitHoldMs = 560;
        public double bathPanicHp = 25.0;
        public double bathExitHp = 45.0;
        public double bathEnterHp = 96.0;
        public int bathMaxCycles = 0;          // 0 = infinite
        public int bathPollMs = 30;
        public bool bathHealGuard = true;
        public bool bathVerifyOut = true;
        public bool bathStopDead = true;
        public bool bathSafeExitOnPause = true;
        public bool bgMode = true;

        // Macros
        public int macLoops = 0;               // 0 = infinite
        public double macSpeed = 1.0;
        public bool macTrimStart = false;
        public bool macKeepEndWait = true;
        public bool macKeysOnly = false;

        // Tools & Bridge
        public bool quickRespawnOn = true;
        public bool bridgeOn = true;
        public bool telegramOn = false;

        static readonly JavaScriptSerializer Ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        static readonly object _ioLock = new object();

        public string GetBind(string id) {
            string val;
            if (binds != null && binds.TryGetValue(id, out val) && !string.IsNullOrWhiteSpace(val)) return val;
            if (KeyBindHelper.DefaultBinds.TryGetValue(id, out val)) return val;
            return "";
        }

        public void EnsureDefaultBinds() {
            if (binds == null) binds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in KeyBindHelper.DefaultBinds) {
                if (!binds.ContainsKey(kv.Key) || string.IsNullOrWhiteSpace(binds[kv.Key])) {
                    binds[kv.Key] = kv.Value;
                }
            }
        }

        public void ResetBinds() {
            binds = new Dictionary<string, string>(KeyBindHelper.DefaultBinds, StringComparer.OrdinalIgnoreCase);
        }

        public static AppConfig Load(string path) {
            var cfg = new AppConfig();
            try {
                if (!File.Exists(path)) { cfg.EnsureDefaultBinds(); return cfg; }
                var d = Ser.DeserializeObject(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                if (d == null) { cfg.EnsureDefaultBinds(); return cfg; }

                cfg.theme          = GetStr(d, "theme", cfg.theme);
                cfg.lang           = GetStr(d, "lang", cfg.lang);
                cfg.activeTab      = GetStr(d, "activeTab", cfg.activeTab);
                cfg.collapsed      = GetBool(d, "collapsed", cfg.collapsed);
                cfg.winX           = GetInt(d, "winX", cfg.winX);
                cfg.winY           = GetInt(d, "winY", cfg.winY);

                cfg.afkMethod      = GetStr(d, "afkMethod", cfg.afkMethod);
                cfg.afkIntervalSec = ClampInt(GetInt(d, "afkIntervalSec", cfg.afkIntervalSec), 30, 900);

                cfg.clickButton    = GetStr(d, "clickButton", cfg.clickButton);
                cfg.clickMs        = ClampInt(GetInt(d, "clickMs", cfg.clickMs), 40, 5000);

                cfg.chkJump        = GetBool(d, "chkJump", cfg.chkJump);
                cfg.chkSync        = GetBool(d, "chkSync", cfg.chkSync);
                cfg.stepMs         = ClampInt(GetInt(d, "stepMs", cfg.stepMs), 30, 1000);

                cfg.useR           = GetBool(d, "useR", cfg.useR);
                cfg.useB           = GetBool(d, "useB", cfg.useB);
                cfg.chkNpcClk      = GetBool(d, "chkNpcClk", cfg.chkNpcClk);
                cfg.npcMinScore    = ClampInt(GetInt(d, "npcMinScore", cfg.npcMinScore), 40, 120);
                cfg.npcOffsetY     = ClampInt(GetInt(d, "npcOffsetY", cfg.npcOffsetY), -40, 80);

                cfg.chkDead        = GetBool(d, "chkDead", cfg.chkDead);
                cfg.chkHP          = GetBool(d, "chkHP", cfg.chkHP);
                cfg.chkRot         = GetBool(d, "chkRot", cfg.chkRot);

                cfg.bathMode            = GetStr(d, "bathMode", cfg.bathMode);
                cfg.bathEnterAction     = GetStr(d, "bathEnterAction", cfg.bathEnterAction);
                cfg.bathExitAction      = GetStr(d, "bathExitAction", cfg.bathExitAction);
                cfg.bathHealAction      = GetStr(d, "bathHealAction", cfg.bathHealAction);
                cfg.bathEnterHoldMs     = ClampInt(GetInt(d, "bathEnterHoldMs", cfg.bathEnterHoldMs), 50, 5000);
                cfg.bathExitHoldMs      = ClampInt(GetInt(d, "bathExitHoldMs", cfg.bathExitHoldMs), 80, 5000);
                cfg.bathPanicHp         = ClampDbl(GetDbl(d, "bathPanicHp", cfg.bathPanicHp), 5.0, 65.0);
                cfg.bathExitHp          = ClampDbl(GetDbl(d, "bathExitHp", cfg.bathExitHp), 10.0, 90.0);
                cfg.bathEnterHp         = ClampDbl(GetDbl(d, "bathEnterHp", cfg.bathEnterHp), 20.0, 100.0);
                cfg.bathMaxCycles       = ClampInt(GetInt(d, "bathMaxCycles", cfg.bathMaxCycles), 0, 99999);
                cfg.bathPollMs          = ClampInt(GetInt(d, "bathPollMs", cfg.bathPollMs), 15, 200);
                cfg.bathHealGuard       = GetBool(d, "bathHealGuard", cfg.bathHealGuard);
                cfg.bathVerifyOut       = GetBool(d, "bathVerifyOut", cfg.bathVerifyOut);
                cfg.bathStopDead        = GetBool(d, "bathStopDead", cfg.bathStopDead);
                cfg.bathSafeExitOnPause = GetBool(d, "bathSafeExitOnPause", cfg.bathSafeExitOnPause);
                cfg.bgMode              = GetBool(d, "bgMode", cfg.bgMode);

                cfg.macLoops       = ClampInt(GetInt(d, "macLoops", cfg.macLoops), 0, 99999);
                cfg.macSpeed       = ClampDbl(GetDbl(d, "macSpeed", cfg.macSpeed), 0.2, 4.0);
                cfg.macTrimStart   = GetBool(d, "macTrimStart", cfg.macTrimStart);
                cfg.macKeepEndWait = GetBool(d, "macKeepEndWait", cfg.macKeepEndWait);
                cfg.macKeysOnly    = GetBool(d, "macKeysOnly", cfg.macKeysOnly);

                cfg.quickRespawnOn = GetBool(d, "quickRespawnOn", cfg.quickRespawnOn);
                cfg.bridgeOn       = GetBool(d, "bridgeOn", cfg.bridgeOn);
                cfg.telegramOn     = GetBool(d, "telegramOn", cfg.telegramOn);

                if (d.ContainsKey("binds")) {
                    var bd = d["binds"] as Dictionary<string, object>;
                    if (bd != null) {
                        foreach (var kv in bd) {
                            string val = Convert.ToString(kv.Value);
                            if (!string.IsNullOrWhiteSpace(val)) cfg.binds[kv.Key] = val;
                        }
                    }
                }
            } catch { }
            cfg.EnsureDefaultBinds();
            return cfg;
        }

        // Atomic write via temp file so config.json can never be half-written or corrupted on power loss
        public void Save(string path) {
            lock (_ioLock) {
                try {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    string json = Ser.Serialize(this);
                    string tmp = path + ".tmp";
                    File.WriteAllText(tmp, json, new UTF8Encoding(false));
                    if (File.Exists(path)) {
                        try { File.Replace(tmp, path, null); }
                        catch { File.Copy(tmp, path, true); File.Delete(tmp); }
                    } else {
                        File.Move(tmp, path);
                    }
                } catch { }
            }
        }

        static int ClampInt(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }
        static double ClampDbl(double v, double lo, double hi) { return v < lo ? lo : (v > hi ? hi : v); }
        static int GetInt(Dictionary<string, object> d, string k, int def) { try { return d.ContainsKey(k) ? Convert.ToInt32(d[k]) : def; } catch { return def; } }
        static double GetDbl(Dictionary<string, object> d, string k, double def) { try { return d.ContainsKey(k) ? Convert.ToDouble(d[k], CultureInfo.InvariantCulture) : def; } catch { return def; } }
        static bool GetBool(Dictionary<string, object> d, string k, bool def) { try { return d.ContainsKey(k) ? Convert.ToBoolean(d[k]) : def; } catch { return def; } }
        static string GetStr(Dictionary<string, object> d, string k, string def) { try { return d.ContainsKey(k) && d[k] != null ? Convert.ToString(d[k]) : def; } catch { return def; } }
    }
}
