<div align="center">

# VoxQuest（声途）

**面向无配音纯 NPC 支线的开源离线语音播放器与 `.vpack` 生产管线**  
100% 屏幕 OCR 只读 · 零内存注入 · 离线 Opus 播放 · 开放社区语音包生态

[![Version](https://img.shields.io/badge/Version-v0.3.3-2563eb.svg)](../../releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-16a34a.svg)](./LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0284c7.svg)](../../releases)
[![.NET](https://img.shields.io/badge/.NET-9.0%20%2B%20Avalonia-7c3aed.svg)](./client)
[![E2E Regression](https://img.shields.io/badge/E2E%20Regression-10%2F10%20PASS-10b981.svg)](./tools/run_regression.ps1)

[立即下载](#-快速下载与安装3-步上手) · [社区语音包目录](./VOICEPACKS.md) · [自己制作语音包](./docs/VOICEPACK_GUIDE.md) · [VPACK 格式规范](./docs/VPACK_SPEC.md) · [参与贡献](./CONTRIBUTING.md) · [合规声明](./DISCLAIMER.md)

</div>

> [!IMPORTANT]
> **普通玩家直接下载即用（无需安装 .NET 或配置环境）**  
> 1. 打开右侧 **[Releases 页面](../../releases)**，下载最新的 **`VoxQuest-vX.Y.Z-win-x64.zip`**（内置 .NET 9 运行时，**请勿下载底部的 `Source code (zip)`**）。  
> 2. 去 **[语音包目录（VOICEPACKS.md）](./VOICEPACKS.md)** 下载你想听的支线 `.vpack` 语音包。  
> 3. 解压客户端并双击 `VoxQuest.exe`，把 `.vpack` 拖进窗口即可开玩！  
> 💡 点击右上角 **⭐ Star** 即可在 GitHub 首页收到新版本与新语音包更新通知。

---

## 这是什么？

许多开放世界 RPG（如《原神》）的大型世界任务与支线剧情文本极其精彩，但没有官方配音，长时间纯看字幕容易疲劳。

**VoxQuest（声途）** 是一个**纯外部、完全离线、跨游戏可扩展**的桌面语音伴侣：
- **对玩家**：只需下载绿色压缩包 + 拖入 `.vpack` 语音包，打开游戏点击「开始配音」，走到支线对话时软件会通过本地 Windows OCR 自动识别字幕，**50–160 ms 内即时播放对应 NPC 配音**；提前打开软件挂机、或者任务做到一半才打开软件（中途热接盘）都能准确接上，大世界跑图/切黑白屏/分支选项全程静默 0 误触。
- **对创作者**：提供完整的开源离线生产管线（本地 RTX 显卡 / Google Colab 一键 Notebook），基于 `Qwen3-TTS-12Hz-1.7B` 的 `VoiceDesign → Base` 方案为每个 NPC 捏出 100% 原创且全章一致的声线，自动统一 `-16 LUFS` 响度并打包为单个 `.vpack` 文件（约 15 MB / 500 句），随时分享给社区共创。

---

## 核心特性

| 特性 | 说明 |
| :--- | :--- |
| **100% 只读零注入** | 仅调用 Windows 标准屏幕抓取（WGC → DWM → BitBlt 三层自动降级）+ 系统内置 `Windows.Media.Ocr`，绝不读内存、不改文件、不注入 DLL、不模拟键鼠 |
| **冷启动 & 中途热接盘** | 提前开软件挂机等触发、或任务做到一半突然打开软件，均支持全局检索 + 50 ms 快通确认，同时兼容本地客户端与《云·原神》高压缩画面 |
| **单文件零落盘 `.vpack`** | 标准 ZIP 容器（`ZIP_STORED` + 48 kbps 单声道 Opus），500 句仅 ~15 MB；直接从内存流解码播放，支持 20 ms 平滑淡出切句，不向硬盘释放碎片文件 |
| **纯净 NPC 原创音色** | 严禁克隆官方 CV，自动跳过派蒙/自机角色；同一 NPC 先生成唯一音色种子再全章克隆，保证剧情连贯 |
| **跨游戏三层解耦** | `profiles/<game_id>.json`（游戏 UI 规则）+ `.vpack`（单支线语音包）+ `registry/registry.json`（社区清单），轻松扩展到其他无配音 RPG |
| **自动化回归保障** | 内置 `S1–S10` 十大场景 Headless Chromium 端到端回归套件（覆盖冷启动、大世界噪音、中途接盘、打字机渐显、狂点切句、亮雪地、云游戏等），当前 **10 / 10 PASS** |

---

## 快速下载与安装（3 步上手）

1. **下载客户端**：前往 [Releases](../../releases) 下载 `VoxQuest-vX.Y.Z-win-x64.zip`（如提供含首个测试语音包的整包，可直接下载整包）。
2. **解压到常规目录**：将压缩包解压到**非系统盘受保护路径**（例如 `D:\Tools\VoxQuest\`），不要直接在压缩软件预览窗口里双击运行。
3. **导入语音包并开始**：
   - 双击 `VoxQuest.exe` 启动客户端；
   - 将下载的 `.vpack`（或 `.zip`）语音包直接**拖入软件窗口**（支持同时导入多个支线包）；
   - 打开游戏（推荐窗口化或无边框全屏，关闭 HDR 滤镜效果最佳），点击软件左下角 **「开始配音」** 即可自动跟随字幕播放。

<details>
<summary><b>遇到 Windows SmartScreen「已保护你的电脑」或杀毒软件提示怎么办？</b></summary>

- **原因**：个人开源免费工具未购买商业 EV 代码签名证书，Windows SmartScreen 会弹出未知发布者提醒；部分杀软也可能因软件包含屏幕 OCR 截图功能而触发启发式误报。
- **SmartScreen 放行**：点击弹窗中的 **「更多信息」** → **「仍要运行」**。
- **杀软误报**：核对下载来源为本仓库官方 Releases 且 SHA-256 一致后，将解压目录（如 `D:\Tools\VoxQuest\`）加入 Windows Defender 或杀软白名单。本软件全部代码开源且由 GitHub Actions 云端透明构建，也可自行拉取源码编译。

</details>

---

## 社区语音包目录

我们正在建设开放的社区共创语音包目录，所有语音包均遵循「纯 NPC 担纲、100% 原创音色、通过官方校验」原则：

| 章节 / 范围 | 语音包名称 | 规模 | 体积 | 状态 | 下载链接 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| 原神 · 至冬 `10283` | 《卑劣者的穷街陋巷》 | 472 句 / 23 位纯 NPC | 14.55 MB | ✅ 已完成 | *待上传（留空占位）* |
| 原神 · 至冬 `10277–10280` | 《晶流与石箱的古歌谣（全四章）》 | 1,125 句 / 17 位纯 NPC | 生成中 | ⏳ 制作中 | *待上传（留空占位）* |

👉 查看完整目录、SHA-256 校验值与社区共创投稿方式，请进入 **[VOICEPACKS.md](./VOICEPACKS.md)**。

---

## 自己制作语音包（创作者指南）

任何人都可以使用本地 RTX 显卡（推荐 12–16 GB 显存）或 **Google Colab（T4/L4 GPU）** 为喜欢的无配音支线制作 `.vpack` 语音包：

1. **阅读完整教程**：**[docs/VOICEPACK_GUIDE.md](./docs/VOICEPACK_GUIDE.md)**（涵盖任务筛选避坑规则、剧本提取、角色性格/音色提示词编写、断点续传合成、FFmpeg `-16 LUFS` / Opus 压制、校验与发布全流程）。
2. **查阅格式规范**：**[docs/VPACK_SPEC.md](./docs/VPACK_SPEC.md)**（`.vpack` 目录结构、`manifest.json` / `script.json` 字段定义与安全校验规则）。
3. **参考硬件耗时**：**[docs/BUILD_BENCHMARKS.md](./docs/BUILD_BENCHMARKS.md)**（RTX 4080 SUPER 实测约 10.7 秒/句，500 句约 93 分钟）。
4. **一键云端制作**：直接打开 **[colab/build_vpack_qwen3_tts.ipynb](./colab/build_vpack_qwen3_tts.ipynb)**。

---

## 仓库目录结构

```text
VoxQuest/
├── .github/                           # Issue/PR 模板与 GitHub Actions 自动构建 Release 工作流
├── client/                            # C# / .NET 9 + Avalonia Windows 离线播放器客户端
│   ├── QuestDub.Core/                 # 匹配引擎、状态机、.vpack 解析器、音频总线
│   ├── QuestDub.App/                  # Avalonia 桌面 UI、抓屏/OCR 服务、回归测试入口
│   └── QuestDub.Tests/                # 核心单元测试
├── profiles/                          # Layer 1: 跨游戏 UI 识别与坐标配置
│   └── hoyoverse.genshin_impact.json
├── registry/                          # Layer 3: 社区语音包机器可读索引
│   └── registry.json
├── tools/                             # 语音包生产、校验与端到端回归工具链
│   ├── vpack_builder/                 # 剧本提取、Qwen3-TTS 批量合成与 .vpack 打包脚本
│   ├── genshin_simulator/             # S1–S10 模拟测试网页（live_test.html）
│   ├── vpack_validate.py              # 官方 .vpack 格式与完整性校验器
│   └── run_regression.ps1             # 一键 Headless Chromium 端到端回归测试脚本
├── colab/                             # Google Colab 一键离线合成 Notebook
│   └── build_vpack_qwen3_tts.ipynb
├── docs/                              # 文档中心（制作指南、VPACK 规范、耗时基准、踩坑录）
├── VOICEPACKS.md                      # 官方与社区语音包下载目录（共创入口）
├── CONTRIBUTING.md                    # 社区贡献指南（投稿语音包 / 适配新游戏 / 提交代码）
├── DISCLAIMER.md                      # 完整合规与免责声明
└── LICENSE                            # MIT 开源协议
```

---

## 开发者本地构建与测试

环境要求：**Windows 10/11 (x64)** + **.NET 9 SDK**。

```powershell
# 1. 运行核心单元测试
dotnet test client/QuestDub.Tests/QuestDub.Tests.csproj -c Release

# 2. 发布绿色免安装自包含版（含 .NET 9 运行时）
dotnet publish client/QuestDub.App/QuestDub.App.csproj -c Release -r win-x64 --self-contained true -o publish/VoxQuest
Copy-Item profiles publish/VoxQuest/profiles -Recurse -Force

# 3. 运行 S1–S10 十大场景端到端回归测试（需已安装 Edge/Chrome 与 10283 测试包）
powershell -ExecutionPolicy Bypass -File tools/run_regression.ps1
```

---

## 合规与开源协议

- 本项目源码基于 **[MIT License](./LICENSE)** 开源；项目 Logo、第三方依赖与社区语音包各自遵循其独立权利声明。
- **三条红线**：① 100% 只读屏幕 OCR，绝不注入或修改游戏；② 严禁克隆官方 CV 或未授权真人声音；③ 仅用于无官方配音的纯 NPC 支线与阅读辅助。详情请阅读 **[DISCLAIMER.md](./DISCLAIMER.md)**。
