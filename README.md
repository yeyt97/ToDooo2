# ToDooo2

English · [简体中文](README.zh-CN.md)

**One iCloud sign-in. Apple Reminders and Apple Calendar together.**
ToDooo2 is a lightweight Windows 11 desktop client that rebuilds the Apple Reminders experience — lists, tags, subtasks and notifications — with WinUI 3, and brings a month-view Apple Calendar, sticky notes, a CLI and an AI Skill into the same app.

<p align="center">
  <img src="docs/images/main.png" width="360" alt="ToDooo2 main window: reminder list tabs, task cards, due dates and tags">
</p>

## Why ToDooo2

- **One account, two syncs** — Apple Reminders and Apple Calendar share a single iCloud sign-in. No separate server address or app-specific password any more.
- **True two-way sync** — Creating, editing, completing, deleting or moving a reminder on Windows writes back to iCloud. Calendar events also sync both ways, including rescheduling and moving between calendars.
- **Rebuilt for Windows** — Not a web page in a window: a native WinUI 3 interface with dark mode, acrylic, multi-monitor DPI handling, touch-friendly window dragging and system notifications.
- **Local cache and offline queue** — Keep browsing and editing through network hiccups. Pending edits go into a persistent queue and resume syncing when the connection returns.
- **Agent-ready** — The installer bundles `td.exe` and the `todooo` Skill, with every command discoverable through `td schema --json`.

## Interface

### Reminders

<p align="center">
  <img src="docs/images/main.png" width="360" alt="Reminders view">
</p>

- Reminder lists appear as tabs that can be reordered by dragging, and their collapsed state is remembered. Dragging a task onto another tab moves it to that reminder list.
- Smart views show counts for Today / Tomorrow / This Week / Overdue, with a choice of all lists or a single list.
- Task cards support due dates, notes, tags, important flags, subtasks, recurrence rules and completion state.
- The search box only appears when search is expanded. Completed items linger briefly instead of vanishing the moment they are checked.
- The add-task composer uses an acrylic surface tinted with the current list colour. On confirm it shrinks into a circular sync indicator, then eases back into the plus button.
- Unwanted reminder lists can be hidden from the main window and settings. Hiding only affects display; iCloud data is never deleted.

### Calendar

<p align="center">
  <img src="docs/images/calendar.png" width="940" alt="ToDooo2 calendar: Apple Calendar events and reminders">
</p>

- Month and day views, with all-day, multi-day and recurring events rendered in their Apple Calendar colours.
- Drag a single-day event to reschedule it, or move an event to another calendar.
- Each calendar can be toggled independently. Reminders have their own filter inside the calendar, so you can choose which reminder lists appear there.
- The calendar sidebar lists the selected day's events and reminders. In the month view, reminders are marked with solid dots in their list colour.
- The calendar is its own window with remembered position and size, edge resizing and auto-hide behaviour.

### Sticky notes

- Separate coloured note windows with pin-on-top, font size, opacity, auto-retract at the top edge, and restoration of the notes that were open last time.
- In sticky-note page mode, the add button sits in the bottom-right corner as a circular plus in the current note colour.
- Clicking an already-open note in the sticky-note manager brings that window to the front and flashes it once in its own colour so you can find it.
- Sticky notes are stored locally and do not sync with iCloud.

### Settings and notifications

