#!/usr/bin/env python3
"""Crop and convert the VoxQuest source icon image into transparent PNGs and multi-size ICO.

Usage:
    python build_voxquest_icons.py <path_to_source_image>
"""
from pathlib import Path
import struct
import sys
from PIL import Image, ImageDraw

OUT_DIRS = [
    Path(r"D:\Workspace\genshin-quest-dub\client\QuestDub.App\Assets"),
    Path(r"D:\Desktop\VoxQuest\图标素材"),
]

# Inset 2px inside the exact [128, 128, 896, 896] tile boundary to remove shadow fringe
CROP_BOX = (130, 130, 894, 894)
SIZE = 1024
RADIUS = 202
SUPERSAMPLE = 4
ICO_SIZES = [16, 24, 32, 48, 64, 128, 256]


def build_icons(src_path: Path) -> None:
    img = Image.open(src_path).convert("RGB")
    cropped = img.crop(CROP_BOX)
    upscaled = cropped.resize((SIZE, SIZE), Image.Resampling.LANCZOS).convert("RGBA")

    mask_hi = Image.new("L", (SIZE * SUPERSAMPLE, SIZE * SUPERSAMPLE), 0)
    draw = ImageDraw.Draw(mask_hi)
    draw.rounded_rectangle(
        [0, 0, SIZE * SUPERSAMPLE - 1, SIZE * SUPERSAMPLE - 1],
        radius=RADIUS * SUPERSAMPLE,
        fill=255,
    )
    mask = mask_hi.resize((SIZE, SIZE), Image.Resampling.LANCZOS)
    upscaled.putalpha(mask)

    icon_256 = upscaled.resize((256, 256), Image.Resampling.LANCZOS)

    for out_dir in OUT_DIRS:
        out_dir.mkdir(parents=True, exist_ok=True)
        upscaled.save(out_dir / "voxquest_icon_1024.png", format="PNG", optimize=True)
        icon_256.save(out_dir / "voxquest_icon_256.png", format="PNG", optimize=True)
        upscaled.save(
            out_dir / "voxquest_icon.ico",
            format="ICO",
            sizes=[(s, s) for s in ICO_SIZES],
        )
        print(f"Saved icons to {out_dir}")


if __name__ == "__main__":
    if len(sys.argv) < 2:
        print("Usage: python build_voxquest_icons.py <source_image>")
        sys.exit(1)
    build_icons(Path(sys.argv[1]))
