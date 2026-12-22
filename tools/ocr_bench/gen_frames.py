#!/usr/bin/env python3
"""生成 6 类高难度实机背景压测帧（1920x1080），用于实测 QuestDub OCR 识别准确率、匹配率与延迟。"""
from __future__ import annotations

import json
import random
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[2]
SCRIPT_PATH = ROOT / "workspace" / "chapter_10283_full_script.json"
OUT_DIR = ROOT / "workspace" / "ocr_bench"

W, H = 1920, 1080
FONT_CANDIDATES = [
    r"C:\Windows\Fonts\msyhbd.ttc",
    r"C:\Windows\Fonts\msyh.ttc",
    r"C:\Windows\Fonts\simhei.ttf",
]


def load_font(size: int) -> ImageFont.FreeTypeFont:
    for p in FONT_CANDIDATES:
        if Path(p).exists():
            return ImageFont.truetype(p, size)
    return ImageFont.load_default()


def make_bg(kind: str, seed: int) -> Image.Image:
    rng = random.Random(seed)
    img = Image.new("RGB", (W, H), (18, 22, 30))
    draw = ImageDraw.Draw(img)

    if kind == "tavern":
        for y in range(H):
            c = int(28 - 18 * (y / H))
            draw.line([(0, y), (W, y)], fill=(c + 12, c + 6, c))
    elif kind == "snow_glare":
        # 极端高亮雪原：底部也故意保留大片亮白反光
        for y in range(H):
            v = int(225 + 28 * (1 - abs(y / H - 0.75)))
            v = min(255, v)
            draw.line([(0, y), (W, y)], fill=(v - 8, v - 2, v))
        for _ in range(250):
            x, y, r = rng.randint(0, W), rng.randint(0, H), rng.randint(2, 9)
            draw.ellipse([x - r, y - r, x + r, y + r], fill=(255, 255, 255))
    elif kind == "vfx_bloom":
        # 火/雷/冰技能特效穿过字幕区
        for y in range(H):
            draw.line([(0, y), (W, y)], fill=(35, 25, 55))
        colors = [(255, 190, 40), (90, 235, 255), (255, 95, 120), (245, 245, 255)]
        for _ in range(90):
            x, y = rng.randint(150, W - 150), rng.randint(700, H)
            rx, ry = rng.randint(25, 130), rng.randint(12, 50)
            draw.ellipse([x - rx, y - ry, x + rx, y + ry], fill=rng.choice(colors))
    elif kind == "clutter_brick":
        # 高频黑白/灰白砖石纹理干扰
        for y in range(720, H, 16):
            for x in range(0, W, 32):
                v = rng.choice([45, 110, 185, 235])
                draw.rectangle([x, y, x + 30, y + 14], fill=(v, v, v))
    elif kind == "combat_noise":
        # 无对话战斗画面：满屏亮色伤害字
        for y in range(H):
            draw.line([(0, y), (W, y)], fill=(60, 80, 105))
        f = load_font(42)
        for _ in range(14):
            x, y = rng.randint(200, W - 300), rng.randint(300, H - 120)
            draw.text((x, y), rng.choice(["28410 暴击", "14920 冻结", "超载", "扩散 9310"]),
                      font=f, fill=rng.choice([(255, 230, 90), (150, 235, 255), (255, 255, 255)]))
        return img

    # 原神真实底部半透明渐变暗幕（注意 snow_glare 故意调浅以压测极限场景）
    scrim = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    sd = ImageDraw.Draw(scrim)
    max_alpha = 115 if kind == "snow_glare" else 175
    top_y = int(H * 0.68)
    for y in range(top_y, H):
        a = int(max_alpha * ((y - top_y) / (H - top_y)))
        sd.line([(0, y), (W, y)], fill=(8, 10, 16, a))
    return Image.alpha_composite(img.convert("RGBA"), scrim).convert("RGB")


def draw_genshin_dialogue(img: Image.Image, speaker: str, text: str) -> Image.Image:
    draw = ImageDraw.Draw(img)
    f_spk = load_font(30)
    f_dlg = load_font(28)

    # 角色名（金色 + 黑描边）居中于 speaker ROI [0.35, 0.77, 0.30, 0.045]
    sb = draw.textbbox((0, 0), speaker, font=f_spk)
    sw = sb[2] - sb[0]
    sx = (W - sw) // 2
    sy = int(H * 0.775)
    for dx, dy in [(-2, 0), (2, 0), (0, -2), (0, 2), (2, 2)]:
        draw.text((sx + dx, sy + dy), speaker, font=f_spk, fill=(0, 0, 0))
    draw.text((sx, sy), speaker, font=f_spk, fill=(246, 201, 76))

    # 台词正文（白色 + 黑描边）自动换行，落在 dialogue ROI [0.16, 0.82, 0.68, 0.13]
    max_chars = 36
    lines = [text[i:i + max_chars] for i in range(0, len(text), max_chars)][:3]
    y0 = int(H * 0.832)
    for row_idx, row in enumerate(lines):
        bb = draw.textbbox((0, 0), row, font=f_dlg)
        rw = bb[2] - bb[0]
        rx = (W - rw) // 2
        ry = y0 + row_idx * 40
        for dx, dy in [(-2, 0), (2, 0), (0, -2), (0, 2), (1, 1), (-1, -1)]:
            draw.text((rx + dx, ry + dy), row, font=f_dlg, fill=(0, 0, 0))
        draw.text((rx, ry), row, font=f_dlg, fill=(255, 255, 255))

    return img


def main() -> None:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    data = json.loads(SCRIPT_PATH.read_text(encoding="utf-8"))
    # 取 20 句覆盖各种长度、{NICKNAME}、短句与不同角色的真实台词
    npc_lines = [l for l in data["lines"] if not l.get("skip") and len(l["text"]) >= 6]
    step = max(1, len(npc_lines) // 20)
    selected = [npc_lines[i * step] for i in range(20)]

    cases = []
    scenarios = ["tavern", "snow_glare", "vfx_bloom", "clutter_brick", "typewriter_prefix"]
    for idx, line in enumerate(selected):
        raw_txt = line["text"].replace("{NICKNAME}", "空")
        for sc in scenarios:
            bg_kind = "snow_glare" if sc == "typewriter_prefix" else sc
            txt = raw_txt[:8] if sc == "typewriter_prefix" else raw_txt
            img = make_bg(bg_kind, seed=idx * 17 + len(sc))
            img = draw_genshin_dialogue(img, line["speaker"], txt)
            fname = f"case_{idx:02d}_{sc}.png"
            img.save(OUT_DIR / fname)
            cases.append({
                "file": fname,
                "scenario": sc,
                "expected_id": line["id"],
                "expected_speaker": line["speaker"],
                "expected_text": txt,
                "is_noise": False,
            })

    # 再加 10 帧无对话战斗干扰帧，测误触发率
    for k in range(10):
        img = make_bg("combat_noise", seed=900 + k)
        fname = f"noise_{k:02d}.png"
        img.save(OUT_DIR / fname)
        cases.append({
            "file": fname,
            "scenario": "combat_noise",
            "expected_id": "",
            "expected_speaker": "",
            "expected_text": "",
            "is_noise": True,
        })

    (OUT_DIR / "cases.json").write_text(json.dumps(cases, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"GENERATED {len(cases)} benchmark frames in {OUT_DIR}")


if __name__ == "__main__":
    main()
