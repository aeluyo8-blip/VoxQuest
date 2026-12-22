# VoxQuest（声途）工程踩坑与经验沉淀（Lessons Learned）

本文档持续记录 VoxQuest 开发、实机测试、TTS 生产与打包发布过程中踩过的真实坑点与已验证的工程规范，避免后续迭代重复犯错。

---

## 1. Windows 窗口抓取与离屏识别（WGC / DWM / BitBlt）

1. **`PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT)` 会导致 Chromium / 云·原神返回全黑帧**
   - **现象**：对 Edge、Electron、`云·原神` 等 DirectComposition 硬件加速窗口调用 `PrintWindow(hwnd, hdc, PW_CLIENTONLY | PW_RENDERFULLCONTENT)`（`0x3`）会返回全黑像素。
   - **根因**：Windows DWM 下 `PW_CLIENTONLY (1)` 与 `PW_RENDERFULLCONTENT (2)` 叠加会破坏 DirectComposition 合成路径。
   - **规范**：必须使用**三层自动降级抓取链**：
     1. `WGC (GPU)`（`Windows.Graphics.Capture` + D3D11 + Win11/Win10 2104+ `IGraphicsCaptureSession3.put_IsBorderRequired(0)` 隐藏黄色录屏框）；
     2. `DWM (离屏)`（仅用 `PW_RENDERFULLCONTENT = 0x2` 配合 `CreateDIBSection` 抓整窗，再用 `ClientToScreen - GetWindowRect` 精确裁剪客户区）；
     3. `BitBlt`（最终兜底，永不黑屏）。
2. **`IGraphicsCaptureItemInterop::CreateForWindow` 的两个 WinRT/COM 坑**
   - **坑 A（vtable 槽位）**：`IGraphicsCaptureItemInterop` 继承自 `IUnknown`（槽位 0..2），`CreateForWindow` 在 **slot 3**，不是 `IInspectable`（slot 6）；在 .NET 9 CsWinRT 中不要用 `[ComImport]` + `GraphicsCaptureItem.As<T>()`，应直接 `WinRT.ActivationFactory.Get(...)` + `Marshal.QueryInterface` + 函数指针调用 slot 3。
   - **坑 B（Win11 24H2 `0x80070005 E_ACCESSDENIED`）**：
     - 必须在带消息泵的 STA 线程（如 `Avalonia.Threading.Dispatcher.UIThread.Invoke`）调用 `CreateForWindow`，不能直接在 MTA 后台线程调用。
     - 若宿主机运行了安全软件（如火绒）或远程隐私屏（如网易 UU 远程 `GameViewerPrivacyMonitor`），未签名本地 `.exe` 调用 WGC/PrintWindow 仍可能收到 `E_ACCESSDENIED (0x80070005 / err=5)`，此时必须静默降级至下一层，不得崩溃或卡死。
3. **跨进程多窗口假切出静音（云游戏坑）**
   - **现象**：点击`云·原神`画面内部时，前台句柄可能切到同进程/子进程浮层窗口，旧版仅比对 `fg == target.Hwnd` 会误判“切出游戏”并强制静音。
   - **规范**：通过 `WindowCaptureService.IsSameAppForeground(target)` 同时比对 `Hwnd`、`GetAncestor(GA_ROOTOWNER)`、`ProcessId` 与 `ProcessName`，并将 `AutoMuteOnBlur` 默认设为 `false`。

---

## 2. OCR 识别与对话匹配引擎（冷启动 / 中途切入 / 云游戏）

1. **云游戏 H.264 压缩导致底部琥珀箭头门控漏检**
   - **现象**：云·原神 4:2:0 色度抽样与视频码率压缩会冲淡底部 `#FFB703` 小箭头饱和度，硬开箭头门控会导致整句漏识别。
   - **规范**：默认关闭 `_requireArrowGate = false`，改由 ROI 帧差（MAD）+ 字幕文本质量 + 多层相似度与防抖兜底。
2. **中途接盘（如第 112 句）与短句误撞平衡**
   - **现象**：玩家做到任务一半才开软件，此时游标为 `-1`，必须走 Tier 3 全局兜底；若全局阈值过高（`0.90`），云游戏 1~2 个错别字就会匹配失败；若过低，大世界杂字或短句（“嗯。”“好的。”）会误触。
   - **规范**：
     - Tier 3 全局阈值设为：**有角色名匹配 `0.82`，无角色名 `0.85`**，配合 `Windows.Media.Ocr` 形近字折叠表（`己/已/巳`、`未/末`、`日/曰`、`口/囗/〇`、`人/入`、`土/士`、`干/千/于`、`太/大`、`买/卖`）与角色名模糊加权（精确 `+0.05`，模糊 `+0.03`）。
     - **自适应快速通道（Fast-Path）**：当 `Score >= 0.93 && QueryLength >= 6 && Margin >= 0.08` 时免去 `150ms` 防抖，首帧瞬时触发播音（冷启动 & 中途切入提速 ~150ms）；短句与低分差候选仍严格走 `150ms` 防抖，确保大世界零误触且不污染游标。
     - **自适应轮询帧率**：冷启动/未锁定或画面变化（`MAD >= 1.2`）时提速至 **20Hz（50ms）**，静止在已播放台词上时回落至 **10Hz（100ms）**。
