"""
Generate fictional data for the README screenshots.

The app runs with TODOOO_DEMO_ACCOUNT=1 against the same throwaway
TODOOO_DATA_DIR. This creates:

- icloud/demo/cache.db: local-only demo reminders and lists
- todo.db: cached Apple Calendar collections and events
- settings.json: a readable dark theme and useful window defaults

Nothing here touches the real ToDooo data directory or any iCloud account.
"""

import json
import os
import sqlite3
import uuid
from datetime import date, datetime, time, timedelta, timezone
from pathlib import Path


ROOT = os.environ.get("TODOOO_DATA_DIR")
if not ROOT:
    raise SystemExit("Set TODOOO_DATA_DIR first (point it at a throwaway folder).")

ROOT_PATH = Path(ROOT).expanduser().resolve()
REAL_PATH = (Path(os.environ["LOCALAPPDATA"]) / "ToDoooApple").resolve()
if ROOT_PATH == REAL_PATH:
    raise SystemExit("Refusing to write demo data into the real ToDooo data directory.")

NOW = datetime.now().astimezone()
TODAY = NOW.date()
UTC_ISO = "%Y-%m-%dT%H:%M:%S.%fZ"
LOCAL_ISO = "%Y-%m-%dT%H:%M:%S"


def local_dt(days: int, hour: int, minute: int = 0) -> datetime:
    return datetime.combine(TODAY + timedelta(days=days), time(hour, minute), NOW.tzinfo)


def utc_iso(value: datetime) -> str:
    return value.astimezone(timezone.utc).strftime(UTC_ISO)


def local_iso(value: datetime) -> str:
    return value.strftime(LOCAL_ISO)


def fresh_sqlite(path: Path) -> sqlite3.Connection:
    path.parent.mkdir(parents=True, exist_ok=True)
    for suffix in ("", "-wal", "-shm"):
        candidate = Path(str(path) + suffix)
        if candidate.exists():
            candidate.unlink()
    return sqlite3.connect(path)


# ---------------------------------------------------------------------------
# Reminders: the local demo account uses icloud/demo/cache.db
# ---------------------------------------------------------------------------

cache_path = ROOT_PATH / "icloud" / "demo" / "cache.db"
cache = fresh_sqlite(cache_path)
cur = cache.cursor()
cur.executescript(
    """
    CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT);
    CREATE TABLE lists (
        id TEXT PRIMARY KEY,
        title TEXT NOT NULL,
        color_hex TEXT,
        count INTEGER NOT NULL DEFAULT 0,
        is_group INTEGER NOT NULL DEFAULT 0,
        position INTEGER NOT NULL DEFAULT 0
    );
    CREATE TABLE reminders (
        id TEXT PRIMARY KEY,
        list_id TEXT NOT NULL,
        parent_id TEXT,
        title TEXT NOT NULL DEFAULT '',
        description TEXT NOT NULL DEFAULT '',
        due_date TEXT,
        priority INTEGER NOT NULL DEFAULT 0,
        completed INTEGER NOT NULL DEFAULT 0,
        completed_date TEXT,
        flagged INTEGER NOT NULL DEFAULT 0,
        all_day INTEGER NOT NULL DEFAULT 0,
        deleted INTEGER NOT NULL DEFAULT 0,
        created TEXT,
        modified TEXT,
        change_tag TEXT,
        notified INTEGER NOT NULL DEFAULT 0,
        dirty INTEGER NOT NULL DEFAULT 0,
        recurrence TEXT,
        recurrence_ids TEXT,
        time_zone TEXT
    );
    CREATE TABLE tags (
        id TEXT PRIMARY KEY,
        name TEXT NOT NULL,
        reminder_id TEXT NOT NULL
    );
    CREATE TABLE related_records (
        id TEXT PRIMARY KEY,
        record_type TEXT NOT NULL,
        json TEXT NOT NULL
    );
    CREATE TABLE outbox (
        seq INTEGER PRIMARY KEY AUTOINCREMENT,
        reminder_id TEXT NOT NULL,
        op TEXT NOT NULL,
        payload TEXT NOT NULL,
        base_tag TEXT,
        created_at TEXT NOT NULL,
        attempts INTEGER NOT NULL DEFAULT 0,
        last_error TEXT
    );
    CREATE TABLE conflicts (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        reminder_id TEXT NOT NULL,
        local_json TEXT NOT NULL,
        remote_json TEXT NOT NULL,
        detected_at TEXT NOT NULL,
        resolved INTEGER NOT NULL DEFAULT 0
    );
    """
)

