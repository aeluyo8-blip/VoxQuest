#!/usr/bin/env python3
"""
VoxQuest（声途）定向重配工具：读取创作者试音工坊导出的 rework_list.json 或 rework_list.csv，
仅重新合成标记为「需重配」的台词，并将新音频原地热替换回 .vpack（其余台词音频字节级无损复用）。

用法示例：
  # 1) 直接读取 JSON 清单（自动使用清单内记录的 vpack_path，也可通过 --vpack 显式指定）
  python tools/vpack_builder/rework_vpack.py --rework workspace/rework_exports/.../rework_list.json

  # 2) 用 Excel / WPS 编辑完 CSV（例如改了 new_tts_text 修正多音字）后直接回炉重配
  python tools/vpack_builder/rework_vpack.py --vpack workspace/releases/xxx.vpack --rework rework_list.csv --seed 108

  # 3) 干跑预览（不加载 GPU 模型，检查清单与目标语音包匹配情况）
  python tools/vpack_builder/rework_vpack.py --vpack workspace/releases/xxx.vpack --rework rework_list.csv --dry-run
"""
from __future__ import annotations

import argparse
import csv
import gc
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
import wave
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def safe_token(s: str) -> str:
    return re.sub(r"[^0-9A-Za-z_-]", "_", str(s))


def seed_hash(speaker: str, meta: dict) -> str:
    return hashlib.sha1(
        f"{speaker}|{meta.get('voice_design_prompt', '')}|{meta.get('seed_text', '')}".encode("utf-8")
    ).hexdigest()[:8]


def is_valid_wav(p: Path) -> bool:
    return p.exists() and p.stat().st_size > 1024


def load_rework_items(rework_path: Path) -> tuple[list[dict], dict]:
    """支持读取 rework_list.json (v1.0/v2.0) 或 rework_list.csv (UTF-8 / UTF-8-BOM)。"""
    suffix = rework_path.suffix.lower()
    if suffix == ".json":
        raw = json.loads(rework_path.read_text(encoding="utf-8-sig"))
        items = []
        for it in raw.get("items", []):
            lid = str(it.get("line_id", "")).strip()
            if not lid:
                continue
            items.append({
                "line_id": lid,
                "speaker": str(it.get("speaker", "")).strip(),
                "note": str(it.get("note") or it.get("review_note") or "").strip(),
                "new_tts_text": str(it.get("new_tts_text", "")).strip(),
                "new_acting_prompt": str(it.get("new_acting_prompt", "")).strip(),
            })
        meta = {
            "pack_id": raw.get("pack_id", ""),
            "vpack_path": raw.get("vpack_path", ""),
        }
        return items, meta

    if suffix == ".csv":
        items = []
        with rework_path.open("r", encoding="utf-8-sig", newline="") as f:
            reader = csv.DictReader(f)
            for row in reader:
                lid = str(row.get("line_id", "")).strip()
                if not lid:
                    continue
                items.append({
                    "line_id": lid,
                    "speaker": str(row.get("speaker", "")).strip(),
                    "note": str(row.get("review_note") or row.get("note") or "").strip(),
                    "new_tts_text": str(row.get("new_tts_text", "")).strip(),
                    "new_acting_prompt": str(row.get("new_acting_prompt", "")).strip(),
                })
        return items, {}

    raise ValueError(f"不支持的清单格式: {rework_path.suffix}（仅支持 .json 或 .csv）")


def normalize_lufs(wav_path: Path) -> None:
    if not shutil.which("ffmpeg"):
        return
    try:
        import soundfile as sf
        orig_sr = sf.info(wav_path).samplerate
    except Exception:
        orig_sr = 24000
    tmp = wav_path.with_suffix(".norm.wav")
    cmd = [
        "ffmpeg", "-y", "-hide_banner", "-loglevel", "error",
        "-i", str(wav_path),
        "-af", "loudnorm=I=-16:TP=-1.5:LRA=11",
        "-ar", str(orig_sr),
        str(tmp),
    ]
    res = subprocess.run(cmd)
    if res.returncode == 0 and is_valid_wav(tmp):
        tmp.replace(wav_path)
    elif tmp.exists():
        tmp.unlink(missing_ok=True)


def encode_to_opus(wav_path: Path, opus_path: Path) -> bool:
    if not shutil.which("ffmpeg"):
        return False
    cmd = [
        "ffmpeg", "-y", "-hide_banner", "-loglevel", "error",
        "-i", str(wav_path),
        "-c:a", "libopus", "-b:a", "48k", "-ac", "1",
        str(opus_path),
    ]
    res = subprocess.run(cmd)
    return res.returncode == 0 and opus_path.exists() and opus_path.stat().st_size > 256


