# ToDooo2

[English](README.md) · 简体中文

**一次登录 iCloud，同时使用 Apple 提醒事项和 Apple 日历。**
ToDooo2 是一个面向 Windows 11 的轻量桌面客户端，用 WinUI 3 重建了 Apple 提醒事项的列表、标签、子任务和通知体验，并把月视图日历、便签、命令行与 AI Skill 放在同一个应用里。

<p align="center">
  <img src="docs/images/main.png" width="360" alt="ToDooo2 主窗口：提醒列表标签页、任务卡片、截止时间和标签">
</p>

## 为什么是 ToDooo2

- **一个账号，两个同步**：Apple 提醒事项和 Apple 日历共用同一次 iCloud 登录，不再分别填写服务器和应用专用密码。
- **真正的双向同步**：在 Windows 上新建、编辑、完成、删除或移动提醒事项，会写回 iCloud；日历日程同样支持双向修改、改期和跨日历移动。
- **为 Windows 重新设计**：不是把网页套进窗口，而是原生 WinUI 3 界面，支持深色模式、毛玻璃、多显示器 DPI、触屏拖动和系统通知。
- **本地缓存与离线队列**：网络波动时仍能浏览和编辑，待补传的改动进入持久队列，恢复后继续同步。
- **可被 Agent 操作**：安装包自带 `td.exe` 和 `todooo` Skill，可通过 `td schema --json` 自描述发现全部命令。

## 界面

### 提醒事项

<p align="center">
  <img src="docs/images/main.png" width="360" alt="提醒事项界面">
</p>

- 提醒列表以标签页展示，支持拖动排序和折叠状态记忆；拖动任务到另一个标签页会修改它所属的提醒列表。
- 智能视图显示「今天 / 明天 / 本周 / 已逾期」数量，可按全部列表或单个列表查看。
- 任务卡片支持截止时间、备注、标签、重要标记、子任务、重复规则和完成态。
- 搜索框仅在展开搜索时出现；已完成项目延迟消失，避免刚勾选就找不到。
- 添加任务框使用融入当前列表色的毛玻璃样式，确认后收缩为圆形同步状态，再平滑回到加号按钮。
- 主窗口和设置里可以隐藏不需要的提醒列表；隐藏只影响显示，不会删除 iCloud 数据。

### 日历

<p align="center">
  <img src="docs/images/calendar.png" width="940" alt="ToDooo2 日历：Apple 日历日程和提醒事项">
</p>

- 月视图和日视图；全天、跨日与循环日程按 Apple 日历颜色显示。
- 拖动单日日程即可改期，也可在多个日历之间移动。
- 每个日历单独控制显示；提醒事项还可以在日历筛选里单独选择显示哪些列表。
- 日历侧栏会展示当天日程和提醒事项；月视图里的提醒事项用实心圆点标记，颜色跟随所属列表。
- 日历是独立窗口，支持记忆位置、尺寸、四边缩放和自动隐藏。

### 便签

- 独立彩色便签窗口，支持置顶、字号、透明度、自动贴顶收起和恢复上次打开的便签。
- 「便签页模式」下添加按钮固定在右下角，使用当前便签颜色的圆形加号。
- 便签管理窗口点击已打开便签时，会把窗口带到前台并闪一次自身颜色，方便定位。
- 便签仅保存在本机，不参与 iCloud 同步。

### 设置与通知

