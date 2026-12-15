"""One bounded listing observation; never contacts an ad or follows links.

The worker receives a bounded snapshot including a few scroll steps. It must
not treat this as complete coverage or a durable continuation checkpoint.
"""
from __future__ import annotations

import argparse
import json
import os
import re
import secrets
from pathlib import Path
from urllib.parse import urlsplit
from uuid import UUID

from .browser_proxy import BrowserProxy
from .browser_session import (_lock_profile, _private_directory, _request_allowed,
                              ProfileInUseError, allowed_request, emit)
from .crawler import validate_target
from .divar_listing import discover_visible_links
from .browser_request_guard import BrowserRequestGuard
from .browser_shared_budget import SharedBrowserBudget


def _guard_error(reason: str | None) -> str:
    return {'AUTH_REQUIRED': 'LISTING_AUTH_REQUIRED', 'ACCESS_DENIED': 'LISTING_ACCESS_DENIED',
            'RATE_LIMITED': 'LISTING_RATE_LIMITED', 'ACCESS_CHALLENGE': 'LISTING_ACCESS_CHALLENGE',
            'REQUEST_BUDGET_EXHAUSTED': 'LISTING_REQUEST_BUDGET_EXHAUSTED',
            'SHARED_BUDGET_EXHAUSTED': 'LISTING_SHARED_BUDGET_EXHAUSTED',
            'BUDGET_CLOCK_ROLLBACK': 'LISTING_BUDGET_CLOCK_ROLLBACK',
            'BUDGET_STORAGE_FAILED': 'LISTING_BUDGET_STORAGE_FAILED'}.get(reason, 'LISTING_BROWSER_FAILED')


def _listing_request_allowed(route, guard: BrowserRequestGuard) -> None:
    # Decorative downloads cannot contribute to discovery and must not consume
    # the shared request allowance. Scripts, stylesheets and API calls still go
    # through the ordinary destination and quota checks.
    if route.request.resource_type in {'image', 'font', 'media'}:
        route.abort()
        return
    _request_allowed(route, guard)


def listing_url(url: str) -> bool:
    if not isinstance(url, str) or len(url) > 1000 or not allowed_request(url):
        return False
    try:
        validate_target(url, {'divar.ir'}, True)
        parts = urlsplit(url)
        return (parts.hostname == 'divar.ir' and not parts.query and not parts.fragment and
                bool(re.fullmatch(r'/s/[^/]+(?:/[^/]+)*/?', parts.path)))
    except ValueError:
        return False


def observe_listing(page, max_links: int = 200, guard: BrowserRequestGuard | None = None) -> dict:
    """Collect visible in-scope anchors over at most three cautious scrolls."""
    page.locator('main').wait_for(state='visible', timeout=15000)
    # Do not silently advance a frontier when a challenge or empty/unfinished
    # rendering makes it impossible to establish what was on this page.
    labels = page.get_by_text(re.compile(r'^(تعداد درخواست بیش از حد مجاز|دسترسی محدود شده است|کد امنیتی)$'))
    if any(labels.nth(i).is_visible() for i in range(min(labels.count(), 10))):
        return {'status': 'failed', 'error_code': 'LISTING_ACCESS_CHALLENGE'}
    try:
        page.locator("main a[href*='/v/']:visible, main a[href*='/s/']:visible").first.wait_for(state='visible', timeout=10000)
    except Exception:
        return {'status': 'failed', 'error_code': 'LISTING_NO_VISIBLE_LINKS'}
    observed: list[str] = []
    result = {'advertisements': [], 'listings': []}
    for step in range(4):
        if guard and guard.reason:
            return {'status': 'failed', 'error_code': _guard_error(guard.reason)}
        if any(labels.nth(i).is_visible() for i in range(min(labels.count(), 10))):
            return {'status': 'failed', 'error_code': 'LISTING_ACCESS_CHALLENGE'}
        hrefs = page.locator('main a[href]:visible').evaluate_all(
            "nodes => nodes.slice(0, 5000).map(node => node.getAttribute('href'))")
        batch = discover_visible_links(hrefs, max_links)
        observed.extend(batch['advertisements'] + batch['listings'])
        result = discover_visible_links(observed, max_links)
        if sum(map(len, result.values())) >= max_links:
            break
        if step == 3:
            break
        page.evaluate('window.scrollBy(0, Math.max(window.innerHeight * 0.8, 400))')
        page.wait_for_timeout(800)
    if not result['advertisements'] and not result['listings']:
        return {'status': 'failed', 'error_code': 'LISTING_NO_SUPPORTED_LINKS'}
    # Even fewer than max_links may be present while additional content awaits
    # scroll or pagination; consumers must not interpret this as full coverage.
    return {'status': 'completed', 'links': result, 'coverage': 'visible_only',
            'may_be_truncated': True}


