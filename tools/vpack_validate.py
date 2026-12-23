#!/usr/bin/env python3
"""VoxQuest（声途）语音包开放格式规范 VPACK v1.0 官方命令行校验工具。

用法：
    python tools/vpack_validate.py path/to/pack.vpack
"""
from __future__ import annotations

import json
import re
import sys
import zipfile
from pathlib import Path

MAX_ENTRIES = 10_000
MAX_MANIFEST_BYTES = 1 * 1024 * 1024
MAX_SCRIPT_BYTES = 32 * 1024 * 1024
MAX_AUDIO_BYTES = 50 * 1024 * 1024
MAX_COVER_BYTES = 10 * 1024 * 1024
MAX_TOTAL_BYTES = 2 * 1024 * 1024 * 1024
MAX_COMPRESSION_RATIO = 100.0
COMPRESSION_RATIO_MIN_BYTES = 1 * 1024 * 1024
ALLOWED_AUDIO_EXTS = {".opus", ".wav", ".ogg"}
ALLOWED_COVER_NAMES = {"cover.png", "cover.jpg", "cover.jpeg", "cover.webp"}
PACK_ID_RE = re.compile(r"^[a-z0-9][a-z0-9._-]{2,127}$")


def norm_path(p: str) -> str:
    p = p.replace("\\", "/").strip()
    while p.startswith("./"):
        p = p[2:]
    return p


def is_junk(p: str) -> bool:
    if p.startswith("__MACOSX/") or p.startswith(".git/"):
        return True
    name = p.rsplit("/", 1)[-1]
    return name in {".DS_Store", "Thumbs.db", "desktop.ini"} or name.startswith("._") or name.endswith(".tmp")


def strip_bom(raw: bytes) -> str:
    return raw.decode("utf-8-sig")


