"""Interactive, isolated Divar sign-in on an interactive Windows desktop.

This process never exports cookies or asks for an OTP.  It is deliberately
separate from the crawler: a signed-in profile alone is not crawl approval.
"""
from __future__ import annotations

import argparse
import csv
import ctypes
import html
import json
import os
import re
import secrets
import stat
from pathlib import Path
import subprocess
import sys
import threading
import time
from urllib.parse import urljoin, urlsplit
from uuid import UUID
from .crawler import _public_addresses, validate_target
from .browser_proxy import BrowserProxy, CAPTCHA_HOSTS
from .browser_request_guard import BrowserRequestGuard
from .browser_shared_budget import SharedBrowserBudget
from .extraction import extract_observation
from .divar_advertiser import classify_advertiser
from .divar_pro_evidence import visible_professional_profile
from .divar_location import visible_location, navigation_location
from .contact_widgets import parse_phone_widgets


def emit(status: str, error_code: str | None = None) -> None:
    result = {"status": status}
    if error_code:
        result["error_code"] = error_code
    print(json.dumps(result), flush=True)


def allowed_request(url: str) -> bool:
    try:
        p = urlsplit(url)
        host = (p.hostname or "").lower().rstrip(".")
        return (p.scheme == "https" and p.username is None and p.password is None
                and p.port in (None, 443)
                and (host == "divar.ir" or host.endswith(".divar.ir")))
    except ValueError:
        return False


def _session_is_interactive() -> bool:
    if os.name != "nt":
        return False
    session = ctypes.c_ulong()
    return bool(ctypes.windll.kernel32.ProcessIdToSessionId(os.getpid(), ctypes.byref(session))) and session.value != 0


def _private_directory(source_id: str) -> Path:
    root = os.environ.get("LOCALAPPDATA")
    if not root:
        raise RuntimeError("PROFILE_UNAVAILABLE")
    profile = Path(root) / "Ellam" / "BrowserSessions" / source_id
    profile.mkdir(parents=True, exist_ok=True)
    if os.lstat(profile).st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
        raise RuntimeError("PROFILE_SECURITY_FAILED")
    # Protect the directory itself before Chromium creates the profile.  SID
    # avoids localized account names; never print process output or errors.
    who = subprocess.run(["whoami", "/user", "/fo", "csv", "/nh"], capture_output=True, text=True, timeout=10, check=True)
    sid = next(csv.reader(who.stdout.splitlines()))[1]
    if not sid.startswith("S-1-") or any(c not in "S-0123456789" for c in sid):
        raise RuntimeError("PROFILE_SECURITY_FAILED")
    # Apply inheritable ACEs to the directory only. Applying these ACEs with
    # /T also applies inherit-only ACEs to ordinary files, including the lock,
    # and makes them inaccessible on the next launch.
    subprocess.run(["icacls", str(profile), "/inheritance:r", "/grant:r", f"*{sid}:(OI)(CI)F", "*S-1-5-18:(OI)(CI)F"],
                   capture_output=True, timeout=60, check=True)
    marker = profile / ".ellam.acl-v2"
    marker_exists = marker.exists()
    if marker_exists and (os.lstat(marker).st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT or not marker.is_file()):
        raise RuntimeError("PROFILE_SECURITY_FAILED")
    if not marker_exists:
        # Refuse to recursively alter ACLs if any descendant is a junction or
        # other reparse point. Never follow one outside the private profile.
        for directory, dirs, files in os.walk(profile, followlinks=False, onerror=lambda e: (_ for _ in ()).throw(e)):
            for name in dirs + files:
                attrs = os.lstat(Path(directory) / name).st_file_attributes
                if attrs & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                    raise RuntimeError("PROFILE_SECURITY_FAILED")
        # Repair profiles created with the previous recursive ACL rule.
        # Reset descendants to inherit the protected parent; do not reset the
        # parent or touch browser data. Run only once per profile version.
        for child in profile.iterdir():
            subprocess.run(["icacls", str(child), "/reset", "/T", "/C", "/L"],
                           capture_output=True, timeout=60, check=True)
        marker.write_text("2", encoding="ascii")
    return profile


class ProfileInUseError(Exception):
    pass


def _request_allowed(route, guard: BrowserRequestGuard | None = None, manual_captcha: bool = False) -> None:
    if not _allowed_resource(route.request.url, route.request.resource_type, route.request.method, manual_captcha):
        route.abort()
        return
    if guard is not None and not guard.allow_request():
        route.abort()
        return
    try:
        _public_addresses(urlsplit(route.request.url).hostname or "")
        route.continue_()
    except Exception:
        route.abort()


