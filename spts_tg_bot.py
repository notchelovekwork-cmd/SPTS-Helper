# -*- coding: utf-8 -*-
"""
SPTS Telegram Remote Controller (@sptscbot)
Connects Telegram Bot API <-> local SPTS Agent Bridge (http://127.0.0.1:8768).
Sends a fresh Roblox screenshot (with optional 0..100 coordinate grid & cursor crosshair)
after EVERY action or button press.
"""
import io
import json
import os
import re
import sys
import threading
import time
import traceback
import urllib.error
import urllib.parse
import urllib.request
import uuid

try:
    from PIL import Image, ImageDraw, ImageFont
    HAS_PIL = True
except Exception:
    HAS_PIL = False

APP_DIR = os.path.dirname(os.path.abspath(__file__))
TOKEN_FILE = os.path.join(APP_DIR, ".tg_bot_token")
BRIDGE_TOKEN_FILE = os.path.join(APP_DIR, ".bridge_token")
ALLOWED_CHAT_FILE = os.path.join(APP_DIR, ".tg_allowed_chat")
LOG_FILE = os.path.join(APP_DIR, "tg_bot.log")
PORT_FILE = os.path.join(APP_DIR, ".bridge_port")
def _read_bridge_port():
    try:
        with open(PORT_FILE, "r", encoding="utf-8") as f: return int(f.read().strip())
    except Exception: return 8768
BRIDGE_URL = f"http://127.0.0.1:{_read_bridge_port()}"

# Russian keyboard layout -> English Roblox key mapping (so accidental RU typing still works!)
RU_TO_EN = {
    "й": "q", "ц": "w", "у": "e", "к": "r", "е": "t", "ш": "i", "щ": "o",
    "ф": "a", "ы": "s", "в": "d", "а": "f", "п": "g",
    "я": "z", "ч": "x", "с": "c", "м": "v", "и": "b", "ь": "m",
}

VALID_KEYS = {
    "1", "2", "3", "4", "5", "6", "7", "8", "9", "0",
    "Q", "W", "E", "R", "T", "I", "O",
    "A", "S", "D", "F", "G",
    "Z", "X", "C", "V", "B", "M", "SPACE",
}

# Build proxy-free opener for localhost bridge so system proxies never break 127.0.0.1
LOCAL_OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))

STATE = {
    "grid": True,
    "cursor_rx": 0.50,
    "cursor_ry": 0.50,
    "allowed_chat_id": None,
}

WATCH_LOCK = threading.Lock()
WATCH = {
    "enabled": True,
    "started_at": 0.0,
    "baseline_ready": False,
    "had_slot": False,
    "last_slot": 0,
    "was_afk": False,
    "was_bath": False,
    "was_clicker": False,
    "was_move": False,
    "was_macro": False,
    "progress_seen": False,
    "last_progress_ts": 0.0,
    "prev_quest_crops": None,
    "slot_miss_cnt": 0,
    "disc_cnt": 0,
    "no_rbx_cnt": 0,
    "bridge_err_cnt": 0,
    "mode_drop_cnt": 0,
    "low_hp_cnt": 0,
    "healthy_streak": 0,
    "active_alert_key": "",
    "last_alert_ts": 0.0,
    "last_check_ts": 0.0,
    "last_summary": "Инициализация...",
}


def log(msg: str) -> None:
    ts = time.strftime("%H:%M:%S")
    line = f"[{ts}] {msg}"
    try:
        print(line, flush=True)
    except Exception:
        pass
    try:
        with open(LOG_FILE, "a", encoding="utf-8") as f:
            f.write(line + "\n")
    except Exception:
        pass


def read_text(path: str) -> str:
    if not os.path.exists(path):
        return ""
    with open(path, "r", encoding="utf-8-sig") as f:
        return f.read().strip()


def load_allowed_chat() -> int | None:
    s = read_text(ALLOWED_CHAT_FILE)
    if s.lstrip("-").isdigit():
        return int(s)
    return None


def save_allowed_chat(chat_id: int) -> None:
    STATE["allowed_chat_id"] = chat_id
    with open(ALLOWED_CHAT_FILE, "w", encoding="utf-8") as f:
        f.write(str(chat_id))


# -------------------- SPTS Local Bridge Client --------------------
def bridge_token() -> str:
    return read_text(BRIDGE_TOKEN_FILE)


def bridge_get(ep: str, timeout: float = 8.0) -> bytes:
    req = urllib.request.Request(
        BRIDGE_URL + ep,
        headers={"X-SPTS-Token": bridge_token()},
        method="GET",
    )
    with LOCAL_OPENER.open(req, timeout=timeout) as r:
        return r.read()


def bridge_get_json(ep: str, timeout: float = 8.0) -> dict:
    raw = bridge_get(ep, timeout=timeout)
    return json.loads(raw.decode("utf-8"))


def bridge_post(ep: str, payload: dict, timeout: float = 12.0) -> dict:
    data = json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(
        BRIDGE_URL + ep,
        data=data,
        headers={
            "X-SPTS-Token": bridge_token(),
            "Content-Type": "application/json; charset=utf-8",
        },
        method="POST",
    )
    try:
        with LOCAL_OPENER.open(req, timeout=timeout) as r:
            raw = r.read().decode("utf-8")
            return json.loads(raw) if raw else {"ok": True}
    except urllib.error.HTTPError as e:
        body = e.read().decode("utf-8", errors="replace")
        return {"ok": False, "http": e.code, "error": body}


def ensure_roblox_focus() -> bool:
    try:
        st = bridge_get_json("/status", timeout=5.0)
        rb = st.get("roblox", {})
        if not rb.get("found"):
            return False
        if not rb.get("isForeground"):
            bridge_post("/action", {"type": "focus_roblox"}, timeout=5.0)
            time.sleep(0.14)
        return True
    except Exception:
        return False


def bridge_action(payload: dict, timeout: float = 12.0) -> dict:
    ensure_roblox_focus()
    res = bridge_post("/action", payload, timeout=timeout)
    if not res.get("ok") and "roblox_not_foreground" in str(res.get("error", "")):
        bridge_post("/action", {"type": "focus_roblox"}, timeout=5.0)
        time.sleep(0.18)
        res = bridge_post("/action", payload, timeout=timeout)
    return res


