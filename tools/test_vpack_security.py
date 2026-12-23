#!/usr/bin/env python3
"""
VoxQuest .vpack 边界与安全复核测试套件。
覆盖：旧版 v1.0 向后兼容、新字段、白名单拦截（含大写/嵌套/非根目录封面）、
单层目录剥离 + 垃圾条目过滤、缺失 manifest 严格失败、压缩比炸弹、路径穿越、registry.json 核验。
"""
from __future__ import annotations

import json
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import vpack_validate as vv  # noqa: E402


def make_base_files() -> dict[str, str | bytes]:
    return {
        "manifest.json": json.dumps(
            {
                "schema_version": "1.0",
                "pack_id": "test.boundary.pack",
                "game_id": "hypergryph.arknights",
                "chapter_id": "1501",
                "title": "BoundaryTest",
                "language": "zh-CN",
            }
        ),
        "script.json": json.dumps(
            {
                "schema_version": "1.1",
                "game_id": "hypergryph.arknights",
                "chapter_id": "1501",
                "lines": [{"id": "1", "speaker": "A", "text": "hi", "audio": "audio/1.opus"}],
            }
        ),
        "audio/1.opus": b"OggS" + b"\x00" * 128,
    }


def build_zip(path: Path, files: dict[str, str | bytes], compress: int = zipfile.ZIP_STORED) -> None:
    with zipfile.ZipFile(path, "w", compression=compress) as zf:
        for k, v in files.items():
            zf.writestr(k, v)


class TestVpackSecurityAndCompat(unittest.TestCase):
    def test_legacy_v1_without_new_fields_passes(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            p = Path(td) / "legacy_v1.vpack"
            build_zip(p, make_base_files())
            errs, warns, summary = vv.validate_vpack(p)
            self.assertEqual(errs, [])
            self.assertEqual(warns, [])
            self.assertEqual(summary["license"], "")
            self.assertEqual(summary["voice_policy"], "")
            self.assertEqual(summary["min_client_version"], "")

    def test_new_fields_and_root_cover_allowed(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            f = make_base_files()
            m = json.loads(str(f["manifest.json"]))
            m.update(
                {
                    "license": "CC-BY-NC-4.0",
                    "voice_policy": "npc_only_original_voices",
                    "min_client_version": "0.3.4",
                }
            )
            f["manifest.json"] = json.dumps(m)
            f["cover.png"] = b"\x89PNG\r\n\x1a\n" + b"\x00" * 64
            p = Path(td) / "with_new_fields.vpack"
            build_zip(p, f)
            errs, warns, summary = vv.validate_vpack(p)
            self.assertEqual(errs, [])
            self.assertEqual(warns, [])
            self.assertEqual(summary["license"], "CC-BY-NC-4.0")
            self.assertEqual(summary["voice_policy"], "npc_only_original_voices")
            self.assertEqual(summary["min_client_version"], "0.3.4")

    def test_non_whitelist_entries_rejected(self) -> None:
        bad_cases = [
            ("payload.exe", b"MZ"),
            ("script.ps1", b"Write-Host hi"),
            ("run.bat", b"@echo off"),
            ("hook.dll", b"MZ"),
            ("UPPER.EXE", b"MZ"),
            ("audio/extra.txt", b"note"),
            ("sub/cover.png", b"png"),
        ]
        with tempfile.TemporaryDirectory() as td:
            for bad_name, bad_bytes in bad_cases:
                with self.subTest(bad_name=bad_name):
                    f = make_base_files()
                    f[bad_name] = bad_bytes
                    p = Path(td) / f"bad_{bad_name.replace('/', '_')}.vpack"
                    build_zip(p, f)
                    errs, _, _ = vv.validate_vpack(p)
                    self.assertTrue(any("非白名单" in e for e in errs), (bad_name, errs))

    def test_single_wrap_and_junk_allowed_but_evil_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            f = {f"MyPack/{k}": v for k, v in make_base_files().items()}
            f["__MACOSX/._manifest.json"] = b"junk"
            f["MyPack/.DS_Store"] = b"junk"
            p_ok = Path(td) / "wrapped_ok.vpack"
            build_zip(p_ok, f)
            errs, warns, _ = vv.validate_vpack(p_ok)
            self.assertEqual(errs, [])
            self.assertGreaterEqual(len(warns), 1)

            f["MyPack/evil.ps1"] = b"boom"
            p_bad = Path(td) / "wrapped_evil.vpack"
            build_zip(p_bad, f)
            errs2, _, _ = vv.validate_vpack(p_bad)
            self.assertTrue(any("非白名单" in e for e in errs2), errs2)

    def test_missing_manifest_fails_strict_validator(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            f = make_base_files()
            del f["manifest.json"]
            p = Path(td) / "no_manifest.vpack"
            build_zip(p, f)
            errs, _, _ = vv.validate_vpack(p)
            self.assertTrue(any("manifest.json" in e for e in errs), errs)

    def test_compression_bomb_ratio_blocked(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            f = make_base_files()
            f["audio/bomb.wav"] = b"\x00" * (2 * 1024 * 1024)
            p = Path(td) / "bomb.vpack"
            build_zip(p, f, compress=zipfile.ZIP_DEFLATED)
            errs, _, _ = vv.validate_vpack(p)
            self.assertTrue(any("压缩比" in e for e in errs), errs)

    def test_zip_slip_blocked(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            p = Path(td) / "zipslip.vpack"
            with zipfile.ZipFile(p, "w") as zf:
                zf.writestr("../evil.opus", b"abc")
            errs, _, _ = vv.validate_vpack(p)
            self.assertTrue(any("非法路径" in e for e in errs), errs)

    def test_uppercase_audio_ext_allowed(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            f = make_base_files()
            f["audio/1.OPUS"] = f.pop("audio/1.opus")
            p = Path(td) / "upper_opus.vpack"
            build_zip(p, f)
            errs, _, _ = vv.validate_vpack(p)
            self.assertEqual(errs, [])

    def test_all_real_packs_and_registry_consistent(self) -> None:
        reg = json.loads((ROOT / "registry" / "registry.json").read_text(encoding="utf-8"))
        self.assertEqual(len(reg["packs"]), 3)
        for pk in reg["packs"]:
            self.assertEqual(pk["url"], "", f"unexpected fabricated url: {pk['url']}")
            self.assertEqual(len(pk["sha256"]), 64, pk["pack_id"])

        for pack_path in sorted((ROOT / "workspace" / "releases").glob("*.vpack")):
            with self.subTest(pack=pack_path.name):
                errs, warns, _ = vv.validate_vpack(pack_path)
                self.assertEqual(errs, [], errs)
                self.assertEqual(warns, [], warns)


if __name__ == "__main__":
    unittest.main()