def resolve_local_or_ms(repo_id: str) -> str:
    cache_dir = ROOT / "workspace" / "ms_cache"
    direct = cache_dir / repo_id.replace("/", os.sep)
    if (direct / "config.json").exists():
        return str(direct)
    from modelscope import snapshot_download
    cache_dir.mkdir(parents=True, exist_ok=True)
    return snapshot_download(repo_id, cache_dir=str(cache_dir))


def find_existing_seed(speaker: str, spk_meta: dict, search_dirs: list[Path]) -> Path | None:
    h = seed_hash(speaker, spk_meta)
    for d in search_dirs:
        if not d.exists():
            continue
        for p in d.glob(f"seed_*_{h}.wav"):
            if is_valid_wav(p):
                return p
    return None


def write_mock_wav(out_wav: Path, tag: str) -> None:
    """自动化测试用：生成合法的 24kHz 单声道短 WAV（不依赖 GPU/PyTorch）。"""
    sr = 24000
    n_frames = 2400  # 0.1s
    digest = hashlib.sha1(tag.encode("utf-8")).digest()
    sample_val = int.from_bytes(digest[:2], "little", signed=True) // 8
    frame = int(sample_val).to_bytes(2, "little", signed=True)
    with wave.open(str(out_wav), "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(sr)
        wf.writeframes(frame * n_frames)


def synthesize_rework_lines(
    targets: list[tuple[dict, dict]],
    speakers_meta: dict[str, dict],
    work_dir: Path,
    extra_seed_dirs: list[Path],
    rng_seed: int,
    mock_tts: bool,
) -> dict[str, Path]:
    """合成指定台词，返回 line_id -> 本地 wav/opus 文件路径映射。"""
    wav_dir = work_dir / "wav"
    seeds_dir = work_dir / "seeds"
    wav_dir.mkdir(parents=True, exist_ok=True)
    seeds_dir.mkdir(parents=True, exist_ok=True)

    result_audio: dict[str, Path] = {}

    if mock_tts:
        for line, req in targets:
            lid = line["id"]
            out_wav = wav_dir / f"{safe_token(lid)}.wav"
            txt = req["new_tts_text"] or line.get("tts_text") or line["text"]
            write_mock_wav(out_wav, f"{lid}|{txt}|{rng_seed}")
            result_audio[lid] = out_wav
        return result_audio

    import soundfile as sf
    import torch
    from qwen_tts import Qwen3TTSModel

    has_cuda = torch.cuda.is_available()
    device = "cuda:0" if has_cuda else "cpu"
    dtype = (torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16) if has_cuda else torch.float32

    torch.manual_seed(rng_seed)
    if has_cuda:
        torch.cuda.manual_seed_all(rng_seed)

    by_speaker: dict[str, list[tuple[dict, dict]]] = {}
    for line, req in targets:
        by_speaker.setdefault(line["speaker"], []).append((line, req))

    search_dirs = list(extra_seed_dirs)
    ws_dir = ROOT / "workspace"
    if ws_dir.exists():
        for d in sorted(ws_dir.glob("build_*")):
            if (d / "seeds").is_dir():
                search_dirs.append(d / "seeds")
        if (ws_dir / "audition" / "qwen3").is_dir():
            search_dirs.append(ws_dir / "audition" / "qwen3")

    seed_files: dict[str, Path] = {}
    need_seeds: list[str] = []
    for spk in by_speaker:
        meta = speakers_meta.get(spk) or {}
        found = find_existing_seed(spk, meta, search_dirs)
        if found is not None:
            seed_files[spk] = found
            print(f"  [复用音色种子] {spk} <- {found}", flush=True)
        else:
            dst = seeds_dir / f"seed_{safe_token(spk)}_{seed_hash(spk, meta)}.wav"
            seed_files[spk] = dst
            need_seeds.append(spk)

    if need_seeds:
        print(f"[Rework 1/2] 加载 VoiceDesign，补生成 {len(need_seeds)} 位角色音色种子...", flush=True)
        vd_path = resolve_local_or_ms("Qwen/Qwen3-TTS-12Hz-1.7B-VoiceDesign")
        vd = Qwen3TTSModel.from_pretrained(vd_path, device_map=device, dtype=dtype, attn_implementation="sdpa")
        for spk in need_seeds:
            meta = speakers_meta.get(spk) or {}
            prompt = meta.get("voice_design_prompt") or "自然清晰的中文角色配音声音，吐字清楚，情绪贴合剧情语境。"
            seed_text = meta.get("seed_text") or "请稍等一下，这件事我们得先确认清楚再做决定。"
            wavs, sr = vd.generate_voice_design(text=seed_text, language="Chinese", instruct=prompt)
            sf.write(seed_files[spk], wavs[0], sr)
            normalize_lufs(seed_files[spk])
        del vd
        gc.collect()
        if has_cuda:
            torch.cuda.synchronize()
            torch.cuda.empty_cache()

    print(f"[Rework 2/2] 加载 Base 模型，定向重配 {len(targets)} 句台词（seed={rng_seed}）...", flush=True)
    base_path = resolve_local_or_ms("Qwen/Qwen3-TTS-12Hz-1.7B-Base")
    base = Qwen3TTSModel.from_pretrained(base_path, device_map=device, dtype=dtype, attn_implementation="sdpa")

    done = 0
    for spk, pairs in by_speaker.items():
        meta = speakers_meta.get(spk) or {}
        ref_text = meta.get("seed_text") or "请稍等一下，这件事我们得先确认清楚再做决定。"
        prompt = base.create_voice_clone_prompt(ref_audio=str(seed_files[spk]), ref_text=ref_text)
        for line, req in pairs:
            lid = line["id"]
            txt = (req["new_tts_text"] or line.get("tts_text") or line["text"]).strip()
            out_wav = wav_dir / f"{safe_token(lid)}.wav"
            wavs, sr = base.generate_voice_clone(text=txt, language="Chinese", voice_clone_prompt=prompt)
            sf.write(out_wav, wavs[0], sr)
            normalize_lufs(out_wav)
            result_audio[lid] = out_wav
            done += 1
            print(f"  [Rework {done}/{len(targets)}] {lid} ({spk}): {txt[:30]}", flush=True)

    del base
    gc.collect()
    if has_cuda:
        torch.cuda.synchronize()
        torch.cuda.empty_cache()

    return result_audio


def patch_vpack(
    src_vpack: Path,
    out_vpack: Path,
    rework_items: list[dict],
    seed_dirs: list[Path],
    rng_seed: int,
    dry_run: bool = False,
    mock_tts: bool = False,
) -> dict:
    with zipfile.ZipFile(src_vpack, "r") as zf:
        manifest = json.loads(zf.read("manifest.json").decode("utf-8-sig"))
        script = json.loads(zf.read("script.json").decode("utf-8-sig"))

    lines_by_id = {str(l["id"]): l for l in script.get("lines", [])}
    targets: list[tuple[dict, dict]] = []
    missing_ids: list[str] = []

    for req in rework_items:
        lid = req["line_id"]
        line = lines_by_id.get(lid)
        if line is None:
            missing_ids.append(lid)
            continue
        targets.append((line, req))

    summary = {
        "source_vpack": str(src_vpack),
        "output_vpack": str(out_vpack),
        "requested": len(rework_items),
        "matched": len(targets),
        "missing_ids": missing_ids,
        "dry_run": dry_run,
    }

    if dry_run or not targets:
        return summary

    with tempfile.TemporaryDirectory(prefix="voxquest_rework_") as tmp_dir:
        tmp_path = Path(tmp_dir)
        generated_wavs = synthesize_rework_lines(
            targets=targets,
            speakers_meta=script.get("speakers", {}),
            work_dir=tmp_path,
            extra_seed_dirs=seed_dirs,
            rng_seed=rng_seed,
            mock_tts=mock_tts,
        )

        # 准备替换映射：arc_name -> bytes，同时记录需要移除的旧音频路径
        replaced_arcs: dict[str, bytes] = {}
        removed_arcs: set[str] = set()
        opus_dir = tmp_path / "opus"
        opus_dir.mkdir(parents=True, exist_ok=True)

        for line, req in targets:
            lid = str(line["id"])
            wav_p = generated_wavs[lid]
            old_arc = line.get("audio")

            if req["new_tts_text"]:
                line["tts_text"] = req["new_tts_text"]
            if req["new_acting_prompt"]:
                line["acting_prompt"] = req["new_acting_prompt"]

            opus_p = opus_dir / f"{safe_token(lid)}.opus"
            if (not mock_tts) and encode_to_opus(wav_p, opus_p):
                new_arc = f"audio/{opus_p.name}"
                new_bytes = opus_p.read_bytes()
            else:
                new_arc = f"audio/{wav_p.name}"
                new_bytes = wav_p.read_bytes()

            if old_arc and old_arc != new_arc:
                removed_arcs.add(old_arc)
            line["audio"] = new_arc
            replaced_arcs[new_arc] = new_bytes

        manifest["reworked_at"] = time.strftime("%Y-%m-%d %H:%M:%S")
        manifest["reworked_lines"] = [str(l["id"]) for l, _ in targets]

        out_vpack.parent.mkdir(parents=True, exist_ok=True)
        tmp_out = out_vpack.with_suffix(".vpack.tmp")

        with zipfile.ZipFile(src_vpack, "r") as zin, zipfile.ZipFile(tmp_out, "w", compression=zipfile.ZIP_STORED) as zout:
            zout.writestr("manifest.json", json.dumps(manifest, ensure_ascii=False, indent=2))
            zout.writestr("script.json", json.dumps(script, ensure_ascii=False, indent=2))
            written = {"manifest.json", "script.json"}

            for info in zin.infolist():
                name = info.filename
                if name in written or name in removed_arcs or name in replaced_arcs:
                    continue
                zout.writestr(name, zin.read(info))
                written.add(name)

            for arc, data_bytes in replaced_arcs.items():
                zout.writestr(arc, data_bytes)

        tmp_out.replace(out_vpack)

    return summary


def main() -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if hasattr(sys.stderr, "reconfigure"):
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")

    parser = argparse.ArgumentParser(description="VoxQuest 定向重配工具（根据 rework_list.json / .csv 原地热替换 .vpack）")
    parser.add_argument("--rework", required=True, help="导出的 rework_list.json 或 rework_list.csv 路径")
    parser.add_argument("--vpack", default="", help="目标 .vpack 路径（省略时自动读取 JSON 中的 vpack_path）")
    parser.add_argument("--out", default="", help="输出 .vpack 路径（默认 <原名>_reworked.vpack）")
    parser.add_argument("--in-place", action="store_true", help="直接覆盖原 .vpack（自动先做 .bak 备份）")
    parser.add_argument("--seeds-dir", action="append", default=[], help="额外音色种子目录（可多次传入）")
    parser.add_argument("--seed", type=int, default=108, help="随机种子（默认 108，与初版 42 错开以获得新演绎）")
    parser.add_argument("--dry-run", action="store_true", help="仅校验清单与台词匹配，不执行推理与写入")
    parser.add_argument("--mock-tts", action="store_true", help="自动化测试用：生成短静音/测试 WAV 而不加载 GPU 模型")
    args = parser.parse_args()

    rework_path = Path(args.rework).resolve()
    if not rework_path.exists():
        print(f"[ERROR] 找不到待重配清单: {rework_path}", file=sys.stderr)
        return 2

    items, meta = load_rework_items(rework_path)
    if not items:
        print("[INFO] 清单中没有任何待重配台词，已退出。")
        return 0

    vpack_str = args.vpack.strip() or str(meta.get("vpack_path", "")).strip()
    if not vpack_str:
        print("[ERROR] 未指定 --vpack，且清单中未包含 vpack_path。", file=sys.stderr)
        return 2

    src_vpack = Path(vpack_str).resolve()
    if not src_vpack.exists():
        print(f"[ERROR] 找不到目标语音包: {src_vpack}", file=sys.stderr)
        return 2

    if args.in_place:
        out_vpack = src_vpack
        if not args.dry_run:
            bak = src_vpack.with_suffix(".vpack.bak")
            shutil.copy2(src_vpack, bak)
            print(f"[BACKUP] 已备份原包至: {bak}", flush=True)
    elif args.out.strip():
        out_vpack = Path(args.out).resolve()
    else:
        out_vpack = src_vpack.with_name(f"{src_vpack.stem}_reworked{src_vpack.suffix}")

    summary = patch_vpack(
        src_vpack=src_vpack,
        out_vpack=out_vpack,
        rework_items=items,
        seed_dirs=[Path(p).resolve() for p in args.seeds_dir],
        rng_seed=args.seed,
        dry_run=args.dry_run,
        mock_tts=args.mock_tts,
    )
    print(json.dumps(summary, ensure_ascii=False, indent=2), flush=True)

    if not args.dry_run and summary["matched"] > 0:
        validator = ROOT / "tools" / "vpack_validate.py"
        if validator.exists():
            res = subprocess.run([sys.executable, str(validator), str(out_vpack)], capture_output=True, text=True)
            print("[VALIDATE]", res.stdout.strip(), flush=True)
            if res.returncode != 0:
                print("[VALIDATE_ERR]", res.stderr.strip(), file=sys.stderr)
                return res.returncode

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
