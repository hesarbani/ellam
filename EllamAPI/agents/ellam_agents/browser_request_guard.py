"""Per-observation request circuit breaker; quotas are local safety limits.

This does not replace the persistent cross-process page/contact budgets.
It neither retries requests nor attempts to evade a remote restriction.
"""
from __future__ import annotations

from collections import deque
from threading import Lock
from time import monotonic
from urllib.parse import urlsplit


class BrowserRequestGuard:
    def __init__(self, max_requests: int = 120, max_per_minute: int = 60, clock=monotonic, shared_budget=None):
        if not (1 <= max_requests <= 120 and 1 <= max_per_minute <= 60):
            raise ValueError('invalid request budget')
        self._max_requests = max_requests
        self._max_per_minute = max_per_minute
        self._clock = clock
        self._shared_budget = shared_budget
        self._lock = Lock()
        self._times = deque()
        self._total = 0
        self._reason: str | None = None

    @property
    def reason(self) -> str | None:
        with self._lock:
            return self._reason

    def begin_observation(self) -> None:
        """Reset the per-observation counter, preserving rate and stop state."""
        with self._lock:
            if self._reason is None:
                self._total = 0

    def allow_request(self) -> bool:
        with self._lock:
            if self._reason:
                return False
            now = self._clock()
            while self._times and now - self._times[0] >= 60:
                self._times.popleft()
            if self._total >= self._max_requests or len(self._times) >= self._max_per_minute:
                self._reason = 'REQUEST_BUDGET_EXHAUSTED'
                return False
            if self._shared_budget is not None:
                try:
                    allowed, reason = self._shared_budget.reserve()
                except Exception:
                    allowed, reason = False, 'BUDGET_STORAGE_FAILED'
                if not allowed:
                    self._reason = reason if reason in {'BUDGET_STORAGE_FAILED', 'BUDGET_CLOCK_ROLLBACK', 'SHARED_BUDGET_EXHAUSTED'} else 'BUDGET_STORAGE_FAILED'
                    return False
            self._times.append(now)
            self._total += 1
            return True

    def observe_response(self, url: str, status: int) -> None:
        try:
            parts = urlsplit(url)
            host = (parts.hostname or '').lower().rstrip('.')
            if parts.scheme != 'https' or host not in {'divar.ir', 'api.divar.ir'}:
                return
        except ValueError:
            return
        reason = {401: 'AUTH_REQUIRED', 403: 'ACCESS_DENIED', 429: 'RATE_LIMITED'}.get(status)
        if reason:
            with self._lock:
                if not self._reason:
                    self._reason = reason

    def observe_challenge(self) -> None:
        with self._lock:
            if not self._reason:
                self._reason = 'ACCESS_CHALLENGE'
