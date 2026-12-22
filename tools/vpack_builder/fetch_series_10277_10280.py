#!/usr/bin/env python3
"""
抓取《原神》至冬纯 NPC 大型世界任务四部曲《晶流与石箱的古歌谣》（10277-10280）全量中文台词：
  - 10277: 长峡深处的晶石城（第一章）
  - 10278: 先使大地张开裂口（第二章）
  - 10279: 遗留悲响的旧街（第三章）
  - 10280: 映向仇雠的镜影（终章）
合并输出统一全剧本 workspace/series_10277_10280_full_script.json，全四章共享同一套角色音色种子。
"""
from __future__ import annotations

import json
import re
import urllib.request
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT_PATH = ROOT / "workspace" / "series_10277_10280_full_script.json"
CHAPTER_IDS = [10277, 10278, 10279, 10280]

SPEAKER_PROFILES: dict[str, dict] = {
    "格林": {
        "skip": False,
        "voice_design_prompt": "22岁左右的机敏青年男性声音，至冬水文调查员。音色清亮干脆、略带直爽与轻微的吐槽感，语速中等偏快，吐字利落有条理，充满好奇心与行动力。",
        "seed_text": "运输局在哪呢，科什金？你说过你对这里可和家一样熟悉，待会儿可得在前面带路。",
    },
    "科什金": {
        "skip": False,
        "voice_design_prompt": "48岁左右的沧桑中年男性声音，新基捷城老工头。嗓音浑厚略带微哑与岁月颗粒感，语速稳重偏慢，重情义而克制，言语间常带着对矿工兄弟们的牵挂与叹息。",
        "seed_text": "唉，矿道底下变化太快了，大家跟紧我的脚步，千万别走散在漆黑的岔路里。",
    },
    "斯露德": {
        "skip": False,
        "voice_design_prompt": "20岁出头的清丽坚定年轻女性声音，矮灵大公之女斯露德殿下。音色清澈温润又不失王室教养与克制力，吐字端庄平稳，语气中藏着温柔的悲悯与面对灾厄时的决绝。",
        "seed_text": "至少从我有记忆以来，新基捷城从未发生过这样的灾变，我必须亲自去看看真相。",
    },
    "烁晶之人": {
        "skip": False,
        "voice_design_prompt": "冷峻傲慢的神秘反派女性偏中低音色，带着非人的冰冷感与微弱回响张力。语速从容低沉，咬字锐利而充满压迫感与讥讽，宛如晶石碰撞般清冽森寒。",
        "seed_text": "看来萨杜诺娃没能做好她该做的事，竟然放任两只不请自来的老鼠闯进了我的庭院。",
    },
    "皮亚特金": {
        "skip": False,
        "voice_design_prompt": "30岁左右的朴实青年男性矿工声音，音色自然敦厚、略带疲惫与劫后余生的喘息感，语速适中接地气，说话实在热心。",
        "seed_text": "我没事，只是出矿的时候稍微被碎石砸到了一下，歇一会儿就已经好很多了。",
    },
    "萨杜诺娃": {
        "skip": False,
        "voice_design_prompt": "32岁左右的冷厉干练成熟御姐女声，王宫亲卫队长。音色偏中低、冷静锐利、极具纪律感与城府，语速沉稳果断，自带不容置疑的威压。",
        "seed_text": "嗯？我记得我已经将这处入口彻底封禁了才对，怎么还会有人擅自闯进来？",
    },
    "旁白": {
        "skip": False,
        "voice_design_prompt": "沉静克制的中性叙述者嗓音，中音区清润平稳，语速偏慢且留白自然，情绪客观淡然，适合剧情黑屏转场与信息记录旁白。",
        "seed_text": "对照签到名单与矿区记录后，所有可能受困的矿工位置都被逐一标记在了手册之中。",
    },
    "恰罗杰娃": {
        "skip": False,
        "voice_design_prompt": "24岁左右的爽朗幽默年轻女性声音，矿区研究员。音色明亮清脆、语调轻快带点笑意，即便身处险境也能从容自嘲，吐字活泼自然。",
        "seed_text": "没事，就是差点被魔物袭击，刚才还在想要是留在这儿，一万年后会不会变成化石呢。",
    },
    "受困的矮灵": {
        "skip": False,
        "voice_design_prompt": "20多岁急切虚弱的年轻男性矿工声音，音色略显沙哑紧绷，语速稍快带着劫后求生的激动与焦急，语气真实迫切。",
        "seed_text": "总算有人来了！老工头，塌方把前面的路全堵死了，快拉我们一把！",
    },
    "实验者的手记": {
        "skip": False,
        "voice_design_prompt": "45岁左右的深沉学者男性独白嗓音，音色低沉克制、带着岁月沉淀的执念与隐秘的疲惫，语速缓慢沉稳，吐字清晰有历史厚重感。",
        "seed_text": "阿尔维斯已经太老了，他开始害怕，甚至开始怀疑自己，即便他已坐拥独一无二的力量。",
    },
    "卢宁": {
        "skip": False,
        "voice_design_prompt": "20岁出头的内向怯懦青年男性声音，音色偏轻偏软、略带紧张时的微弱颤抖与结巴停顿，语速犹豫小心，显得腼腆又善良。",
        "seed_text": "咦、吓到你们了吗？抱歉，我不太会说话，所以这种安静幽暗的矿洞才比较适合我。",
    },
    "「灰眸」": {
        "skip": False,
        "voice_design_prompt": "冷静空灵的无情绪中性电子播报质感声音，音色清冽平滑、极度克制而精准，语速均匀稳定，像古老精密遗迹装置发出的提示音。",
        "seed_text": "前方区域检测到高浓度影域波动，建议立刻调整行进路线，小心前行。",
    },
    "克尼亚什娜": {
        "skip": False,
        "voice_design_prompt": "22岁左右的温和细心年轻女性矮灵声音，音色柔和清甜、略带担忧与好奇，语速舒缓自然，给人亲切善良的感觉。",
        "seed_text": "真是奇怪，昨天这里还一切正常，怎么一夜之间突然长出来了这么多黑晶石？",
    },
    "拉普捷夫": {
        "skip": False,
        "voice_design_prompt": "40岁左右的憨厚务实中年男性矿工声音，音色低沉宽厚、朴实诚恳，语速平稳不急躁，透着老实人的可靠感。",
        "seed_text": "那倒不是，科什金，萨杜诺娃这段时间确实是很认真地在各个矿点记录着什么。",
    },
    "克留科夫": {
        "skip": False,
        "voice_design_prompt": "32岁左右的沉稳干练青年男性矿区巡守声音，音色扎实清晰、语气客观冷静，语速适中，吐字干净利落。",
        "seed_text": "我亲眼看见她核对完名单之后，一个人走进了那条通往矿区深处的旧矿道。",
    },
    "惊慌失措的兽怪": {
        "skip": False,
        "voice_design_prompt": "粗哑低沉且充满惊恐的野性男性嗓音，声带略带粗糙摩擦感，语速急促慌乱、情绪起伏明显。",
        "seed_text": "什么？到底怎么回事？这股黑色的晶石力量怎么会突然失控！",
    },
    "王宫亲卫队成员": {
        "skip": False,
        "voice_design_prompt": "26岁左右的洪亮干练青年士兵男性声音，音色明亮有力、吐字规整恭敬，带着卫兵特有的纪律感与焦急。",
        "seed_text": "啊，那是斯露德殿下！殿下，我们奉命在矿区外围找了您很久了！",
    },
    "派蒙": {"skip": True, "voice_design_prompt": "", "seed_text": ""},
    "旅人": {"skip": True, "voice_design_prompt": "", "seed_text": ""},
    "旅行者": {"skip": True, "voice_design_prompt": "", "seed_text": ""},
    "影域魔物": {"skip": True, "voice_design_prompt": "", "seed_text": ""},
}

