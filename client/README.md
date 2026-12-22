# VoxQuest 客户端（.NET 9 + Avalonia）

本目录包含 VoxQuest（声途）Windows 桌面离线语音播放器源码：

- `QuestDub.Core/`：核心匹配引擎（三层前向游标 + 同形字归一化 + 50ms 快通状态机）、`VPACK Spec v1.0` 零落盘解析器与 `NAudio + Concentus` Opus 音频总线。
- `QuestDub.App/`：Avalonia 11 桌面 UI、WGC → DWM → BitBlt 三层抓屏服务、`Windows.Media.Ocr` 识别服务，以及 `--regression` 无头回归测试入口。
- `QuestDub.Tests/`：匹配引擎、状态机与 VPACK 安全校验单元测试。
- `QuestDub.OcrBench/` & `QuestDub.SelfTest/`：OCR 预处理基准与音频自测工具。

## 构建与测试

```powershell
# 运行单元测试
dotnet test client/QuestDub.Tests/QuestDub.Tests.csproj -c Release

# 发布自包含便携版
dotnet publish client/QuestDub.App/QuestDub.App.csproj -c Release -r win-x64 --self-contained true -o publish/VoxQuest
```