# -------------------- Screenshot + Coordinate Grid Overlay --------------------
def capture_roblox_png(with_grid: bool = True) -> bytes | None:
    try:
        png = bridge_get("/screenshot?crop=full&annotate=0", timeout=10.0)
    except Exception as e:
        log(f"Screenshot error: {e}")
        return None
    if not with_grid or not HAS_PIL:
        return png
    try:
        im = Image.open(io.BytesIO(png)).convert("RGBA")
        w, h = im.size
        overlay = Image.new("RGBA", (w, h), (0, 0, 0, 0))
        draw = ImageDraw.Draw(overlay)

        # Crisp 0..100 coordinate grid (every 10%)
        for pct in range(10, 100, 10):
            x = int(w * pct / 100.0)
            y = int(h * pct / 100.0)
            col = (255, 255, 255, 110) if pct == 50 else (255, 255, 255, 58)
            width = 2 if pct == 50 else 1
            draw.line([(x, 0), (x, h)], fill=col, width=width)
            draw.line([(0, y), (w, y)], fill=col, width=width)
            # Label background pills on top & left edges
            draw.rectangle([x - 11, 2, x + 13, 18], fill=(0, 0, 0, 165))
            draw.text((x - 8, 4), str(pct), fill=(255, 240, 120, 245))
            draw.rectangle([2, y - 8, 24, y + 8], fill=(0, 0, 0, 165))
            draw.text((5, y - 6), str(pct), fill=(255, 240, 120, 245))

        # Bright red crosshair showing current tracked cursor position
        cx = int(w * STATE["cursor_rx"])
        cy = int(h * STATE["cursor_ry"])
        r = 12
        draw.ellipse([cx - r, cy - r, cx + r, cy + r], outline=(255, 60, 60, 250), width=3)
        draw.line([(cx - 20, cy), (cx + 20, cy)], fill=(255, 60, 60, 250), width=2)
        draw.line([(cx, cy - 20), (cx, cy + 20)], fill=(255, 60, 60, 250), width=2)
        tag = f"M({int(round(STATE['cursor_rx']*100))},{int(round(STATE['cursor_ry']*100))})"
        tx = min(w - 75, cx + 16)
        ty = max(20, cy - 16)
        draw.rectangle([tx - 3, ty - 2, tx + 68, ty + 14], fill=(0, 0, 0, 190))
        draw.text((tx, ty), tag, fill=(255, 110, 110, 255))

        out = Image.alpha_composite(im, overlay).convert("RGB")
        buf = io.BytesIO()
        out.save(buf, format="JPEG", quality=84, optimize=True)
        return buf.getvalue()
    except Exception as e:
        log(f"Grid draw error: {e}")
        return png


# -------------------- Telegram Bot API Helpers --------------------
def tg_api(token: str, method: str, data: dict | None = None, timeout: float = 35.0) -> dict:
    url = f"https://api.telegram.org/bot{token}/{method}"
    if data is not None:
        raw = json.dumps(data).encode("utf-8")
        req = urllib.request.Request(url, data=raw, headers={"Content-Type": "application/json"}, method="POST")
    else:
        req = urllib.request.Request(url, method="GET")
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read().decode("utf-8"))


def tg_send_text(token: str, chat_id: int, text: str, reply_markup: dict | None = None) -> bool:
    payload = {"chat_id": chat_id, "text": text, "parse_mode": "HTML"}
    if reply_markup:
        payload["reply_markup"] = reply_markup
    for attempt in range(3):
        try:
            tg_api(token, "sendMessage", payload, timeout=18.0)
            return True
        except Exception as e:
            log(f"sendMessage err (try {attempt+1}/3): {e}")
            if attempt < 2:
                time.sleep(2.0 * (attempt + 1))
    return False


def tg_send_photo(token: str, chat_id: int, img_bytes: bytes, caption: str, reply_markup: dict | None = None) -> bool:
    boundary = "----SptsTgBoundary" + uuid.uuid4().hex
    parts = []

    def add_field(name: str, value: str):
        parts.append(f"--{boundary}\r\n".encode("utf-8"))
        parts.append(f'Content-Disposition: form-data; name="{name}"\r\n\r\n'.encode("utf-8"))
        parts.append(value.encode("utf-8") + b"\r\n")

    add_field("chat_id", str(chat_id))
    if caption:
        add_field("caption", caption[:1000])
        add_field("parse_mode", "HTML")
    if reply_markup:
        add_field("reply_markup", json.dumps(reply_markup))

    is_jpg = img_bytes[:2] == b"\xff\xd8"
    fname = "roblox.jpg" if is_jpg else "roblox.png"
    ctype = "image/jpeg" if is_jpg else "image/png"
    parts.append(f"--{boundary}\r\n".encode("utf-8"))
    parts.append(f'Content-Disposition: form-data; name="photo"; filename="{fname}"\r\n'.encode("utf-8"))
    parts.append(f"Content-Type: {ctype}\r\n\r\n".encode("utf-8"))
    parts.append(img_bytes + b"\r\n")
    parts.append(f"--{boundary}--\r\n".encode("utf-8"))
    body = b"".join(parts)

    url = f"https://api.telegram.org/bot{token}/sendPhoto"
    for attempt in range(3):
        try:
            req = urllib.request.Request(
                url,
                data=body,
                headers={"Content-Type": f"multipart/form-data; boundary={boundary}"},
                method="POST",
            )
            with urllib.request.urlopen(req, timeout=28.0) as r:
                r.read()
            return True
        except Exception as e:
            log(f"sendPhoto err (try {attempt+1}/3): {e}")
            if attempt < 2:
                time.sleep(2.0 * (attempt + 1))
    # Fallback to text-only alert if photo upload failed all 3 times
    if caption:
        return tg_send_text(token, chat_id, caption + "\n<i>(фото не отправилось из-за сети)</i>", reply_markup)
    return False


def tg_answer_cb(token: str, cb_id: str, text: str = "") -> None:
    try:
        tg_api(token, "answerCallbackQuery", {"callback_query_id": cb_id, "text": text[:180]}, timeout=10.0)
    except Exception:
        pass


def control_keyboard() -> dict:
    return {
        "inline_keyboard": [
            [
                {"text": "📷 Скрин", "callback_data": "shot"},
                {"text": "⬅ Кам", "callback_data": "cl 180"},
                {"text": "➡ Кам", "callback_data": "cr 180"},
                {"text": "⬆ Кам", "callback_data": "cu 120"},
                {"text": "⬇ Кам", "callback_data": "cd 120"},
            ],
            [
                {"text": "🕊 2×Space", "callback_data": "fly"},
                {"text": "⬆ E*1с", "callback_data": "e*1000"},
                {"text": "⬇ Q*1с", "callback_data": "q*1000"},
                {"text": "🎯 V", "callback_data": "v"},
                {"text": "3️⃣ PP", "callback_data": "3"},
            ],
            [
                {"text": "🛁 Ванна ON", "callback_data": "bath on"},
                {"text": "⏸ Ванна OFF", "callback_data": "bath off"},
                {"text": "🛑 СТОП", "callback_data": "stop"},
                {"text": "🔕 Охрана", "callback_data": "watch off"},
            ],
        ]
    }


