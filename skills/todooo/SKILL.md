---
name: todooo
version: 2.5.0
source: https://github.com/yeyt97/ToDooo2
description: 通过 td 命令行管理本机 ToDooo2 的待办、子任务、提醒列表和日程（含 iCloud 双向同步）。当用户要求查看、添加、修改、完成、删除待办或子任务，管理 iCloud 提醒列表，或者查看、创建、删除、同步日历日程时使用。
---

# ToDooo2 (`td`)

用 `td` 命令行与运行中的 ToDooo2 桌面应用通信。所有写入都经由命名管道交给常驻进程，**界面立刻可见、提醒照常触发**；不要直接读写 `todo.db`。

- 应用未运行时，`td` 会自动以 `/bg` 静默拉起托盘实例并重试（`td status` 除外）；加 `--no-start` 可关闭自动拉起。
- 输出被重定向时自动返回 UTF-8 JSON；交互终端可显式加 `--json`。
- 完整命令与字段随时可通过 `td schema --json` 自查。

## 常用命令

### 状态与自发现
```powershell
td status --json
td schema --json
```

### 待办（Todo）
```powershell
# 新建（支持 ISO 时间或中文自然语言；建议 Agent 重试时带 --dedupe-key）
td todo add "写周报" --due "明天 9:00" --important --note "附上周数据" --tag 工作 --dedupe-key "agent-20261211-01" --json

# 标签（--tag 是 iCloud 提醒事项文本标签，不要求预先存在；可重复传或用逗号分隔）
td todo add "整理发票" --tag 财务 --tag 2026 --json

# 新建到指定 iCloud 提醒列表（--list 收列表名称或 ID）
td todo add "买咖啡豆" --list "生活" --json

# 列表（filter: all | open | done | overdue | today；--tag 按文本标签筛选，多个需同时满足）
td todo list --filter open --limit 50 --json
td todo list --tag 财务 --json
td todo list --search "周报" --json
td todo list --list "工作" --json

# 查看单条（含子任务，从 1 编号）
td todo show 12 --json

# 修改（只改传入的字段；--clear-due 清除截止时间）
td todo update 12 --title "新标题" --due "2026-12-15 18:00" --json

# 修改标签（--tag 替换全部标签，--tag "" 清空；--add-tag 追加，--remove-tag 移除）
td todo update 12 --add-tag 紧急 --remove-tag 待整理 --json

# 把待办真正迁移到另一个 iCloud 提醒列表
td todo update 12 --list "工作" --json

# 完成 / 取消完成
td todo done 12 --json
td todo undone 12 --json

# 删除（不可撤销，必须显式 --force，执行前应先向用户确认）
td todo delete 12 --force --json
```

### 提醒列表（Reminder Lists）
列表名称可以给名称或 ID；有同名列表时必须用 ID。颜色支持调色板键、中文名或 `#RRGGBB`：
```powershell
td lists --json
td lists add "学习" --color green --json
td lists update "学习" --title "课程" --color blue --json
td lists rename "课程" "学习计划" --json
td lists color "学习计划" red --json

# 删除列表会同步删除其中的全部提醒事项（含子任务），必须 --force 且先向用户确认
td lists delete "学习计划" --force --json
```

### 子任务（Subtask）
子任务按父待办内从 `1` 开始的序号定位（与 `td todo show` 显示一致），支持标题、备注、截止时间、完成态全部字段：
```powershell
td todo subtask add 12 "收集数据" --due "明天 10:00" --note "先拉上月报表" --tag 资料 --json
td todo subtask list 12 --json
td todo subtask update 12 1 --title "整理数据" --due "后天 12:00" --note "含同比增长" --tag 核对 --done false --json
td todo subtask update 12 1 --clear-due --json
td todo subtask done 12 1 --json
td todo subtask undone 12 1 --json
td todo subtask rename 12 1 "整理数据" --json
td todo subtask delete 12 1 --force --json
```

### 日历（Calendar）
```powershell
# 查看日历集合（defaultCalendar 为不传 --calendar 时的默认写入目标）
td cal calendars --json

# 首次使用或刷新 iCloud 日历缓存（与提醒事项共用一次登录）
td cal sync --json

# 查日程（读同步缓存；默认今天起 30 天）
td cal list --from "2026-12-01" --to "2026-12-31" --json

# 写日程（不传 --end 默认 1 小时；全天用 --all-day --date）
td cal add "产品评审" --start "明天 15:00" --end "明天 16:00" --location "3楼会议室" --url "https://example.com" --json
td cal add "年度体检" --all-day --date "2026-12-15" --json

# 改日程（按 UID，只改传入的字段；--clear-repeat 清除重复）
td cal update "<uid>" --title "产品评审（改期）" --start "后天 14:00" --location "4楼" --json

# 删日程（按 UID，循环日程会删整个系列；必须 --force 且先向用户确认）
td cal delete "<uid>" --force --json

# 立刻与 iCloud 双向同步
td cal sync --json
```

## 关键约定与退出码

- **时间**：输入和输出均为本地时间。输入支持 `2026-12-12 09:00`、`明天 9:00`、`周五`、`3天后`；输出为带时区偏移的 ISO 8601。
- **幂等**：新建待办传 `--dedupe-key <唯一键>`，重复调用不会插第二条，返回 `deduplicated: true`。
- **标签**：`--tag` 对应 iCloud 提醒事项的文本标签，新名字会自动创建（限文字、数字、`_`、`-`，最长 128 字符），JSON 中见 `tags` 字段；`--color-tag` 才是旧版 0–7 的本地颜色标签。
- **破坏性操作**：`todo delete`、`todo subtask delete`、`cal delete`、`lists delete` 必须带 `--force`；调用前先确认用户意图。删除提醒列表会同时删除列表里的全部提醒事项。
- **退出码**：
  - `0`：成功
  - `2`：参数错误，或缺少 `--force` 确认
  - `3`：找不到目标（待办 / 子任务 / 日程 / 日历 / 提醒列表）
  - `5`：应用不可用、超时或网络不通（可重试）
  - `6`：日程已存本机但尚未推到云端（网络恢复后自动补传）
  - `7`：需要用户处理 iCloud 账号或应用专用密码（重试无效，提示用户去「设置 › 日历」重登）
  - `8`：`td` 与 ToDooo2 协议版本不匹配
