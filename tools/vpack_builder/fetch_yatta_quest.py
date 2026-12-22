#!/usr/bin/env python3
"""
从 Project Amber (gi.yatta.moe) 公开 JSON API 提取《原神》任务对话树，
转换为本项目标准化的 script.json（包含说话人清单、分支 next_ids、前缀匹配键 match_key）。

用法示例：
  python tools/vpack_builder/fetch_yatta_quest.py --chapter 10283 --quest-id 77142 --out workspace/quest_77142_script.json
"""

from __future__ import annotations

import argparse
import json
import re
import urllib.request
from collections import Counter
from pathlib import Path
from typing import Any

# 默认跳过官方已有 CV 的核心角色（纯 NPC 优先策略，可在生成前手动修改 skip 字段）
DEFAULT_SKIP_SPEAKERS = {
    "派蒙",
    "旅行者",
    "旅人",
    "空",
    "荧",
    "{NICKNAME}",
    "",
}

# 用于生成纯净前缀匹配键的正则
TAG_RE = re.compile(r"<[^>]+>")
PLACEHOLDER_RE = re.compile(r"\{[^}]+\}|#")
PUNCT_WS_RE = re.compile(r"[\s\u3000，。！？、；：“”‘’（）()《》〈〉「」『』—…\-·,.!?;:\"'~～]+")


def clean_display_text(raw: str) -> str:
    """清理游戏内富文本标签（如 <color=#...>、<i> 等），保留自然可读中文台词。"""
    text = TAG_RE.sub("", raw or "")
    text = text.replace("\\n", " ").replace("\n", " ")
    # 移除米哈游性别分支标记前导 '#'
    if text.startswith("#"):
        text = text[1:]
    # 简化常见性别变量 {F#她}{M#他} -> 保留一个可读字（匹配键里会剔除变量）
    text = re.sub(r"\{F#([^}]*)\}\{M#([^}]*)\}", r"\1", text)
    text = re.sub(r"\{M#([^}]*)\}\{F#([^}]*)\}", r"\1", text)
    return re.sub(r"\s+", " ", text).strip()


def clean_tts_text(display_text: str) -> str:
    text = display_text.replace('{NICKNAME}', '旅行者')
    text = re.sub(r'\{[^}]+\}', '', text)
    return re.sub(r'\s+', ' ', text).strip()


def make_match_key(raw: str) -> str:
    """生成用于 OCR 前缀模糊匹配的纯文本键（去除标签、占位符、标点与空白）。"""
    text = TAG_RE.sub("", raw or "")
    text = PLACEHOLDER_RE.sub("", text)
    text = PUNCT_WS_RE.sub("", text)
    return text


def fetch_chapter_json(chapter_id: int, lang: str = "chs") -> dict[str, Any]:
    url = f"https://gi.yatta.moe/api/v2/{lang}/quest/{chapter_id}"
    req = urllib.request.Request(
        url,
        headers={
            "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) QuestDubVPackBuilder/0.1"
        },
    )
    with urllib.request.urlopen(req, timeout=20) as resp:
        return json.loads(resp.read().decode("utf-8"))