# -------------------- Command Parser & Executor --------------------
def norm_key(k: str) -> str | None:
    k = k.strip().lower()
    if k in ("sp", "space", "пробел"):
        return "SPACE"
    if len(k) == 1 and k in RU_TO_EN:
        k = RU_TO_EN[k]
    ku = k.upper()
    return ku if ku in VALID_KEYS else None


def hold_keys_long(keys: list[str], total_ms: int) -> None:
    total_ms = max(20, min(20000, total_ms))
    rem = total_ms
    while rem > 0:
        chunk = min(4800, rem)
        bridge_action({"type": "hold", "keys": keys, "ms": chunk}, timeout=12.0)
        rem -= chunk


def move_mouse_smart(x_tok: str, y_tok: str) -> str:
    rx = STATE["cursor_rx"]
    ry = STATE["cursor_ry"]
    if x_tok.startswith(("+", "-")):
        rx = max(0.01, min(0.99, rx + float(x_tok) / 100.0))
    else:
        xv = float(x_tok)
        rx = max(0.01, min(0.99, xv / 1366.0 if xv > 100 else xv / 100.0))
    if y_tok.startswith(("+", "-")):
        ry = max(0.01, min(0.99, ry + float(y_tok) / 100.0))
    else:
        yv = float(y_tok)
        ry = max(0.01, min(0.99, yv / 705.0 if yv > 100 else yv / 100.0))

    STATE["cursor_rx"] = rx
    STATE["cursor_ry"] = ry
    bridge_action({"type": "move", "rx": round(rx, 4), "ry": round(ry, 4)})
    return f"Мышь -> ({int(round(rx*100))}, {int(round(ry*100))})"