- The General page brings iCloud connection status, switch account and sign out together in one place.
- The Calendar page manages auto-refresh, default calendar, font size, first day of the week and the month-view title style.
- Reminder notifications offer **Done** and **Dismiss**; due reminders and recurrence rules are processed continuously by the app.
- In-app updates pull from the [yeyt97/ToDooo2](https://github.com/yeyt97/ToDooo2) Releases and pick the x64 or ARM64 package matching the running Windows architecture.

## How iCloud sync works

ToDooo2 signs in through Apple's official login page, including two-factor authentication, and stores the session in Windows Credential Manager. Reminders and calendar both obtain their service endpoints from that one session:

- **Reminders** use the iCloud Reminders data API, preserving lists, tags, subtasks, completion state and recurrence rules.
- **Calendar** uses the calendar service of the same account, caches raw iCalendar data and expands recurring events on read.
- Every write is applied locally first and then queued for sync; failed operations are never silently dropped.
- Signing out only ends the session — existing local caches stay on the PC and you will be asked to sign in to iCloud again next time.

> ToDooo2 is a personal open-source project and is not affiliated with Apple. Sync depends on Apple's iCloud services. Windows 11 22H2 or later is required.

## Install

Download from [Releases](https://github.com/yeyt97/ToDooo2/releases):

| Architecture | Installer | Portable |
| --- | --- | --- |
| Windows x64 | `ToDooo-<version>-setup.exe` | `ToDooo-<version>-win-x64.zip` |
| Windows ARM64 | `ToDooo-<version>-arm64-setup.exe` | `ToDooo-<version>-win-arm64.zip` |

The installer is per-user and needs no administrator rights. The portable ZIP runs `ToDooo.exe` after extraction. Both packages include:

- a self-contained app that needs no separate .NET runtime;
- the `cli/td.exe` command-line tool;
- the `skills/todooo/SKILL.md` AI Skill.

Current builds are not code-signed, so SmartScreen may prompt on first launch. Choose "More info → Run anyway".

## Data location and privacy

The default data directory is `%LocalAppData%\ToDoooApple`:

- `icloud/cache.db` — Apple Reminders cache, tags and the pending upload queue;
- `todo.db` — Apple Calendar cache and local app state;
- `settings.json` — appearance, window bounds, filters, visible lists and sync preferences;
- Windows Credential Manager — the encrypted iCloud session.

The app sends no telemetry and uses no third-party analytics. Beyond Apple iCloud sync, the only network access is the place-search provider you explicitly enable when using location suggestions.

## CLI and AI Skill

Both the portable and installed builds expose `td` in a terminal:

```powershell
td status --json
td schema --json
td todo list --filter open --json
td cal list --from 2026-12-01 --to 2026-12-31 --json
```

`td` hands commands to the running ToDooo2 instance over a named pipe, so the UI updates immediately and notifications and iCloud sync stay with the desktop app. Install the Skill:

```powershell
npx skills add yeyt97/ToDooo2
```

Run `td schema --json` at any time for the full list of commands, parameters, time formats and exit codes.

## Build from source

Requires Windows 11, the [.NET 11 SDK](https://dotnet.microsoft.com/) and the Windows App SDK build tools.

```powershell
# Debug build
dotnet build src/ToDooo.App/ToDooo.csproj -p:Platform=x64

# Unit tests
dotnet test tests/ToDooo.Tests/ToDooo.Tests.csproj

# Self-contained publish
dotnet publish src/ToDooo.App/ToDooo.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:WindowsAppSDKSelfContained=true
dotnet publish src/ToDooo.App/ToDooo.csproj -c Release -r win-arm64 --self-contained true -p:Platform=ARM64 -p:WindowsAppSDKSelfContained=true
```

The one-step release script keeps the app, CLI and Skill versions in sync, runs the tests, and builds the x64 and ARM64 app, `td.exe`, ZIPs and installers:

```powershell
pwsh scripts/release.ps1 -Version 2.1.0
```

Pushing a `v*` tag makes GitHub Actions build both architectures in parallel, generate the installers, verify versions and publish the GitHub Release.

Live iCloud tests are skipped by default. Enable them with:

```powershell
$env:CALDAV_APPLE_ID = 'you@example.com'
$env:CALDAV_APP_PASSWORD = 'your-app-password'
dotnet test --filter LiveICloud
```

## Demo data and screenshots

The README screenshots use entirely fictional data and never come from a real account. Demo mode only opens local test reminder lists and makes no iCloud connection:

```powershell
$env:TODOOO_DATA_DIR = "$env:TEMP\todooo-demo"
$env:TODOOO_DEMO_ACCOUNT = "1"
python scripts/make-demo-data.py

# Build once with these same environment variables, then launch ToDooo.exe
dotnet build src/ToDooo.App/ToDooo.csproj -c Debug -p:Platform=x64
```

`TODOOO_DATA_DIR` switches both the data directory and the single-instance name, so a demo instance can run next to your normal one without touching real data. `TODOOO_DEMO_ACCOUNT=1` forces the local demo account.

## Project structure

```text
src/ToDooo.App/
├── MainWindow.xaml(.cs)          # Main window, hotkeys, tray and plugin host
├── MainWindow.CloudTabs.cs       # Reminder list tabs and groups
├── MainWindow.ListComposer.cs    # Add-task composer and confirm animation
├── MainWindow.TodoMorph.cs       # Task, subtask and drag interactions
├── Services/                     # Sync, cache, notifications, settings, auto-update
├── Services/ICloud/              # Unified session, reminders and calendar transport
├── ViewModels/                   # Filtering, sorting and list state
├── Views/                        # Calendar, settings, editor and sticky note windows
├── Models/                       # Task, tag, reminder list and calendar event models
└── Helpers/                      # DPI, window dragging, natural-language dates
src/ToDooo.Cli/                   # td command-line entry point
skills/todooo/SKILL.md            # Agent Skill
tests/ToDooo.Tests/               # xUnit tests
scripts/                          # Release and demo data scripts
```

## License

[MIT](LICENSE) © 2026 yyt
