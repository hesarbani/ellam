"""Optional live check: anonymous Divar login dialog through the proxy.

No saved profile or contact page is used; output never includes page content.
Run only on an authorized network after installing Playwright and Edge.
"""
import json
import secrets
from urllib.parse import urlsplit, parse_qsl
from playwright.sync_api import sync_playwright
from ellam_agents.browser_proxy import BrowserProxy
from ellam_agents.browser_session import _request_allowed


def main():
    password = secrets.token_urlsafe(32)
    result = {"browser_launched": False, "navigation_completed": False}
    try:
        with BrowserProxy(("ellam:" + password).encode("ascii")) as proxy, sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel="msedge", headless=True,
                proxy={"server": f"http://127.0.0.1:{proxy.port}", "username": "ellam", "password": password, "bypass": "<-loopback>"},
                args=["--disable-quic", "--force-webrtc-ip-handling-policy=disable_non_proxied_udp"])
            result["browser_launched"] = True
            try:
                context = browser.new_context(service_workers="block", accept_downloads=False)
                context.route("**/*", _request_allowed)
                context.route_web_socket("**/*", lambda ws: ws.close())
                page = context.new_page()
                blocked = set()
                failed = set()
                api_responses = set()
                page.on("response", lambda response: api_responses.add((urlsplit(response.url).hostname, response.status)) if urlsplit(response.url).hostname == "api.divar.ir" else None)
                page.on("requestfailed", lambda request: failed.add((urlsplit(request.url).hostname, request.resource_type, request.failure)))
                context.unroute("**/*")
                def route_request(route):
                    from ellam_agents.browser_session import _allowed_resource
                    if not _allowed_resource(route.request.url, route.request.resource_type, route.request.method):
                        blocked.add((urlsplit(route.request.url).hostname, route.request.resource_type))
                        if urlsplit(route.request.url).hostname == "s100.divarcdn.com" and route.request.resource_type == "xhr":
                            result["blocked_cdn_xhr_path"] = urlsplit(route.request.url).path
                            result["blocked_cdn_xhr_method"] = route.request.method
                            result["blocked_cdn_xhr_query_keys"] = [key for key, _ in parse_qsl(urlsplit(route.request.url).query)]
                        if urlsplit(route.request.url).hostname == "map.divarcdn.com" and route.request.resource_type == "xhr":
                            result["blocked_map_path"] = urlsplit(route.request.url).path
                    _request_allowed(route)
                context.route("**/*", route_request)
                response = page.goto("https://divar.ir/s/tehran", wait_until="domcontentloaded", timeout=30000)
                result["navigation_completed"] = response is not None
                if response:
                    result["http_status"] = response.status
                page.wait_for_timeout(15000)
                result["blocked_resource_hosts"] = sorted(blocked)
                result["failed_resource_hosts"] = sorted(failed)
                result["api_responses"] = sorted(api_responses)
                menu = page.get_by_text("دیوار من", exact=True)
                result["menu_count"] = menu.count()
                if menu.count():
                    menu.first.click(timeout=5000)
                    page.wait_for_timeout(3000)
                    login_button = page.get_by_text("ورود به حساب کاربری", exact=True)
                    result["login_visible"] = login_button.count() > 0 and login_button.first.is_visible()
                    if result["login_visible"]:
                        login_button.first.click(timeout=5000)
                        page.wait_for_timeout(2000)
                        result["login_dialog_visible"] = page.get_by_role("dialog").count() > 0
            finally:
                browser.close()
    except Exception as exc:
        result["error_type"] = type(exc).__name__
    print(json.dumps(result), flush=True)
    return 0 if result.get("login_dialog_visible") else 1


if __name__ == "__main__":
    raise SystemExit(main())
