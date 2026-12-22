#!/usr/bin/env python3
"""
本地 RTX 4080 SUPER 快速盲听试音脚本（Qwen3-TTS-12Hz-1.7B VoiceDesign -> Base Clone）。
已按零上下文审阅意见加固：
- Windows 控制台 UTF-8 输出保护
- 强制 attn_implementation="sdpa"，无 CUDA 时回退 float32
- ffmpeg -16 LUFS 归一化保留原采样率（-ar）并校验输出合法性
- 种子文件名带 prompt+text 短哈希，防止改设定后误复用旧音色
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
from pathlib import Path

import soundfile as sf
import torch
from qwen_tts import Qwen3TTSModel

ROOT = Path(__file__).resolve().parents[2]
SCRIPT_PATH = ROOT / "workspace" / "chapter_10283_full_script.json"
OUT_DIR = ROOT / "workspace" / "audition" / "qwen3"
TARGET_SPEAKERS = ["索菲亚", "兹梅伊", "瓦西里", "葛列娃", "「屠夫」", "？？？"]


def is_valid_wav(p: Path) -> bool:
    return p.exists() and p.stat().st_size > 2048


def normalize_lufs(wav_path: Path) -> None:
    if not shutil.which("ffmpeg"):
        print("[WARN] 未检测到 ffmpeg，跳过 -16 LUFS 响度归一化。")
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


def safe_token(s: str) -> str:
    return re.sub(r"[^0-9A-Za-z_-]", "_", str(s))


def seed_filename(idx: int, speaker: str, meta: dict) -> str:
    digest = hashlib.sha1(
        f"{speaker}|{meta.get('voice_design_prompt','')}|{meta.get('seed_text','')}".encode("utf-8")
    ).hexdigest()[:8]
    return f"seed_{idx:02d}_{digest}.wav"


def resolve_model_dir(repo_id: str) -> str:
    source = os.environ.get("MODEL_SOURCE", "modelscope").lower()
    if source == "modelscope":
        try:
            from modelscope import snapshot_download
            cache_dir = ROOT / "workspace" / "ms_cache"
            cache_dir.mkdir(parents=True, exist_ok=True)
            print(f"[ModelScope] 下载/加载本地缓存: {repo_id} -> {cache_dir}", flush=True)
            return snapshot_download(repo_id, cache_dir=str(cache_dir))
        except Exception as e:
            print(f"[WARN] ModelScope 加载失败，回退 HuggingFace: {e}", flush=True)
    return repo_id


def pick_sample_lines(data: dict) -> dict[str, list[dict]]:
    picked: dict[str, list[dict]] = {}
    for spk in TARGET_SPEAKERS:
        cand = [
            l for l in data["lines"]
            if l["speaker"] == spk and not l.get("skip") and len(l.get("tts_text") or l.get("text", "")) >= 8
        ]
        with_act = [l for l in cand if l.get("acting_prompt")]
        chosen = []
        if with_act:
            chosen.append(with_act[0])
        for l in cand:
            if l not in chosen:
                chosen.append(l)
            if len(chosen) >= 2:
                break
        picked[spk] = chosen
    return picked


def main() -> None:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if hasattr(sys.stderr, "reconfigure"):
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")

    OUT_DIR.mkdir(parents=True, exist_ok=True)
    if not shutil.which("sox"):
        print("[WARN] 未检测到 sox.exe，如 qwen-tts 某些路径报错可通过 winget/scoop 安装 SoX。")
    print(f"[Audition] HF_ENDPOINT={os.environ.get('HF_ENDPOINT', 'default')}")

    data = json.loads(SCRIPT_PATH.read_text(encoding="utf-8"))
    samples = pick_sample_lines(data)

    has_cuda = torch.cuda.is_available()
    device = "cuda:0" if has_cuda else "cpu"
    dtype = (torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16) if has_cuda else torch.float32
    print(f"[Audition] Device={device}, dtype={dtype}, attn=sdpa")
    torch.manual_seed(42)
    if has_cuda:
        torch.cuda.manual_seed_all(42)

    t0 = time.time()
    seed_map: dict[str, Path] = {}
    manifest_items = []

    seed_files = {
        spk: OUT_DIR / seed_filename(idx, spk, data["speakers"][spk])
        for idx, spk in enumerate(TARGET_SPEAKERS)
    }
    need_seeds = [spk for spk, p in seed_files.items() if not is_valid_wav(p)]
    if need_seeds:
        print(f"[1/2] 加载 Qwen/Qwen3-TTS-12Hz-1.7B-VoiceDesign 生成 {len(need_seeds)} 个角色基准音色种子...")
        vd_path = resolve_model_dir("Qwen/Qwen3-TTS-12Hz-1.7B-VoiceDesign")
        vd = Qwen3TTSModel.from_pretrained(
            vd_path,
            device_map=device,
            dtype=dtype,
            attn_implementation="sdpa",
        )
        for spk in need_seeds:
            meta = data["speakers"][spk]
            seed_wav = seed_files[spk]
            print(f"  -> 捏音色 [{spk}]: {meta['voice_design_prompt'][:32]}...")
            wavs, sr = vd.generate_voice_design(
                text=meta["seed_text"], language="Chinese", instruct=meta["voice_design_prompt"]
            )
            sf.write(seed_wav, wavs[0], sr)
            normalize_lufs(seed_wav)
        del vd
        gc.collect()
        if has_cuda:
            torch.cuda.synchronize()
            torch.cuda.empty_cache()

    for idx, spk in enumerate(TARGET_SPEAKERS):
        meta = data["speakers"][spk]
        seed_wav = seed_files[spk]
        seed_map[spk] = seed_wav
        info = sf.info(seed_wav)
        manifest_items.append({
            "kind": "seed", "model": "qwen3-tts-1.7b", "speaker": spk, "line_id": f"seed_{idx:02d}",
            "text": meta["seed_text"], "acting_prompt": meta["voice_design_prompt"],
            "file": f"workspace/audition/qwen3/{seed_wav.name}", "duration_sec": round(info.duration, 2),
        })

    print("[2/2] 加载 Qwen/Qwen3-TTS-12Hz-1.7B-Base 锁音色克隆演绎代表台词...")
    base_path = resolve_model_dir("Qwen/Qwen3-TTS-12Hz-1.7B-Base")
    base = Qwen3TTSModel.from_pretrained(
        base_path,
        device_map=device,
        dtype=dtype,
        attn_implementation="sdpa",
    )
    for idx, spk in enumerate(TARGET_SPEAKERS):
        meta = data["speakers"][spk]
        prompt = base.create_voice_clone_prompt(ref_audio=str(seed_map[spk]), ref_text=meta["seed_text"])
        for j, line in enumerate(samples.get(spk, [])):
            out_wav = OUT_DIR / f"line_{idx:02d}_{j}_{safe_token(line['id'])}.wav"
            txt = line.get("tts_text") or line["text"]
            if not is_valid_wav(out_wav):
                print(f"  -> 合成 [{spk}] {line['id']}: {txt[:32]}...")
                wavs, sr = base.generate_voice_clone(text=txt, language="Chinese", voice_clone_prompt=prompt)
                sf.write(out_wav, wavs[0], sr)
                normalize_lufs(out_wav)
            info = sf.info(out_wav)
            manifest_items.append({
                "kind": "line", "model": "qwen3-tts-1.7b", "speaker": spk, "line_id": line["id"],
                "quest_title": line.get("quest_title", ""), "text": txt,
                "acting_prompt": line.get("acting_prompt", ""),
                "file": f"workspace/audition/qwen3/{out_wav.name}", "duration_sec": round(info.duration, 2),
            })

    manifest_path = ROOT / "workspace" / "audition" / "manifest.json"
    manifest_path.parent.mkdir(parents=True, exist_ok=True)
    manifest_path.write_text(
        json.dumps({"generated_at": time.strftime("%Y-%m-%d %H:%M:%S"), "items": manifest_items}, ensure_ascii=False, indent=2),
        encoding="utf-8",
    )
    print(f"[DONE] 试听生成完成，共 {len(manifest_items)} 条音频，耗时 {time.time()-t0:.1f}s -> {manifest_path}")


if __name__ == "__main__":
    main()