def _observation_request_allowed(route, guard: BrowserRequestGuard) -> None:
    # Images, fonts and media do not supply the visible text or contact data
    # used by this observation. Reject them before reserving shared quota.
    if route.request.resource_type in {"image", "font", "media"}:
        route.abort()
        return
    _request_allowed(route, guard)


def _allowed_resource(url: str, resource_type: str, method: str = "GET", manual_captcha: bool = False) -> bool:
    if allowed_request(url):
        return True
    try:
        p = urlsplit(url)
        if (manual_captcha and p.scheme == 'https' and p.hostname in CAPTCHA_HOSTS
                and p.username is None and p.password is None and p.port in (None, 443)
                and method in {'GET', 'POST'} and resource_type in {'document', 'script', 'stylesheet', 'font', 'image', 'xhr', 'fetch'}):
            return True
        if (p.scheme == "https" and p.hostname == "map.divarcdn.com" and p.username is None
                and p.password is None and p.port in (None, 443) and method == "GET"
                and resource_type in {"xhr", "fetch"} and p.path == "/places-web.json"
                and not p.query and not p.fragment):
            return True
        if not (p.scheme == "https" and p.hostname == "s100.divarcdn.com"
                and p.username is None and p.password is None and p.port in (None, 443)
                and method == "GET"):
            return False
        return (resource_type in {"script", "stylesheet", "font", "image"} or
                (resource_type in {"xhr", "fetch"} and p.path == "/static/public/search/filters-config.json"
                 and (not p.query or bool(re.fullmatch(r"version=[A-Za-z0-9._-]{1,80}", p.query)))
                 and not p.fragment))
    except ValueError:
        return False


def _lock_profile(profile: Path):
    import msvcrt
    lock = open(profile / ".ellam.lock", "a+b")
    try:
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError as exc:
            raise ProfileInUseError from exc
        lock.seek(0, os.SEEK_END)
        if lock.tell() == 0:
            lock.write(b"0")
            lock.flush()
        return lock
    except Exception:
        lock.close()
        raise


def _ad_url(url: str) -> bool:
    if not allowed_request(url) or any(ord(char) < 32 or ord(char) == 127 for char in url):
        return False
    try:
        validate_target(url, {"divar.ir"}, True)
        p = urlsplit(url)
    except ValueError:
        return False
    return (p.hostname == "divar.ir" and not p.query and not p.fragment
            and bool(re.fullmatch(r"/v/[^/]+/[A-Za-z0-9_-]{1,80}/?", p.path)))


def visible_observation(title: str, links: list[str], url: str) -> dict:
    if not _ad_url(url) or len(title) > 2000 or len(links) > 100:
        raise ValueError("Invalid page observation")
    anchors = "".join('<a href="' + html.escape(link, quote=True) + '"></a>'
                      for link in links if isinstance(link, str) and len(link) <= 100 and link.lower().startswith("tel:"))
    return extract_observation("<title>" + html.escape(title) + "</title><main>" + anchors + "</main>", url)


def visible_ad_title(page) -> str:
    """Wait for the ad heading; never treat the generic site title as an ad."""
    try:
        heading = page.locator("main h1:visible").first
        heading.wait_for(state="visible", timeout=10000)
        title = " ".join(heading.inner_text(timeout=3000).split())
        if title and title not in {"دیوار", "سایت دیوار"}:
            return title[:2000]
    except Exception:
        pass
    title = " ".join(page.title().split())
    if title and title not in {"دیوار", "سایت دیوار", "Divar", "divar"}:
        return title[:2000]
    raise ValueError("Advertisement title unavailable")


def visible_advertiser(page) -> dict:
    """Use visible, semantically paired fields only; never export their text."""
    fields = page.evaluate('''() => {
      const visible = el => {
        if (!el || !el.getClientRects().length) return false;
        for (let node = el; node; node = node.parentElement) {
          const style = getComputedStyle(node);
          if (style.display === 'none' || style.visibility !== 'visible' || Number(style.opacity) === 0) return false;
        }
        return true;
      };
      const main = document.querySelector('main');
      if (!main) return [];
      const result = [];
      for (const label of main.querySelectorAll('dl dt, table tr th')) {
        if (result.length >= 100) break;
        const value = label.nextElementSibling;
        if (!value || !visible(label) || !visible(value) ||
            !((label.tagName === 'DT' && value.tagName === 'DD') ||
              (label.tagName === 'TH' && value.tagName === 'TD'))) continue;
        result.push({label: (label.innerText || '').slice(0, 200), value: (value.innerText || '').slice(0, 200)});
      }
      return result;
    }''')
    return classify_advertiser(fields)


