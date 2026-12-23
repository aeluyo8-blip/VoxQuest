<div align="center">

<img src="./client/QuestDub.App/Assets/voxquest_icon_256.png" width="96" height="96" alt="VoxQuest 声途 Logo" />

# VoxQuest（声途）

**面向无配音纯 NPC 支线的开源离线语音播放器与 `.vpack` 生产管线**  
100% 屏幕 OCR 只读 · 零内存注入 · 离线 Opus 播放 · 开放社区语音包生态

[![Version](https://img.shields.io/badge/Version-v0.4.4-2563eb.svg)](../../releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-16a34a.svg)](./LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0284c7.svg)](../../releases)
[![.NET](https://img.shields.io/badge/.NET-9.0%20%2B%20Avalonia-7c3aed.svg)](./client)
[![SelfTest](https://img.shields.io/badge/SelfTest-15%2F15%20PASS-10b981.svg)](./client/QuestDub.SelfTest)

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
- **对玩家**：只需下载绿色压缩包 + 拖入 `.vpack` 语音包，打开游戏点击「开始配音」，走到支线对话时软件会通过本地 Windows OCR 自动识别字幕，**约 35–65 ms 内即时播放对应角色配音**；支持提前挂机等待、任务中途热接盘、画面与识别框可视化检验、0.5x–3.0x 变速不变调，大世界跑图/切黑白屏/分支选项全程静默 0 误触。
- **对创作者**：提供完整的开源离线生产管线（本地 RTX 显卡 / Google Colab 一键 Notebook），基于 `Qwen3-TTS-12Hz-1.7B` 的 `VoiceDesign → Base` 方案为每个角色生成独立且全章一致的原创声线，自动统一 `-16 LUFS` 响度并打包为单个 `.vpack` 文件（约 15 MB / 500 句），随时分享给社区共创。

---

## 核心特性

| 特性 | 说明 |
| :--- | :--- |
| **100% 只读零注入** | 默认锁定 **DWM 离屏抓帧**（零 Win11/NVIDIA 鼠标拖影、黑屏转场不回退、不占显存；设置内提供手动 WGC 备用）+ 系统内置 `Windows.Media.Ocr`，绝不读内存、不改文件、不注入 DLL、不模拟键鼠 |
| **极速识别 & 画面检验** | 台词优先 OCR + 零分配缓冲 + 自适应轮询 + 后台直发音频 + 前瞻预热缓存，实测响应 **35–65 ms**；内置可视化「画面与识别框检验」面板，一眼确认窗口与绿/蓝识别框是否对准 |
| **冷启动 & 中途热接盘** | 提前开软件挂机等触发、或任务做到一半突然打开软件，均支持全局检索 + 25–35 ms 快通确认，同时兼容本地客户端、模拟器（MuMu 12 等）与《云·原神》高压缩画面 |
| **单文件零落盘 `.vpack`** | 标准 ZIP 容器（`ZIP_STORED` + 48 kbps 单声道 Opus），500 句仅 ~15 MB；直接从内存流解码播放，支持 0.5x–3.0x 变速不变调与 20 ms 平滑淡出切句，不向硬盘释放碎片文件 |
| **原创角色音色** | 采用 100% 原创/合法授权音色合成；同一角色先生成唯一音色种子再全章统一生成，保证剧情连贯，可按需配置跳过特定角色 |
| **跨游戏三层解耦** | `profiles/<game_id>.json`（游戏 UI 规则，已内置《原神》《明日方舟》《崩坏：星穹铁道》）+ `.vpack`（单支线语音包）+ `registry/registry.json`（社区清单），轻松扩展到其他无配音 RPG |
| **自动化回归保障** | 内置 `QuestDub.SelfTest` 核心自测（**15 / 15 PASS**）与 `S1–S14` Headless Chromium 端到端回归套件（覆盖冷启动、大世界噪音、中途接盘、打字机渐显、狂点切句、亮雪地、云游戏、变速播放等） |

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

我们正在建设开放的社区共创语音包目录，所有语音包均采用原创/合法授权音色并通过校验：

| 游戏 / 章节 | 语音包名称 | 规模 | 体积 | 状态 | 下载链接 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| 原神 · 至冬 `10283` | 《卑劣者的穷街陋巷》 | 472 句 / 23 位角色 | 14.55 MB | ✅ 已完成 | [百度网盘（提取码 p5aj）](https://pan.baidu.com/s/1Q2J7hx_a9_gqLDBlLqJbJg?pwd=p5aj) |
| 原神 · 至冬 `10277–10280` | 《晶流与石箱的古歌谣（全四章）》 | 1,125 句 / 17 位角色 | 38.57 MB | ✅ 已完成 | [百度网盘（提取码 p5aj）](https://pan.baidu.com/s/1Q2J7hx_a9_gqLDBlLqJbJg?pwd=p5aj) |
| 明日方舟 · 第15章 `1501` | 《15-1 过去与现在的终点》 | 99 句（含旁白）/ 11 位 | 3.08 MB | ✅ 已完成 | [百度网盘（提取码 p5aj）](https://pan.baidu.com/s/1Q2J7hx_a9_gqLDBlLqJbJg?pwd=p5aj) |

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
│   ├── QuestDub.Core/                 # 匹配引擎、状态机、窗口过滤、试音复核、.vpack 解析
│   ├── QuestDub.App/                  # Avalonia 桌面 UI、DWM 抓屏、WinRT OCR、图标 Assets
│   ├── QuestDub.Tests/                # 核心单元测试
│   └── QuestDub.SelfTest/             # 离线自测执行器（15/15 PASS）
├── profiles/                          # Layer 1: 跨游戏 UI 识别与坐标配置
│   ├── hoyoverse.genshin_impact.json
│   ├── hoyoverse.star_rail.json
│   └── hypergryph.arknights.json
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

## 致谢（Acknowledgements）

感谢以下社区资料库与开源项目为 VoxQuest 提供的支持与灵感：

- **游戏剧情 Wiki 与社区资料站**：感谢 **[Project Amber（gi.yatta.moe）](https://gi.yatta.moe/)**、**原神 Wiki / 米游社观测枢**、**[PRTS Wiki（prts.wiki）](https://prts.wiki/)** 以及所有长期维护游戏剧情文本、任务分支与角色资料的社区贡献者们，没有你们的整理就没有离线语音包的剧本基础。
- **开源语音与多媒体生态**：感谢 **[Qwen3-TTS](https://github.com/QwenLM/Qwen3-TTS)**、**[Avalonia UI](https://github.com/AvaloniaUI/Avalonia)**、**[NAudio](https://github.com/naudio/NAudio)**、**[Concentus](https://github.com/lostromb/concentus)** 与 **[FFmpeg](https://ffmpeg.org/)** 开源社区。
- **社区工具灵感**：客户端内「画面与识别框检验」的直观交互思路参考了 **[MAA（MaaAssistantArknights）](https://github.com/MaaAssistantArknights/MaaAssistantArknights)** 等优秀开源社区工具的设计理念。

---

## 合规与开源协议

- 本项目源码基于 **[MIT License](./LICENSE)** 开源；项目 Logo、第三方依赖与社区语音包各自遵循其独立权利声明。
- **三条原则**：① 100% 只读屏幕 OCR，绝不注入或修改游戏；② 仅使用原创或合法授权音色，绝不侵犯他人声音权益；③ 仅用于无配音剧情与阅读辅助。详情请阅读 **[DISCLAIMER.md](./DISCLAIMER.md)**。
