#!/usr/bin/env python3
"""
将 script.json 与离线生成的单句 Opus 音频打包为单文件 .vpack 容器：
  - manifest.json
  - index.sqlite   （供 C# 客户端 <1ms 查询 match_key、游标与音频字节偏移）
  - audio/lines.ogg.bundle （合并后的单文件音频流，彻底避免硬盘散落大量小文件）

用法示例：
  python tools/vpack_builder/pack_vpack.py \
      --script workspace/quest_77142_script.json \
      --audio-dir workspace/quest_77142_opus \
      --out workspace/quest_77142_zh-CN.vpack
"""

from __future__ import annotations

import argparse
import hashlib
import json
import sqlite3
import tempfile
import zipfile
from pathlib import Path


def build_vpack(script_path: Path, audio_dir: Path, out_path: Path) -> None:
    script = json.loads(script_path.read_text(encoding="utf-8"))
    lines = script.get("lines", [])

    with tempfile.TemporaryDirectory() as tmpdir:
        tmp = Path(tmpdir)
        db_path = tmp / "index.sqlite"
        bundle_path = tmp / "lines.ogg.bundle"

        conn = sqlite3.connect(db_path)
        cur = conn.cursor()
        cur.execute(
            """
            CREATE TABLE lines (
                seq INTEGER PRIMARY KEY,
                line_id TEXT UNIQUE NOT NULL,
                speaker TEXT NOT NULL,
                text TEXT NOT NULL,
                match_key TEXT NOT NULL,
                next_ids_json TEXT NOT NULL,
                skip INTEGER NOT NULL,
                bundle_offset INTEGER NOT NULL,
                bundle_length INTEGER NOT NULL
            )
            """
        )
        cur.execute("CREATE INDEX idx_lines_match_key ON lines(match_key)")

        packed_audio_count = 0
        current_offset = 0

        with bundle_path.open("wb") as bf:
            for seq, line in enumerate(lines):
                line_id = str(line["id"])
                skip = 1 if line.get("skip") else 0
                audio_file = audio_dir / f"{line_id}.opus"

                offset = 0
                length = 0
                if not skip and audio_file.exists():
                    blob = audio_file.read_bytes()
                    offset = current_offset
                    length = len(blob)
                    bf.write(blob)
                    current_offset += length
                    packed_audio_count += 1

                cur.execute(
                    """
                    INSERT INTO lines
                    (seq, line_id, speaker, text, match_key, next_ids_json, skip, bundle_offset, bundle_length)
                    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
                    """,
                    (
                        seq,
                        line_id,
                        line.get("speaker", ""),
                        line.get("text", ""),
                        line.get("match_key", ""),
                        json.dumps(line.get("next_ids", []), ensure_ascii=False),
                        skip,
                        offset,
                        length,
                    ),
                )

        conn.commit()
        conn.close()

        manifest = {
            "schema_version": "1.0",
            "pack_id": f"{script.get('game_id', 'unknown')}.quest_{script.get('quest_id')}.{script.get('language', 'zh-CN')}",
            "game_id": script.get("game_id", "hoyoverse.genshin_impact"),
            "quest_id": script.get("quest_id"),
            "title": script.get("title", ""),
            "language": script.get("language", "zh-CN"),
            "audio_codec": "opus",
            "total_lines": len(lines),
            "packed_audio_lines": packed_audio_count,
            "bundle_bytes": current_offset,
        }
        manifest_path = tmp / "manifest.json"
        manifest_path.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")

        out_path.parent.mkdir(parents=True, exist_ok=True)
        # 使用 ZIP_STORED 无压缩存储，支持客户端零解压 O(1) 字节偏移随机读取
        with zipfile.ZipFile(out_path, "w", compression=zipfile.ZIP_STORED) as zf:
            zf.write(manifest_path, "manifest.json")
            zf.write(db_path, "index.sqlite")
            zf.write(bundle_path, "audio/lines.ogg.bundle")

    sha256 = hashlib.sha256(out_path.read_bytes()).hexdigest()
    size_mb = out_path.stat().st_size / (1024 * 1024)
    print(f"打包完成 -> {out_path} ({size_mb:.2f} MB, 含 {packed_audio_count} 条音频)")
    print(f"SHA256: {sha256}")


def main() -> None:
    parser = argparse.ArgumentParser(description="打包单文件 .vpack 语音包")
    parser.add_argument("--script", type=Path, required=True)
    parser.add_argument("--audio-dir", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    build_vpack(args.script, args.audio_dir, args.out)


if __name__ == "__main__":
    main()
