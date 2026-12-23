#!/usr/bin/env python3
"""
《明日方舟》主线 15-1《过去与现在的终点》（level_st_15-01.txt）离线配音生产 + .vpack 打包管线。
特性：
- 直接解析官方 ArknightsGameData 原始剧本（workspace/arknights_15_1_raw.txt）
- 覆盖全部底部对话框台词（10 位角色对话 + 旁白叙述），自动过滤纯省略号/动作描写并剥离朗读用括号舞台提示
- 100% 复用本地 workspace/ms_cache 权重（零重复下载）
- 断点续跑（已有合法 WAV 自动跳过）+ FFmpeg -16 LUFS 归一化 + 48kbps Opus 打包
- 打包完成后自动调用 tools/vpack_validate.py 校验产物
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
from collections import Counter
from pathlib import Path

import soundfile as sf
import torch
from qwen_tts import Qwen3TTSModel

ROOT = Path(__file__).resolve().parents[2]
RAW_SCRIPT_PATH = ROOT / "workspace" / "arknights_15_1_raw.txt"
SCRIPT_PATH = ROOT / "workspace" / "arknights_15_1_full_script.json"
BUILD_DIR = ROOT / "workspace" / "build_arknights_15_1"
SEEDS_DIR = BUILD_DIR / "seeds"
WAV_DIR = BUILD_DIR / "wav"
OPUS_DIR = BUILD_DIR / "opus"
RELEASE_DIR = ROOT / "workspace" / "releases"
VPACK_NAME = "arknights_15_1_v1.vpack"

SPEAKER_VOICE_SPECS: dict[str, dict[str, str]] = {
    "坚强的感染者": {
        "voice_design_prompt": "清澈温柔而坚定的年轻女性声音，略带一丝疲惫与虔诚的怜悯，语速平和自然，吐字清晰，透着历经苦难却依然善良的韧性。",
        "seed_text": "不用担心我，修士们教会了我很多避开危险的办法。只要能再多救一个人，任何一个人，我都愿意试一试。",
    },
    "疲惫的伤员": {
        "voice_design_prompt": "低沉略带沙哑的中年男性军人声音，透着负伤后的疲惫与沧桑，但语气温厚坦然、重情重义，带着父亲般的柔和与豁达。",
        "seed_text": "有你帮忙治疗，我已经能走动路了。无论如何，谢谢你，孩子，这片战场还能遇到你这样的好心人真不容易。",
    },
    "主教": {
        "voice_design_prompt": "慈祥沉稳的老年男性声音，嗓音温润厚重、富有共鸣，语速舒缓从容，像河畔教堂里娓娓道来的长者，饱含智慧与抚慰人心的力量。",
        "seed_text": "信仰不在经文上，也不在祷告词和赞美诗当中，而是在我们的生命里，在心脏每一次律动与一呼一吸之中。",
    },
    "兴奋的军人": {
        "voice_design_prompt": "洪亮干脆的年轻男性士兵声音，充满干劲与自信，语速偏快而利落，带着前线胜利在望时的昂扬与直率。",
        "seed_text": "请相信，这场混乱马上就会结束了。我们小队刚刚收到消息，得立刻赶往西部大堂的前线阵地支援！",
    },
    "特雷西斯": {
        "voice_design_prompt": "极具威严与压迫感的成熟男性声音，低沉冷峻、磁性沉稳，吐字克制而有力，带着统帅千军、直面命运的决绝与孤高。",
        "seed_text": "一如过往，你为我指引方向，我的剑会开辟前路。最后这段路，我会亲自替你走完，绝不食言。",
    },
    "整合运动成员": {
        "voice_design_prompt": "冷静务实的成年男性声音，略带风霜感，语调克制温和却不失关切，像久经战火的同伴在临别前认真叮嘱。",
        "seed_text": "放心吧，那个孩子我们会照顾好的。这些抑制剂和防护装备我留给你，外面的局势很危险，你自己多加小心。",
    },
    "满脸厌恶的孩子": {
        "voice_design_prompt": "嗓音清脆略带倔强的少年声音，语气起初带着防备与不情愿，说话干脆直接，但骨子里仍守着答应别人的承诺。",
        "seed_text": "我答应过帮你忙，刚才情况太突然，我也没有别的地方能藏他了，跟我来吧。",
    },
    "恐惧的孩子": {
        "voice_design_prompt": "胆怯细弱的孩童声音，带着明显的紧张与不安，语速稍急且有些结巴，透着小心翼翼的歉意与脆弱。",
        "seed_text": "对、对不起，我不是故意的，我以前很少接触外面的人，我会乖乖躲在这里不发出声音的。",
    },
    "沉默的孩子": {
        "voice_design_prompt": "安静沉闷的少年声音，语调平淡简短、缺乏起伏，带着与年龄不符的冷静与疏离感。",
        "seed_text": "外面的士兵随时可能搜到这里，他不能继续留在这里，你得尽快带他离开。",
    },
    "阿米娅": {
        "voice_design_prompt": "清亮柔和的少女声音，语气温柔诚挚而带着沉静的责任感，语速平稳，在悲伤与凝重中依然保持着温柔的坚定。",
        "seed_text": "博士，这段时间我们已经见过太多离去的人了。我们走吧，该去面对最后的一切，结束这场战争了。",
    },
    "旁白": {
        "voice_design_prompt": "低沉克制、富有电影叙事感的中性偏低沉成年人旁白声音，吐字清晰温润，节奏从容沉静，适合文学性与史诗感兼具的剧情叙述。",
        "seed_text": "远处炮火正响，小小的身影穿过废墟与烟尘，继续向着天际线上的那座城市静静前行。",
    },
}


def is_valid_wav(p: Path) -> bool:
    return p.exists() and p.stat().st_size > 2048


def safe_token(s: str) -> str:
    return re.sub(r"[^0-9A-Za-z_-]", "_", str(s))


def seed_hash(speaker: str, meta: dict) -> str:
    return hashlib.sha1(
        f"{speaker}|{meta.get('voice_design_prompt', '')}|{meta.get('seed_text', '')}".encode("utf-8")
    ).hexdigest()[:8]


def make_match_key(text: str) -> str:
    s = re.sub(r"\{[^}]*\}", "", text)
    s = re.sub(r"<[^>]*>", "", s)
    s = re.sub(r"[^\w\u4e00-\u9fff]", "", s)
    return s


def clean_tts_text(text: str) -> str:
    # 剥离如（小声）、（快速地点头）等中文/英文括号舞台提示，避免 TTS 直接念出动作说明
    t = re.sub(r"[（(][^）)]{1,12}[）)]", "", text).strip()
    t = re.sub(r"\{@nickname\}", "博士", t)
    return t


def parse_arknights_raw(raw_path: Path) -> dict:
    raw_lines = raw_path.read_text(encoding="utf-8-sig").splitlines()
    entries: list[dict] = []
    idx = 0

    for line_no, raw in enumerate(raw_lines, 1):
        s = raw.strip()
        if not s or s.startswith("//"):
            continue

        m = re.match(r'^\[name="([^"]*)"\]\s*(.*)$', s)
        if m:
            speaker = m.group(1).strip() or "旁白"
            text = m.group(2).strip()
        elif not s.startswith("["):
            speaker = "旁白"
            text = s
        else:
            continue

        idx += 1
        tts_text = clean_tts_text(text)
        eff_tts = re.sub(r"[^\w\u4e00-\u9fff]", "", tts_text)
        skip = len(eff_tts) == 0

        entries.append({
            "id": f"ak_1501_{idx:04d}",
            "step_id": 150101,
            "step_title": "15-1 过去与现在的终点",
            "speaker": speaker,
            "is_black_screen": False,
            "raw_text": text,
            "text": text,
            "tts_text": tts_text if not skip else "",
            "match_key": make_match_key(text),
            "next_ids": [],
            "emotion": "neutral",
            "skip": skip,
            "quest_id": 1501,
            "quest_title": "15-1 过去与现在的终点",
            "acting_prompt": "",
        })

    for i in range(len(entries) - 1):
        entries[i]["next_ids"] = [entries[i + 1]["id"]]

    spk_counts = Counter(e["speaker"] for e in entries if not e["skip"])
    speakers_meta: dict[str, dict] = {}
    for spk, cnt in spk_counts.most_common():
        spec = SPEAKER_VOICE_SPECS.get(spk)
        if spec is None:
            spec = {
                "voice_design_prompt": "自然清晰的中文剧情配音声音，吐字清楚，情绪贴合废土战场语境。",
                "seed_text": "前方的路还很长，无论发生什么，我们都必须坚持走下去。",
            }
        speakers_meta[spk] = {
            "line_count": cnt,
            "skip": False,
            "voice_design_prompt": spec["voice_design_prompt"],
            "seed_text": spec["seed_text"],
        }

    voiced_lines = [e for e in entries if not e["skip"]]
    total_chars = sum(len(re.sub(r"[^\w\u4e00-\u9fff]", "", e["tts_text"])) for e in voiced_lines)

    return {
        "schema_version": "1.1",
        "game_id": "hypergryph.arknights",
        "chapter_id": 1501,
        "quest_id": 1501,
        "title": "15-1 过去与现在的终点",
        "description": "主线第15章《离解复合》开篇纯剧情关（level_st_15-01），含角色对话与旁白叙述。",
        "language": "zh-CN",
        "quests": [
            {
                "quest_id": 1501,
                "title": "15-1 过去与现在的终点",
                "description": "伦蒂尼姆外围战场、无名避难所与源石内化宇宙开篇剧情。",
                "total_lines": len(entries),
                "npc_voiced_lines": len(voiced_lines),
                "skipped_lines": len(entries) - len(voiced_lines),
                "total_chars_to_synth": total_chars,
            }
        ],
        "stats": {
            "total_lines": len(entries),
            "npc_voiced_lines": len(voiced_lines),
            "skipped_lines": len(entries) - len(voiced_lines),
            "total_chars_to_synth": total_chars,
        },
        "speakers": speakers_meta,
        "lines": entries,
    }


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

    vpack_path = RELEASE_DIR / VPACK_NAME
    vpack_manifest = {
        "schema_version": "1.0",
        "pack_id": "hypergryph.arknights.ep15_1.zh-cn.qwen3",
        "game_id": "hypergryph.arknights",
        "chapter_id": 1501,
        "title": "明日方舟 15-1 过去与现在的终点",
        "language": "zh-CN",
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

    data = parse_arknights_raw(RAW_SCRIPT_PATH)
    SCRIPT_PATH.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")

    speakers_meta: dict[str, dict] = data["speakers"]
    active_speakers = [
        spk for spk, m in sorted(speakers_meta.items(), key=lambda kv: -kv[1].get("line_count", 0))
        if not m.get("skip")
    ]
    npc_lines = [l for l in data["lines"] if not l.get("skip")]

    has_cuda = torch.cuda.is_available()
    device = "cuda:0" if has_cuda else "cpu"
    dtype = (torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16) if has_cuda else torch.float32
    print(
        f"[ArknightsBuild] Stage={data['title']} | 角色={len(active_speakers)} | 待配台词={len(npc_lines)} | 有效字数={data['stats']['total_chars_to_synth']}",
        flush=True,
    )
    print(f"[ArknightsBuild] Device={device}, dtype={dtype}, attn=sdpa", flush=True)

    torch.manual_seed(42)
    if has_cuda:
        torch.cuda.manual_seed_all(42)

    t_start = time.time()

    # Stage 1: 生成音色种子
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

    # Stage 2: 按角色批量合成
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

            if done % 5 == 0 or done == len(npc_lines):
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

    # Stage 3: 打包 + 校验
    print("[Stage 3/3] 正在转码 Opus 并打包单文件 .vpack ...", flush=True)
    vpack_path = package_vpack(data, wav_by_id)
    size_mb = vpack_path.stat().st_size / (1024 * 1024)
    print(
        f"[DONE] 15-1 配音与打包完成！共 {done} 句台词 + {len(active_speakers)} 角色种子 | 总耗时 {(time.time() - t_start) / 60:.1f}min | 产物: {vpack_path} ({size_mb:.2f} MB)",
        flush=True,
    )

    val_res = subprocess.run(
        [sys.executable, str(ROOT / "tools" / "vpack_validate.py"), str(vpack_path)],
        capture_output=True,
        text=True,
    )
    print("[VALIDATE]", val_res.stdout.strip(), flush=True)
    if val_res.returncode != 0:
        print("[VALIDATE_ERR]", val_res.stderr.strip(), flush=True)


if __name__ == "__main__":
    main()
