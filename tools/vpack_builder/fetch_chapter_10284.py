#!/usr/bin/env python3
"""
抓取《原神》至冬世界任务《白与黑的变奏舞》（chapter_id=10284，聚所·科洛列夫茨基剧院·其二）
完整中文对话脚本，消歧 ？？？ 说话人，并注入全角色性格与 Qwen3-TTS-12Hz-1.7B-VoiceDesign 声线设定。
输出：workspace/chapter_10284_full_script.json
"""
from __future__ import annotations

import json
import re
import urllib.request
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
RAW_PATH = ROOT / "workspace" / "quest_10284_raw.json"
OUT_PATH = ROOT / "workspace" / "chapter_10284_full_script.json"
API_URL = "https://gi.yatta.moe/api/v2/chs/quest/10284"

# 全角色声线与性格设定（Qwen3-TTS-12Hz-1.7B-VoiceDesign）
# 本任务为无配音世界任务（type=wq），仅跳过玩家选项（旅人/旅行者）与派蒙（保持与 10283 一致）
SPEAKER_PROFILES: dict[str, dict] = {
    "奥黛塔": {
        "skip": False,
        "voice_design_prompt": "20岁出头的清冷优雅年轻女性声音，科洛列夫茨基剧院首席芭蕾舞者。音色清亮如冰湖微澜，略带克制的倔强与隐秘的疲惫感，吐字精致平稳，语速不疾不徐，情绪克制而富有舞台张力。",
        "seed_text": "舞台上的灯光很亮，但真正能看清自己舞步的，往往只有幕布落下后的寂静时刻。",
    },
    "沃雅妮莎": {
        "skip": False,
        "voice_design_prompt": "25岁左右的温润优雅女性女高音嗓音，水精灵出身的剧院主唱。音色柔美富有共鸣与水波般的流动感，中音区温暖通透，语速舒缓从容，关怀中带着清醒的锋芒与洞察力。",
        "seed_text": "舞台不是用来困住天鹅的牢笼，奥黛塔，你比任何人都清楚自己想要跳出怎样的舞步。",
    },
    "桑多涅": {
        "skip": False,
        "voice_design_prompt": "20多岁傲娇冷淡的年轻女性声音，愚人众第七席执行官木偶。音色清脆偏冷，带着居高临下的审视感与轻微的不耐烦，吐字干脆利落，语速略快，句尾常带几分漫不经心的讥诮。",
        "seed_text": "哼，真是无聊的闹剧。如果连这点分寸都拿捏不好，又何必站在聚光灯下面浪费时间？",
    },
    "舒瓦洛夫": {
        "skip": False,
        "voice_design_prompt": "35至40岁左右的男性剧院主持人，嗓音醇厚明亮、吐字圆润清晰，带有标准播音腔的从容感。音调偏中低，语速中等偏稳，句尾微扬展现热情与礼貌，富有舞台仪式感。",
        "seed_text": "各位远道而来的贵宾与剧迷朋友们，欢迎来到科洛列夫茨基剧院开放日，下面有请我们的首席舞者登场。",
    },
    "米提亚": {
        "skip": False,
        "voice_design_prompt": "22岁左右的斯文理性青年男性声音，皇家能源协会研究员。音色清朗干净、偏温和知性，语速平稳有条理，说话礼貌克制，偶有陷入思考时的轻柔停顿。",
        "seed_text": "从能源回路的观测数据来看，这里的波动确实不同寻常，请容我再仔细核对一遍记录。",
    },
    "阿罗夏": {
        "skip": False,
        "voice_design_prompt": "20岁出头的爽朗热血少年男性声音，雪原猎人与嚎叫社成员。音色明亮带有一点风雪历练的粗粝感，语速轻快直率，重音果断，透着真诚与仗义。",
        "seed_text": "雪原上的风可不会等人，既然决定要走这一趟，就趁着天还没黑赶紧出发吧！",
    },
    "瓦列里": {
        "skip": False,
        "voice_design_prompt": "28至32岁的沉稳冷峻青年男性声音，特勤营队长。音色低沉扎实、带有军人的纪律感与克制力，语速稳健有力，吐字清晰干练，令人感到可靠与威严。",
        "seed_text": "行动路线已经确认完毕，保持警惕，有任何异常情况立刻向我汇报。",
    },
    "塔西娅": {
        "skip": False,
        "voice_design_prompt": "20岁出头的年轻女性歌剧演员，音色清澈柔和、略带共鸣感，音调偏中高，语速轻快利落，带有真诚礼貌的清晨问候语气，温暖自然。",
        "seed_text": "早安，奥黛塔小姐！今天的排练厅已经提前点亮灯火了，祝你排练顺利。",
    },
    "剧迷观众": {
        "skip": False,
        "voice_design_prompt": "25岁左右的真诚年轻剧迷声音，音色明亮自然，语速适中略带敬佩与好奇，吐字清晰，像在剧院开放日现场举手提问的观众。",
        "seed_text": "奥黛塔小姐，我一直非常喜欢你在舞台上的演出，请问你是怎么在压力下保持从容的呢？",
    },
    "旁白": {
        "skip": False,
        "voice_design_prompt": "中性克制的叙述者嗓音，音色沉静清润，中音区平稳输出，语速偏慢且留白自然，情绪淡然客观，适合剧情黑屏转场旁白。",
        "seed_text": "夜雪悄然落下，剧院后台的灯火渐渐熄灭，只余下湖面般的寂静在窗外蔓延。",
    },
    "派蒙": {"skip": True, "voice_design_prompt": "", "seed_text": ""},
    "旅人": {"skip": True, "voice_design_prompt": "", "seed_text": ""},
    "旅行者": {"skip": True, "voice_design_prompt": "", "seed_text": ""},
}

