### 修复
- `td.exe` 的版本元数据纳入发布版本管理，不再停留在 `1.0.0.0`。
- 发布脚本和 CI 同时校验主程序、CLI 与 Skill 的版本，避免发布包内容与 Release 标签漂移。
- CLI 状态、帮助和自描述 schema 统一使用 ToDooo2 名称，Skill 说明也同步更新。

### 发布资产
- x64：`ToDooo-2.0.1-win-x64.zip`、`ToDooo-2.0.1-setup.exe`
- ARM64：`ToDooo-2.0.1-win-arm64.zip`、`ToDooo-2.0.1-arm64-setup.exe`
