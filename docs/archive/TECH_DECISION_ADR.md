# 技术架构决策记录（ADR-001）：跨游戏开源配音播放器技术选型

> **日期**：2026-12-21  
> **状态**：待拍板确认（C#/.NET Avalonia vs Rust+Tauri v2）  
> **目标**：从第一性原理出发，构建一个零磁盘垃圾、低延迟、跨游戏解耦、支持社区共建语音包的开源桌面架构。

---

## 1. 借鉴 MAA / MaaFramework / BetterGI：零缓存抓屏与防误读架构

### 1.1 零磁盘垃圾（Zero-Disk-Write）抓屏机制
- **绝对不往硬盘写临时截图**：采用 **DXGI Desktop Duplication**（默认首选）和 **Windows Graphics Capture (WGC)**（备选），帧数据直接停留在 GPU 共享纹理或进程内存的单个复用缓冲（`Mat` / `DIB`）中，下一帧到来直接原地覆盖，配合确定性内存释放（RAII / `using var`），全程零临时文件、零句柄泄漏。
- **规避 WGC 实战坑**：
  - 非 MSIX 打包的绿色 `.exe` 在调用 WGC 时会出现系统黄色录制边框（Win10 无法关闭）；因此默认优先 **DXGI Desktop Duplication**。
  - 借鉴 BetterGI Issue #3603：WGC 读回线程与 UI/键鼠钩子线程必须彻底隔离（使用 `CreateFreeThreaded`），并将采样率节流在 **8–15 FPS**，避免游戏 98% GPU 满载时拖慢玩家操作。

### 1.2 三道门禁：杜绝“无对话瞎读”与“角色名误读”
借鉴 BetterGI `AutoSkip` 的分层过滤理念，**绝不无脑每帧全屏 OCR**：
1. **门禁 1（极低开销存在性检测）**：
   - 将字幕区缩放到 `64×16` 灰度缩略图计算帧差（MAD），静止画面直接跳过。
   - 检测固定 UI 锚点（如《原神》左上角“播放/暂停”按钮区、底部黄色小三角 HSV+轮廓检测，并反向排除大世界派蒙头像），非对话状态直接休眠。
2. **门禁 2（硬切分 ROI + 内存中白字剥离 + `rec-only` 极速 OCR）**：
   - 物理拆分为 `NAMEPLATE_ROI`（说话人名框）与 `BODY_ROI`（对话正文框），绝不拼接识别。
   - 内存中对半透明背景做 **HSV 亮白字掩码（`V >= 195, S <= 65`）+ 暗色描边邻域交集**，剔除背景雪地/技能白光，反色为纯白底黑字。
   - **OCR 引擎**：首选 **RapidOCR（`PP-OCRv5_mobile` ONNX / OpenVINO CPU）**，固定行区域直接跑 `rec-only`（仅识别，耗时可压至 **~6–30 ms**），比 v4 中文准确率提升 ~13 pp；`Windows.Media.Ocr` 作为零依赖备选。
3. **门禁 3（游标前缀抢跑 + 角色名校验）**：
   - 在当前任务游标后 `5–15` 句的局部窗口内做 `rapidfuzz` 锚定前缀匹配（有效汉字 ≥ 5 且相似度 ≥ 80% 即抢跑播放，不等打字机打完）。
   - 短句（如“嗯。”“走吧。”）强制校验 `NAMEPLATE_ROI` 说话人匹配，防止误触。

---

## 2. 开源客户端技术栈三选一对比

| 评估维度 | 方案 A：C# / .NET 9 (Avalonia + Velopack) | 方案 B：Rust + Tauri v2 (Web UI + 原生 Win32 悬浮窗) | 方案 C：Python + PySide6 |
| :--- | :--- | :--- | :--- |
| **安装包体积** | 依赖框架 5–10 MB；自包含约 65–90 MB（+OCR 约 50–80 MB） | 极小：**5–15 MB** 壳（+OCR 约 25–60 MB） | 臃肿：**120–350 MB+** |
| **内存占用** | 待机 ~50–120 MB（无浏览器内核） | 待机 ~20–80 MB（注意多 WebView 内存开销） | 待机 ~90–180 MB，运行 OCR 达 250–500+ MB |
| **Windows 原生能力** | **最强**：DXGI/WGC、WinRT OCR、Win32 穿透、NAudio WASAPI 回环开箱即用 | 引擎层极强（`windows` crate）；**坑点**：穿透悬浮窗必须用原生 Win32 窗口，不可用透明 WebView2（DWM 黑屏竞态） | 依赖 `ctypes`/`pywin32` 胶水，高 DPI 与多屏穿透易踩坑 |
| **20ms 音频淡出稳定性** | 强（使用 `Span<float>` / 非托管缓冲避开 GC 暂停） | **最强**（`cpal` + `kira` 零 GC 确定性回调） | 最弱（GIL 竞争风险，必须全权下沉 C 回调） |
| **杀软误报与更新** | 低误报 + **Velopack** 差量热更新 + SignPath 免费开源签名 | 低误报 + Tauri Updater + SignPath 免费开源签名 | **PyInstaller 极易触发 15–18 家杀软误报** |
| **开源社区生态** | **中文游戏工具第一阵营**（BetterGI、MAA/MaaUnified 同栈） | 前端贡献门槛低，但 Rust 引擎层门槛较高 | **AI/TTS 工具链王者**，适合做离线生产端，不适合做玩家客户端 |