def validate_vpack(path: Path) -> tuple[list[str], list[str], dict]:
    errors: list[str] = []
    warnings: list[str] = []
    summary: dict = {"file": str(path)}

    if not path.exists():
        return [f"文件不存在: {path}"], warnings, summary
    if not zipfile.is_zipfile(path):
        return [f"不是有效的 ZIP/VPACK 归档: {path}"], warnings, summary

    with zipfile.ZipFile(path, "r") as zf:
        infos = zf.infolist()
        if len(infos) > MAX_ENTRIES:
            errors.append(f"条目数超出上限 ({len(infos)} > {MAX_ENTRIES})")
            return errors, warnings, summary

        valid: list[tuple[str, zipfile.ZipInfo]] = []
        for info in infos:
            if info.is_dir():
                continue
            np = norm_path(info.filename)
            if is_junk(np):
                warnings.append(f"包含可忽略系统文件: {np}")
                continue
            if np.startswith("/") or ":" in np or "\x00" in np or ".." in np.split("/"):
                errors.append(f"安全拦截：非法路径 {np}")
                continue
            if ((info.external_attr >> 16) & 0xF000) == 0xA000:
                errors.append(f"安全拦截：包含符号链接 {np}")
                continue
            valid.append((np, info))

        if errors:
            return errors, warnings, summary

        root_prefix = ""
        has_root = any(p.lower() == "manifest.json" for p, _ in valid)
        if not has_root:
            tops = {p.split("/", 1)[0] for p, _ in valid if "/" in p}
            if len(tops) == 1:
                cand = next(iter(tops))
                if any(p.lower() == f"{cand.lower()}/manifest.json" for p, _ in valid):
                    root_prefix = cand
                    warnings.append(f"检测到单层嵌套目录 '{cand}/'（客户端兼容，建议扁平打包）")

        def strip_p(p: str) -> str:
            if root_prefix and p.lower().startswith(root_prefix.lower() + "/"):
                return p[len(root_prefix) + 1 :]
            return p

        by_rel = {strip_p(p).lower(): (strip_p(p), info) for p, info in valid}

        total_uncompressed = 0
        for rel_lower, (rel_orig, info) in by_rel.items():
            ext = Path(rel_lower).suffix
            is_allowed = (
                rel_lower in {"manifest.json", "script.json"}
                or rel_lower in ALLOWED_COVER_NAMES
                or ext in ALLOWED_AUDIO_EXTS
            )
            if not is_allowed:
                errors.append(f"安全拦截：包含非白名单文件 {rel_orig}")
                continue
            if info.file_size > COMPRESSION_RATIO_MIN_BYTES and info.compress_size > 0:
                if (info.file_size / info.compress_size) > MAX_COMPRESSION_RATIO:
                    errors.append(f"安全拦截：文件压缩比异常（疑似压缩炸弹） {rel_orig}")
                    continue
            if rel_lower in ALLOWED_COVER_NAMES and info.file_size > MAX_COVER_BYTES:
                errors.append(f"封面文件超过 10 MiB 上限: {rel_orig}")
                continue
            total_uncompressed += max(0, info.file_size)
            if total_uncompressed > MAX_TOTAL_BYTES:
                errors.append("安全拦截：语音包总解压体积超过 2 GiB 上限")
                break
        if errors:
            return errors, warnings, summary

        if "manifest.json" not in by_rel:
            errors.append("缺少必填文件 manifest.json")
        if "script.json" not in by_rel:
            errors.append("缺少必填文件 script.json")
        if errors:
            return errors, warnings, summary

        m_info = by_rel["manifest.json"][1]
        s_info = by_rel["script.json"][1]
        if m_info.file_size > MAX_MANIFEST_BYTES:
            errors.append("manifest.json 超过 1 MiB 上限")
        if s_info.file_size > MAX_SCRIPT_BYTES:
            errors.append("script.json 超过 32 MiB 上限")
        if errors:
            return errors, warnings, summary

        manifest = json.loads(strip_bom(zf.read(m_info)))
        script = json.loads(strip_bom(zf.read(s_info)))

        for req in ("schema_version", "pack_id", "game_id", "chapter_id", "title", "language"):
            if req not in manifest or manifest[req] in (None, ""):
                errors.append(f"manifest.json 缺少必填字段: {req}")

        pid = str(manifest.get("pack_id", ""))
        if pid and (not PACK_ID_RE.match(pid) or ".." in pid or pid.endswith(".")):
            errors.append(f"pack_id 不符合规范正则: {pid}")

        lines = script.get("lines", [])
        if not isinstance(lines, list) or len(lines) == 0:
            errors.append("script.json 缺少有效的 lines 数组")

        audio_dir = norm_path(str(manifest.get("audio_dir", "audio"))).strip("/")
        missing_audio = 0
        voiced = 0
        for ln in lines:
            if ln.get("skip"):
                continue
            aud = ln.get("audio")
            candidates = []
            if aud:
                an = norm_path(str(aud))
                candidates.append(an.lower())
                if "/" not in an:
                    candidates.append(f"{audio_dir}/{an}".lower())
            lid = str(ln.get("id", ""))
            candidates.extend([f"{audio_dir}/{lid}.opus".lower(), f"{audio_dir}/{lid}.wav".lower()])

            hit = next((c for c in candidates if c in by_rel), None)
            if hit:
                if by_rel[hit][1].file_size == 0:
                    errors.append(f"音频文件为空: {hit}")
                elif by_rel[hit][1].file_size > MAX_AUDIO_BYTES:
                    errors.append(f"音频文件超过 50 MiB: {hit}")
                else:
                    voiced += 1
            else:
                missing_audio += 1

        if missing_audio > 0:
            warnings.append(f"有 {missing_audio} 句 NPC 台词尚未包含音频文件")

        summary.update({
            "pack_id": pid,
            "title": manifest.get("title"),
            "game_id": manifest.get("game_id"),
            "version": manifest.get("version", "1.0.0"),
            "license": manifest.get("license", ""),
            "voice_policy": manifest.get("voice_policy", ""),
            "min_client_version": manifest.get("min_client_version", ""),
            "total_lines": len(lines),
            "voiced_lines": voiced,
            "missing_audio": missing_audio,
        })

    return errors, warnings, summary


def main() -> int:
    if len(sys.argv) < 2:
        print("用法: python tools/vpack_validate.py <pack.vpack|pack.zip>")
        return 2
    errs, warns, summary = validate_vpack(Path(sys.argv[1]))
    status = "FAIL" if errs else ("PASS_WITH_WARNINGS" if warns else "PASS")
    print(json.dumps({"status": status, "summary": summary, "errors": errs, "warnings": warns}, ensure_ascii=False, indent=2))
    return 1 if errs else 0


if __name__ == "__main__":
    raise SystemExit(main())
