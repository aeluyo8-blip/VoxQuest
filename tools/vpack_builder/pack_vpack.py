#!/usr/bin/env python3
"""
将 script.json 与离线生成的单句 Opus/WAV 音频打包为符合 VPACK Spec v1.0 的单文件 .vpack 容器：
  - manifest.json      （语音包元数据，UTF-8 无 BOM）
  - script.json        （台词匹配字典与角色元数据，UTF-8 无 BOM，含 audio 相对路径）
  - audio/<id>.opus    （或 .wav，扁平音频目录，ZIP_STORED 无压缩存储支持零落盘随机读取）

用法示例：
  python tools/vpack_builder/pack_vpack.py \
      --script workspace/quest_77142_script.json \
      --audio-dir workspace/opus \
      --out workspace/releases/genshin_chapter_10283_v1.vpack \
      --author "VoxQuest Community" \
      --game-display-name "原神 · 至冬 7.0"
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import zipfile
from datetime import datetime, timezone
from pathlib import Path


def _sanitize_pack_id(raw: str) -> str:
    cleaned = re.sub(r"[^a-z0-9._-]+", "_", raw.lower()).strip("._-")
    cleaned = re.sub(r"\.{2,}", ".", cleaned)
    return cleaned[:128] if len(cleaned) >= 3 else "community.voxquest.pack"


def build_vpack(
    script_path: Path,
    audio_dir: Path,
    out_path: Path,
    *,
    pack_id: str | None = None,
    author: str = "VoxQuest Community",
    version: str = "1.0.0",
    game_display_name: str = "",
    tts_engine: str = "Qwen3-TTS-12Hz-1.7B",
    description: str = "",
    license_name: str = "",
    voice_policy: str = "npc_only_original_voices",
    min_client_version: str = "",
) -> None:
    script = json.loads(script_path.read_text(encoding="utf-8-sig"))
    lines = script.get("lines", [])
    speakers = script.get("speakers", {})

    game_id = str(script.get("game_id") or "unknown.game")
    chapter_id = script.get("chapter_id")
    if chapter_id is None:
        chapter_id = script.get("quest_id", "custom")
    language = str(script.get("language") or "zh-CN")
    title = str(script.get("title") or f"Chapter {chapter_id}")

    if not pack_id:
        scope = f"ch{chapter_id}" if script.get("chapter_id") is not None else f"quest_{chapter_id}"
        pack_id = _sanitize_pack_id(f"{game_id}.{scope}.{language}.qwen3")

    packed_audio: list[tuple[Path, str]] = []
    formats_seen: set[str] = set()
    active_speakers: set[str] = set()

    for line in lines:
        line_id = str(line["id"])
        if line.get("skip"):
            line["audio"] = None
            continue

        opus_file = audio_dir / f"{line_id}.opus"
        wav_file = audio_dir / f"{line_id}.wav"
        chosen: Path | None = None
        if opus_file.exists() and opus_file.stat().st_size > 0:
            chosen = opus_file
            formats_seen.add("opus")
        elif wav_file.exists() and wav_file.stat().st_size > 0:
            chosen = wav_file
            formats_seen.add("wav")

        if chosen is not None:
            arcname = f"audio/{chosen.name}"
            line["audio"] = arcname
            packed_audio.append((chosen, arcname))
            spk = str(line.get("speaker") or "").strip()
            if spk:
                active_speakers.add(spk)
        else:
            line["audio"] = None

    script["schema_version"] = "1.1"
    script["game_id"] = game_id
    script["chapter_id"] = chapter_id
    script["title"] = title
    script["language"] = language

    if len(formats_seen) == 1:
        audio_format = next(iter(formats_seen))
    elif len(formats_seen) > 1:
        audio_format = "mixed"
    else:
        audio_format = "opus"

    voiced_count = len(packed_audio)
    speaker_count = len(active_speakers) or sum(1 for m in speakers.values() if not m.get("skip"))

    manifest = {
        "schema_version": "1.0",
        "pack_id": pack_id,
        "game_id": game_id,
        "game_display_name": game_display_name or game_id,
        "chapter_id": chapter_id,
        "title": title,
        "language": language,
        "version": version,
        "author": author,
        "description": description or f"包含《{title}》{voiced_count} 句纯 NPC 离线配音。",
        "tts_engine": tts_engine,
        "voice_policy": voice_policy,
        "license": license_name,
        "min_client_version": min_client_version,
        "audio_dir": "audio",
        "audio_format": audio_format,
        "sample_rate": 48000 if audio_format == "opus" else 24000,
        "channels": 1,
        "voiced_lines": voiced_count,
        "stats": {
            "total_lines": len(lines),
            "voiced_lines": voiced_count,
            "speakers": speaker_count,
        },
        "created_at": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    }

    out_path.parent.mkdir(parents=True, exist_ok=True)
    # 使用 ZIP_STORED 无压缩存储，支持客户端零落盘毫秒级随机读取
    with zipfile.ZipFile(out_path, "w", compression=zipfile.ZIP_STORED) as zf:
        zf.writestr("manifest.json", json.dumps(manifest, ensure_ascii=False, indent=2).encode("utf-8"))
        zf.writestr("script.json", json.dumps(script, ensure_ascii=False, indent=2).encode("utf-8"))
        for src_file, arcname in packed_audio:
            zf.write(src_file, arcname)

    size_bytes = out_path.stat().st_size
    size_mb = size_bytes / (1024 * 1024)
    sha256 = hashlib.sha256(out_path.read_bytes()).hexdigest()
    print(f"打包完成 -> {out_path}")
    print(f"pack_id : {pack_id}")
    print(f"size    : {size_mb:.2f} MB ({size_bytes} bytes)")
    print(f"audio   : {voiced_count} / {len(lines)} lines ({speaker_count} speakers, {audio_format})")
    print(f"SHA256  : {sha256}")


def main() -> None:
    parser = argparse.ArgumentParser(description="按 VPACK Spec v1.0 打包单文件 .vpack 语音包")
    parser.add_argument("--script", type=Path, required=True, help="输入的 script.json 路径")
    parser.add_argument("--audio-dir", type=Path, required=True, help="包含 <line_id>.opus 或 .wav 的目录")
    parser.add_argument("--out", type=Path, required=True, help="输出的 .vpack 文件路径")
    parser.add_argument("--pack-id", type=str, default=None, help="自定义 pack_id（默认按规则生成）")
    parser.add_argument("--author", type=str, default="VoxQuest Community", help="创作者署名")
    parser.add_argument("--version", type=str, default="1.0.0", help="SemVer 版本号")
    parser.add_argument("--game-display-name", type=str, default="", help="游戏/版本展示标签")
    parser.add_argument("--tts-engine", type=str, default="Qwen3-TTS-12Hz-1.7B", help="TTS 引擎标识")
    parser.add_argument("--description", type=str, default="", help="语音包简介")
    parser.add_argument("--license", type=str, default="", help="语音包授权声明（可选，如 CC-BY-NC-4.0）")
    parser.add_argument("--voice-policy", type=str, default="npc_only_original_voices", help="音色合规策略声明")
    parser.add_argument("--min-client-version", type=str, default="", help="最低兼容客户端版本（可选，如 0.3.4）")
    args = parser.parse_args()

    build_vpack(
        args.script,
        args.audio_dir,
        args.out,
        pack_id=args.pack_id,
        author=args.author,
        version=args.version,
        game_display_name=args.game_display_name,
        tts_engine=args.tts_engine,
        description=args.description,
        license_name=args.license,
        voice_policy=args.voice_policy,
        min_client_version=args.min_client_version,
    )


if __name__ == "__main__":
    main()
