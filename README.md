# SPTS Helper v2.0 — Open-Source Autofarm & Macro Tool for SPTS Classic (Roblox)

[![Build & Self-Tests](https://github.com/notchelovekwork-cmd/SPTS-Helper/actions/workflows/build.yml/badge.svg)](https://github.com/notchelovekwork-cmd/SPTS-Helper/actions/workflows/build.yml)
[![Latest Release](https://img.shields.io/github/v/release/notchelovekwork-cmd/SPTS-Helper?color=DDA13B)](https://github.com/notchelovekwork-cmd/SPTS-Helper/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-22C55E.svg)](LICENSE)
[![Platform: Windows x64](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-blue.svg)](https://notchelovekwork-cmd.github.io/SPTS-Helper/)

A lightweight, open-source Windows **autofarm & macro helper** for **Super Power Training Simulator (SPTS Classic)** on Roblox — written in pure, readable C# + DirectX WPF with zero external dependencies.

> **100% OS-level input & screen vision only.** No memory reading, no DLL injection, no game file tampering, and no anti-cheat bypass.
>
> **Website & Quick Guide:** https://notchelovekwork-cmd.github.io/SPTS-Helper/ · **Download `.exe`:** [Latest Release (v2.0.0)](https://github.com/notchelovekwork-cmd/SPTS-Helper/releases/latest)

---

### Screenshots

<table>
  <tr>
    <td align="center"><img src="assets/screenshots/farm_dark.png" alt="SPTS Helper v2.0 Farm Autofarm Dark Theme" width="380" /><br/><sub><b>Farm Modules</b> (Obsidian Dark) — Anti-AFK, Auto-Clicker, Movement, Auto-NPC</sub></td>
    <td align="center"><img src="assets/screenshots/auto_bath_light.png" alt="SPTS Helper v2.0 Smart Auto-Bath Light Theme" width="380" /><br/><sub><b>Smart Auto-Bath</b> (Alabaster Light) — Fail-Safe HP Limits &amp; Dumbbell 6 + Max</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="assets/screenshots/macros_dark.png" alt="SPTS Classic Macro Recorder" width="380" /><br/><sub><b>Roblox-Only Macro Recorder</b> — Repeat, Speed, Keep End Wait, Live Keyboard Only</sub></td>
    <td align="center"><img src="assets/screenshots/compact_bar.png" alt="SPTS Helper Compact Bar Overlay" width="320" /><br/><sub><b>Compact Bar</b> — Smart Pause/Play (keeps Anti-AFK alive), AFK toggle, GFX 1–10, Close</sub></td>
  </tr>
</table>

---

## Features & Stat Training Coverage

Designed to safely automate **Fist Strength (FS)**, **Body Toughness (BT)**, **Psychic Power (PP)**, **Movement Speed (MS)**, **Jump Force (JF)**, **Sathopian quests**, and overnight **24h Stay Alive** runs:

- **Fail-Safe Smart Auto-Bath (Body Toughness / 24h Stay Alive Ready):**
  - Runs on an isolated `Highest`-priority HP monitoring thread with its own GDI screen capture — never stalls from UI, disk logs, or background tools.
  - **Independent Freeze Watchdog & Blind-Exit Protection:** if the Roblox HP bar becomes unreadable or screen capture stalls while inside Lava / Acid / Iceberg / Tornado / Slot-5 Dimension, it triggers an automatic emergency exit instead of leaving your character to die.
  - **Priority Exit Playback:** never silently aborts an exit when a Windows notification steals focus — reclaims Roblox focus and retries until safe.
  - **While Healing Action (Default: `Dumbbell 6 + Max Weight`):** automatically equips Slot 6 and selects your highest unlocked Weight (`Weight I` – `Weight IX`) while waiting for HP to recover, or runs any custom macro — stops instantaneously before entering or on `Heal Guard`.
  - **Safe Pause & Safe Close:** pausing (`F3`) or closing the app while inside a bath executes your Exit macro first.
  - Supports **Custom Macros** (Slot 5 / V-Teleport) and built-in **Fly Presets** (`Q+W` / `E+W`), plus **Work in Background** mode.
- **Training Modules (`Farm`):**
  - **Anti-AFK:** prevents Roblox 20-minute idle kick (**Error 278**) using safe micro right-clicks inside Roblox without breaking Invisibility (`T`), Psychic meditation, or bath loops.
  - **Auto-Clicker:** Left or Right click for **Fist Strength (FS)** / Energy Sphere farming; pauses automatically while your cursor is over the helper window.
  - **Movement:** `W + Space` or in-place `A/D + Jump` to train **Movement Speed** and **Jump Force** without drifting.
  - **Auto-NPC Targeter:** overhead health-bar lock (Gangsters, Bullies, Sathopian quest mobs) with customizable `R` / `B` / `Click` attacks.
  - **Global Safety:** Auto-Stop on Death or Disconnected screen, Step Back at `<30%` HP, and Slot `1–3` rotation.
- **SPTS Classic Macro Recorder (`Macros`):**
  - Records keyboard + mouse input **strictly inside Roblox**.
  - Preserves trailing wait (`Keep end wait`) so timed loops and Slot-5 exit cooldowns stay exact.
  - Direct editable Repeat count (`1 / 10 / 50 / ∞` or any custom number), Speed multiplier, live `Keyboard only` toggle (applies mid-run without restart), inline Rename, and 1-click **Use for Bath**.
- **Custom Hotkeys, Graphics 1–10 & Compact Bar (`Keys & Tools`):**
  - Rebind any shortcut live (`Ctrl` / `Alt` / `Shift` combos supported) with duplicate detection and built-in protection for Roblox keys (`T`, `O`, `I`, `WASD`).
  - 1-click **Roblox Graphics / View Distance (1–10)** switcher (requires `Graphics Mode → Manual` in Roblox settings once).
  - Instant **Obsidian Dark / Alabaster Light** themes, live **English / Russian (`EN / RU`)** switch, hover `?` help tooltips, and a minimal **Compact Bar** (`Pause/Play` active mode without turning off Anti-AFK).
  - Optional local **Telegram Phone Alerts & Remote Control** (`spts_tg_bot.py`) using your own `@BotFather` token stored strictly on your PC.

---

## Quick Start

1. Download **`SPTS_Helper.exe`** from [**Latest Releases**](https://github.com/notchelovekwork-cmd/SPTS-Helper/releases/latest) *(or compile it yourself from source in 2 seconds below)*.
2. Put `SPTS_Helper.exe` in its own folder (100% portable — creates `config.json` and `macros/` next to the `.exe`).
3. Open Roblox (**SPTS Classic**) and launch `SPTS_Helper.exe`.
4. *(Recommended)* In Roblox settings (`Esc → Settings`), set **Graphics Mode → Manual** once so 1–10 View Distance works.

---

## Building from Source (Windows 10 / 11)

No Visual Studio or NuGet needed — compiles directly using the official Microsoft `.NET Framework 4.8` compiler already built into Windows:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Run the built-in automated fail-safe self-tests (13 checks):

```powershell
.\SPTS_Helper.exe --self-test
```

---

## Security & How to Verify There Are No Viruses

You **never** have to blindly trust any prebuilt `.exe`. This project is 100% open-source, readable C# (9 small `.cs` files in `src/`), with **zero obfuscation, zero hidden binaries, and zero external DLLs**.

1. **Don't trust the `.exe`? Build it yourself in 2 seconds:**
   Download the source code ZIP from GitHub, open the folder in PowerShell, and run:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\build.ps1
   ```
   It compiles directly from `src/*.cs` using Microsoft's built-in `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`.
2. **Audit the code yourself (or paste `src/` into ChatGPT / Gemini / Claude):**
   - Zero outbound internet connections (the optional local HTTP bridge binds strictly to `127.0.0.1` and rejects browser `Origin` headers; optional Telegram alerts only run if you manually enable them with your own `@BotFather` token).
   - Zero reading of browser cookies, Discord/Roblox tokens, or Windows registry/startup.
   - Verified automatically on every push by [GitHub Actions CI](https://github.com/notchelovekwork-cmd/SPTS-Helper/actions/workflows/build.yml).
3. **Verify the prebuilt `.exe` (VirusTotal + SHA-256):**
   Upload `SPTS_Helper.exe` to [virustotal.com](https://www.virustotal.com/) and verify its hash in PowerShell (`Get-FileHash -Algorithm SHA256 .\SPTS_Helper.exe`):
   - `v2.0.0` `SPTS_Helper.exe` SHA-256: `AFE184A2446C74506D3EF96BCE53581E34684E47780BBC8A9CC8B1855374C378`
   - *Why Windows SmartScreen may show "Unknown publisher":* free open-source indie tools don't buy a \$300/year signing certificate. If you prefer 100% peace of mind, compile directly from `src/` using `build.ps1`.
4. **Safe for Roblox (Not an exploit/cheat):**
   Uses **only standard Windows OS input (`SendInput`) and screen pixel capture** — the same OS APIs used by AutoHotkey and OBS. Zero memory reading, zero DLL injection.

---

## Reporting Bugs

Open the **Support** tab inside the app, click **Run Check** → **Copy Debug Info** (sanitized — never includes tokens or private data), and open a [GitHub Issue](https://github.com/notchelovekwork-cmd/SPTS-Helper/issues/new?template=bug_report.yml).

---

## Описание на русском (SPTS Classic Автофарм и Макросы)

**SPTS Helper v2.0** — бесплатный open-source помощник и **автофарм для SPTS Classic (Super Power Training Simulator, Roblox)** под Windows 10/11 с открытым исходным кодом на C# (без инжекта, без чтения памяти, работает строго через стандартный ввод Windows и анализ экрана).

- **Умная автованна (Auto-Bath)** для прокачки **Body Toughness (BT)** и безопасного прохождения квеста **24h Stay Alive**: отдельный высокоприоритетный поток чтения HP, сторожевой таймер зависания, аварийный выход при потере полоски HP, работа в фоне и автоматическое действие во время отхила (**Гантель / Dumbbell слот 6 + выбор максимального доступного веса** или свой макрос).
- **Макрос SPTS (Macro Recorder):** запись клавиатуры и мыши только внутри Roblox, сохранение паузы в конце цикла, выбор повторов и скорости, переключение `Keyboard only` прямо на лету.
- **Фарм-модули и Анти-АФК Roblox:** безопасный **Анти-АФК** от кика за 20 минут (Error 278), **Автокликер** (Fist Strength / шар), **Движение** (`W+Space`, `A/D+Jump` для Movement Speed и Jump Force), **Авто-NPC** по полоскам HP, переключение графики `1–10` в 1 клик, смена любых горячих клавиш, темы Dark / Light и интерфейс **EN / RU**.
- **Проверка на вирусы:** весь код открыт в папке `src/` (9 файлов C#). Можно скачать готовый `SPTS_Helper.exe` из раздела [Releases](https://github.com/notchelovekwork-cmd/SPTS-Helper/releases/latest) и проверить хэш SHA-256, либо собрать `.exe` самому за 2 секунды командой `powershell -ExecutionPolicy Bypass -File .\build.ps1`.

## License

MIT License — see [LICENSE](LICENSE).
