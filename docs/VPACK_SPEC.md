# VoxQuest（声途）语音包开放格式规范（VPACK Spec v1.0）

> 本文档是 **VoxQuest（声途）** 跨游戏离线支线语音包的官方开放格式规范（支持 `.vpack` 与 `.zip` 后缀）。  
> 任何社区创作者只要按本规范封装，玩家将压缩包拖入 VoxQuest 即可自动识别支线名称、所属游戏与角色阵容，**无需手动配对剧情、零落盘解包、即拖即用**。

---

## 1. 核心原则

1. **单包自包含（Self-Contained）**：每个语音包以「一个支线任务 / 章节」为最小单元，包内同时包含元数据（`manifest.json`）、台词匹配字典（`script.json`）与音频目录（`audio/`）。客户端本体不预置任何剧情文本。
2. **标准 ZIP 兼容**：`.vpack` 本质是标准 ZIP 归档（推荐 `ZIP_STORED` 无压缩存储，因 Opus 音频已高度压缩，可实现毫秒级随机读取；解析器同样兼容 `ZIP_DEFLATED`）。客户端同时接受 `.vpack` 与 `.zip` 后缀。
3. **版本解耦与向后兼容**：`manifest.json` 使用 `schema_version: "1.0"`，`script.json` 使用 `schema_version: "1.1"`（兼容 `"1.0"`），两文件独立演进。
4. **跨游戏不透明 ID**：`game_id`、`chapter_id`、`quest_id`、`lines[].id` 在协议语义上均为逻辑标识符；JSON 中 `chapter_id` 与 `quest_id` 允许 **`integer | string`**（如原神 `10283` 或其他游戏 `"act3_side_01"`）。

---

## 2. 压缩包目录结构与社区打包容错

推荐扁平根目录结构：

```text
genshin_chapter_10283_v1.vpack   # 或 .zip
├── manifest.json                # [必填] 语音包元数据（UTF-8 无 BOM）
├── script.json                  # [必填] 台词匹配字典与角色元数据（UTF-8 无 BOM）
└── audio/                       # [必填] 音频文件（推荐 ASCII 文件名）
    ├── 771420101.opus
    ├── 771420102.opus
    └── ...
```

### 社区压缩工具容错规则（客户端强制支持）