def exec_single_cmd(raw_cmd: str) -> tuple[str, bool]:
    """Returns (summary_note, should_send_photo)."""
    cmd = raw_cmd.strip()
    if not cmd:
        return "", False
    low = cmd.lower()

    if low in ("/start", "/help", "help", "помощь", "?"):
        return ("__HELP__", False)

    if low in ("s", "shot", "скрин", "фото"):
        return ("📷 Свежий скрин", True)

    if low in ("grid", "сетка", "#"):
        STATE["grid"] = not STATE["grid"]
        return (f"# Сетка: {'ВКЛ' if STATE['grid'] else 'ВЫКЛ'}", True)

    if low in ("status", "статус", "hp", "хп"):
        st = bridge_get_json("/status")
        b = st.get("bath", {})
        a = st.get("afk", {})
        hp = st.get("hp", {})
        note = (
            f"HP: {hp.get('pct', '?')}% | Ванна: {b.get('state')} (ok:{b.get('okCycles')}, min:{b.get('minHp')})\n"
            f"AFK: {'ON' if a.get('enabled') else 'OFF'} ({a.get('mode')}, imp:{a.get('pulseCount')}) | "
            f"Мышь: ({int(round(STATE['cursor_rx']*100))},{int(round(STATE['cursor_ry']*100))})"
        )
        return (note, True)

    if low in ("stop", "стоп", "f8"):
        bridge_post("/action", {"type": "stop"})
        watchdog_sync_after_user_cmd()
        return ("🛑 Экстренный стоп всего", True)

    if low in ("watch", "охрана", "монитор", "watchdog"):
        return (watchdog_status_text(), False)
    if low in ("watch on", "охрана on", "охрана вкл", "монитор on"):
        watchdog_reset(enable=True)
        return ("🛡 Ночной мониторинг ВКЛ (эталон обновлён под текущий фарм)", True)
    if low in ("watch off", "охрана off", "охрана выкл", "монитор off"):
        watchdog_reset(enable=False)
        return ("🔕 Ночной мониторинг ВЫКЛ", False)

    if low in ("focus", "фокус"):
        bridge_post("/action", {"type": "focus_roblox"})
        return ("🎯 Фокус -> Roblox", True)

    if low in ("reset", "ресет", "k", "респавн"):
        bridge_post("/return", {"action": "reset_now"})
        time.sleep(1.5)
        return ("💀 Ресет (Esc+R+Enter)", True)

    # Bath / AFK / Clicker shortcuts
    if low in ("bath on", "ванна on", "ванна старт", "f3"):
        bridge_post("/bath", {"action": "start"})
        watchdog_sync_after_user_cmd()
        return ("🛁 Ванна ЗАПУЩЕНА", True)
    if low in ("bath off", "ванна off", "ванна стоп", "ванна пауза"):
        bridge_post("/bath", {"action": "pause"})
        watchdog_sync_after_user_cmd()
        return ("⏸ Ванна на ПАУЗЕ", True)
    if low in ("park", "парк", "сейф"):
        bridge_post("/bath", {"action": "park"})
        return ("🅿 Сейф-парк выполнен", True)
    m_bath_ms = re.match(r"^(?:bath|ванна)\s+(\d{2,4})\s+(\d{2,4})$", low)
    if m_bath_ms:
        in_ms, out_ms = int(m_bath_ms.group(1)), int(m_bath_ms.group(2))
        bridge_post("/bath", {"enterHoldMs": in_ms, "exitHoldMs": out_ms})
        return (f"🛁 Ванна тайминги: Вход {in_ms}мс / Выход {out_ms}мс", True)

    if low in ("afk on", "афк on"):
        bridge_post("/afk", {"enabled": True, "mode": "rmb", "intervalSec": 180})
        watchdog_sync_after_user_cmd()
        return ("🛡 Анти-AFK ВКЛ (ПКМ ±2px / 180с)", True)
    if low in ("afk off", "афк off"):
        bridge_post("/afk", {"enabled": False})
        watchdog_sync_after_user_cmd()
        return ("🛡 Анти-AFK ВЫКЛ", True)
    if low in ("clicker on", "кликер on", "f9"):
        bridge_post("/mode", {"clicker": True})
        watchdog_sync_after_user_cmd()
        return ("🖱 Автокликер ВКЛ", True)
    if low in ("clicker off", "кликер off"):
        bridge_post("/mode", {"clicker": False})
        watchdog_sync_after_user_cmd()
        return ("🖱 Автокликер ВЫКЛ", True)

    # Double-jump flight toggle
    if low in ("fly", "2space", "2sp", "полет", "полёт", "взлет", "взлёт"):
        bridge_action({"type": "tap", "keys": ["SPACE", "SPACE"], "holdMs": 110, "gapMs": 85})
        return ("🕊 2×Space (полёт)", True)

    # Wait / pause inside command chains: wait 1000
    m_wait = re.match(r"^(?:wait|sleep|пауза)\s+(\d+)$", low)
    if m_wait:
        ms = min(10000, int(m_wait.group(1)))
        time.sleep(ms / 1000.0)
        return (f"⏳ Пауза {ms}мс", True)

    # Wheel zoom: zoom 3 / zoom -3 / z+ / z-
    if low in ("z+", "zoom+", "зум+"):
        for _ in range(3):
            bridge_action({"type": "wheel", "delta": 120})
            time.sleep(0.05)
        return ("🔍 Зум +3", True)
    if low in ("z-", "zoom-", "зум-"):
        for _ in range(3):
            bridge_action({"type": "wheel", "delta": -120})
            time.sleep(0.05)
        return ("🔎 Зум -3", True)
    m_zoom = re.match(r"^(?:zoom|z|зум)\s*([+-]?\d+)$", low)
    if m_zoom:
        n = max(-15, min(15, int(m_zoom.group(1))))
        step = 120 if n > 0 else -120
        for _ in range(abs(n)):
            bridge_action({"type": "wheel", "delta": step})
            time.sleep(0.04)
        return (f"🔍 Зум {n:+d}", True)

    # Camera rotation shortcuts: cl / cr / cu / cd [px], cam dx dy, turn dx, rot dx dy
    m_dir = re.match(r"^(cl|cr|cu|cd|влево|вправо|вверх|вниз)(?:\s+(\d+))?$", low)
    if m_dir:
        d = m_dir.group(1)
        px = int(m_dir.group(2)) if m_dir.group(2) else 160
        px = max(10, min(1500, px))
        dx = -px if d in ("cl", "влево") else (px if d in ("cr", "вправо") else 0)
        dy = -px if d in ("cu", "вверх") else (px if d in ("cd", "вниз") else 0)
        steps = max(6, min(30, abs(px) // 16))
        bridge_action({"type": "drag_cam", "dx": dx, "dy": dy, "steps": steps, "stepMs": 10})
        return (f"🎥 Камера ({dx:+d}, {dy:+d})", True)

    m_cam = re.match(r"^(?:cam|rot|turn|поворот|кам)\s+([+-]?\d+)(?:\s+([+-]?\d+))?$", low)
    if m_cam:
        dx = max(-1800, min(1800, int(m_cam.group(1))))
        dy = max(-900, min(900, int(m_cam.group(2)))) if m_cam.group(2) else 0
        steps = max(6, min(35, max(abs(dx), abs(dy)) // 18))
        bridge_action({"type": "drag_cam", "dx": dx, "dy": dy, "steps": steps, "stepMs": 10})
        return (f"🎥 Камера ({dx:+d}, {dy:+d})", True)

    # Mouse move: m 50 50 | m +10 -5 | mouse 680 350
    m_mv = re.match(r"^(?:m|mouse|мышь)\s+([+-]?\d+(?:\.\d+)?)\s+([+-]?\d+(?:\.\d+)?)$", low)
    if m_mv:
        note = move_mouse_smart(m_mv.group(1), m_mv.group(2))
        return ("🖱 " + note, True)

    # Mouse click: c | click | c 50 50 | rc | rc 50 50
    m_clk = re.match(r"^(c|click|лкм|rc|rclick|пкм)(?:\s+([+-]?\d+(?:\.\d+)?)\s+([+-]?\d+(?:\.\d+)?))?$", low)
    if m_clk:
        btn = "right" if m_clk.group(1) in ("rc", "rclick", "пкм") else "left"
        note = ""
        if m_clk.group(2) and m_clk.group(3):
            note = move_mouse_smart(m_clk.group(2), m_clk.group(3)) + " + "
        bridge_action({"type": "click", "rx": round(STATE["cursor_rx"], 4), "ry": round(STATE["cursor_ry"], 4), "button": btn, "holdMs": 60})
        return (f"🖱 {note}{'ПКМ' if btn == 'right' else 'ЛКМ'}", True)

    # Teleport V at coordinates: v 65 35
    m_vxy = re.match(r"^(?:v|м|тп)\s+([+-]?\d+(?:\.\d+)?)\s+([+-]?\d+(?:\.\d+)?)$", low)
    if m_vxy:
        note = move_mouse_smart(m_vxy.group(1), m_vxy.group(2))
        time.sleep(0.10)
        bridge_action({"type": "tap", "keys": ["V"], "holdMs": 70, "gapMs": 30})
        return (f"⚡ {note} -> V", True)

    # Key hold: e*2000 | e+s*9000 | q+w*420 | w 500
    m_hold = re.match(r"^([a-zа-яё0-9+]+)\s*\*\s*(\d+)$", low)
    if not m_hold:
        m_hold = re.match(r"^([a-zа-яё0-9+]+)\s+(\d{2,5})$", low)
    if m_hold:
        raw_ks = [x for x in m_hold.group(1).split("+") if x]
        ms = int(m_hold.group(2))
        ks = []
        for rk in raw_ks:
            nk = norm_key(rk)
            if not nk:
                return (f"❌ Неизвестная клавиша: {rk}", False)
            ks.append(nk)
        hold_keys_long(ks, ms)
        return (f"⌨ {'+'.join(ks)} × {ms}мс", True)

    # Single key tap or combo tap: v, t, 3, 1, space, e+w
    raw_ks = [x for x in low.split("+") if x]
    if 1 <= len(raw_ks) <= 3:
        ks = [norm_key(x) for x in raw_ks]
        if all(ks):
            if len(ks) == 1:
                bridge_action({"type": "tap", "keys": ks, "holdMs": 65, "gapMs": 30})
            else:
                hold_keys_long(ks, 120)
            return (f"⌨ Нажато {'+'.join(ks)}", True)

    return (f"❓ Не понял команду: <code>{cmd}</code> (напиши /help)", False)


HELP_TEXT = (
    "<b>🎮 SPTS Remote Bot — команды:</b>\n\n"
    "<b>Клавиши (удержание в мс):</b>\n"
    "• <code>e*2000</code> — держать E 2 сек\n"
    "• <code>e+s*9000</code> / <code>q+w*420</code> — комбо клавиш\n"
    "• <code>w*500</code>, <code>a*300</code>, <code>d*300</code>, <code>s*400</code>\n"
    "• <code>fly</code> (или <code>2space</code>) — дабл-прыжок (полёт)\n"
    "• <code>1</code>..<code>5</code>, <code>v</code>, <code>t</code>, <code>space</code> — короткое нажатие\n"
    "• <code>reset</code> — ресет (Esc+R+Enter)\n\n"
    "<b>Поворот камеры (ПКМ) и зум:</b>\n"
    "• <code>cl 200</code> / <code>cr 200</code> — камера влево / вправо\n"
    "• <code>cu 120</code> / <code>cd 120</code> — камера вверх / вниз\n"
    "• <code>cam 200 -80</code> — произвольный поворот (dx dy)\n"
    "• <code>zoom 3</code> / <code>zoom -3</code> — колесо мыши\n\n"
    "<b>Мышь и телепорт V по сетке (0..100):</b>\n"
    "• <code>m 60 40</code> — навести курсор в (X=60, Y=40)\n"
    "• <code>m +5 -10</code> — сдвинуть курсор относительно\n"
    "• <code>c 60 40</code> / <code>rc 60 40</code> — ЛКМ / ПКМ в точку\n"
    "• <code>v 60 40</code> — навести курсор и сразу телепорт V!\n"
    "• <code>grid</code> — вкл/выкл координатную сетку\n\n"
    "<b>Хелпер и цепочки:</b>\n"
    "• Цепочки через <code>;</code>: <code>fly; e+s*3000; cr 180</code>\n"
    "• <code>s</code> — скрин | <code>status</code> — статус\n"
    "• <code>bath on</code> / <code>bath off</code> / <code>park</code>\n"
    "• <code>afk on</code> / <code>clicker on</code> / <code>stop</code>\n"
    "• <code>watch</code> / <code>watch on</code> / <code>watch off</code> — ночной мониторинг"
)


# -------------------- Night Farm Watchdog (Zero False-Positives, Zero Misses) --------------------
def detect_active_hotbar_slot(im: "Image.Image") -> tuple[int, int]:
    """Returns (slot_1_to_6_or_0, max_border_blue_px).
    Measures ONLY the 6px perimeter ring of each hotbar slot so blue icons inside Slot 3/5 give 0."""
    w, h = im.size
    pix = im.load()
    y0, y1 = int(h * 0.905), int(h * 0.992)
    best_slot = 0
    best_px = 0
    for s in range(6):
        sx0 = int(w * (0.358 + s * 0.0475))
        sx1 = int(w * (0.358 + (s + 1) * 0.0475))
        cnt = 0
        for y in range(y0, y1):
            is_tb = (y < y0 + 6) or (y > y1 - 7)
            for x in range(sx0, sx1):
                if not is_tb and (x >= sx0 + 7 and x <= sx1 - 7):
                    continue
                r, g, b = pix[x, y]
                if b > 175 and (b - r) > 75 and g > 85:
                    cnt += 1
        if cnt > best_px:
            best_px = cnt
            best_slot = s + 1
    return (best_slot if best_px >= 320 else 0, best_px)


def detect_disconnected_popup(im: "Image.Image") -> bool:
    """Detects Roblox center modal Disconnected / Kicked dialog (dark charcoal card + white button)."""
    w, h = im.size
    pix = im.load()
    # Center card interior
    grey_px = 0
    tot_px = 0
    for y in range(int(h * 0.37), int(h * 0.59), 3):
        for x in range(int(w * 0.39), int(w * 0.61), 3):
            tot_px += 1
            r, g, b = pix[x, y]
            if 44 <= r <= 72 and 44 <= g <= 72 and 46 <= b <= 76 and (max(r, g, b) - min(r, g, b)) <= 12:
                grey_px += 1
    if tot_px == 0 or (grey_px / tot_px) < 0.48:
        return False
    # White Reconnect / Leave button inside lower part of dialog
    white_px = 0
    btn_tot = 0
    for y in range(int(h * 0.52), int(h * 0.62), 2):
        for x in range(int(w * 0.40), int(w * 0.60), 2):
            btn_tot += 1
            r, g, b = pix[x, y]
            if r >= 210 and g >= 210 and b >= 210 and (max(r, g, b) - min(r, g, b)) <= 14:
                white_px += 1
    return btn_tot > 0 and (white_px / btn_tot) >= 0.08


def extract_progress_crops(im: "Image.Image") -> tuple[bool, list[bytes]]:
    """Checks if Main Quest is visible and extracts compact RGB crops of FS/BT/PP quest counters + Next Aura."""
    w, h = im.size
    pix = im.load()
    mq_yellow = 0
    for y in range(int(h * 0.535), int(h * 0.568), 2):
        for x in range(int(w * 0.865), int(w * 0.985), 2):
            r, g, b = pix[x, y]
            if r > 200 and g > 160 and b < 90:
                mq_yellow += 1
    mq_visible = mq_yellow >= 120

    boxes = [
        (0.028, 0.660, 0.115, 0.695),  # Next Aura counter (always visible on left!)
    ]
    if mq_visible:
        boxes.extend([
            (0.868, 0.580, 0.975, 0.625),  # Main Quest FS
            (0.868, 0.665, 0.975, 0.710),  # Main Quest BT
            (0.868, 0.750, 0.975, 0.795),  # Main Quest PP
        ])
    crops = []
    for x0, y0, x1, y1 in boxes:
        c = im.crop((int(w * x0), int(h * y0), int(w * x1), int(h * y1)))
        crops.append(c.tobytes())
    return mq_visible, crops


def count_crops_diff_pixels(prev_crops: list[bytes] | None, cur_crops: list[bytes]) -> int:
    if not prev_crops or len(prev_crops) != len(cur_crops):
        return 0
    changed = 0
    for a, b in zip(prev_crops, cur_crops):
        if len(a) != len(b):
            continue
        # Step by 3 bytes (RGB pixel)
        for i in range(0, len(a), 3):
            if abs(a[i] - b[i]) + abs(a[i + 1] - b[i + 1]) + abs(a[i + 2] - b[i + 2]) > 55:
                changed += 1
    return changed


def watchdog_reset(enable: bool | None = None) -> None:
    with WATCH_LOCK:
        if enable is not None:
            WATCH["enabled"] = enable
        WATCH["baseline_ready"] = False
        WATCH["had_slot"] = False
        WATCH["last_slot"] = 0
        WATCH["progress_seen"] = False
        WATCH["last_progress_ts"] = time.time()
        WATCH["prev_quest_crops"] = None
        WATCH["slot_miss_cnt"] = 0
        WATCH["disc_cnt"] = 0
        WATCH["no_rbx_cnt"] = 0
        WATCH["bridge_err_cnt"] = 0
        WATCH["mode_drop_cnt"] = 0
        WATCH["low_hp_cnt"] = 0
        WATCH["healthy_streak"] = 0
        WATCH["active_alert_key"] = ""
        WATCH["last_alert_ts"] = 0.0
        WATCH["started_at"] = time.time()


def watchdog_sync_after_user_cmd() -> None:
    """When owner deliberately toggles modes via Telegram, re-sync baseline so we don't false-alert."""
    with WATCH_LOCK:
        WATCH["baseline_ready"] = False
        WATCH["mode_drop_cnt"] = 0
        WATCH["active_alert_key"] = ""


def watchdog_status_text() -> str:
    with WATCH_LOCK:
        en = WATCH["enabled"]
        slot = WATCH["last_slot"]
        had_slot = WATCH["had_slot"]
        p_seen = WATCH["progress_seen"]
        idle_s = int(max(0, time.time() - WATCH["last_progress_ts"])) if WATCH["last_progress_ts"] > 0 else 0
        alert = WATCH["active_alert_key"]
        summ = WATCH["last_summary"]
    lines = [
        f"🛡 <b>Ночной мониторинг:</b> {'ВКЛ' if en else 'ВЫКЛ'}",
        f"• Слот: {'#' + str(slot) if slot else 'нет'} (отслеживается: {'да' if had_slot else 'нет'})",
        f"• Рост статов: {'активен (тик ' + str(idle_s) + 'с назад)' if p_seen else 'ожидаю первый тик'}",
        f"• Состояние: {summ}",
    ]
    if alert:
        lines.append(f"• ⚠️ Активная тревога: <code>{alert}</code>")
    lines.append("Команды: <code>watch on</code> / <code>watch off</code> / <code>watch</code>")
    return "\n".join(lines)


def send_watchdog_alert(token: str, key: str, title: str, details: str, img_bytes: bytes | None = None) -> None:
    chat_id = STATE.get("allowed_chat_id")
    if not chat_id:
        return
    now = time.time()
    with WATCH_LOCK:
        same_key = (WATCH["active_alert_key"] == key)
        since_last = now - WATCH["last_alert_ts"]
        if same_key and since_last < 900.0:  # Remind every 15 min if unresolved
            return
        WATCH["active_alert_key"] = key
        WATCH["last_alert_ts"] = now

    ts = time.strftime("%H:%M:%S")
    prefix = "🔁 <b>Напоминание:</b> " if same_key else "🚨 "
    msg = f"{prefix}<b>{title}</b> ({ts})\n{details}"
    log(f"WATCHDOG ALERT [{key}]: {title} | {details}")
    if img_bytes:
        ok = tg_send_photo(token, chat_id, img_bytes, msg, control_keyboard())
    else:
        ok = tg_send_text(token, chat_id, msg, control_keyboard())
    if not ok:
        with WATCH_LOCK:
            WATCH["last_alert_ts"] = 0.0
            WATCH["active_alert_key"] = ""


def watchdog_loop(token: str) -> None:
    """Runs every 5 seconds in background without ever sending input to Roblox."""
    WATCH["started_at"] = time.time()
    WATCH["last_progress_ts"] = time.time()
    log("Watchdog thread started (5s interval)")
    time.sleep(2.0)

    while True:
        try:
            time.sleep(5.0)
            with WATCH_LOCK:
                if not WATCH["enabled"]:
                    continue

            # 1. Query Bridge /status
            try:
                st = bridge_get_json("/status", timeout=5.0)
            except Exception as e:
                with WATCH_LOCK:
                    WATCH["bridge_err_cnt"] += 1
                    cnt = WATCH["bridge_err_cnt"]
                    WATCH["last_summary"] = f"Bridge недоступен ({cnt}/3)"
                if cnt >= 3:
                    send_watchdog_alert(
                        token, "bridge_down",
                        "SPTS_Helper перестал отвечать!",
                        f"Bridge 127.0.0.1:8768 недоступен 15+ сек ({e}).",
                        None,
                    )
                continue

            with WATCH_LOCK:
                WATCH["bridge_err_cnt"] = 0

            rb = st.get("roblox", {})
            modes = st.get("modes", {})
            afk = st.get("afk", {})
            bath = st.get("bath", {})
            mac = st.get("macro", {})

            # 2. Check Roblox process/window presence
            if not rb.get("found"):
                with WATCH_LOCK:
                    WATCH["no_rbx_cnt"] += 1
                    cnt = WATCH["no_rbx_cnt"]
                    WATCH["last_summary"] = f"Roblox не найден ({cnt}/3)"
                if cnt >= 3:
                    send_watchdog_alert(
                        token, "no_roblox",
                        "Окно Roblox пропало / закрылось!",
                        "SPTS_Helper не видит окно Roblox уже 15+ секунд.",
                        None,
                    )
                continue
            else:
                with WATCH_LOCK:
                    WATCH["no_rbx_cnt"] = 0

            cur_afk = bool(afk.get("enabled"))
            cur_bath = (bath.get("state", "PAUSED") != "PAUSED")
            cur_clicker = bool(modes.get("clicker"))
            cur_move = int(modes.get("moveMode", 0)) > 0
            cur_macro = bool(mac.get("isPlaying"))

            # 3. Direct HP check via /hp (fast live bar check)
            hp_dead_now = False
            hp_pct = 100.0
            try:
                hp = bridge_get_json("/hp", timeout=5.0)
                if hp.get("visible") and float(hp.get("confidence", 0)) >= 80:
                    hp_pct = float(hp.get("pct", 100.0))
                    if hp_pct <= 2.5:
                        # Instant 1.5s re-verify to eliminate single-frame flash artifacts
                        time.sleep(1.5)
                        hp2 = bridge_get_json("/hp", timeout=5.0)
                        if hp2.get("visible") and float(hp2.get("confidence", 0)) >= 80 and float(hp2.get("pct", 100.0)) <= 2.5:
                            hp_dead_now = True
                            hp_pct = float(hp2.get("pct", 0.0))
            except Exception:
                pass

            # 4. Grab clean raw screenshot for visual detectors (hotbar slot, Disconnected, stat progress)
            raw_png = None
            im = None
            slot_now = 0
            slot_px = 0
            is_disc = False
            mq_vis = False
            cur_crops = None
            if HAS_PIL:
                try:
                    raw_png = bridge_get("/screenshot?crop=full&annotate=0", timeout=8.0)
                    im = Image.open(io.BytesIO(raw_png)).convert("RGB")
                    slot_now, slot_px = detect_active_hotbar_slot(im)
                    is_disc = detect_disconnected_popup(im)
                    mq_vis, cur_crops = extract_progress_crops(im)
                except Exception as e:
                    log(f"Watchdog capture err: {e}")

            # Helper to prepare clean JPEG screenshot for alert
            def make_alert_jpg() -> bytes | None:
                if im is not None:
                    try:
                        buf = io.BytesIO()
                        im.save(buf, format="JPEG", quality=85, optimize=True)
                        return buf.getvalue()
                    except Exception:
                        return raw_png
                return raw_png

            now = time.time()

            # Initialize / expand baseline on first healthy frame
            boot_msg = None
            with WATCH_LOCK:
                if not WATCH["baseline_ready"]:
                    WATCH["baseline_ready"] = True
                    WATCH["was_afk"] = cur_afk
                    WATCH["was_bath"] = cur_bath
                    WATCH["was_clicker"] = cur_clicker
                    WATCH["was_move"] = cur_move
                    WATCH["was_macro"] = cur_macro
                    WATCH["had_slot"] = (slot_now > 0 and not cur_macro and not cur_bath)
                    WATCH["last_slot"] = slot_now
                    WATCH["prev_quest_crops"] = cur_crops
                    WATCH["last_progress_ts"] = now
                    WATCH["last_check_ts"] = now
                    WATCH["last_summary"] = f"OK · слот #{slot_now if slot_now else '—'} · AFK={'ON' if cur_afk else 'OFF'}"
                    log(f"Watchdog baseline: slot={slot_now}({slot_px}px) afk={cur_afk} bath={cur_bath} clicker={cur_clicker} mq_vis={mq_vis}")
                    if (now - WATCH["started_at"]) < 25.0:
                        boot_msg = (
                            f"🛡 <b>Ночной мониторинг запущен</b> ({time.strftime('%H:%M:%S')})\n"
                            f"• Слот: <b>{'#' + str(slot_now) if slot_now else 'не выбран'}</b>\n"
                            f"• Режимы: AFK={'ON' if cur_afk else 'OFF'}"
                            + (", Ванна=ON" if cur_bath else "")
                            + (", Кликер=ON" if cur_clicker else "")
                            + (", Макрос=ON" if cur_macro else "") + "\n"
                            f"• Слежу за: смертью (HP 0% / сброс слота), остановкой роста статов (90с), Disconnected, остановкой хелпера и закрытием Roblox.\n"
                            f"Команды: <code>watch</code> · <code>watch off</code>"
                        )
                    need_cont = True
                else:
                    need_cont = False
            if need_cont:
                boot_chat = STATE.get("allowed_chat_id")
                if boot_msg and boot_chat:
                    tg_send_text(token, boot_chat, boot_msg)
                continue

            with WATCH_LOCK:

                # If user turned ON any mode manually later, start guarding it too!
                if cur_afk: WATCH["was_afk"] = True
                if cur_bath: WATCH["was_bath"] = True
                if cur_clicker: WATCH["was_clicker"] = True
                if cur_move: WATCH["was_move"] = True
                if cur_macro: WATCH["was_macro"] = True
                # In Macro or Bath mode, hotbar slots are intentionally toggled on/off (e.g. D5), so don't enforce slot_lost!
                if cur_macro or cur_bath:
                    WATCH["had_slot"] = False
                    WATCH["slot_miss_cnt"] = 0
                elif slot_now > 0:
                    WATCH["had_slot"] = True
                    WATCH["last_slot"] = slot_now

                # Check stat progress pixels (Main Quest + Next Aura)
                if cur_crops is not None:
                    diff_px = count_crops_diff_pixels(WATCH["prev_quest_crops"], cur_crops)
                    if diff_px >= 35:
                        WATCH["progress_seen"] = True
                        WATCH["last_progress_ts"] = now
                    WATCH["prev_quest_crops"] = cur_crops

                had_slot = WATCH["had_slot"]
                was_afk = WATCH["was_afk"]
                was_bath = WATCH["was_bath"]
                was_clicker = WATCH["was_clicker"]
                was_move = WATCH["was_move"]
                was_macro = WATCH["was_macro"]
                progress_seen = WATCH["progress_seen"]
                stall_sec = now - WATCH["last_progress_ts"]

            # --- CHECK A: Direct HP = 0% death (already double-verified over 1.5s!) ---
            if hp_dead_now:
                send_watchdog_alert(
                    token, "hp_dead",
                    "Тебя УБИЛИ (HP 0%)!",
                    f"Два замера подряд подтвердили HP = {hp_pct:.1f}%.",
                    make_alert_jpg(),
                )
                continue

            # --- CHECK B: Roblox Disconnected / Kick modal (2 consecutive frames = 10s) ---
            if is_disc:
                with WATCH_LOCK:
                    WATCH["disc_cnt"] += 1
                    dc = WATCH["disc_cnt"]
                if dc >= 2:
                    send_watchdog_alert(
                        token, "disconnected",
                        "Roblox вылетел (Disconnected)!",
                        "На экране появилось окно Disconnected / Reconnect.",
                        make_alert_jpg(),
                    )
                continue
            else:
                with WATCH_LOCK:
                    WATCH["disc_cnt"] = 0

            # --- CHECK C: Active helper mode stopped unexpectedly (2 checks = 10s) ---
            stopped_reasons = []
            if was_bath and not cur_bath:
                stopped_reasons.append(f"Ванна встала на паузу ({bath.get('lastLog', '')})")
            if was_afk and not cur_afk:
                reason_hint = bath.get("lastLog", "") or mac.get("lastResult", "")
                stopped_reasons.append(f"Анти-AFK выключился ({reason_hint})" if reason_hint else "Анти-AFK выключился")
            if was_clicker and not cur_clicker:
                stopped_reasons.append("Автокликер выключился")
            if was_move and not cur_move:
                stopped_reasons.append("Режим движения выключился")
            if was_macro and not cur_macro and "aborted=True" in str(mac.get("lastResult", "")):
                stopped_reasons.append(f"Макрос прервался ({mac.get('lastResult', '')})")

            if stopped_reasons:
                with WATCH_LOCK:
                    WATCH["mode_drop_cnt"] += 1
                    mc = WATCH["mode_drop_cnt"]
                if mc >= 2:
                    send_watchdog_alert(
                        token, "mode_stopped",
                        "Фарм в SPTS_Helper остановился!",
                        " • " + "\n • ".join(stopped_reasons),
                        make_alert_jpg(),
                    )
                continue
            else:
                with WATCH_LOCK:
                    WATCH["mode_drop_cnt"] = 0

            # --- CHECK D: Active hotbar slot disappeared (ONLY for static Star/Island farm — NOT during Macro/Bath!) ---
            # 3 consecutive checks = 15s (zero false positives on lag/flicker!)
            if had_slot and not cur_macro and not cur_bath and im is not None and slot_now == 0:
                with WATCH_LOCK:
                    WATCH["slot_miss_cnt"] += 1
                    WATCH["healthy_streak"] = 0
                    sc = WATCH["slot_miss_cnt"]
                    WATCH["last_summary"] = f"Слот пропал ({sc}/3)"
                if sc >= 3:
                    send_watchdog_alert(
                        token, "slot_lost",
                        "Тебя УБИЛИ или сбросился слот фарма!",
                        "Синяя рамка активного слота в хотбаре пропала уже 15+ секунд (классический признак респавна после смерти).",
                        make_alert_jpg(),
                    )
                continue
            else:
                with WATCH_LOCK:
                    WATCH["slot_miss_cnt"] = 0

            # If screenshot capture timed out, NEVER treat as healthy recovery (prevents alert-reset spam!)
            if HAS_PIL and im is None:
                continue

            # --- CHECK E: Stat progress completely stalled (90s static farm, 180s for long macro/bath cycles) ---
            stall_limit = 180.0 if (cur_macro or cur_bath) else 90.0
            if progress_seen and stall_sec >= stall_limit:
                with WATCH_LOCK:
                    WATCH["healthy_streak"] = 0
                send_watchdog_alert(
                    token, "farm_stalled",
                    "Фарм остановился — статы не растут!",
                    f"Цифры в Main Quest и Next Aura не менялись уже {int(stall_sec)} сек (возможно, откинули со звезды или перестал бить).",
                    make_alert_jpg(),
                )
                continue

            # Everything is healthy! Require 6 consecutive healthy checks (30s) before clearing active alert
            recovered_key = ""
            with WATCH_LOCK:
                WATCH["healthy_streak"] += 1
                if WATCH["active_alert_key"] and WATCH["healthy_streak"] >= 6:
                    recovered_key = WATCH["active_alert_key"]
                    WATCH["active_alert_key"] = ""
                    WATCH["last_alert_ts"] = 0.0
                WATCH["last_check_ts"] = now
                WATCH["last_summary"] = f"OK · слот #{slot_now if slot_now else '—'} · тик {int(stall_sec)}с назад · AFK={'ON' if cur_afk else 'OFF'}"

            if recovered_key:
                chat_id = STATE.get("allowed_chat_id")
                if chat_id:
                    tg_send_text(token, chat_id, f"✅ <b>Фарм снова в норме!</b> (снята тревога <code>{recovered_key}</code>)\nПродолжаю следить.")

        except Exception as e:
            log(f"Watchdog loop error: {e}")
            time.sleep(5.0)


def handle_command_text(token: str, chat_id: int, text: str) -> None:
    chunks = [c.strip() for c in re.split(r"[;\n]+", text) if c.strip()]
    notes = []
    want_photo = False
    for idx, ch in enumerate(chunks):
        note, photo = exec_single_cmd(ch)
        if note == "__HELP__":
            tg_send_text(token, chat_id, HELP_TEXT, control_keyboard())
            return
        if note:
            notes.append(note)
        if photo:
            want_photo = True
        if idx < len(chunks) - 1:
            time.sleep(0.15)

    caption = " · ".join(notes) if notes else "OK"
    if want_photo:
        # Short settle pause so Roblox renders the post-action frame cleanly
        time.sleep(0.22)
        img = capture_roblox_png(STATE["grid"])
        if img:
            tg_send_photo(token, chat_id, img, caption, control_keyboard())
        else:
            tg_send_text(token, chat_id, caption + "\n⚠️ Не удалось снять скрин (проверь SPTS_Helper)", control_keyboard())
    else:
        tg_send_text(token, chat_id, caption, control_keyboard())


def main() -> None:
    token = read_text(TOKEN_FILE)
    if not token:
        log("FATAL: .tg_bot_token missing!")
        sys.exit(1)

    STATE["allowed_chat_id"] = load_allowed_chat()
    log(f"SPTS Telegram Bot started (PIL={HAS_PIL}, allowed_chat={STATE['allowed_chat_id']})")

    wd_thread = threading.Thread(target=watchdog_loop, args=(token,), daemon=True)
    wd_thread.start()

    offset = 0
    while True:
        try:
            url = f"https://api.telegram.org/bot{token}/getUpdates?timeout=25&offset={offset}"
            with urllib.request.urlopen(url, timeout=35.0) as r:
                data = json.loads(r.read().decode("utf-8"))
            if not data.get("ok"):
                time.sleep(2.0)
                continue

            for upd in data.get("result", []):
                offset = upd["update_id"] + 1
                msg = upd.get("message")
                cb = upd.get("callback_query")

                if msg and "text" in msg:
                    chat_id = msg["chat"]["id"]
                    user = msg.get("from", {}).get("username", str(chat_id))
                    text = msg["text"].strip()

                    if STATE["allowed_chat_id"] is None:
                        save_allowed_chat(chat_id)
                        log(f"Bound owner chat_id={chat_id} (@{user})")
                        tg_send_text(token, chat_id, f"✅ Бот привязан только к тебе (@{user}).\n\n" + HELP_TEXT, control_keyboard())
                        if text.lower() not in ("/start", "/help"):
                            handle_command_text(token, chat_id, text)
                        else:
                            img = capture_roblox_png(STATE["grid"])
                            if img:
                                tg_send_photo(token, chat_id, img, "📷 Текущий экран Roblox (сетка 0..100)", control_keyboard())
                        continue

                    if chat_id != STATE["allowed_chat_id"]:
                        log(f"Ignored unauthorized chat_id={chat_id}")
                        continue

                    log(f"CMD from {chat_id}: {text}")
                    handle_command_text(token, chat_id, text)

                elif cb:
                    cb_id = cb["id"]
                    chat_id = cb["message"]["chat"]["id"]
                    cdata = cb.get("data", "").strip()
                    if STATE["allowed_chat_id"] is None:
                        save_allowed_chat(chat_id)
                    if chat_id != STATE["allowed_chat_id"]:
                        tg_answer_cb(token, cb_id, "Нет доступа")
                        continue
                    tg_answer_cb(token, cb_id, cdata)
                    log(f"BTN from {chat_id}: {cdata}")
                    handle_command_text(token, chat_id, cdata)

        except KeyboardInterrupt:
            log("Stopped by user")
            break
        except Exception as e:
            log(f"Poll error: {e}")
            time.sleep(3.0)


if __name__ == "__main__":
    main()