### 架构拍板建议（双轨制）
- **离线语音包生产端（`vpack-builder`）**：**固定用 Python**（天然对接开源 TTS、LLM 标注、FFmpeg 压制与 Colab）。
- **玩家客户端（长期开源基座）**：**放弃用 Python 打包发布客户端**，在 **方案 A（C#/.NET 9 + Avalonia）** 与 **方案 B（Rust + Tauri v2）** 之间二选一：
  - 优先看重**中文游戏开源社区贡献者数量 + Windows 原生开发效率** → 选 **C# / .NET 9 + Avalonia**（与 BetterGI / MAA 同生态）。
  - 优先看重**极致小体积 + 现代 Web 商店界面 + 零 GC 音频引擎 + 未来跨 SteamOS** → 选 **Rust + Tauri v2（原生 Win32 穿透窗）**。

---

## 3. 跨游戏开源生态：三层解耦协议（借鉴 MaaFramework）

为了让社区给任何游戏（原神、星铁、绝区零、轨迹系列、独立 RPG）做适配都**无需改一行客户端代码**，彻底拆分三层：

1. **Layer 1：Game Profile（`game-profile.json`）** — 描述“怎么读这款游戏”：进程名、基准分辨率、说话人/正文 ROI 相对坐标、对话存在性锚点（HSV/模板）、模糊匹配阈值。
2. **Layer 2：Voice Pack（`.vpack` 单文件容器）** — 描述“播什么声音”：
   - `manifest.json`（绑定 `game_id`、任务名、语言、协议、SHA-256）
   - `index.sqlite`（归一化文本/游标索引 → 指向 `lines.ogg.bundle` 的字节偏移 `offset` 与 `length`、增益与淡出参数）
   - `audio/lines.ogg.bundle`（合并后的单文件 Opus 音频流，避免杀毒软件扫描几万个零碎音频文件）
3. **Layer 3：Community Registry（`registry.json`）** — 静态 Git/CDN 索引清单，客户端支持订阅官方库或任意第三方社区源，按需拉取单个任务包。

---

## 4. 离线开源语音包生产：利用 Google AI Pro（Colab 云端 GPU）

- **已核实算力权益**：Google AI Pro 订阅包含 **每月 200 个 Colab 计算单元（CCU）**（滚动 90 天有效，另含每月 $10 Google Cloud 额度），可使用 **T4 (16 GB, ~1.1 CCU/h)**、**L4 (24 GB, ~1.5–1.9 CCU/h)** 及 **A100**。
- **三大开源 TTS 模型适配度**：
  - **Qwen3-TTS 1.7B**（Apache-2.0，~5.2–6 GB VRAM）：商用/开源协议最干净，T4 用 `fp16`、L4 用 `bf16`。
  - **IndexTTS-2.5**（~5.9 GB VRAM，已验证跑通 Colab L4）：情绪演戏最强，注意检查其模型许可条款。
  - **Fun-CosyVoice 3.0**（Apache-2.0，~3.4–8 GB VRAM）：需在 Colab 中用 `uv` 建独立 Python 3.10 环境。
- **耗时与成本核算**：生成一条 20 分钟支线（如《烧去仓房与马棚》）仅需 **10–25 分钟**，消耗 **< 0.8 CCU**；生成一条 10 小时大型世界任务也只需 **7–15 CCU**（不到月度额度的 8%）。
- **防断联设计**：Google AI Pro 的 Colab 不支持后台运行，因此开源一键 Notebook 必须挂载 Google Drive 实现**逐句断点续传**，并在最后一行自动调用 `runtime.unassign()` 释放算力。