LISTS = [
    ("demo-work", "工作", "#3B82F6", 4),
    ("demo-life", "生活", "#22C55E", 4),
    ("demo-study", "学习", "#A855F7", 3),
    ("demo-ideas", "灵感", "#F59E0B", 2),
]
for position, (list_id, title, color, count) in enumerate(LISTS):
    cur.execute(
        "INSERT INTO lists(id,title,color_hex,count,is_group,position) VALUES(?,?,?,?,0,?)",
        (list_id, title, color, count, position),
    )

REMINDERS = [
    # id, list, parent, title, note, due days, hour, minute, flagged, completed, all_day
    ("task-review", "demo-work", None, "准备产品评审演示", "把新流程、交互稿和关键数据整理进演示稿。", 0, 15, 0, 1, 0, 0),
    ("task-followup", "demo-work", "task-review", "确认评审会议室", None, -1, 10, 0, 0, 1, 0),
    ("task-outline", "demo-work", "task-review", "完成演示大纲", None, -1, 16, 0, 0, 1, 0),
    ("task-rehearse", "demo-work", "task-review", "完整彩排一次", "重点检查 10 分钟的时间分配。", 0, 13, 30, 0, 0, 0),
    ("task-review-notes", "demo-work", None, "整理季度复盘", "汇总三个项目的进展、风险和下一步。", 1, 17, 0, 0, 0, 0),
    ("task-vendor", "demo-work", None, "回复供应商邮件", None, 2, 11, 0, 0, 0, 0),
    ("task-report", "demo-work", None, "发送本周周报", "已完成，保留在列表中展示完成态。", -1, 18, 0, 0, 1, 0),
    ("task-checkup", "demo-life", None, "预约年度体检", "记得空腹，并带上既往检查报告。", 2, 9, 30, 1, 0, 0),
    ("task-groceries", "demo-life", None, "周末采购清单", "牛奶、燕麦、水果和咖啡豆。", 3, 18, 0, 0, 0, 0),
    ("task-plants", "demo-life", None, "给阳台植物换盆", None, 6, 10, 0, 0, 0, 0),
    ("task-rent", "demo-life", None, "续签停车位", None, None, 0, 0, 0, 0, 0),
    ("task-book", "demo-study", None, "读《设计数据密集型应用》第 4 章", "记下编码、复制和一致性之间的取舍。", 4, 20, 30, 0, 0, 0),
    ("task-notes", "demo-study", None, "整理读书笔记", "把划线的段落整理成一篇短文。", 5, 21, 0, 0, 0, 0),
    ("task-course", "demo-study", None, "完成在线课程作业", None, -2, 19, 0, 0, 1, 0),
    ("task-sticky", "demo-ideas", None, "做一个更安静的便签窗口", "少一点装饰，多一点触感。", None, 0, 0, 0, 0, 0),
    ("task-shortcut", "demo-ideas", None, "设计一键收集入口", "全局快捷键呼出，输入后回车即保存。", None, 0, 0, 0, 0, 0),
]

for (
    reminder_id,
    list_id,
    parent_id,
    title,
    note,
    days,
    hour,
    minute,
    flagged,
    completed,
    all_day,
) in REMINDERS:
    due = utc_iso(local_dt(days, hour, minute)) if days is not None else None
    completed_at = utc_iso(NOW - timedelta(hours=3)) if completed else None
    cur.execute(
        """
        INSERT INTO reminders(
            id,list_id,parent_id,title,description,due_date,priority,completed,
            completed_date,flagged,all_day,deleted,created,modified,change_tag,
            notified,dirty,recurrence,recurrence_ids,time_zone
        ) VALUES(?,?,?,?,?,?,?,?,?,?,?,0,?,?,NULL,0,0,NULL,NULL,?)
        """,
        (
            reminder_id,
            list_id,
            parent_id,
            title,
            note or "",
            due,
            1 if flagged else 0,
            completed,
            completed_at,
            flagged,
            all_day,
            utc_iso(NOW - timedelta(days=8)),
            utc_iso(NOW - timedelta(hours=2)),
            "Asia/Shanghai",
        ),
    )

TAGS = [
    ("tag-review", "评审", "task-review"),
    ("tag-product", "产品", "task-review"),
    ("tag-recap", "复盘", "task-review-notes"),
    ("tag-communication", "沟通", "task-vendor"),
    ("tag-health", "健康", "task-checkup"),
    ("tag-home", "家庭", "task-groceries"),
    ("tag-reading", "阅读", "task-book"),
    ("tag-notes", "笔记", "task-notes"),
    ("tag-idea", "想法", "task-sticky"),
]
cur.executemany("INSERT INTO tags(id,name,reminder_id) VALUES(?,?,?)", TAGS)

