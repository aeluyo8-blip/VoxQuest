# VoxQuest（声途）语音包目录（官方 & 社区共创）

> **使用方法**：下载任意 `.vpack`（或 `.zip`）文件后，直接将其**拖入 VoxQuest 客户端窗口**即可自动识别导入，无需解压。  
> **收录原则**：仅收录 **原创/合法授权音色** 且通过 `tools/vpack_validate.py` 校验的无配音剧情语音包。

---

## 一、官方 / 维护者语音包

| 游戏 / 版本 | 章节 ID | 语音包名称 | 台词 / 角色 | 体积 | TTS 引擎 | 状态 | 制作者 | 下载链接 | SHA-256 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| 原神 · 至冬 7.0 | `10283` | 《卑劣者的穷街陋巷》 | 472 句 / 23 位纯 NPC | 14.55 MB | Qwen3-TTS-12Hz-1.7B | ✅ 已完成 | VoxQuest | [百度网盘（提取码 p5aj）](https://pan.baidu.com/s/1Q2J7hx_a9_gqLDBlLqJbJg?pwd=p5aj) | `730244a6fd7374a3a085f731b947343827ea6ea7b3631ba8c46a960bad3ebd35` |
| 原神 · 至冬 7.0 | `10277–10280` | 《晶流与石箱的古歌谣（全四章）》 | 1,125 句 / 17 位纯 NPC | 38.57 MB | Qwen3-TTS-12Hz-1.7B | ✅ 已完成 | VoxQuest | [百度网盘（提取码 p5aj）](https://pan.baidu.com/s/1Q2J7hx_a9_gqLDBlLqJbJg?pwd=p5aj) | `b9bfdd5cdc487cd706b7f593416443e2e703c6619fa2164ac5a895f2a9d24226` |
| 明日方舟 · 第15章 | `1501` | 《15-1 过去与现在的终点》 | 99 句（含旁白）/ 11 位 | 3.08 MB | Qwen3-TTS-12Hz-1.7B | ✅ 已完成 | VoxQuest | [百度网盘（提取码 p5aj）](https://pan.baidu.com/s/1Q2J7hx_a9_gqLDBlLqJbJg?pwd=p5aj) | `c965c610c2513b7cb14d7b104203cc22b6113780f5b2412fa0e231f4190deb6b` |

---

## 二、社区共创语音包

欢迎社区创作者为任意无配音支线（不限于《原神》，也欢迎其他适配了 `profiles/<game_id>.json` 的 RPG）制作并分享 `.vpack` 语音包！

| 游戏 / 版本 | 章节 / 任务 ID | 语音包名称 | 台词 / 角色 | 体积 | TTS 引擎 | 状态 | 制作者 | 下载链接 | SHA-256 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| *（虚位以待）* | — | *欢迎提交首个社区语音包 PR 或 Issue* | — | — | — | 🌟 征集中 | — | [投稿指南](./CONTRIBUTING.md#1-投稿-vpack-语音包链接) | — |

---

## 三、如何把你的语音包加入目录？

1. 参考 **[语音包制作指南（docs/VOICEPACK_GUIDE.md）](./docs/VOICEPACK_GUIDE.md)** 生成 `.vpack` 文件。
2. 本地运行校验，确认 `errors` 为空且无缺失音频：
   ```powershell
   python tools/vpack_validate.py <your_pack>.vpack
   ```
3. 计算 SHA-256（Windows PowerShell）：
   ```powershell
   Get-FileHash <your_pack>.vpack -Algorithm SHA256
   ```
4. 将 `.vpack` 上传至你自己的 GitHub Releases、网盘直链或对象存储（**请勿直接把 `.vpack` 提交到本 Git 仓库**）。
5. 通过 **[语音包投稿 Issue](../../issues/new?template=voicepack_submission.yml)** 提交信息，或直接提交 PR 同步更新本页表格与 `registry/registry.json`（详见 [CONTRIBUTING.md](./CONTRIBUTING.md)）。
