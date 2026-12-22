#!/usr/bin/env python3
"""
《白与黑的变奏舞》（chapter_id=10284）全章节离线配音生产 + .vpack 打包管线。
特性：
- 100% 复用本地 workspace/ms_cache 权重（Qwen3-TTS-12Hz-1.7B-VoiceDesign + Base，零重复下载）
- 断点续跑（已有合法 WAV 自动跳过）
- FFmpeg -16 LUFS 归一化（保持原采样率 -ar）+ 全部完成后自动打包 ZIP_STORED .vpack 并校验
"""
from __future__ import annotations

import gc
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import time
import zipfile
from pathlib import Path

import soundfile as sf
import torch
from qwen_tts import Qwen3TTSModel

ROOT = Path(__file__).resolve().parents[2]
SCRIPT_PATH = ROOT / "workspace" / "chapter_10284_full_script.json"
BUILD_DIR = ROOT / "workspace" / "build_10284"
SEEDS_DIR = BUILD_DIR / "seeds"
WAV_DIR = BUILD_DIR / "wav"
OPUS_DIR = BUILD_DIR / "opus"
RELEASE_DIR = ROOT / "workspace" / "releases"


def is_valid_wav(p: Path) -> bool:
    return p.exists() and p.stat().st_size > 2048


def safe_token(s: str) -> str:
    return re.sub(r"[^0-9A-Za-z_-]", "_", str(s))


def seed_hash(speaker: str, meta: dict) -> str:
    return hashlib.sha1(
        f"{speaker}|{meta.get('voice_design_prompt','')}|{meta.get('seed_text','')}".encode("utf-8")
    ).hexdigest()[:8]


def normalize_lufs(wav_path: Path) -> None:
    if not shutil.which("ffmpeg"):
        return
    try:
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


def resolve_local_or_ms(repo_id: str) -> str:
    cache_dir = ROOT / "workspace" / "ms_cache"
    direct = cache_dir / repo_id.replace("/", os.sep)
    if (direct / "config.json").exists():
        return str(direct)
    from modelscope import snapshot_download
    cache_dir.mkdir(parents=True, exist_ok=True)
    return snapshot_download(repo_id, cache_dir=str(cache_dir))


def package_vpack(data: dict, wav_by_id: dict[str, Path]) -> Path:
    RELEASE_DIR.mkdir(parents=True, exist_ok=True)
    OPUS_DIR.mkdir(parents=True, exist_ok=True)
    has_ffmpeg = bool(shutil.which("ffmpeg"))

    out_script = json.loads(json.dumps(data))
    audio_files: list[tuple[str, Path]] = []

    for line in out_script["lines"]:
        lid = line["id"]
        if lid not in wav_by_id:
            continue
        wav_p = wav_by_id[lid]
        if has_ffmpeg:
            opus_p = OPUS_DIR / f"{safe_token(lid)}.opus"
            if not (opus_p.exists() and opus_p.stat().st_size > 512):
                cmd = [
                    "ffmpeg", "-y", "-hide_banner", "-loglevel", "error",
                    "-i", str(wav_p),
                    "-c:a", "libopus", "-b:a", "48k", "-ac", "1",
                    str(opus_p),
                ]
                subprocess.run(cmd)
            if opus_p.exists() and opus_p.stat().st_size > 512:
                arc = f"audio/{opus_p.name}"
                line["audio"] = arc
                audio_files.append((arc, opus_p))
                continue
        arc = f"audio/{wav_p.name}"
        line["audio"] = arc
        audio_files.append((arc, wav_p))

    vpack_path = RELEASE_DIR / "genshin_chapter_10284_v1.vpack"
    vpack_manifest = {
        "schema_version": "1.0",
        "pack_id": "hoyoverse.genshin_impact.ch10284.zh-cn.qwen3",
        "game_id": data.get("game_id", "hoyoverse.genshin_impact"),
        "chapter_id": data.get("chapter_id", 10284),
        "title": data.get("title", "白与黑的变奏舞"),
        "language": data.get("language", "zh-CN"),
        "model": "Qwen3-TTS-12Hz-1.7B",
        "voiced_lines": len(audio_files),
        "created_at": time.strftime("%Y-%m-%d %H:%M:%S"),
    }

    with zipfile.ZipFile(vpack_path, "w", compression=zipfile.ZIP_STORED) as zf:
        zf.writestr("manifest.json", json.dumps(vpack_manifest, ensure_ascii=False, indent=2))
        zf.writestr("script.json", json.dumps(out_script, ensure_ascii=False, indent=2))
        for arc, src in audio_files:
            zf.write(src, arc)

    return vpack_path