def visible_category_path(candidates: object, url: str) -> list[dict]:
    """Use only one explicit breadcrumb ending at this ad, never guessed labels."""
    if not _ad_url(url) or not isinstance(candidates, list) or len(candidates) > 20:
        return []
    ad_id = urlsplit(url).path.rstrip('/').split('/')[-1]
    found = []
    for candidate in candidates:
        if not isinstance(candidate, dict) or not isinstance(candidate.get('items'), list):
            continue
        items = candidate['items']
        if not 1 <= len(items) <= 20 or candidate.get('ad_id') != ad_id:
            continue
        path = []
        for item in items:
            if not isinstance(item, dict) or not isinstance(item.get('label'), str) or not isinstance(item.get('url'), str):
                path = []
                break
            label = ' '.join(item['label'].split())
            target = urljoin('https://divar.ir/', item['url'])
            parts = urlsplit(target)
            # /s/<city>/<category> is a category route; /s/<city> is a
            # geographic landing page, not a category. Reject external links.
            if not (allowed_request(target) and parts.hostname == 'divar.ir' and not parts.query and not parts.fragment):
                path = []
                break
            if not label or len(label) > 150:
                path = []
                break
            if re.fullmatch(r'/s/[^/]+/[^/]+/?', parts.path):
                path.append({'name': label, 'url': target})
        if path and path not in found:
            found.append(path)
    return found[0] if len(found) == 1 else []


def contact_state(result: object, explicit_chat_only: bool) -> str:
    """Do not turn failures or a generic chat button into a chat-only result."""
    if isinstance(result, dict) and result.get('status') == 'completed' and result.get('phones'):
        return 'phone'
    if explicit_chat_only and isinstance(result, dict) and result.get('error_code') == 'CONTACT_CONTROL_NOT_FOUND':
        return 'chat_only'
    return 'unavailable'


def _contact_response_matches(response, ad_id: str) -> bool:
    try:
        parts = urlsplit(response.url)
        return (parts.scheme == "https" and parts.hostname == "api.divar.ir" and parts.port in (None, 443)
                and parts.username is None and parts.password is None and not parts.query and not parts.fragment
                and parts.path == "/v8/postcontact/web/contact_info_v2/" + ad_id
                and response.request.method == "POST")
    except ValueError:
        return False


def _visible_verification_challenge(page) -> bool:
    """Detect an actual visible verification prompt; never solve it."""
    try:
        prompts = page.get_by_text(re.compile(r'چالش زیر را حل کنید|برای دیدن اطلاعات آگهی.?گذار.*چالش|کد تأیید را وارد کنید|کد تایید را وارد کنید|کد امنیتی را وارد کنید'))
        return any(prompts.nth(i).is_visible() for i in range(min(prompts.count(), 10)))
    except Exception:
        return False