def extract_quest_script(
    chapter_data: dict[str, Any],
    chapter_id: int,
    target_quest_id: int | None = None,
) -> dict[str, Any]:
    data = chapter_data.get("data", {})
    chapter_info = data.get("info", {})
    story_list = data.get("storyList", {})

    selected_story = None
    for _, story_obj in story_list.items():
        if target_quest_id is None or story_obj.get("id") == target_quest_id:
            selected_story = story_obj
            break

    if not selected_story:
        available = [(v.get("id"), v.get("info", {}).get("title")) for v in story_list.values()]
        raise ValueError(f"未找到 quest_id={target_quest_id}，当前章节包含任务: {available}")

    quest_id = selected_story.get("id")
    quest_info = selected_story.get("info", {})
    quest_title = quest_info.get("title") or chapter_info.get("chapterTitle") or f"quest_{quest_id}"

    lines: list[dict[str, Any]] = []
    seen_dialog_ids: set[str] = set()
    speaker_counts: Counter[str] = Counter()

    stories = selected_story.get("story", {})
    for step_key, step_obj in stories.items():
        step_id = step_obj.get("id")
        step_title = step_obj.get("title") or step_obj.get("stepDescription") or ""
        task_data_list = step_obj.get("taskData") or []
        if isinstance(task_data_list, dict):
            task_data_list = list(task_data_list.values())

        for task in task_data_list:
            if not isinstance(task, dict):
                continue
            items = task.get("items") or {}
            if not isinstance(items, dict):
                continue

            for dialog_id_str, item in items.items():
                if not isinstance(item, dict):
                    continue
                if dialog_id_str in seen_dialog_ids:
                    continue
                item_type = item.get("type", "")
                # MultiDialog 通常是玩家选项列表，不配音但保留在拓扑外或按需记录
                if item_type not in ("SingleDialog", ""):
                    continue

                raw_speaker = (item.get("role") or "").strip()
                is_black_screen = bool(item.get("isBlackScreen", False))
                # Project Amber API 中非黑屏且 role 为空的条目对应派蒙台词
                speaker = raw_speaker if raw_speaker else ("(黑屏旁白)" if is_black_screen else "派蒙")
                text_entries = item.get("text") or []
                if not isinstance(text_entries, list):
                    continue

                for idx, entry in enumerate(text_entries):
                    if not isinstance(entry, dict):
                        continue
                    raw_text = entry.get("text") or ""
                    display_text = clean_display_text(raw_text)
                    match_key = make_match_key(raw_text)
                    if not display_text or not match_key:
                        continue

                    next_raw = entry.get("next")
                    next_ids: list[str] = []
                    if isinstance(next_raw, list):
                        next_ids = [str(x) for x in next_raw if x is not None]
                    elif next_raw is not None:
                        next_ids = [str(next_raw)]

                    line_id = dialog_id_str if len(text_entries) == 1 else f"{dialog_id_str}_{idx}"
                    seen_dialog_ids.add(dialog_id_str)
                    speaker_counts[speaker or "(旁白/无名)"] += 1

                    lines.append(
                        {
                            "id": line_id,
                            "step_id": step_id,
                            "step_title": step_title,
                            "speaker": speaker,
                            "is_black_screen": is_black_screen,
                            "raw_text": raw_text,
                            "text": display_text,
                            "match_key": match_key,
                            "next_ids": next_ids,
                            "emotion": "neutral",
                            "skip": (speaker in DEFAULT_SKIP_SPEAKERS) or is_black_screen,
                        }
                    )

    speakers_meta: dict[str, dict[str, Any]] = {}
    for spk, cnt in speaker_counts.most_common():
        raw_spk = "" if spk == "(旁白/无名)" else spk
        is_skip = raw_spk in DEFAULT_SKIP_SPEAKERS
        speakers_meta[spk] = {
            "line_count": cnt,
            "skip": is_skip,
            "voice_design_prompt": (
                ""
                if is_skip
                else "请在此填写该 NPC 的原创中文音色描述（如：沉稳略带沧桑的成年男性，语速适中，带着至冬街头的戒备感）"
            ),
            "seed_text": (
                ""
                if is_skip
                else "喂，站住！这片街区可不是外人随便乱逛的地方，把东西交出来再说话。"
            ),
        }

    return {
        "schema_version": "1.0",
        "game_id": "hoyoverse.genshin_impact",
        "chapter_id": chapter_id,
        "quest_id": quest_id,
        "title": quest_title,
        "description": quest_info.get("description", ""),
        "language": "zh-CN",
        "stats": {
            "total_lines": len(lines),
            "npc_voiced_lines": sum(1 for x in lines if not x["skip"]),
            "skipped_lines": sum(1 for x in lines if x["skip"]),
            "total_chars_to_synth": sum(len(x["match_key"]) for x in lines if not x["skip"]),
        },
        "speakers": speakers_meta,
        "lines": lines,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description="从 Project Amber API 提取原神任务剧本 JSON")
    parser.add_argument("--chapter", type=int, required=True, help="章节 ID（如 10283 = 卑劣者的穷街陋巷）")
    parser.add_argument("--quest-id", type=int, default=None, help="子任务 ID（如 77142 = 烧去仓房与马棚）")
    parser.add_argument("--lang", type=str, default="chs", help="语言代码，默认 chs")
    parser.add_argument("--out", type=Path, required=True, help="输出 script.json 路径")
    args = parser.parse_args()

    print(f"[1/2] 正在拉取 Project Amber API: chapter={args.chapter} ({args.lang}) ...")
    raw = fetch_chapter_json(args.chapter, args.lang)
    script = extract_quest_script(raw, args.chapter, args.quest_id)

    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(script, ensure_ascii=False, indent=2), encoding="utf-8")

    st = script["stats"]
    print(f"[2/2] 提取完成 -> {args.out}")
    print(f"      任务名：{script['title']} (quest_id={script['quest_id']})")
    print(
        f"      总台词：{st['total_lines']} 句 | 待配音 NPC 台词：{st['npc_voiced_lines']} 句 "
        f"({st['total_chars_to_synth']} 汉字) | 跳过：{st['skipped_lines']} 句"
    )
    print("      出场角色统计（Top 15）：")
    for spk, meta in list(script["speakers"].items())[:15]:
        flag = "[SKIP]" if meta["skip"] else "[NPC ]"
        print(f"        {flag} {spk}: {meta['line_count']} 句")


if __name__ == "__main__":
    main()
