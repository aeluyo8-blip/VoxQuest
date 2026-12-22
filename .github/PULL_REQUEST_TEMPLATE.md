## 变更说明
<!-- 简述本次 PR 解决的问题或新增的内容 -->

## 贡献类型
- [ ] 投稿 `.vpack` 语音包链接（同步更新 `VOICEPACKS.md` 与 `registry/registry.json`）
- [ ] 新增或更新游戏配置（`profiles/<game_id>.json`）
- [ ] 客户端识别 / 状态机 / UI 改进（`client/`）
- [ ] 语音包制作工具链或文档改进（`tools/` / `colab/` / `docs/`）

## 合并前自检
- [ ] 未向仓库提交 `.vpack`、`*.wav`、`*.opus`、`*.zip` 或模型权重等大文件
- [ ] 严格遵守 100% 屏幕 OCR 只读零注入边界与零官方 CV 克隆红线
- [ ] 若修改了客户端代码，已运行 `dotnet test client/QuestDub.Tests/QuestDub.Tests.csproj -c Release`
- [ ] 若修改了抓屏 / OCR / 匹配 / 状态机，已运行 `powershell -ExecutionPolicy Bypass -File tools/run_regression.ps1` 且 **10 / 10 PASS**