TAG_RE = re.compile(r"<[^>]+>")


def clean_tts_text(raw: str) -> str:
    t = TAG_RE.sub("", raw or "")
    t = t.replace("{NICKNAME}", "旅行者").replace("#", "")
    t = re.sub(r"\{[^}]+\}", "", t)
    t = t.replace("\\n", "，").replace("\n", "，")
    return t.strip()


def resolve_speaker(raw_role: str, text: str) -> str:
    role = (raw_role or "").strip()
    if role in ("旅行者", "旅人", "主角", "Player"):
        return "旅人"
    if role == "派蒙":
        return "派蒙"
    if role in ("灰眸", "「灰眸」"):
        return "「灰眸」"
    if role == "远处的呼救声":
        return "受困的矮灵"
    if role == "查看":
        return "烁晶之人"
    if not role:
        # gi.yatta.moe 部分章节（如 10278-10280）中 role 为空字符串的 SingleDialog 实为派蒙台词，必须跳过避免误配
        return "派蒙"
    if role == "？？？":
        return "旁白"
    return role


def walk_dialog_node(
    node: dict,
    chapter_id: int,
    quest_id: int,
    quest_title: str,
    out_lines: list[dict],
    seen: set[str],
    key_id: str = "",
) -> None:
    if not isinstance(node, dict):
        return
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
            item_id = f"{chapter_id}_{lid}" if idx == 0 else f"{chapter_id}_{lid}_{idx}"
            if item_id in seen:
                continue
            seen.add(item_id)
            nxt = entry.get("next") if isinstance(entry, dict) else None
            next_ids = [f"{chapter_id}_{nxt}"] if nxt else []
            spk = "旅人" if is_multi else resolve_speaker(raw_role, txt)
            tts_txt = clean_tts_text(txt)
            # 过滤纯符号/无中英文字符的拟声破折号（如影域魔物的 "——！"）
            has_speech = bool(re.search(r"[\u4e00-\u9fa5A-Za-z0-9]", tts_txt))
            skip = SPEAKER_PROFILES.get(spk, {}).get("skip", False) or (not has_speech) or (spk == "影域魔物")
            out_lines.append({
                "id": item_id,
                "chapter_id": chapter_id,
                "quest_id": quest_id,
                "quest_title": quest_title,
                "speaker": spk,
                "raw_speaker": raw_role,
                "text": txt,
                "tts_text": tts_txt,
                "skip": skip,
                "next_ids": next_ids,
                "acting_prompt": "",
            })
        return

    for k, v in node.items():
        if k in ("text", "next"):
            continue
        if isinstance(v, dict):
            walk_dialog_node(v, chapter_id, quest_id, quest_title, out_lines, seen, key_id=str(k))
        elif isinstance(v, list):
            for el in v:
                if isinstance(el, dict):
                    walk_dialog_node(el, chapter_id, quest_id, quest_title, out_lines, seen)


