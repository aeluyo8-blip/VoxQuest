# 客户端架构（C# / .NET 9 + Avalonia + Velopack）

> 当前状态：Phase 1 待初始化（完成 Phase 0 首个 `.vpack` 音质验证后启动）

## 核心模块划分

```text
client/
├── QuestDub.Core/          # 纯跨游戏核心引擎（零游戏硬编码）
│   ├── Capture/            # DXGI Desktop Duplication（首选）+ WGC（CreateFreeThreaded 备选）
│   ├── Vision/             # 帧差门禁 + 锚点检测 + 内存中 HSV 白字掩码剥离
│   ├── Ocr/                # RapidOCR (PP-OCRv5_mobile ONNX/OpenVINO CPU) + WinRT OCR 备选
│   ├── Matcher/            # 游标状态机 + 局部窗口前缀模糊匹配 + 失步全局重定位
│   ├── Audio/              # 预解码 PCM 内存池 + 20ms 线性淡出混音 + 150ms 狂点防抖 + WASAPI 回环 VAD
│   └── VPack/              # 单文件 .vpack 容器零解压读取（manifest + index.sqlite + lines.ogg.bundle）
├── QuestDub.App/           # Avalonia 跨平台/Windows 桌面主控台（任务库按需下载、播报策略、调试日志）
└── QuestDub.Overlay/       # 原生 Win32 透明穿透框选层（WS_EX_TRANSPARENT | WS_EX_LAYERED，支持 Per-Monitor V2 DPI 与游戏窗口跟随）
```
