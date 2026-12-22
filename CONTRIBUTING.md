# 参与贡献（Contributing to VoxQuest）

感谢你对 **VoxQuest（声途）** 的关注！无论是分享自制的 `.vpack` 语音包、适配新的无配音 RPG 游戏，还是改进 OCR 识别与状态机代码，我们都非常欢迎。

在提交任何 Issue 或 Pull Request 前，请遵守以下**两条底线**：
1. **严禁向 Git 仓库提交大文件**：`.vpack`、`*.wav`、`*.opus`、`*.zip`、模型权重等一律托管在外部（如 GitHub Releases / 网盘直链），仓库仅收录元数据与链接。
2. **严禁侵犯声音版权或越过只读边界**：不接收任何克隆官方 CV / 未授权真人的语音包投稿；不接收任何涉及游戏内存读取、DLL 注入、封包修改或自动键鼠操作的代码 PR。

---

## 1. 投稿 `.vpack` 语音包链接

如果你想把自制语音包收录进社区目录（[VOICEPACKS.md](./VOICEPACKS.md) 与 [registry/registry.json](./registry/registry.json)）：

1. 按 [语音包制作完整指南](./docs/VOICEPACK_GUIDE.md) 与 [VPACK Spec v1.0](./docs/VPACK_SPEC.md) 完成语音包制作。
2. 本地执行官方校验，确保 `errors` 为空且 `missing_audio == 0`：
   ```powershell
   python tools/vpack_validate.py <your_pack>.vpack
   ```
3. 计算文件字节数与 SHA-256：
   ```powershell
   (Get-Item <your_pack>.vpack).Length
   (Get-FileHash <your_pack>.vpack -Algorithm SHA256).Hash.ToLower()
   ```
4. 将 `.vpack` 上传至你自己的 GitHub Releases 或稳定直链网盘。
5. **方式 A（最简单）**：直接填写 [语音包投稿 Issue](../../issues/new?template=voicepack_submission.yml)。  
   **方式 B（直接提 PR）**：同步在 `VOICEPACKS.md` 的「社区共创语音包」表格新增一行，并在 `registry/registry.json` 的 `packs` 数组中追加对应条目（`pack_id` 需符合 `^[a-z0-9][a-z0-9._-]{2,127}$`，推荐 `<publisher>.<game>.<scope>.<lang>.<variant>`）。

---

## 2. 适配新游戏（新增 `profiles/<game_id>.json`）

VoxQuest 通过 `profiles/<game_id>.json` 解耦不同游戏的对话 UI 坐标与匹配策略，参考模板为 [profiles/hoyoverse.genshin_impact.json](./profiles/hoyoverse.genshin_impact.json)。

提交新游戏配置 PR 时，请包含：
- `profiles/<publisher>.<game_name>.json`：正确标注 `process_names`、`reference_resolution`、`regions.speaker`、`regions.dialogue`（归一化 `[x, y, w, h]` 坐标）与 `matching` 参数；
- 至少 1 张脱敏的 16:9 游戏对话界面坐标标定截图（附在 PR 描述中即可，无需提交进 Git）；
- 在 `registry/registry.json` 的 `profiles` 数组中同步补充声明。

---

## 3. 提交客户端或工具链代码 PR

### 本地开发环境
- **客户端**：Windows 10/11 (x64) + `.NET 9 SDK`（代码位于 `client/QuestDub.Core` 与 `client/QuestDub.App`）
- **工具链**：Python 3.10+（代码位于 `tools/`）

### 合并前强制自检
1. **单元测试全部通过**：
   ```powershell
   dotnet test client/QuestDub.Tests/QuestDub.Tests.csproj -c Release
   ```
2. **涉及抓屏 / OCR / 匹配 / 状态机的改动，必须运行 S1–S10 端到端回归测试**：
   ```powershell
   powershell -ExecutionPolicy Bypass -File tools/run_regression.ps1
   ```
   请将生成的 `workspace/logs/regression_report.md` 摘要（要求 **10 / 10 PASS**、静默误触为 0）粘贴到 PR 描述中。
3. 若修改了 `.vpack` 字段或安全规则，请同步更新 [docs/VPACK_SPEC.md](./docs/VPACK_SPEC.md) 与 [tools/vpack_validate.py](./tools/vpack_validate.py)。