3. **测试必须覆盖真实网页模拟器与回归矩阵**
   - 任何抓取/OCR/匹配改动后，必须用 `tools/genshin_simulator/live_test.html` 在真实浏览器窗口下跑通回归测试集（冷启动、大世界噪音、中途切入 #112/#260、短句、打字机半句、狂点切句、选项遮罩、黑屏过场、至冬亮雪地、云游戏模糊无箭头、`{NICKNAME}` 通配符）。

---

## 3. 音频播放与 `.vpack` 打包规范

1. **Opus 零落盘内存解码 + 零文件锁卸载**
   - 严禁把 `.vpack` 内的 `.opus` 解压到临时文件再播放（易残留且导致卸载报文件占用）；统一用 `Concentus.Oggfile` 直接从 `MemoryStream` 解码 PCM 喂给 `NAudio`，卸载语音包时零文件锁。
2. **打包压缩方式必须为 `ZIP_STORED`**
   - `.opus` 已高度压缩，二次 `ZIP_DEFLATED` 既省不下体积又拖慢随机读取；`.vpack` 统一使用 `ZIP_STORED`，并通过 `tools/vpack_validate.py` 强制校验 `missing_audio == 0`、`0 errors, 0 warnings`。
3. **客户端发布包与语音包解耦**
   - 发布客户端压缩包（如 `VoxQuest-v0.3.x-win-x64.zip`）时，保持干净的首次启动状态（不含预装 `.vpack`），仅附带 `profiles/*.json`，让用户独立导入任意章节 `.vpack`。

---

## 4. Qwen3-TTS 1.7B 离线语音生产与剧本解析坑

1. **绝不触碰系统 Conda `pytorch` 环境**
   - 所有 TTS 推理与脚本统一使用项目独立虚拟环境 `D:\Workspace\genshin-quest-dub\.venv-tts\Scripts\python.exe`，权重 100% 复用 `workspace/ms_cache/`。
2. **FFmpeg 响度归一化必须显式保持原采样率**
   - `loudnorm=I=-16:TP=-1.5:LRA=11` 默认会把输出重采样到 192kHz，导致 WAV 体积暴涨 8 倍；必须显式加 `-ar <orig_sr>`（Qwen3-TTS 为 24000Hz）。
3. **Project Amber (`gi.yatta.moe`) 剧本解析两大陷阱**
   - `items` 字典中台词 ID 是 **字典键名**（如 `"770000201"`），不是节点里的 `"id"` 字段；漏取键名会导致所有台词被去重吞掉。
   - 必须人工/规则消歧 `role == "？？？"`（如《白与黑的变奏舞》`77012` 里的 `？？？` 实为执行官**桑多涅**，`77235–77237` 为门外的**奥黛塔/沃雅妮莎**，`770050133`/`770110131` 为黑屏**旁白**），不可一刀切扔进杂兵音色。
4. **选品与配音合规红线（只配纯 NPC 主导的无声大支线）**
   - 启动 TTS 构建前，必须核查核心出场角色是否已有官方配音（自机角色、执行官、魔神任务常驻角色等）。例如《白与黑的变奏舞》（`10284`）虽为无配音世界任务，但奥黛塔（潘丹妮）、沃雅妮莎（苏婉）、桑多涅三人占了 91.3% 台词，既严禁克隆官方 CV 声音，套原创 AI 声线又会导致强烈出戏。
   - **选品铁律**：优先挑选像《卑劣者的穷街陋巷》（`10283`）这类 **纯 NPC 担纲、台词量大、无官方 CV 冲突** 的大型世界任务；若纯 NPC 大支线中偶有少量自机客串，默认跳过自机台词仅配 NPC。

---

## 5. Windows 桌面写入与 Git 版本管理规范

1. **Windows 受控文件夹访问（Controlled Folder Access）**
   - Python 直接向 `D:\Desktop\` 写 `.zip` 会触发 `PermissionError`；统一先生成到 `workspace/releases/`，再由 PowerShell `Copy-Item` 复制到 `[Environment]::GetFolderPath('Desktop')`。
2. **Git 版本管理纪律**
   - `.gitignore` 严格忽略 `bin/`、`obj/`、`.venv*/`、`workspace/build_*/`、`workspace/ms_cache/`、`*.wav`、`*.opus`、`*.vpack`、`*.zip`、`workspace/ui_audit/*.png`，保持仓库轻量。
   - 每次重大里程碑或发包前先跑通 `QuestDub.SelfTest` 与回归测试，提交并打 Annotated Tag（如 `v0.3.2`、`v0.3.3`），确保随时一键回退。