def fetch_listing(source_id: str, origin: str, url: str) -> int:
    if origin.rstrip('/') != 'https://divar.ir' or not listing_url(url):
        emit('failed', 'URL_NOT_ALLOWED')
        return 1
    try:
        source_id = str(UUID(source_id))
    except ValueError:
        emit('failed', 'INVALID_SOURCE_ID')
        return 1
    root = os.environ.get('LOCALAPPDATA')
    if not root or not (Path(root) / 'Ellam' / 'BrowserSessions' / source_id / 'chromium').is_dir():
        emit('failed', 'SESSION_PROFILE_NOT_FOUND')
        return 1
    try:
        from playwright.sync_api import sync_playwright
        profile = _private_directory(source_id)
        lock = _lock_profile(profile)
    except ProfileInUseError:
        emit('failed', 'PROFILE_IN_USE')
        return 1
    except ImportError:
        emit('failed', 'PLAYWRIGHT_NOT_INSTALLED')
        return 1
    except Exception:
        emit('failed', 'PROFILE_SECURITY_FAILED')
        return 1
    guard = BrowserRequestGuard(shared_budget=SharedBrowserBudget(profile / 'browser-budget.sqlite3'))
    try:
        proxy_password = secrets.token_urlsafe(32)
        with BrowserProxy(('ellam:' + proxy_password).encode('ascii')) as proxy, sync_playwright() as playwright:
            context = playwright.chromium.launch_persistent_context(
                str(profile / 'chromium'), headless=True, channel='msedge', service_workers='block', accept_downloads=False,
                proxy={'server': f'http://127.0.0.1:{proxy.port}', 'username': 'ellam', 'password': proxy_password, 'bypass': '<-loopback>'},
                args=['--disable-quic', '--force-webrtc-ip-handling-policy=disable_non_proxied_udp'])
            try:
                context.route('**/*', lambda route: _listing_request_allowed(route, guard))
                context.on('response', lambda response: guard.observe_response(response.url, response.status))
                context.route_web_socket('**/*', lambda ws: ws.close())
                page = context.pages[0] if context.pages else context.new_page()
                response = page.goto(url, wait_until='domcontentloaded', timeout=30000)
                if response is None or response.status != 200:
                    code = _guard_error(guard.reason) if guard.reason else {401: 'LISTING_AUTH_REQUIRED', 403: 'LISTING_ACCESS_DENIED', 429: 'LISTING_RATE_LIMITED'}.get(response.status if response else 0, 'LISTING_HTTP_ERROR')
                    emit('failed', code)
                    return 1
                if not listing_url(page.url) or urlsplit(page.url).path.rstrip('/') != urlsplit(url).path.rstrip('/'):
                    emit('failed', 'NAVIGATION_CHANGED')
                    return 1
                result = observe_listing(page, guard=guard)
                if result.get('error_code') == 'LISTING_ACCESS_CHALLENGE':
                    guard.observe_challenge()
                if guard.reason:
                    emit('failed', _guard_error(guard.reason))
                    return 1
                print(json.dumps(result, ensure_ascii=False), flush=True)
                return 0 if result['status'] == 'completed' else 1
            finally:
                context.close()
    except Exception:
        emit('failed', _guard_error(guard.reason))
        return 1
    finally:
        lock.close()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument('--source-id', required=True)
    parser.add_argument('--origin', required=True)
    parser.add_argument('--url', required=True)
    args = parser.parse_args()
    return fetch_listing(args.source_id, args.origin, args.url)


if __name__ == '__main__':
    raise SystemExit(main())
