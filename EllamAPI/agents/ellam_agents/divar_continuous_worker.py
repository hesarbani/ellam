"""Private stdin/stdout protocol for one guarded persistent Divar browser.

This process does not own database leases or make scheduling decisions. Its
caller must reserve each operation and persist its result under a valid lease.
"""
from __future__ import annotations

import argparse
import json
import os
import secrets
import sys
from contextlib import redirect_stdout
from io import StringIO
from pathlib import Path
from uuid import UUID

from .browser_proxy import BrowserProxy
from .browser_request_guard import BrowserRequestGuard
from .browser_session import (_lock_profile, _observation_request_allowed,
                              _private_directory, ProfileInUseError)
from .browser_shared_budget import SharedBrowserBudget
from .divar_continuous_navigation import ContinuousNavigation


def _send(value: dict) -> None:
    print(json.dumps(value, ensure_ascii=False, separators=(',', ':')), flush=True)


def execute(navigator: ContinuousNavigation, command: object) -> tuple[dict, bool]:
    if not isinstance(command, dict) or set(command) - {'op', 'url', 'reveal_contact'}:
        return {'status': 'failed', 'error_code': 'INVALID_COMMAND'}, False
    op = command.get('op')
    if op == 'close' and len(command) == 1:
        return {'status': 'closed'}, True
    url = command.get('url')
    if op not in ('listing', 'return', 'ad', 'preflight') or not isinstance(url, str) or len(url) > 2048:
        return {'status': 'failed', 'error_code': 'INVALID_COMMAND'}, False
    try:
        if op in ('listing', 'return', 'preflight'):
            if 'reveal_contact' in command:
                return {'status': 'failed', 'error_code': 'INVALID_COMMAND'}, False
            result = navigator.open_listing(url) if op == 'listing' else navigator.return_to_listing(url) if op == 'return' else navigator.preflight_ad(url)
        else:
            reveal = command.get('reveal_contact', False)
            if not isinstance(reveal, bool):
                return {'status': 'failed', 'error_code': 'INVALID_COMMAND'}, False
            captured = StringIO()
            with redirect_stdout(captured):
                navigator.open_ad(url, reveal)
            result = json.loads(captured.getvalue())
        if not isinstance(result, dict):
            raise ValueError('invalid result')
        reason = navigator.guard.reason
        if reason:
            return {'status': 'failed', 'error_code': 'BROWSER_' + reason}, True
        return result, False
    except ValueError:
        reason = navigator.guard.reason
        return ({'status': 'failed', 'error_code': 'BROWSER_' + reason}, True) if reason else ({'status': 'failed', 'error_code': 'CONTINUOUS_INVALID_NAVIGATION'}, False)
    except Exception:
        reason = navigator.guard.reason
        return {'status': 'failed', 'error_code': 'BROWSER_' + reason if reason else 'CONTINUOUS_NAVIGATION_FAILED'}, bool(reason)


def run(source_id: str) -> int:
    try:
        source_id = str(UUID(source_id))
        root = os.environ.get('LOCALAPPDATA')
        if not root or not (Path(root) / 'Ellam' / 'BrowserSessions' / source_id / 'chromium').is_dir():
            _send({'status': 'failed', 'error_code': 'SESSION_PROFILE_NOT_FOUND'})
            return 1
        profile = _private_directory(source_id)
        lock = _lock_profile(profile)
    except ProfileInUseError:
        _send({'status': 'failed', 'error_code': 'PROFILE_IN_USE'})
        return 1
    except Exception:
        _send({'status': 'failed', 'error_code': 'PROFILE_SECURITY_FAILED'})
        return 1
    try:
        from playwright.sync_api import sync_playwright
        password = secrets.token_urlsafe(32)
        budget = SharedBrowserBudget(profile / 'browser-budget.sqlite3')
        guard = BrowserRequestGuard(shared_budget=budget)
        with BrowserProxy(('ellam:' + password).encode('ascii')) as proxy, sync_playwright() as playwright:
            context = playwright.chromium.launch_persistent_context(
                str(profile / 'chromium'), headless=True, channel='msedge', service_workers='block', accept_downloads=False,
                proxy={'server': f'http://127.0.0.1:{proxy.port}', 'username': 'ellam', 'password': password, 'bypass': '<-loopback>'},
                args=['--disable-quic', '--force-webrtc-ip-handling-policy=disable_non_proxied_udp'])
            try:
                context.route('**/*', lambda route: _observation_request_allowed(route, guard))
                context.on('response', lambda response: guard.observe_response(response.url, response.status))
                context.route_web_socket('**/*', lambda ws: ws.close())
                page = context.pages[0] if context.pages else context.new_page()
                navigator = ContinuousNavigation(page, guard)
                _send({'status': 'ready'})
                while True:
                    line = sys.stdin.readline(8194)
                    if not line:
                        break
                    if len(line) > 8192 or not line.endswith('\n'):
                        _send({'status': 'failed', 'error_code': 'INVALID_COMMAND'})
                        break
                    try:
                        command = json.loads(line)
                    except (ValueError, RecursionError):
                        _send({'status': 'failed', 'error_code': 'INVALID_COMMAND'})
                        break
                    guard.begin_observation()
                    result, stop = execute(navigator, command)
                    _send(result)
                    if stop:
                        break
            finally:
                context.close()
        return 0
    except Exception:
        _send({'status': 'failed', 'error_code': 'CONTINUOUS_PROCESS_FAILED'})
        return 1
    finally:
        lock.close()


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--source-id', required=True)
    raise SystemExit(run(parser.parse_args().source_id))
