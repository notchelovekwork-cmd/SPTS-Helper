# SPTS Helper v2.0

A lightweight, open-source Windows desktop helper for **Super Power Training Simulator (SPTS Classic)** — built in native C# + DirectX WPF with zero external runtimes.

> **100% OS-level input & screen vision only.** No memory reading, no DLL injection, no game file modification, and no anti-cheat tampering.

## Highlights

- **Fail-Safe Auto-Bath (Built for 24h Stay Alive Quests):**
  - Runs on a dedicated `Highest`-priority HP monitoring thread isolated from UI, logs, and background tools.
  - **Independent Freeze Watchdog** & **Blind-Exit Protection**: if the HP bar becomes unreadable or screen capture stalls while inside a bath, it automatically triggers an emergency exit instead of leaving you burning.
  - **Priority Exit Playback**: never silently aborts an exit if a Windows notification steals focus — reclaims Roblox focus and retries until safe.
  - **Safe Pause & Safe Close**: pausing or closing while inside a bath runs your Exit macro first.
  - Supports both **Custom Macros** (Slot 5 Dimension / V-Teleport) and built-in **Fly Presets** (`Q+W` / `E+W`), plus **Work in Background** mode.
- **Training Modules (`Farm`):**
  - **Anti-AFK**: prevents Roblox 20-minute idle kick (Error 278) using safe micro right-clicks inside Roblox without breaking invisibility (`T`), meditation, or bath loops.
  - **Auto-Clicker**: Left or Right click at custom intervals; automatically pauses while your mouse is over the helper window.
  - **Movement**: `W + Space` or in-place `A/D + Jump` training.
  - **Auto-NPC Targeter**: overhead health-bar lock with configurable `R` / `B` / `Click` attacks.
  - **Global Safety**: Auto-Stop on Death or Disconnected screen, Step Back at `<30%` HP, and Slot 1–3 rotation.
- **Roblox-Only Macro Recorder (`Macros`):**
  - Records keyboard + mouse input only while Roblox is active.
  - Preserves trailing wait time (`Keep end wait`) so timed loops and Slot-5 exit cooldowns stay exact.
  - Direct editable Repeat count (`1 / 10 / 50 / ∞` or any custom number), Speed multiplier, inline Rename, live progress indicator, and 1-click **Use for Bath**.
- **Custom Hotkeys & Tools (`Keys & Tools`):**
  - Rebind any shortcut live (supports `Ctrl` / `Alt` / `Shift` combos) with duplicate detection and protection for Roblox keys (`T`, `O`, `I`, `WASD`).
  - 1-click **Roblox Graphics / View Distance (1–10)** switcher (requires `Graphics Mode → Manual` in Roblox settings).
  - Live **Obsidian Dark / Alabaster Light** themes and **English / Russian (`EN / RU`)** localization.
  - Optional local **Telegram Phone Alerts & Remote Control** using your own `@BotFather` token (stored locally on your PC only).
- **Clean, Instant UI (`Support`):**
  - Click anywhere on the top bar to collapse into a minimal **Compact Bar**; click the bar body to expand back.
  - Hover any `?` badge for plain-English help synced with your current hotkeys.
  - Built-in **Quick Health Check** and 1-click **Copy Debug Info** (sanitized — never copies tokens or private data) for GitHub bug reports.

## Quick Start

1. Download the latest `SPTS_Helper.exe` from **Releases** (or build from source below).
2. Place `SPTS_Helper.exe` in its own folder (portable — saves `config.json` and `macros\` right next to the `.exe`).
3. Launch Roblox (SPTS Classic) and open `SPTS_Helper.exe`.
4. *(Recommended)* In Roblox settings (`Esc → Settings`), set **Graphics Mode → Manual** once so the 1–10 View Distance bar works.

## Building from Source (Windows 10 / 11)

No Visual Studio or NuGet needed — compiles directly with the built-in Windows `.NET Framework 4.8` compiler:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Run the automated fail-safe self-tests:

```powershell
.\SPTS_Helper.exe --self-test
```

## Security & How to Verify There Are No Viruses

You **never** have to blindly trust a prebuilt `.exe`. This project is 100% open-source, readable C# (~9 small `.cs` files in `src/`), with **zero hidden binaries, zero obfuscation, and zero external DLLs**.

Here is how you can verify it yourself in under 1 minute:

1. **Don't trust the `.exe`? Build it yourself in 2 seconds!**
   Download the source code ZIP from GitHub, open the folder in PowerShell, and run:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\build.ps1
   ```
   It compiles directly from the readable `.cs` files in `src/` using the official Microsoft compiler already built into Windows (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`).
2. **Audit the source code yourself (or paste it into ChatGPT / Gemini / Claude):**
   Every line of code is in `src/`. You can check that it makes **zero outbound internet connections**, never touches Roblox memory/files, never reads browser cookies/Discord/Roblox tokens, and never modifies Windows startup/registry.
   - *(Note: The optional local HTTP bridge binds strictly to `127.0.0.1` — your own PC only — and rejects browser `Origin` headers. Optional Telegram alerts only run if you manually enable them and enter your own `@BotFather` token.)*
3. **Check the `.exe` on VirusTotal & verify its SHA-256 hash:**
   Upload `SPTS_Helper.exe` to [virustotal.com](https://www.virustotal.com/) and check the file hash in PowerShell:
   ```powershell
   Get-FileHash -Algorithm SHA256 .\SPTS_Helper.exe
   ```
   - **Why Windows SmartScreen may show "Unknown publisher":** Open-source indie tools don't have a paid \$300/year code-signing certificate. That warning only means the `.exe` is unsigned — if you want 100% peace of mind, use **Step 1** and compile it straight from `src/` yourself.
4. **Why it's safe for Roblox (Not an exploit/cheat):**
   SPTS Helper uses **only standard Windows OS input (`SendInput`) and screen pixel capture** — the same APIs used by AutoHotkey and OBS. Zero memory reading, zero DLL injection, zero Byfron/Hyperion tampering.

## Customizing Links

Edit `links.json` next to `SPTS_Helper.exe` to point the Support tab buttons to your own GitHub repository, Issues template, YouTube tutorial, or Community link.

## Reporting Bugs

Open the **Support** tab inside the app, click **Run Check** → **Copy Debug Info**, and paste it into a new [GitHub Issue](https://github.com/notchelovekwork-cmd/SPTS-Helper/issues/new?template=bug_report.yml).

## License

MIT License — see [LICENSE](LICENSE).
