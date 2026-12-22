# VoxQuest（声途）语音包制作完整指南

> 本指南面向社区创作者，带你从零完成一个符合 **[VPACK Spec v1.0](./VPACK_SPEC.md)** 规范的 `.vpack` 离线支线语音包——从选题避坑、剧本提取、角色性格与音色设定，到批量合成、响度统一、Opus 压制、自动校验与社区发布。

---

## 1. 选题避坑与合规红线（动工前必读）

在开始跑 TTS 前，务必先检查目标支线是否符合以下两条红线：

1. **严禁克隆官方 CV 或未授权真人声音**：本项目采用 `Qwen3-TTS-12Hz-1.7B` 的 `VoiceDesign → Base` 两段式方案，用自然语言为每位 NPC 捏出 **100% 原创音色**，绝不使用官方语音样本做克隆。
2. **优先选择纯 NPC 占比 > 90% 的大型无配音世界任务**：
   - **正例**：《卑劣者的穷街陋巷（10283）》（23 位纯 NPC / 472 句）、《晶流与石箱的古歌谣（10277–10280 全四章）》（17 位纯 NPC / 1,125 句）。
   - **反例**：《白与黑的变奏舞（10284）》虽然没有官方配音，但 91.3% 的台词属于已有官方 CV 的自机/执行官角色，强行套 AI 原创声线会导致玩家听感强烈出戏。
   - **自机与派蒙处理**：纯 NPC 大支线中如含派蒙、旅行者或少量客串自机，在 `script.json` 的 `speakers` 中将对应角色标记为 `"skip": true`，客户端播放时会自动跳过。

---

## 2. 方案选择：本地 RTX 显卡 vs Google Colab 云端

| 方案 | 硬件要求 | 实测速度（`Qwen3-TTS-12Hz-1.7B`） | 适合人群 |
| :--- | :--- | :--- | :--- |
| **本地 RTX 显卡** | 建议 ≥ 12–16 GB 显存（如 RTX 4080 / 4090 / 4070 Ti Super） | RTX 4080 SUPER（`bfloat16` + `sdpa`）实测 **10.7 秒/句**（500 句约 **93 分钟**，详见 [耗时基准](./BUILD_BENCHMARKS.md)） | 有独显、想批量跑长篇多章支线、不担心断联 |
| **Google Colab** | 免费/Pro T4（16 GB）或 L4（24 GB）GPU | T4 自动回退 `fp16`，L4 启用 `bf16`；支持 Google Drive 逐句断点续传与跑完自动释放 GPU | 无本地独显、想零配置一键跑通 |

---

## 3. 环境准备

### 3.1 剧本提取与校验环境（所有创作者均需）
只需 Python 3.10+：
```powershell
pip install -r tools/vpack_builder/requirements.txt
```

### 3.2 本地 GPU 合成环境（仅本地跑 TTS 时需要）
建议新建独立虚拟环境（**切勿污染已有 Conda / 系统 Python 环境**）：
```powershell
python -m venv .venv-tts
.\.venv-tts\Scripts\activate
pip install torch torchaudio --index-url https://download.pytorch.org/whl/cu124
pip install qwen-tts soundfile tqdm modelscope
```
另外需安装 **FFmpeg**（确保支持 `libopus` 编码器）并加入系统 `PATH`：
```powershell
ffmpeg -version
ffmpeg -encoders | findstr libopus
```

---

## 4. 提取任务剧本并人工核查

### 4.1 从 Project Amber API 提取标准 `script.json`
以《原神》章节 `10283` 中的子任务 `77142` 为例：
```powershell
python tools/vpack_builder/fetch_yatta_quest.py --chapter 10283 --quest-id 77142 --out workspace/quest_77142_script.json
```
如果要把多章合并为一个完整系列包（确保跨章同一 NPC 声音 100% 一致），可参考 `tools/vpack_builder/fetch_series_10277_10280.py` 的写法。

### 4.2 提取后必做的 3 项核查
打开生成的 `script.json` 检查：
1. **角色占比**：确认非自机/非派蒙的纯 NPC 台词占比足够高，将派蒙、旅行者、旁白（如不需要配音）设为 `"skip": true`。
2. **`？？？` 角色消歧**：很多支线开头角色名是 `？？？`，需要对照上下文确认是黑屏旁白还是某个尚未报名的 NPC，避免张冠李戴。
3. **占位符清洗**：
   - `text` 字段保留游戏内原始字幕（含 `{NICKNAME}`），供客户端 OCR 通配符匹配；
   - `tts_text` 字段用于 TTS 朗读，将 `{NICKNAME}` 替换为 `"旅行者"`，并移除 `<color=...>` 等富文本标签。

---

## 5. 编写角色性格与音色描述（VoiceDesign 核心技巧）

同一位 NPC 的音色一致性取决于两件事：`voice_design_prompt`（声线设定）和 `seed_text`（5–8 秒试音种子台词）。

在 `script.json` 的 `speakers` 对象中为每个待配音 NPC 补充这两个字段：

```json
"speakers": {
  "伊绍古": {
    "line_count": 12,
    "skip": false,
    "voice_design_prompt": "35岁左右的精明帮派头目男性声音，略带沙哑与压迫感，语速偏快、吐字干脆，带着警惕和审视的语气。",
    "seed_text": "谁在那？！这片街区可不是外人随便乱逛的地方，把东西交出来再说话。"
  },
  "派蒙": {
    "line_count": 112,
    "skip": true
  }
}
```