def _reveal_contact(page, ad_id: str, timings: dict | None = None) -> dict:
    """One explicitly requested UI action; never repeat or guess phone data."""
    try:
        buttons = page.get_by_role("button", name=re.compile(r"^(اطلاعات تماس|نمایش اطلاعات تماس)$"))
        # Divar hydrates the interactive button after the initial HTML arrives.
        # A count immediately after DOMContentLoaded can therefore be zero.
        from playwright.sync_api import TimeoutError as PlaywrightTimeoutError
        started = time.monotonic()
        try:
            buttons.first.wait_for(state="visible", timeout=30000)
        except PlaywrightTimeoutError:
            if _visible_verification_challenge(page):
                return {"status": "failed", "error_code": "CONTACT_ACCESS_CHALLENGE"}
            return {"status": "failed", "error_code": "CONTACT_CONTROL_NOT_FOUND"}
        finally:
            if timings is not None:
                timings['control_ms'] = round((time.monotonic() - started) * 1000)
        if buttons.count() > 10:
            return {"status": "failed", "error_code": "CONTACT_CONTROL_AMBIGUOUS"}
        visible = [buttons.nth(i) for i in range(buttons.count()) if buttons.nth(i).is_visible()]
        if len(visible) != 1:
            return {"status": "failed", "error_code": "CONTACT_CONTROL_NOT_FOUND" if not visible else "CONTACT_CONTROL_AMBIGUOUS"}
        started = time.monotonic()
        try:
            with page.expect_response(lambda response: _contact_response_matches(response, ad_id), timeout=30000) as waiting:
                visible[0].click(timeout=10000)
        except PlaywrightTimeoutError:
            if _visible_verification_challenge(page):
                return {"status": "failed", "error_code": "CONTACT_ACCESS_CHALLENGE"}
            return {"status": "failed", "error_code": "CONTACT_RESPONSE_TIMEOUT"}
        finally:
            if timings is not None:
                timings['response_ms'] = round((time.monotonic() - started) * 1000)
        response = waiting.value
        if _visible_verification_challenge(page):
            return {"status": "failed", "error_code": "CONTACT_ACCESS_CHALLENGE"}
        if response.status in (401, 403):
            return {"status": "failed", "error_code": "CONTACT_ACCESS_DENIED"}
        if response.status == 429:
            return {"status": "failed", "error_code": "CONTACT_RATE_LIMITED"}
        if response.status != 200:
            return {"status": "failed", "error_code": "CONTACT_HTTP_ERROR"}
        body = response.body()
        if len(body) > 65536:
            return {"status": "failed", "error_code": "CONTACT_RESPONSE_TOO_LARGE"}
        phones = parse_phone_widgets(json.loads(body))
        return {"status": "completed", "phones": phones}
    except (ValueError, TypeError, json.JSONDecodeError):
        if _visible_verification_challenge(page):
            return {"status": "failed", "error_code": "CONTACT_ACCESS_CHALLENGE"}
        return {"status": "failed", "error_code": "CONTACT_RESPONSE_INVALID"}
    except Exception:
        if _visible_verification_challenge(page):
            return {"status": "failed", "error_code": "CONTACT_ACCESS_CHALLENGE"}
        return {"status": "failed", "error_code": "CONTACT_NOT_AVAILABLE"}


def login(source_id: str, origin: str) -> int:
    if origin.rstrip("/") != "https://divar.ir":
        emit("failed", "ORIGIN_NOT_ALLOWED")
        return 1
    try:
        source_id = str(UUID(source_id))
    except ValueError:
        emit("failed", "INVALID_SOURCE_ID")
        return 1
    if not _session_is_interactive():
        emit("failed", "INTERACTIVE_DESKTOP_REQUIRED")
        return 1
    try:
        from playwright.sync_api import sync_playwright
    except ImportError:
        emit("failed", "PLAYWRIGHT_NOT_INSTALLED")
        return 1
    try:
        profile = _private_directory(source_id)
    except Exception:
        emit("failed", "PROFILE_SECURITY_FAILED")
        return 1

    # Lock lifetime is tied to this process, including unexpected termination.
    try:
        lock = _lock_profile(profile)
    except ProfileInUseError:
        emit("failed", "PROFILE_IN_USE")
        return 1
    except OSError:
        emit("failed", "PROFILE_SECURITY_FAILED")
        return 1

    stop = threading.Event()
    def receive_commands() -> None:
        for line in sys.stdin:
            if line.strip() == "close":
                stop.set()
                break
    threading.Thread(target=receive_commands, daemon=True).start()
    try:
        proxy_password = secrets.token_urlsafe(32)
        with BrowserProxy(("ellam:" + proxy_password).encode("ascii"), manual_captcha=True) as proxy, sync_playwright() as playwright:
            context = playwright.chromium.launch_persistent_context(
                str(profile / "chromium"), headless=False,
                channel="msedge", service_workers="block", accept_downloads=False,
                proxy={"server": f"http://127.0.0.1:{proxy.port}", "username": "ellam",
                       "password": proxy_password, "bypass": "<-loopback>"},
                args=["--disable-quic", "--force-webrtc-ip-handling-policy=disable_non_proxied_udp"],
            )
            # Playwright supplies a Request as a second positional argument to
            # handlers that accept it; it must not be passed as our budget guard.
            context.route("**/*", lambda route: _request_allowed(route, manual_captcha=True))
            context.route_web_socket("**/*", lambda ws: ws.close())
            page = context.pages[0] if context.pages else context.new_page()
            page.goto("https://divar.ir/", wait_until="domcontentloaded", timeout=45000)
            emit("open")
            while context.pages and not stop.is_set():
                # Playwright dispatches UI and route events while waiting.
                try:
                    context.pages[0].wait_for_timeout(250)
                except Exception:
                    if context.pages and not stop.is_set():
                        raise
            context.close()
        emit("closed")
        return 0
    except Exception:
        # Exception strings may contain URLs or authentication material.
        emit("failed", "BROWSER_LAUNCH_OR_NAVIGATION_FAILED")
        return 1
    finally:
        lock.close()