def main() -> None:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if hasattr(sys.stderr, "reconfigure"):
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")

    SEEDS_DIR.mkdir(parents=True, exist_ok=True)
    WAV_DIR.mkdir(parents=True, exist_ok=True)

    data = json.loads(SCRIPT_PATH.read_text(encoding="utf-8"))
    speakers_meta: dict[str, dict] = data["speakers"]
    active_speakers = [
        spk for spk, m in sorted(speakers_meta.items(), key=lambda kv: -kv[1].get("line_count", 0))
        if not m.get("skip")
    ]
    npc_lines = [l for l in data["lines"] if not l.get("skip")]

    has_cuda = torch.cuda.is_available()
    device = "cuda:0" if has_cuda else "cpu"
    dtype = (torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16) if has_cuda else torch.float32
    print(f"[FullBuild 10284] Chapter={data.get('title')} | 角色={len(active_speakers)} | 待配台词={len(npc_lines)}", flush=True)
    print(f"[FullBuild 10284] Device={device}, dtype={dtype}, attn=sdpa", flush=True)

    torch.manual_seed(42)
    if has_cuda:
        torch.cuda.manual_seed_all(42)

    t_start = time.time()

    # Stage 1: 为所有发声角色生成音色种子
    seed_files: dict[str, Path] = {}
    need_seeds: list[tuple[int, str]] = []
    for idx, spk in enumerate(active_speakers):
        meta = speakers_meta[spk]
        h = seed_hash(spk, meta)
        dst = SEEDS_DIR / f"seed_{idx:02d}_{h}.wav"
        if not is_valid_wav(dst):
            need_seeds.append((idx, spk))
        seed_files[spk] = dst

    if need_seeds:
        print(f"[Stage 1/3] 加载 VoiceDesign，为 {len(need_seeds)} 位角色生成音色种子...", flush=True)
        vd_path = resolve_local_or_ms("Qwen/Qwen3-TTS-12Hz-1.7B-VoiceDesign")
        vd = Qwen3TTSModel.from_pretrained(
            vd_path, device_map=device, dtype=dtype, attn_implementation="sdpa"
        )
        for i, (idx, spk) in enumerate(need_seeds, 1):
            meta = speakers_meta[spk]
            dst = seed_files[spk]
            print(f"  [Seed {i}/{len(need_seeds)}] {spk}: {meta['voice_design_prompt'][:28]}...", flush=True)
            wavs, sr = vd.generate_voice_design(
                text=meta["seed_text"], language="Chinese", instruct=meta["voice_design_prompt"]
            )
            sf.write(dst, wavs[0], sr)
            normalize_lufs(dst)
        del vd
        gc.collect()
        if has_cuda:
            torch.cuda.synchronize()
            torch.cuda.empty_cache()
    else:
        print(f"[Stage 1/3] {len(active_speakers)} 位角色种子已全部就绪，跳过 VoiceDesign。", flush=True)

    # Stage 2: 按角色分组全量克隆合成
    lines_by_spk: dict[str, list[dict]] = {s: [] for s in active_speakers}
    for l in npc_lines:
        if l["speaker"] in lines_by_spk:
            lines_by_spk[l["speaker"]].append(l)

    print(f"[Stage 2/3] 加载 Base 模型，开始全量合成 {len(npc_lines)} 句台词...", flush=True)
    base_path = resolve_local_or_ms("Qwen/Qwen3-TTS-12Hz-1.7B-Base")
    base = Qwen3TTSModel.from_pretrained(
        base_path, device_map=device, dtype=dtype, attn_implementation="sdpa"
    )

    wav_by_id: dict[str, Path] = {}
    done = 0
    synthesized_now = 0
    t_synth_start = time.time()

    for spk in active_speakers:
        spk_lines = lines_by_spk[spk]
        if not spk_lines:
            continue
        meta = speakers_meta[spk]
        prompt = None

        for line in spk_lines:
            lid = line["id"]
            txt = (line.get("tts_text") or line["text"]).strip()
            out_wav = WAV_DIR / f"{safe_token(lid)}.wav"

            if not is_valid_wav(out_wav):
                if prompt is None:
                    prompt = base.create_voice_clone_prompt(
                        ref_audio=str(seed_files[spk]), ref_text=meta["seed_text"]
                    )
                wavs, sr = base.generate_voice_clone(
                    text=txt, language="Chinese", voice_clone_prompt=prompt
                )
                sf.write(out_wav, wavs[0], sr)
                normalize_lufs(out_wav)
                synthesized_now += 1

            wav_by_id[lid] = out_wav
            done += 1

            if done % 10 == 0 or done == len(npc_lines):
                elapsed = time.time() - t_synth_start
                avg = elapsed / max(1, synthesized_now) if synthesized_now else 0.0
                rem = len(npc_lines) - done
                eta_min = (rem * avg) / 60.0 if avg > 0 else 0.0
                print(
                    f"  [Progress {done}/{len(npc_lines)}] 当前={spk} | 新合成={synthesized_now} | 均速={avg:.1f}s/句 | 预计剩余={eta_min:.1f}min",
                    flush=True,
                )

    del base
    gc.collect()
    if has_cuda:
        torch.cuda.synchronize()
        torch.cuda.empty_cache()

    # Stage 3: 转码 48kbps Opus 并打包 .vpack + 校验
    print("[Stage 3/3] 正在转码 Opus 并打包单文件 .vpack ...", flush=True)
    vpack_path = package_vpack(data, wav_by_id)
    size_mb = vpack_path.stat().st_size / (1024 * 1024)
    print(
        f"[DONE] 全章配音与打包完成！共 {done} 句台词 + {len(active_speakers)} 角色种子 | 总耗时 {(time.time()-t_start)/60:.1f}min | 产物: {vpack_path} ({size_mb:.2f} MB)",
        flush=True,
    )

    validator = ROOT / "tools" / "vpack_validate.py"
    if validator.exists():
        print("[Validate] Running vpack_validate.py ...", flush=True)
        subprocess.run([sys.executable, str(validator), str(vpack_path)], check=False)


if __name__ == "__main__":
    main()
