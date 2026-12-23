#!/usr/bin/env python3
"""
端到端自动化测试：验证 tools/vpack_builder/rework_vpack.py
- 支持 JSON (v2.0) 与 Excel UTF-8-BOM CSV 两种待重配清单格式
- 仅替换标记为需重配的台词音频，其余音频字节级完全保持不变
- 支持通过 new_tts_text / new_acting_prompt 修正多音字或戏感提示并写回 script.json
- 输出的 .vpack 100% 通过 tools/vpack_validate.py 校验
"""
from __future__ import annotations

import csv
import json
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "vpack_builder"))
sys.path.insert(0, str(ROOT / "tools"))

import rework_vpack  # noqa: E402
import vpack_validate  # noqa: E402


def build_synthetic_vpack(vpack_path: Path) -> None:
    manifest = {
        "schema_version": "1.0",
        "pack_id": "hypergryph.arknights.ep15_1.zh-cn.qwen3",
        "game_id": "hypergryph.arknights",
        "chapter_id": 1501,
        "title": "明日方舟 15-1 测试包",
        "language": "zh-CN",
        "model": "Qwen3-TTS-12Hz-1.7B",
        "voiced_lines": 3,
    }
    script = {
        "schema_version": "1.1",
        "game_id": "hypergryph.arknights",
        "chapter_id": 1501,
        "title": "15-1 过去与现在的终点",
        "speakers": {
            "坚强的感染者": {
                "line_count": 2,
                "skip": False,
                "voice_design_prompt": "清澈温柔而坚定的年轻女性声音",
                "seed_text": "不用担心我。",
            },
            "疲惫的伤员": {
                "line_count": 1,
                "skip": False,
                "voice_design_prompt": "低沉沙哑的中年男性声音",
                "seed_text": "谢谢你，孩子。",
            },
        },
        "lines": [
            {
                "id": "ak_1501_0001",
                "speaker": "疲惫的伤员",
                "text": "源石……",
                "tts_text": "源石……",
                "acting_prompt": "",
                "skip": False,
                "audio": "audio/ak_1501_0001.wav",
            },
            {
                "id": "ak_1501_0002",
                "speaker": "坚强的感染者",
                "text": "一行人穿过废墟。",
                "tts_text": "一行人穿过废墟。",
                "acting_prompt": "平静",
                "skip": False,
                "audio": "audio/ak_1501_0002.wav",
            },
            {
                "id": "ak_1501_0003",
                "speaker": "坚强的感染者",
                "text": "救赎从来不是毫无代价的。",
                "tts_text": "救赎从来不是毫无代价的。",
                "acting_prompt": "",
                "skip": False,
                "audio": "audio/ak_1501_0003.wav",
            },
        ],
    }

    with zipfile.ZipFile(vpack_path, "w", compression=zipfile.ZIP_STORED) as zf:
        zf.writestr("manifest.json", json.dumps(manifest, ensure_ascii=False, indent=2))
        zf.writestr("script.json", json.dumps(script, ensure_ascii=False, indent=2))
        zf.writestr("audio/ak_1501_0001.wav", b"ORIG_AUDIO_1_" + b"\x01" * 2048)
        zf.writestr("audio/ak_1501_0002.wav", b"ORIG_AUDIO_2_" + b"\x02" * 2048)
        zf.writestr("audio/ak_1501_0003.wav", b"ORIG_AUDIO_3_" + b"\x03" * 2048)


class TestReworkVpack(unittest.TestCase):
    def test_rework_from_excel_bom_csv_preserves_untouched_and_validates(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            src = root / "orig.vpack"
            out = root / "reworked.vpack"
            csv_path = root / "rework_list.csv"
            build_synthetic_vpack(src)

            with csv_path.open("w", encoding="utf-8-sig", newline="") as f:
                w = csv.writer(f)
                w.writerow([
                    "line_id", "speaker", "quest_title", "text", "tts_text",
                    "current_acting_prompt", "review_note", "new_tts_text", "new_acting_prompt",
                ])
                w.writerow([
                    "ak_1501_0002", "坚强的感染者", "15-1", "一行人穿过废墟。", "一行人穿过废墟。",
                    "平静", "多音字「行」读错了", "一形人穿过废墟。", "语气略微沉重",
                ])

            items, _ = rework_vpack.load_rework_items(csv_path)
            self.assertEqual(len(items), 1)
            self.assertEqual(items[0]["new_tts_text"], "一形人穿过废墟。")

            summary = rework_vpack.patch_vpack(
                src_vpack=src,
                out_vpack=out,
                rework_items=items,
                seed_dirs=[],
                rng_seed=108,
                dry_run=False,
                mock_tts=True,
            )
            self.assertEqual(summary["matched"], 1)
            self.assertEqual(summary["missing_ids"], [])
            self.assertTrue(out.exists())

            with zipfile.ZipFile(src, "r") as z_orig, zipfile.ZipFile(out, "r") as z_new:
                # 未标记台词的音频字节级完全一致
                self.assertEqual(z_orig.read("audio/ak_1501_0001.wav"), z_new.read("audio/ak_1501_0001.wav"))
                self.assertEqual(z_orig.read("audio/ak_1501_0003.wav"), z_new.read("audio/ak_1501_0003.wav"))
                # 标记重配的台词音频已被替换
                self.assertNotEqual(z_orig.read("audio/ak_1501_0002.wav"), z_new.read("audio/ak_1501_0002.wav"))

                new_script = json.loads(z_new.read("script.json").decode("utf-8"))
                line2 = next(l for l in new_script["lines"] if l["id"] == "ak_1501_0002")
                self.assertEqual(line2["tts_text"], "一形人穿过废墟。")
                self.assertEqual(line2["acting_prompt"], "语气略微沉重")

                new_manifest = json.loads(z_new.read("manifest.json").decode("utf-8"))
                self.assertEqual(new_manifest["reworked_lines"], ["ak_1501_0002"])

            errs, warns, _ = vpack_validate.validate_vpack(out)
            self.assertEqual(errs, [])
            self.assertEqual(warns, [])

    def test_rework_from_json_dry_run_does_not_write(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            src = root / "orig.vpack"
            out = root / "should_not_exist.vpack"
            json_path = root / "rework_list.json"
            build_synthetic_vpack(src)

            payload = {
                "schema_version": "2.0",
                "pack_id": "hypergryph.arknights.ep15_1.zh-cn.qwen3",
                "vpack_path": str(src),
                "total_rework": 2,
                "items": [
                    {"line_id": "ak_1501_0001", "speaker": "疲惫的伤员", "note": "音量偏小"},
                    {"line_id": "non_existent_id", "speaker": "未知", "note": "测试缺失ID"},
                ],
            }
            json_path.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")

            items, meta = rework_vpack.load_rework_items(json_path)
            self.assertEqual(meta["vpack_path"], str(src))
            summary = rework_vpack.patch_vpack(
                src_vpack=src,
                out_vpack=out,
                rework_items=items,
                seed_dirs=[],
                rng_seed=108,
                dry_run=True,
                mock_tts=True,
            )
            self.assertEqual(summary["matched"], 1)
            self.assertEqual(summary["missing_ids"], ["non_existent_id"])
            self.assertFalse(out.exists())


if __name__ == "__main__":
    unittest.main()