cur.executemany(
    "INSERT INTO meta(key,value) VALUES(?,?)",
    [
        ("schema_version", "3"),
        ("demo_seeded", "1"),
        (
            "settings",
            json.dumps(
                {
                    "theme": "dark",
                    "sync_minutes": 1,
                    "notifications_enabled": True,
                    "default_list_id": "demo-work",
                    "onboarded": True,
                    "list_order": ["demo-work", "demo-life", "demo-study", "demo-ideas"],
                    "reminder_order": {},
                },
                ensure_ascii=False,
            ),
        ),
    ],
)
cache.commit()
cache.close()


# ---------------------------------------------------------------------------
# Calendar: todo.db stores the visible Apple Calendar cache
# ---------------------------------------------------------------------------

calendar_path = ROOT_PATH / "todo.db"
calendar = fresh_sqlite(calendar_path)
cur = calendar.cursor()
cur.executescript(
    """
    CREATE TABLE calendar_sources (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        href TEXT NOT NULL UNIQUE,
        display_name TEXT NOT NULL DEFAULT '',
        color TEXT NOT NULL DEFAULT '',
        is_visible INTEGER NOT NULL DEFAULT 1,
        sort_order INTEGER NOT NULL DEFAULT 0,
        sync_token TEXT NULL
    );
    CREATE TABLE calendar_events (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        calendar_href TEXT NOT NULL,
        resource_href TEXT NOT NULL,
        uid TEXT NOT NULL DEFAULT '',
        start_at TEXT NOT NULL,
        end_at TEXT NULL,
        is_all_day INTEGER NOT NULL DEFAULT 0,
        summary TEXT NOT NULL DEFAULT '',
        location TEXT NOT NULL DEFAULT '',
        recurrence_id TEXT NULL,
        rrule TEXT NOT NULL DEFAULT '',
        etag TEXT NOT NULL DEFAULT '',
        last_modified TEXT NULL,
        notes TEXT NOT NULL DEFAULT '',
        url TEXT NOT NULL DEFAULT '',
        categories TEXT NOT NULL DEFAULT '',
        is_busy INTEGER NOT NULL DEFAULT 1,
        status TEXT NOT NULL DEFAULT 'CONFIRMED',
        class TEXT NOT NULL DEFAULT 'PUBLIC',
        priority INTEGER NOT NULL DEFAULT 0
    );
    CREATE TABLE calendar_pending (
        resource_href TEXT PRIMARY KEY,
        kind TEXT NOT NULL,
        calendar_href TEXT NOT NULL,
        etag TEXT NOT NULL DEFAULT '',
        payload TEXT NOT NULL DEFAULT ''
    );
    CREATE TABLE calendar_event_masters (
        resource_href TEXT PRIMARY KEY,
        calendar_href TEXT NOT NULL,
        uid TEXT NOT NULL DEFAULT '',
        etag TEXT NOT NULL DEFAULT '',
        raw_ics TEXT NOT NULL DEFAULT ''
    );
    CREATE INDEX idx_events_range ON calendar_events(start_at);
    CREATE INDEX idx_events_calendar ON calendar_events(calendar_href);
    CREATE INDEX idx_masters_calendar ON calendar_event_masters(calendar_href);
    """
)

CALENDARS = [
    ("demo://calendar/work", "工作", "#3B82F6"),
    ("demo://calendar/personal", "个人", "#F97316"),
    ("demo://calendar/family", "家庭", "#22C55E"),
    ("demo://calendar/study", "学习", "#A855F7"),
]
for position, (href, name, color) in enumerate(CALENDARS):
    cur.execute(
        "INSERT INTO calendar_sources(href,display_name,color,is_visible,sort_order) VALUES(?,?,?,1,?)",
        (href, name, color, position),
    )

WORK, PERSONAL, FAMILY, STUDY = (item[0] for item in CALENDARS)


def ical_utc(value: datetime) -> str:
    return value.astimezone(timezone.utc).strftime("%Y%m%dT%H%M%SZ")