TAG_RE = re.compile(r"<[^>]+>")


def clean_tts_text(raw: str) -> str:
    t = TAG_RE.sub("", raw or "")
    t = t.replace("{NICKNAME}", "旅行者").replace("#", "")
    t = re.sub(r"\{[^}]+\}", "", t)
    return t.strip()


def resolve_speaker(quest_id: int, line_id: str, raw_role: str, text: str) -> str:
    role = (raw_role or "").strip()
    if role in ("旅行者", "旅人", "主角", "Player"):
        return "旅人"
    if role == "？？？":
        if line_id in ("770050133", "770110131"):
            return "旁白"
        if quest_id == 77012:
            return "桑多涅"
        if quest_id == 77235:
            # 门外沃雅妮莎与奥黛塔对话：根据语气与首尾交替归位
            if any(k in text for k in ("奥黛塔", "排练", "状态", "休息", "别太勉强")):
                return "沃雅妮莎"
            return "奥黛塔"
        if quest_id in (77236, 77237):
            return "奥黛塔"
        return "旁白"
    if not role:
        return "剧迷观众"
    return role


def walk_dialog_node(node: dict, quest_id: int, quest_title: str, out_lines: list[dict], seen: set[str], key_id: str = "") -> None:
    if not isinstance(node, dict):
        return
    # SingleDialog / MultiDialog entries (line ID is the dict key inside 'items')
    if "text" in node and isinstance(node.get("text"), list) and node.get("type") in ("SingleDialog", "MultiDialog"):
        lid = str(node.get("id") or key_id)
        if not lid:
            return
        raw_role = str(node.get("role", "") or "")
        is_multi = node.get("type") == "MultiDialog"
        for idx, entry in enumerate(node["text"]):
            txt = entry.get("text", "") if isinstance(entry, dict) else str(entry)
            txt = (txt or "").strip()
            if not txt:
                continue
            item_id = lid if idx == 0 else f"{lid}_{idx}"
            if item_id in seen:
                continue
            seen.add(item_id)
            nxt = entry.get("next") if isinstance(entry, dict) else None
            next_ids = [str(nxt)] if nxt else []
            # MultiDialog choices are player options -> mark as 旅人 (skip)
            spk = "旅人" if is_multi else resolve_speaker(quest_id, lid, raw_role, txt)
            skip = SPEAKER_PROFILES.get(spk, {}).get("skip", False)
            out_lines.append({
                "id": item_id,
                "quest_id": quest_id,
                "quest_title": quest_title,
                "speaker": spk,
                "raw_speaker": raw_role,
                "text": txt,
                "tts_text": clean_tts_text(txt),
                "skip": skip,
                "next_ids": next_ids,
                "acting_prompt": "",
            })
        return

    # Recurse into child dicts / lists (story, taskData, items, etc.)
    for k, v in node.items():
        if k in ("text", "next"):
            continue
        if isinstance(v, dict):
            walk_dialog_node(v, quest_id, quest_title, out_lines, seen, key_id=str(k))
        elif isinstance(v, list):
            for el in v:
                if isinstance(el, dict):
                    walk_dialog_node(el, quest_id, quest_title, out_lines, seen)