def observe_ad_page(page, url: str, guard: BrowserRequestGuard, reveal_contact: bool, *, already_navigated: bool = False, navigation_response=None) -> int:
    navigation_started = time.monotonic()
    response = navigation_response if already_navigated else page.goto(url, wait_until="domcontentloaded", timeout=30000)
    navigation_ms = round((time.monotonic() - navigation_started) * 1000)
    if guard.reason:
        emit("failed", "BROWSER_" + guard.reason)
        return 1
    if (response is None and not already_navigated) or (response is not None and response.status != 200):
        emit("failed", "HTTP_ERROR")
        return 1
    if (not _ad_url(page.url) or
            urlsplit(page.url).path.rstrip("/").split("/")[-1] != urlsplit(url).path.rstrip("/").split("/")[-1]):
        emit("failed", "NAVIGATION_CHANGED")
        return 1
    challenges = page.get_by_text(re.compile(r'^(تعداد درخواست بیش از حد مجاز|دسترسی محدود شده است|کد امنیتی)$'))
    if any(challenges.nth(i).is_visible() for i in range(min(challenges.count(), 10))) or _visible_verification_challenge(page):
        guard.observe_challenge()
        emit("failed", "BROWSER_" + guard.reason)
        return 1
    # Only visible DOM items are returned. This does not press the
    # contact button or infer that the saved login remains valid.
    title = visible_ad_title(page)
    links = page.locator("main a[href^='tel:']:visible").evaluate_all(
        "nodes => nodes.slice(0, 100).map(node => node.getAttribute('href'))")
    result = visible_observation(title, links, url)
    output = {"status": "completed", "auth_status": "unknown", "http_status": 200, "observation": result}
    # The seller card is rendered asynchronously on some ads.
    # A missing card is normal (e.g. personal ads).
    try:
        page.locator("main article a[href^='/pro/'] :is(.kt-event-row__text--title, .kt-event-card__title)").first.wait_for(state="visible", timeout=5000)
    except Exception:
        pass
    output['advertiser'] = visible_advertiser(page)
    output['professional_profile'] = visible_professional_profile(page, url)
    output['location'] = visible_location(page, url)
    # Read only this navigation's bounded HTML; never log or emit
    # hydration state, which may contain unrelated account data.
    length = response.headers.get('content-length') if response is not None else None
    try:
        state_script = page.evaluate('''() => {
          for (const script of [...document.scripts].slice(0, 1000)) {
            const text = script.textContent || '';
            if (text.length <= 8000000 && text.includes('window.__PRELOADED_STATE__')) return text;
          }
          return null;
        }''')
    except Exception:
        state_script = None
    if isinstance(state_script, str) or (length and length.isdigit() and int(length) <= 8_000_000):
        try:
            source_html = '<script>' + state_script + '</script>' if isinstance(state_script, str) else response.text()
            html_location = navigation_location(source_html, url, page.url)
            dom_location = output['location']
            html_point = (html_location.get('latitude'), html_location.get('longitude'))
            dom_point = (dom_location.get('latitude'), dom_location.get('longitude'))
            if all(v is not None for v in html_point):
                if all(v is None for v in dom_point) or dom_point == html_point:
                    dom_location['latitude'], dom_location['longitude'] = html_point
                else:
                    dom_location['latitude'] = dom_location['longitude'] = None
        except (ValueError, RuntimeError):
            pass  # Location is optional; do not discard an otherwise valid ad.
    # Only semantic breadcrumb containers that visibly terminate in
    # this ad are considered. Never serialize the entire DOM.
    candidates = page.evaluate('''() => {
      const id = location.pathname.replace(/\\/$/, '').split('/').pop();
      const title = document.querySelector('h1')?.innerText?.trim();
      return [...document.querySelectorAll('nav, [aria-label*="breadcrumb" i], [itemtype*="BreadcrumbList"]')]
        .slice(0,20).map(node => {
          const visible = el => !!(el.offsetWidth || el.offsetHeight || el.getClientRects().length);
          const anchors = [...node.querySelectorAll('a[href]')].filter(visible).slice(0,20);
          const text = node.innerText || '';
          return {ad_id: title && text.includes(title) ? id : null,
            items: anchors.map(a => ({label: a.innerText || '', url: a.href}))};
        });
    }''')
    output['category_path'] = visible_category_path(candidates, url)
    if guard.reason:
        emit("failed", "BROWSER_" + guard.reason)
        return 1
    if reveal_contact:
        timings = {'navigation_ms': navigation_ms}
        output["contact_result"] = _reveal_contact(page, urlsplit(url).path.rstrip("/").split("/")[-1], timings)
        output["contact_timings"] = timings
        if output["contact_result"].get("error_code") == "CONTACT_ACCESS_CHALLENGE":
            guard.observe_challenge()
        # A general chat control is present on many phone ads too.
        # Only an explicit chat-only statement is enough evidence.
        chat_labels = page.get_by_text(re.compile(r'^(فقط از طریق چت|فقط چت)$'))
        explicit_chat_only = any(chat_labels.nth(i).is_visible() for i in range(min(chat_labels.count(), 10)))
        output['contact_state'] = contact_state(output['contact_result'], explicit_chat_only)
    if guard.reason:
        emit("failed", "BROWSER_" + guard.reason)
        return 1
    print(json.dumps(output, ensure_ascii=False), flush=True)
    return 0