def add_event(
    calendar_href: str,
    summary: str,
    start: datetime,
    end: datetime,
    *,
    all_day: bool = False,
    location: str = "",
    notes: str = "",
    rrule: str = "",
):
    uid = str(uuid.uuid4()).upper()
    resource_href = f"{calendar_href}/{uid}.ics"
    lines = [
        "BEGIN:VCALENDAR",
        "VERSION:2.0",
        "PRODID:-//ToDooo2//Demo//EN",
        "BEGIN:VEVENT",
        f"UID:{uid}",
        f"DTSTAMP:{ical_utc(NOW)}",
    ]
    if all_day:
        lines.append(f"DTSTART;VALUE=DATE:{start.strftime('%Y%m%d')}")
        lines.append(f"DTEND;VALUE=DATE:{end.strftime('%Y%m%d')}")
    else:
        lines.append(f"DTSTART:{ical_utc(start)}")
        lines.append(f"DTEND:{ical_utc(end)}")
    lines.append(f"SUMMARY:{summary}")
    if location:
        lines.append(f"LOCATION:{location}")
    if notes:
        lines.append(f"DESCRIPTION:{notes}")
    if rrule:
        lines.append(f"RRULE:{rrule}")
    lines.extend(["END:VEVENT", "END:VCALENDAR"])
    raw_ics = "\r\n".join(lines) + "\r\n"

    cur.execute(
        """
        INSERT INTO calendar_event_masters(resource_href,calendar_href,uid,etag,raw_ics)
        VALUES(?,?,?,?,?)
        """,
        (resource_href, calendar_href, uid, "", raw_ics),
    )
    cur.execute(
        """
        INSERT INTO calendar_events(
            calendar_href,resource_href,uid,start_at,end_at,is_all_day,summary,
            location,recurrence_id,rrule,etag,last_modified,notes,url,categories,
            is_busy,status,class,priority
        ) VALUES(?,?,?,?,?,?,?,?,NULL,?,?,NULL,?,?,?,1,'CONFIRMED','PUBLIC',0)
        """,
        (
            calendar_href,
            resource_href,
            uid,
            local_iso(start),
            local_iso(end),
            1 if all_day else 0,
            summary,
            location,
            rrule,
            "",
            notes,
            "",
            "",
        ),
    )


# Timed work events
add_event(WORK, "产品评审", local_dt(0, 14), local_dt(0, 15, 30), location="3F 创意会议室")
add_event(WORK, "客户回访", local_dt(1, 11), local_dt(1, 12), location="线上会议")
add_event(WORK, "一对一沟通", local_dt(2, 16), local_dt(2, 16, 45))
monday = TODAY - timedelta(days=TODAY.weekday())
start = datetime.combine(monday, time(10, 0), NOW.tzinfo)
add_event(
    WORK,
    "团队周会",
    start,
    start + timedelta(hours=1),
    location="大会议室",
    rrule="FREQ=WEEKLY;BYDAY=MO",
)

# Multi-day and all-day events
add_event(WORK, "杭州出差", local_dt(3, 0), local_dt(6, 0), all_day=True, location="客户现场")
add_event(FAMILY, "家人生日", local_dt(4, 0), local_dt(5, 0), all_day=True)
add_event(FAMILY, "周末露营", local_dt(8, 0), local_dt(10, 0), all_day=True, location="楠溪江")

# Personal and study events
add_event(PERSONAL, "健身", local_dt(0, 19), local_dt(0, 20), location="社区运动中心")
add_event(PERSONAL, "朋友聚餐", local_dt(2, 18, 30), local_dt(2, 20, 30), location="万象城")
add_event(PERSONAL, "牙医预约", local_dt(6, 9, 30), local_dt(6, 10))
add_event(STUDY, "读书会", local_dt(5, 19), local_dt(5, 21), location="城市书房")
add_event(STUDY, "线上课程", local_dt(-2, 20), local_dt(-2, 21), notes="第 4 讲：复制与一致性")

calendar.commit()
calendar.close()


# ---------------------------------------------------------------------------
# App settings: readable dark appearance and useful screenshot geometry
# ---------------------------------------------------------------------------

settings = {
    "WindowX": 820,
    "WindowY": 90,
    "WindowLogicalWidth": 500,
    "WindowLogicalHeight": 820,
    "WindowDpi": 96,
    "ThemeMode": 1,
    "WindowOpacity": 0.94,
    "SmartViewEnabled": True,
    "TodoTabOrder": ["demo-work", "demo-life", "demo-study", "demo-ideas"],
    "HiddenTodoListIds": [],
    "CalendarOpen": True,
    "CalendarOpenOnStartup": True,
    "CalendarX": 70,
    "CalendarY": 80,
    "CalendarWidth": 1160,
    "CalendarHeight": 760,
    "CalendarViewMode": 0,
    "CalendarShowTodos": True,
    "CalendarHideCompleted": True,
    "CalendarHiddenTodoListIds": [],
    "CalendarRefreshMinutes": 0,
    "CalendarDetailsCollapsed": False,
    "CalendarDrawerWidth": 250,
    "CalendarFirstDayOfWeek": 1,
    "ReminderLeadMinutes": 10,
    "CalendarSyncEnabled": True,
}
(ROOT_PATH / "settings.json").write_text(
    json.dumps(settings, ensure_ascii=False, indent=2) + "\n",
    encoding="utf-8",
)

print(f"demo reminders: {cache_path}")
print(f"demo calendar: {calendar_path}")
print(f"demo settings: {ROOT_PATH / 'settings.json'}")