def main() -> None:
    if not RAW_PATH.exists():
        req = urllib.request.Request(
            API_URL,
            headers={"User-Agent": "Mozilla/5.0 (compatible; VoxQuestBuilder/1.0)"},
        )
        with urllib.request.urlopen(req, timeout=20) as resp:
            raw_bytes = resp.read()
        RAW_PATH.parent.mkdir(parents=True, exist_ok=True)
        RAW_PATH.write_bytes(raw_bytes)
        print(f"[Fetch] Downloaded {len(raw_bytes):,} bytes -> {RAW_PATH}")
    else:
        print(f"[Fetch] Using cached {RAW_PATH}")

    raw = json.loads(RAW_PATH.read_text(encoding="utf-8"))
    data = raw.get("data", raw)
    info = data.get("info", {})
    story_list = data.get("storyList", {})

    lines: list[dict] = []
    seen_ids: set[str] = set()
    quests_meta: list[dict] = []

    def sort_key(k: str):
        try:
            return (0, int(k))
        except ValueError:
            return (1, k)

    for qk in sorted(story_list.keys(), key=sort_key):
        qobj = story_list[qk]
        if not isinstance(qobj, dict):
            continue
        qid = int(qobj.get("id", qk)) if str(qobj.get("id", qk)).isdigit() else 0
        qtitle = qobj.get("title") or info.get("chapterTitle") or "白与黑的变奏舞"
        qdesc = qobj.get("description") or ""
        before = len(lines)
        walk_dialog_node(qobj, qid, qtitle, lines, seen_ids)
        q_lines = lines[before:]
        npc_q = [x for x in q_lines if not x["skip"]]
        quests_meta.append({
            "quest_id": qid,
            "title": qtitle,
            "description": qdesc,
            "total_lines": len(q_lines),
            "npc_voiced_lines": len(npc_q),
            "skipped_lines": len(q_lines) - len(npc_q),
            "total_chars_to_synth": sum(len(x["tts_text"]) for x in npc_q),
        })

    # Build speakers dictionary
    spk_counts = Counter(x["speaker"] for x in lines)
    speakers_out: dict[str, dict] = {}
    for spk, cnt in spk_counts.most_common():
        prof = SPEAKER_PROFILES.get(spk)
        if prof is None:
            prof = {
                "skip": False,
                "voice_design_prompt": "30岁左右自然清晰的至冬居民声音，语速适中，吐字清晰，情绪贴合剧场对话氛围。",
                "seed_text": "听说今晚科洛列夫茨基剧院有一场特别演出，我们早点过去看看吧。",
            }
        speakers_out[spk] = {
            "line_count": cnt,
            "skip": prof["skip"],
            "voice_design_prompt": prof["voice_design_prompt"],
            "seed_text": prof["seed_text"],
        }

    npc_lines = [x for x in lines if not x["skip"]]
    out_doc = {
        "schema_version": "1.1",
        "game_id": "hoyoverse.genshin_impact",
        "chapter_id": 10284,
        "quest_id": None,
        "title": info.get("chapterTitle") or "白与黑的变奏舞",
        "description": "至冬「聚所·科洛列夫茨基剧院」聚所纪事·其二（含 5 大结局分支全量台词）",
        "language": "zh-CN",
        "quests": quests_meta,
        "stats": {
            "total_lines": len(lines),
            "npc_voiced_lines": len(npc_lines),
            "skipped_lines": len(lines) - len(npc_lines),
            "total_chars_to_synth": sum(len(x["tts_text"]) for x in npc_lines),
            "nickname_lines_normalized": sum(1 for x in lines if "{NICKNAME}" in x["text"]),
        },
        "speakers": speakers_out,
        "lines": lines,
    }

    OUT_PATH.write_text(json.dumps(out_doc, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"[Done] Saved {OUT_PATH}")
    print(f"       Total={len(lines)} | Voiced={len(npc_lines)} | Skipped={len(lines)-len(npc_lines)} | Chars={out_doc['stats']['total_chars_to_synth']}")
    for spk, meta in speakers_out.items():
        tag = "SKIP" if meta["skip"] else "VOICE"
        print(f"       - {spk}: {meta['line_count']} ({tag})")


if __name__ == "__main__":
    main()