- 通用页集中管理 iCloud 连接状态、切换账号和退出登录。
- 日历页管理自动刷新、默认日历、字号、每周起始日和月视图月份提示样式。
- 提醒通知支持「已完成」与「取消」；截止提醒和重复规则由应用持续处理。
- 自动更新从 [`yeyt97/ToDooo2`](https://github.com/yeyt97/ToDooo2) 的 Release 获取，并按当前系统选择 x64 或 ARM64 安装包。

## iCloud 同步说明

ToDooo2 使用 Apple 官方登录页面完成账号验证和双重认证，然后把登录会话保存在本机 Windows 凭据库中。提醒事项和日历从同一会话中取得服务入口：

- **提醒事项**走 iCloud Reminders 数据接口，保留列表、标签、子任务、完成状态和重复规则。
- **日历**走该账号对应的日历服务，缓存原始 iCalendar 数据并在读取时展开重复事件。
- 所有写入先在本地应用，再进入同步队列；失败的操作不会静默丢失。
- 退出登录只结束会话，本机已有缓存会保留；下次启动时需要重新登录 iCloud。

> ToDooo2 是个人开源项目，与 Apple 没有关联。同步能力依赖 Apple 的 iCloud 服务；系统要求 Windows 11 22H2 或更新版本。

## 安装

从 [Releases](https://github.com/yeyt97/ToDooo2/releases) 下载：

| 架构 | 安装版 | 便携版 |
| --- | --- | --- |
| Windows x64 | `ToDooo-<version>-setup.exe` | `ToDooo-<version>-win-x64.zip` |
| Windows ARM64 | `ToDooo-<version>-arm64-setup.exe` | `ToDooo-<version>-win-arm64.zip` |

安装版按用户安装，不需要管理员权限；便携版解压后运行 `ToDooo.exe`。两种包都包含：

- 自包含主程序，不要求单独安装 .NET 运行时；
- `cli/td.exe` 命令行工具；
- `skills/todooo/SKILL.md` AI Skill。

当前构建尚未代码签名，首次启动可能被 SmartScreen 提示；可选择「更多信息 → 仍要运行」。

## 数据位置与隐私

默认数据目录是 `%LocalAppData%\ToDoooApple`：

- `icloud/cache.db`：Apple 提醒事项缓存、标签和待上传队列；
- `todo.db`：Apple 日历缓存及本地应用状态；
- `settings.json`：外观、窗口位置、筛选、显示列表和同步偏好；
- Windows 凭据库：加密保存的 iCloud 会话。

应用不会上传遥测或使用第三方分析服务。除 Apple iCloud 同步外，只有在你主动启用地点联想时才访问所选地点的搜索服务。

## 命令行与 AI Skill

便携包或安装版都可以在终端使用 `td`：

```powershell
td status --json
td schema --json
td todo list --filter open --json
td cal list --from 2026-12-01 --to 2026-12-31 --json
```

`td` 通过命名管道把命令交给正在运行的 ToDooo2，因此界面会立即更新，通知和 iCloud 同步仍由桌面应用处理。安装 Skill：

```powershell
npx skills add yeyt97/ToDooo2
```

完整命令、参数、时间格式和退出码可随时通过 `td schema --json` 查看。

## 从源码构建

要求 Windows 11、[.NET 11 SDK](https://dotnet.microsoft.com/) 和 Windows App SDK 构建环境。

```powershell
# Debug 构建
dotnet build src/ToDooo.App/ToDooo.csproj -p:Platform=x64

# 单元测试
dotnet test tests/ToDooo.Tests/ToDooo.Tests.csproj

# 自包含发布
dotnet publish src/ToDooo.App/ToDooo.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:WindowsAppSDKSelfContained=true
dotnet publish src/ToDooo.App/ToDooo.csproj -c Release -r win-arm64 --self-contained true -p:Platform=ARM64 -p:WindowsAppSDKSelfContained=true
```

一步发布脚本会同步主程序、CLI 与 Skill 版本，运行测试，构建 x64 和 ARM64 主程序、`td.exe`、ZIP 与安装包：

```powershell
pwsh scripts/release.ps1 -Version 2.0.1
```

推送 `v*` 标签后，GitHub Actions 会并行构建两个架构、生成安装包、校验版本并发布 GitHub Release。

真实 iCloud 测试默认跳过；需要时设置：

```powershell
$env:CALDAV_APPLE_ID = 'you@example.com'
$env:CALDAV_APP_PASSWORD = 'your-app-password'
dotnet test --filter LiveICloud
```

## 演示数据与截图

README 截图使用完全虚构的数据，不来自任何真实账号。演示模式只打开本地测试提醒列表，不连接 iCloud：

```powershell
$env:TODOOO_DATA_DIR = "$env:TEMP\todooo-demo"
$env:TODOOO_DEMO_ACCOUNT = "1"
python scripts/make-demo-data.py

# 先用同一组环境变量完成一次 Debug 构建并启动 ToDooo.exe
dotnet build src/ToDooo.App/ToDooo.csproj -c Debug -p:Platform=x64
```

`TODOOO_DATA_DIR` 会切换数据目录和单实例名，因此演示实例可以与正式实例同时运行，不会碰到真实数据；`TODOOO_DEMO_ACCOUNT=1` 则强制使用本地演示账号。

## 项目结构

```text
src/ToDooo.App/
├── MainWindow.xaml(.cs)          # 主窗口、热键、托盘与插件宿主
├── MainWindow.CloudTabs.cs       # 提醒列表标签页与分组
├── MainWindow.ListComposer.cs    # 添加任务框与确认动效
├── MainWindow.TodoMorph.cs       # 任务、子任务与拖动交互
├── Services/                     # 同步、缓存、通知、设置、自动更新
├── Services/ICloud/              # 统一会话、提醒事项与日历传输
├── ViewModels/                   # 过滤、排序和列表状态
├── Views/                        # 日历、设置、编辑器和便签窗口
├── Models/                       # 任务、标签、提醒列表与日程模型
└── Helpers/                      # DPI、窗口拖动、自然语言日期等
src/ToDooo.Cli/                   # td 命令行入口
skills/todooo/SKILL.md            # Agent Skill
tests/ToDooo.Tests/               # xUnit 测试
scripts/                          # 发布与演示数据脚本
```

## 许可证

[MIT](LICENSE) © 2026 yyt