- **垃圾条目过滤**：扫描结构前自动忽略 `__MACOSX/`、`.DS_Store`、`._*`、`Thumbs.db`、`desktop.ini`、`.git/`、`*.tmp`。
- **单层嵌套目录剥离**：过滤垃圾条目后，若根目录无 `manifest.json` 但所有有效文件共享同一个顶层文件夹（例如选中文件夹直接右键压缩产生的 `卑劣者的穷街陋巷/manifest.json`），客户端自动剥离这一层前缀。超过一层嵌套则明确报错提示。
- **编码与分隔符**：打包器应置位 ZIP UTF-8 标志（bit 11 = `0x0800`）并使用正斜杠 `/`；客户端解析时自动将 `\` 归一化为 `/`，剥离 JSON 开头可选 UTF-8 BOM。

---

## 3. `manifest.json` 规范（`schema_version: "1.0"`）

```json
{
  "schema_version": "1.0",
  "pack_id": "hoyoverse.genshin_impact.ch10283.zh-cn.qwen3",
  "game_id": "hoyoverse.genshin_impact",
  "game_display_name": "原神 · 至冬 7.0",
  "chapter_id": 10283,
  "title": "卑劣者的穷街陋巷",
  "language": "zh-CN",
  "version": "1.0.0",
  "author": "VoxQuest Community",
  "description": "包含《烧去仓房与马棚》《无仁义的争执》完整 472 句 NPC 离线配音。",
  "tts_engine": "Qwen3-TTS-12Hz-1.7B",
  "audio_dir": "audio",
  "audio_format": "opus",
  "sample_rate": 48000,
  "channels": 1,
  "voiced_lines": 472,
  "stats": {
    "total_lines": 673,
    "voiced_lines": 472,
    "speakers": 23
  },
  "created_at": "2026-12-22T10:00:00Z"
}
```

### 字段表

| 字段 | 必填 | 类型 | 说明与兼容性约定 |
| :--- | :---: | :--- | :--- |
| `schema_version` | **是** | `string` | 固定 `"1.0"` |
| `pack_id` | **是** | `string` | 匹配 `^[a-z0-9][a-z0-9._-]{2,127}$`（禁止连续 `..`）。推荐 5 段反向命名空间 `<publisher>.<game>.<scope>.<lang>.<variant>`，确保同支线不同音色/模型版本可共存互不覆盖 |
| `game_id` | **是** | `string` | 对应 `profiles/<game_id>.json`，如 `"hoyoverse.genshin_impact"` |
| `chapter_id` | **是** | `int \| string` | 章节/支线标识（如 `10283` 或 `"act3_side_01"`） |
| `title` | **是** | `string` | 展示在软件左栏的支线标题 |
| `language` | **是** | `string` | BCP 47 语言码，默认推荐 `"zh-CN"`（解析器等价兼容 `"zh-Hans"`，大小写不敏感） |
| `game_display_name` | 否 | `string` | 展示在副标题的游戏/版本标签 |
| `version` | 否 | `string` | SemVer 版本号（默认 `"1.0.0"`），同 `pack_id` 升级覆盖依据 |
| `author` / `description` | 否 | `string` | 创作者署名与语音包简介 |
| `tts_engine` | 否 | `string` | 合成引擎/模型说明（兼容别名 `model`，读取优先级 `tts_engine ?? model`） |
| `voice_policy` | 否 | `string` | 推荐填写 `"original_voices"` 或 `"npc_only_original_voices"`，声明使用原创/合法授权音色 |
| `license` | 否 | `string` | 可选授权声明（如 `"CC-BY-NC-4.0"`） |
| `min_client_version` | 否 | `string` | 可选最低兼容客户端版本（SemVer，如 `"0.3.4"`） |
| `audio_dir` | 否 | `string` | 音频子目录，默认 `"audio"` |
| `audio_format` | 否 | `string` | `"opus"` / `"wav"` / `"mixed"` / `"auto"`（默认 `"auto"`，以 `lines[].audio` 实际后缀为准） |
| `sample_rate` / `channels` | 否 | `int` | 声明采样率与声道（默认 `48000` / `1`） |
| `stats` / `voiced_lines` | 否 | `object / int` | 统计信息；读取优先级 `stats.voiced_lines` → 顶层 `voiced_lines` → 实际扫描 `lines` |
| `created_at` | 否 | `string` | 推荐 RFC 3339 UTC（如 `2026-12-22T10:00:00Z`），兼容 `"YYYY-MM-DD HH:MM:SS"` |

---

## 4. `script.json` 规范（`schema_version: "1.1"`）

严格对齐客户端 `QuestScript` 模型：

```json
{
  "schema_version": "1.1",
  "game_id": "hoyoverse.genshin_impact",
  "chapter_id": 10283,
  "title": "卑劣者的穷街陋巷",
  "language": "zh-CN",
  "speakers": {
    "伊绍古": {
      "line_count": 12,
      "skip": false,
      "voice_design_prompt": "尖锐急促的成年男性帮派分子声音，警惕性高，穿透力强。",
      "seed_text": "谁在那？！——有人动了货！快来人啊！"
    },
    "派蒙": {
      "line_count": 112,
      "skip": true
    }
  },
  "lines": [
    {
      "id": "771420101",
      "quest_id": 77142,
      "quest_title": "烧去仓房与马棚",
      "speaker": "伊绍古",
      "text": "谁在那？！",
      "tts_text": "谁在那？！",
      "match_key": "谁在那",
      "next_ids": ["771420102"],
      "acting_prompt": "语气干脆、带惊呼或强调",
      "skip": false,
      "audio": "audio/771420101.opus"
    }
  ]
}
```

### 字段表

| 位置 | 字段 | 必填 | 类型 | 说明 |
| :--- | :--- | :---: | :--- | :--- |
| `speakers[name]` | `skip` | 否 | `bool` | `true` 表示纯净 NPC 模式下跳过该角色（如派蒙、主角），默认 `false` |
| `speakers[name]` | `line_count` / `voice_design_prompt` / `seed_text` | 否 | `int / string` | 角色句数与创作者音色元数据（仅在「试音工坊」展示） |
| `lines[]` | `id` | **是** | `string` | 包内唯一台词 ID |
| `lines[]` | `speaker` | **是** | `string` | 说话人名称 |
| `lines[]` | `text` | **是** | `string` | 屏幕实际显示的字幕原文，玩家昵称统一使用 `{NICKNAME}` |
| `lines[]` | `audio` | 否 | `string \| null` | 相对包根的 POSIX 路径（如 `"audio/771420101.opus"`）；不含 `/` 时自动回退拼接 `{audio_dir}/{audio}` |
| `lines[]` | `skip` | 否 | `bool` | `true` 表示跳过配音，默认 `false` |
| `lines[]` | `match_key` | 否 | `string` | 去标点归一化的匹配键；省略时客户端自动按 `text` 生成 |
| `lines[]` | `next_ids` | 否 | `string[]` | 后继台词 ID 列表（支持分支多后继），加速三层前向游标匹配 |
| `lines[]` | `quest_id` / `quest_title` | 否 | `int\|string / string` | 所属子任务 ID 与名称 |
| `lines[]` | `tts_text` / `acting_prompt` | 否 | `string` | 合成用读音修正文本与戏感标注（仅「试音工坊」可见） |

---

## 5. 音频制作标准

- **推荐格式**：**Ogg Opus**（`.opus`，48 kHz，单声道，48 kbps，500 句仅约 15–20 MB）；兼容 16-bit PCM `.wav`（客户端内部统一重采样至 48 kHz 立体声浮点总线，无缝混播与 20ms 平滑淡出）。
- **响度标准**：`-16 LUFS`（峰值上限 `-1.5 dBTP`），建议裁剪句首超过 `80 ms` 的静音以压低体感延迟。

```bash
ffmpeg -i input.wav -af "loudnorm=I=-16:TP=-1.5:LRA=11" -c:a libopus -b:a 48k -ac 1 -ar 48000 output.opus
```

---

## 6. 安全边界与导入校验（P0 强制）

VoxQuest 在读取压缩包任何内容前强制执行以下安全检查（严禁裸解压）：

1. **防路径穿越（Zip Slip）与符号链接**：归一化路径后拒绝以 `/` 开头、含盘符（`C:`）、含 `..` 段、含 `\0` 或 Unix symlink 的归档。
2. **文件白名单**：仅允许 `manifest.json`、`script.json`、音频文件（`.opus` / `.wav` / `.ogg`）与可选根目录封面图（`cover.png` / `cover.jpg` / `cover.jpeg` / `cover.webp`）；拒绝 `.exe` / `.ps1` / `.bat` / `.dll` 等任何非白名单条目。
3. **防 ZIP 炸弹（头部 + 流式双校验）**：硬上限为 **单包条目 ≤ 10,000**、**整包解压总体积 ≤ 2 GiB**、**单条压缩比 > 100:1（且解压 > 1 MiB）立即中止**。
4. **单文件大小上限**：`manifest.json` ≤ 1 MiB、`script.json` ≤ 32 MiB、单个音频文件 ≤ 50 MiB、封面图 ≤ 10 MiB。
5. **官方包 vs 本地拖入容错**：官方目录与 `vpack_validate.py` 强制要求 `manifest.json`；客户端本地拖入仍保留缺失 `manifest.json` 时的最佳努力回退（不阻断非正式个人测试包）。
6. **短连接无文件锁**：导入后归档至 `%AppData%\VoxQuest\packs\<pack_id>.vpack`；运行时按需短时只读打开并拷贝字节到内存立即关闭句柄，确保卸载或覆盖升级同 `pack_id` 零 `IOException`。