def fetch(source_id: str, origin: str, url: str, reveal_contact: bool = False) -> int:
    if origin.rstrip("/") != "https://divar.ir":
        emit("failed", "ORIGIN_NOT_ALLOWED")
        return 1
    try:
        source_id = str(UUID(source_id))
    except ValueError:
        emit("failed", "INVALID_SOURCE_ID")
        return 1
    if not _ad_url(url):
        emit("failed", "URL_NOT_ALLOWED")
        return 1
    try:
        from playwright.sync_api import sync_playwright
    except ImportError:
        emit("failed", "PLAYWRIGHT_NOT_INSTALLED")
        return 1
    root = os.environ.get("LOCALAPPDATA")
    if not root or not (Path(root) / "Ellam" / "BrowserSessions" / source_id / "chromium").is_dir():
        emit("failed", "SESSION_PROFILE_NOT_FOUND")
        return 1
    try:
        profile = _private_directory(source_id)
    except Exception:
        emit("failed", "PROFILE_SECURITY_FAILED")
        return 1
    try:
        lock = _lock_profile(profile)
    except ProfileInUseError:
        emit("failed", "PROFILE_IN_USE")
        return 1
    except OSError:
        emit("failed", "PROFILE_SECURITY_FAILED")
        return 1
    guard = BrowserRequestGuard(shared_budget=SharedBrowserBudget(profile / 'browser-budget.sqlite3'))
    try:
        proxy_password = secrets.token_urlsafe(32)
        with BrowserProxy(("ellam:" + proxy_password).encode("ascii")) as proxy, sync_playwright() as playwright:
            context = playwright.chromium.launch_persistent_context(
                str(profile / "chromium"), headless=True, channel="msedge", service_workers="block", accept_downloads=False,
                proxy={"server": f"http://127.0.0.1:{proxy.port}", "username": "ellam", "password": proxy_password, "bypass": "<-loopback>"},
                args=["--disable-quic", "--force-webrtc-ip-handling-policy=disable_non_proxied_udp"])
            try:
                context.route("**/*", lambda route: _observation_request_allowed(route, guard))
                context.on("response", lambda response: guard.observe_response(response.url, response.status))
                context.route_web_socket("**/*", lambda ws: ws.close())
                page = context.pages[0] if context.pages else context.new_page()
                return observe_ad_page(page, url, guard, reveal_contact)
            finally:
                context.close()
    except Exception:
        emit("failed", "BROWSER_" + guard.reason if guard.reason else "BROWSER_FETCH_FAILED")
        return 1
    finally:
        lock.close()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=["login", "fetch"])
    parser.add_argument("--source-id", required=True)
    parser.add_argument("--origin", required=True)
    parser.add_argument("--url")
    parser.add_argument("--reveal-contact", action="store_true")
    args = parser.parse_args()
    if args.command == "login":
        return login(args.source_id, args.origin)
    return fetch(args.source_id, args.origin, args.url or "", args.reveal_contact)


if __name__ == "__main__":
    raise SystemExit(main())