def main() -> None:
    lines: list[dict] = []
    seen_ids: set[str] = set()
    quests_meta: list[dict] = []

    def sort_key(k: str):
        try:
            return (0, int(k))
        except ValueError:
            return (1, k)

    for cid in CHAPTER_IDS:
        raw_path = ROOT / "workspace" / f"quest_{cid}_raw.json"
        if not raw_path.exists():
            req = urllib.request.Request(
                f"https://gi.yatta.moe/api/v2/chs/quest/{cid}",
                headers={"User-Agent": "Mozilla/5.0 (compatible; VoxQuestBuilder/1.0)"},
            )
            with urllib.request.urlopen(req, timeout=20) as resp:
                raw_bytes = resp.read()
            raw_path.parent.mkdir(parents=True, exist_ok=True)
            raw_path.write_bytes(raw_bytes)
            print(f"[Fetch] Chapter {cid}: downloaded {len(raw_bytes):,} bytes")
        else:
            print(f"[Fetch] Chapter {cid}: using cached {raw_path.name}")

        raw = json.loads(raw_path.read_text(encoding="utf-8"))
        data = raw.get("data", raw)
        info = data.get("info", {})
        story_list = data.get("storyList", {})
        chap_title = info.get("chapterTitle") or info.get("name") or f"Chapter {cid}"

        for qk in sorted(story_list.keys(), key=sort_key):
            qobj = story_list[qk]
            if not isinstance(qobj, dict):
                continue
            qid = int(qobj.get("id", qk)) if str(qobj.get("id", qk)).isdigit() else 0
            qtitle = qobj.get("title") or chap_title
            before = len(lines)
            walk_dialog_node(qobj, cid, qid, qtitle, lines, seen_ids)
            q_lines = lines[before:]
            npc_q = [x for x in q_lines if not x["skip"]]
            quests_meta.append({
                "chapter_id": cid,
                "quest_id": qid,
                "title": qtitle,
                "total_lines": len(q_lines),
                "npc_voiced_lines": len(npc_q),
                "skipped_lines": len(q_lines) - len(npc_q),
                "total_chars_to_synth": sum(len(x["tts_text"]) for x in npc_q),
            })

    spk_counts = Counter(x["speaker"] for x in lines)
    speakers_out: dict[str, dict] = {}
    for spk, cnt in spk_counts.most_common():
        prof = SPEAKER_PROFILES.get(spk)
        if prof is None:
            prof = {
                "skip": False,
                "voice_design_prompt": "自然清晰的中性至冬居民声音，语速适中，吐字平稳真实。",
                "seed_text": "矿区深处最近不太平，路过的时候多留个心眼吧。",
            }
        speakers_out[spk] = {
            "line_count": cnt,
            "skip": prof["skip"],
            "voice_design_prompt": prof["voice_design_prompt"],
            "seed_text": prof["seed_text"],
        }

    voiced = [x for x in lines if not x["skip"]]
    payload = {
        "schema_version": "1.1",
        "game_id": "hoyoverse.genshin_impact",
        "chapter_id": 10277,
        "series_chapters": CHAPTER_IDS,
        "quest_id": None,
        "title": "晶流与石箱的古歌谣（全四章）",
        "description": "至冬纯 NPC 大型开图史诗四部曲：长峡深处的晶石城 / 先使大地张开裂口 / 遗留悲响的旧街 / 映向仇雠的镜影（0 官方 CV 角色冲突）",
        "language": "zh-CN",
        "quests": quests_meta,
        "stats": {
            "total_lines": len(lines),
            "npc_voiced_lines": len(voiced),
            "skipped_lines": len(lines) - len(voiced),
            "total_chars_to_synth": sum(len(x["tts_text"]) for x in voiced),
            "active_speakers": sum(1 for m in speakers_out.values() if not m["skip"]),
        },
        "speakers": speakers_out,
        "lines": lines,
    }

    OUT_PATH.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"\n[Done] Wrote {OUT_PATH}")
    print(
        f"  Total lines={len(lines)} | Voiced NPC={len(voiced)} ({payload['stats']['total_chars_to_synth']} chars) "
        f"| Skipped={len(lines) - len(voiced)} | Active speakers={payload['stats']['active_speakers']}"
    )
    for spk, m in speakers_out.items():
        tag = "SKIP" if m["skip"] else "VOICED"
        print(f"  - {spk}: {m['line_count']} [{tag}]")


if __name__ == "__main__":
    main()
