### 新增
- CLI 的 `--tag` 改为直接读写 iCloud 提醒事项标签：支持添加尚不存在的新标签（自动创建），支持重复传入或用逗号分隔多个标签。
- `td todo update` 新增 `--add-tag` 和 `--remove-tag`，可单独追加或移除指定标签；`--tag ""` 可清空全部标签。
- 子任务 `td todo subtask add` 和 `td todo subtask update` 支持 `--tag` 设置标签。

### 改进
- `td todo list --tag` 改为按 iCloud 文本标签筛选（多个标签需同时满足）；JSON 输出新增 `tags` 字段，`td` 文本列表与详情同步显示标签。
- 旧版本地颜色标签改用 `--color-tag`（0–7 下标或设置中的名字），不再占用 `--tag`。
- 更新 Skill 说明，补充文本标签的添加、筛选和修改用法。

### 发布资产
- x64：`ToDooo-2.5.0-win-x64.zip`、`ToDooo-2.5.0-setup.exe`
- ARM64：`ToDooo-2.5.0-win-arm64.zip`、`ToDooo-2.5.0-arm64-setup.exe`