**写好 `voice_design_prompt` 的 5 要素公式**：
> **年龄与性别** + **身份气质** + **音色质感**（清亮/低沉/沙哑/柔和） + **语速与咬字** + **情绪底色**

**挑选 `seed_text` 的 3 条原则**：
- 长度控制在 **20–40 个汉字**（生成 4–7 秒音频，最利于 Base 模型提取稳定音色特征）；
- 优先选该角色剧本里最具性格代表性的完整句子；
- **不要包含** `{NICKNAME}`、生僻外文音译词或大段省略号。

---

## 6. 批量合成语音（支持断点续传）

### 方式 A：使用 Google Colab 一键生成（推荐新手）
1. 将整理好的 `script.json` 上传至 Google Drive（例如 `MyDrive/quest_dub/my_script.json`）。
2. 在 Google Colab 中打开本仓库的 **[colab/build_vpack_qwen3_tts.ipynb](../colab/build_vpack_qwen3_tts.ipynb)**，右上角切换运行时为 **T4 / L4 GPU**。
3. 在 Cell 1 填入 `SCRIPT_JSON_PATH` 与 `WORK_DIR`，点击「全部运行」。
4. Notebook 会自动执行：
   - **Step 1**：`Qwen3-TTS-12Hz-1.7B-VoiceDesign` 为每个 NPC 生成唯一音色种子 `.wav`；
   - **Step 2**：`Qwen3-TTS-12Hz-1.7B-Base` 逐句克隆所有台词，实时保存至 Drive（断联后重跑自动跳过已完成的句子）；
   - **Step 3**：自动裁剪首尾静音、`-16 LUFS` 响度统一、压制 48 kbps Opus，并直接打包为符合 **VPACK Spec v1.0** 的 `.vpack`；
   - **Step 4**：自动释放 Colab GPU 运行时，防止白白消耗计算单元。

### 方式 B：本地 RTX 显卡批量合成
参考 `tools/vpack_builder/build_chapter_10283.py` 或 `tools/vpack_builder/build_series_10277_10280.py` 的三阶段流水线结构：
- **Stage 1（音色种子）**：按 `speaker | voice_design_prompt | seed_text` 的 SHA-1 命名种子文件，修改某个角色设定后重跑只会重生成该角色；
- **Stage 2（按角色分组批量克隆）**：每位角色只调一次 `create_voice_clone_prompt`，随后连续生成该角色全部台词，跳过已存在且 `> 2048 bytes` 的 `.wav` 文件实现断点续传；
- **Stage 3（音频后期与打包）**：见第 7 节。

---

## 7. FFmpeg 响度统一、Opus 压制与 `.vpack` 打包

### 7.1 音频后期标准
为确保所有 NPC 音量均衡且切句零延迟，统一采用 **`-16 LUFS`** 响度与 **48 kHz 单声道 48 kbps Ogg Opus**：

```bash
# 裁首尾静音 + -16 LUFS 响度统一 + 48kHz 单声道 48kbps Opus
ffmpeg -y -loglevel error -i input.wav \
  -af "silenceremove=start_periods=1:start_silence=0.05:start_threshold=-45dB,areverse,silenceremove=start_periods=1:start_silence=0.05:start_threshold=-45dB,areverse,loudnorm=I=-16:TP=-1.5:LRA=11" \
  -ac 1 -ar 48000 -c:a libopus -b:a 48k output.opus
```

> **踩坑提醒**：如果你先输出中间 `.wav` 再转 Opus，执行 `loudnorm` 时**务必显式加上 `-ar 24000`**（或原采样率），否则 FFmpeg `loudnorm` 会默认升采样到 `192 kHz` 导致临时 WAV 体积暴涨 8 倍！

### 7.2 打包为标准 `.vpack`（VPACK Spec v1.0）
把所有 `<line_id>.opus` 放在同一目录（如 `workspace/opus/`），使用仓库内置的通用打包脚本：

```powershell
python tools/vpack_builder/pack_vpack.py \
  --script workspace/my_script.json \
  --audio-dir workspace/opus \
  --out workspace/releases/genshin_chapter_10283_v1.vpack \
  --author "你的GitHub名称" \
  --game-display-name "原神 · 至冬 7.0"
```

脚本会自动生成标准 `manifest.json`、补齐每句的 `audio: "audio/<id>.opus"` 路径，并以 **`ZIP_STORED`**（无压缩存储，供客户端零落盘毫秒级随机读取）打包成单文件 `.vpack`，同时打印文件体积与 SHA-256。

---

## 8. 官方校验与实机试听

打包完成后，**务必运行官方校验器**：

```powershell
python tools/vpack_validate.py workspace/releases/your_pack.vpack
```

通过标准：
- `status` 为 `PASS`（`errors` 列表为空）；
- `missing_audio` 为 `0`；
- 将 `.vpack` 直接拖入 **VoxQuest 客户端**，在「试音工坊」随机抽听 3–5 位核心 NPC 的台词，确认音量均衡、无爆音、角色辨识度清晰。

---

## 9. 分享到社区共创目录

1. 将 `.vpack` 上传到你自己的 **GitHub Releases**、网盘直链或对象存储（请勿把 `.vpack` 提交进本 Git 仓库）。
2. 在 PowerShell 计算校验和：
   ```powershell
   Get-FileHash workspace/releases/your_pack.vpack -Algorithm SHA256
   ```
3. 打开本仓库的 **[语音包投稿 Issue](../../../issues/new?template=voicepack_submission.yml)** 或提交 PR 更新 `VOICEPACKS.md` 与 `registry/registry.json`，审核通过后即可展示在社区目录中供所有玩家下载使用！
