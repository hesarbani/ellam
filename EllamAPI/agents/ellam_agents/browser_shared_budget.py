"""Durable local request reservations. No URLs or credentials are recorded.

Place the SQLite file inside the source profile directory, after that directory
has been secured and checked for reparse points by the caller. This coordinates
processes sharing that directory on one Windows account and machine only.
It does not coordinate machines, different accounts, or manual browsers.
"""
from __future__ import annotations

import os
from contextlib import closing
import sqlite3
import stat
import time
from pathlib import Path


class SharedBrowserBudget:
    def __init__(self, path: Path, per_minute: int = 60, per_day: int = 20000, clock=time.time):
        if not (1 <= per_minute <= 60 and 1 <= per_day <= 20000):
            raise ValueError('invalid budget')
        self.path = Path(path)
        self.per_minute = per_minute
        self.per_day = per_day
        self.clock = clock

    def reserve(self) -> tuple[bool, str | None]:
        return self._update(0)

    def defer(self, seconds: int) -> bool:
        if type(seconds) is not int or not 1 <= seconds <= 31_536_000:
            return False
        return self._update(seconds)[0]

    def _update(self, seconds: int) -> tuple[bool, str | None]:
        """Reserve one request before network I/O; any storage error denies it."""
        try:
            # The caller supplies an already-private directory. Refuse an
            # existing symlink or Windows junction as the DB target.
            if self.path.exists() or self.path.is_symlink():
                attrs = os.lstat(self.path)
                if stat.S_ISLNK(attrs.st_mode) or getattr(attrs, 'st_file_attributes', 0) & getattr(stat, 'FILE_ATTRIBUTE_REPARSE_POINT', 0):
                    return False, 'BUDGET_STORAGE_FAILED'
                if not stat.S_ISREG(attrs.st_mode):
                    return False, 'BUDGET_STORAGE_FAILED'
            now = float(self.clock())
            if not (0 < now < 100000000000):
                return False, 'BUDGET_STORAGE_FAILED'
            with closing(sqlite3.connect(str(self.path), timeout=2, isolation_level=None)) as conn:
                conn.execute('PRAGMA busy_timeout=2000')
                conn.execute('PRAGMA synchronous=FULL')
                conn.execute('BEGIN IMMEDIATE')
                conn.execute('CREATE TABLE IF NOT EXISTS budget_clock (id INTEGER PRIMARY KEY CHECK(id=1), last REAL NOT NULL)')
                conn.execute('CREATE TABLE IF NOT EXISTS budget_requests (at REAL NOT NULL)')
                conn.execute('CREATE INDEX IF NOT EXISTS ix_budget_requests_at ON budget_requests(at)')
                row = conn.execute('SELECT last FROM budget_clock WHERE id=1').fetchone()
                if row is not None and now < row[0]:
                    conn.rollback()
                    return False, 'BUDGET_CLOCK_ROLLBACK'
                conn.execute('INSERT INTO budget_clock(id,last) VALUES(1,?) ON CONFLICT(id) DO UPDATE SET last=excluded.last', (now,))
                conn.execute('CREATE TABLE IF NOT EXISTS budget_retry (id INTEGER PRIMARY KEY CHECK(id=1), deadline REAL NOT NULL)')
                if seconds:
                    conn.execute('INSERT INTO budget_retry VALUES(1,?) ON CONFLICT(id) DO UPDATE SET deadline=max(deadline,excluded.deadline)', (now + seconds,))
                    conn.commit()
                    return True, None
                if conn.execute('SELECT 1 FROM budget_retry WHERE deadline > ?', (now,)).fetchone():
                    conn.commit()
                    return False, 'RATE_LIMITED'
                conn.execute('DELETE FROM budget_requests WHERE at <= ?', (now - 86400,))
                minute, day = conn.execute('SELECT COALESCE(SUM(CASE WHEN at > ? THEN 1 ELSE 0 END),0), COUNT(*) FROM budget_requests', (now - 60,)).fetchone()
                if minute >= self.per_minute or day >= self.per_day:
                    conn.commit()
                    return False, 'SHARED_BUDGET_EXHAUSTED'
                conn.execute('INSERT INTO budget_requests(at) VALUES(?)', (now,))
                conn.commit()
                return True, None
        except (OSError, sqlite3.Error, OverflowError, TypeError, ValueError):
            return False, 'BUDGET_STORAGE_FAILED'
