import json
import os
import csv
import subprocess
import tempfile
import unittest
from contextlib import redirect_stdout
from io import StringIO
from unittest.mock import MagicMock, Mock, patch

from ellam_agents.browser_session import allowed_request, login, fetch, _request_allowed, _observation_request_allowed, _allowed_resource, _ad_url, visible_observation, visible_ad_title, visible_category_path, contact_state, _contact_response_matches, _reveal_contact, _private_directory, _lock_profile, ProfileInUseError


class BrowserSessionPolicyTests(unittest.TestCase):
    def test_captcha_is_available_only_in_manual_browser(self):
        url = 'https://widget.arcaptcha.ir/1/api.js'
        self.assertFalse(_allowed_resource(url, 'script'))
        self.assertTrue(_allowed_resource(url, 'script', manual_captcha=True))
        self.assertTrue(_allowed_resource('https://api.arcaptcha.ir/challenge', 'fetch', 'POST', manual_captcha=True))
        self.assertFalse(_allowed_resource('https://widget.arcaptcha.ir.evil.example/1/api.js', 'script', manual_captcha=True))
        self.assertFalse(_allowed_resource('http://widget.arcaptcha.ir/1/api.js', 'script', manual_captcha=True))

    def test_title_waits_for_visible_ad_heading(self):
        page = MagicMock()
        page.title.return_value = "سایت دیوار"
        heading = page.locator.return_value.first
        heading.inner_text.return_value = "  افشون زرد زیبا  "
        self.assertEqual(visible_ad_title(page), "افشون زرد زیبا")
        heading.wait_for.assert_called_once_with(state="visible", timeout=10000)

    def test_generic_page_title_is_not_saved(self):
        page = MagicMock()
        page.locator.return_value.first.wait_for.side_effect = TimeoutError()
        page.title.return_value = "سایت دیوار"
        with self.assertRaises(ValueError):
            visible_ad_title(page)
        page.title.return_value = "عنوان واقعی در دیوار"
        self.assertEqual(visible_ad_title(page), "عنوان واقعی در دیوار")

    def test_observation_blocks_decorative_requests_before_reserving_quota(self):
        guard = Mock()
        guard.allow_request.return_value = True
        for kind in ("image", "font", "media"):
            route = Mock()
            route.request.resource_type = kind
            _observation_request_allowed(route, guard)
            route.abort.assert_called_once()
        guard.allow_request.assert_not_called()
        route = Mock()
        route.request.resource_type = "script"
        route.request.url = "https://divar.ir/script.js"
        route.request.method = "GET"
        with patch("ellam_agents.browser_session._public_addresses"):
            _observation_request_allowed(route, guard)
        guard.allow_request.assert_called_once()
        route.continue_.assert_called_once()

    @unittest.skipUnless(os.name == "nt", "Windows ACL and byte-range locking")
    def test_existing_profile_acl_allows_close_and_reopen(self):
        source_id = "00000000-0000-0000-0000-000000000001"
        with tempfile.TemporaryDirectory() as root, patch.dict(os.environ, {"LOCALAPPDATA": root}):
            profile = _private_directory(source_id)
            data = profile / "chromium" / "Default"
            data.mkdir(parents=True)
            (data / "retained.txt").write_text("retained", encoding="utf-8")
            lock = _lock_profile(profile)
            with self.assertRaises(ProfileInUseError):
                _lock_profile(profile)
            lock.close()
            # Reproduce the old rule on an existing profile, then verify the
            # repair retains contents and restores access to the lock file.
            identity = subprocess.run(["whoami", "/user", "/fo", "csv", "/nh"], capture_output=True, text=True, check=True)
            sid = next(csv.reader(identity.stdout.splitlines()))[1]
            (profile / ".ellam.acl-v2").unlink()
            subprocess.run(["icacls", str(profile), "/inheritance:r", "/grant:r", f"*{sid}:(OI)(CI)F", "*S-1-5-18:(OI)(CI)F", "/T", "/C"], capture_output=True, check=True)
            self.assertEqual(_private_directory(source_id), profile)
            reopened = _lock_profile(profile)
            reopened.close()
            self.assertEqual((data / "retained.txt").read_text(encoding="utf-8"), "retained")

    def test_cdn_exception_is_exact_and_static_only(self):
        for kind in ("script", "stylesheet", "font", "image"):
            self.assertTrue(_allowed_resource("https://s100.divarcdn.com/bundle", kind))
        for kind in ("document", "fetch", "xhr", "websocket", "other"):
            self.assertFalse(_allowed_resource("https://s100.divarcdn.com/bundle", kind))
        for url in ("https://evil.s100.divarcdn.com/x", "https://s100.divarcdn.com.evil.test/x", "http://s100.divarcdn.com/x", "https://s100.divarcdn.com:444/x", "https://user@s100.divarcdn.com/x"):
            self.assertFalse(_allowed_resource(url, "script"))
        self.assertFalse(allowed_request("https://s100.divarcdn.com/x"))
        config = "https://s100.divarcdn.com/static/public/search/filters-config.json"
        self.assertTrue(_allowed_resource(config, "xhr", "GET"))
        self.assertFalse(_allowed_resource(config, "xhr", "POST"))
        self.assertFalse(_allowed_resource(config + "?secret=x", "xhr", "GET"))
        self.assertTrue(_allowed_resource(config + "?version=123.4", "xhr", "GET"))
        map_config = "https://map.divarcdn.com/places-web.json"
        self.assertTrue(_allowed_resource(map_config, "xhr", "GET"))
        self.assertFalse(_allowed_resource(map_config, "document", "GET"))
        self.assertFalse(_allowed_resource(map_config, "xhr", "POST"))
        self.assertFalse(_allowed_resource(map_config + "?token=x", "xhr", "GET"))
        self.assertFalse(_allowed_resource("https://map.divarcdn.com/other", "xhr", "GET"))

    def test_exact_or_subdomain_https_only(self):
        self.assertTrue(allowed_request("https://divar.ir/v/a"))
        self.assertTrue(allowed_request("https://api.divar.ir/v8/a"))
        for value in ("http://divar.ir", "https://divar.ir.evil.test", "https://evildivar.ir", "https://divar.ir:444", "https://user@divar.ir", "http://127.0.0.1", "file:///x"):
            with self.subTest(value=value):
                self.assertFalse(allowed_request(value))

    def test_rejects_origin_and_id_without_exposing_input(self):
        output = StringIO()
        with redirect_stdout(output):
            code = login("not-a-uuid-secret", "https://divar.ir")
        self.assertEqual(code, 1)
        self.assertEqual(json.loads(output.getvalue()), {"status": "failed", "error_code": "INVALID_SOURCE_ID"})
        output = StringIO()
        with redirect_stdout(output):
            code = login("00000000-0000-0000-0000-000000000001", "https://other.invalid")
        self.assertEqual(code, 1)
        self.assertEqual(json.loads(output.getvalue())["error_code"], "ORIGIN_NOT_ALLOWED")

    def test_denies_nonpublic_resolution_and_cross_origin_redirect(self):
        route = Mock()
        route.request.url = "https://api.divar.ir/path"
        with patch("ellam_agents.browser_session._public_addresses", side_effect=ValueError("blocked")):
            _request_allowed(route)
        route.abort.assert_called_once()
        route.continue_.assert_not_called()
        route.reset_mock()
        route.request.url = "https://evil.example/"
        with patch("ellam_agents.browser_session._public_addresses") as dns:
            _request_allowed(route)
        route.abort.assert_called_once()
        dns.assert_not_called()

    def test_ad_url_is_explicit_and_unambiguous(self):
        self.assertTrue(_ad_url("https://divar.ir/v/example/abc123"))
        for value in ("https://divar.ir/", "https://api.divar.ir/v/x/id", "https://divar.ir/v/x/id?token=secret", "https://divar.ir/v/x/id#secret", "https://divar.ir/v/x%2fid/abc"):
            with self.subTest(value=value):
                self.assertFalse(_ad_url(value))

    def test_observation_only_uses_explicit_visible_tel_links(self):
        result = visible_observation("نمونه <script>", ["tel:0123456789", "https://bad.example", "tel:invalid"], "https://divar.ir/v/example/abc123")
        self.assertEqual(result["title"], "نمونه <script>")
        self.assertEqual(result["phones"], ["0123456789"])
        self.assertFalse(result["is_business_detail"])
        self.assertEqual(result["contact_permission"], "unknown")

    def test_fetch_rejects_non_ad_without_leaking_url(self):
        output = StringIO()
        with redirect_stdout(output):
            code = fetch("00000000-0000-0000-0000-000000000001", "https://divar.ir", "https://divar.ir/?token=secret")
        self.assertEqual(code, 1)
        self.assertEqual(json.loads(output.getvalue()), {"status": "failed", "error_code": "URL_NOT_ALLOWED"})

    def test_fetch_extracts_only_visible_links_and_keeps_auth_unknown(self):
        url = "https://divar.ir/v/example/abc123"
        page = MagicMock()
        page.url = url
        page.goto.return_value.status = 200
        page.get_by_text.return_value.count.return_value = 0
        page.title.return_value = "Sample"
        page.evaluate.return_value = []
        page.locator.return_value.evaluate_all.return_value = ["tel:0123456789"]
        context = MagicMock()
        context.pages = [page]
        driver = MagicMock()
        driver.chromium.launch_persistent_context.return_value = context
        playwright_manager = MagicMock()
        playwright_manager.__enter__.return_value = driver
        proxy_manager = MagicMock()
        proxy_manager.__enter__.return_value.port = 12345
        output = StringIO()
        with patch.dict("os.environ", {"LOCALAPPDATA": "unused"}), \
             patch("pathlib.Path.is_dir", return_value=True), \
             patch("ellam_agents.browser_session._private_directory", return_value=__import__('pathlib').Path("profile")), \
             patch("ellam_agents.browser_session._lock_profile"), \
             patch("ellam_agents.browser_session.BrowserProxy", return_value=proxy_manager), \
             patch("playwright.sync_api.sync_playwright", return_value=playwright_manager), redirect_stdout(output):
            code = fetch("00000000-0000-0000-0000-000000000001", "https://divar.ir", url)
        self.assertEqual(code, 0)
        result = json.loads(output.getvalue())
        self.assertEqual(result["auth_status"], "unknown")
        self.assertEqual(result["observation"]["phones"], ["0123456789"])
        page.locator.assert_any_call("main a[href^='tel:']:visible")
        page.locator.assert_any_call("main article a[href^='/pro/'] :is(.kt-event-row__text--title, .kt-event-card__title)")
        context.close.assert_called_once()
        page.get_by_role.assert_not_called()

    def test_fetch_stops_on_remote_rate_limit_before_contact(self):
        url = "https://divar.ir/v/example/abc123"
        page = MagicMock()
        page.url = url
        context = MagicMock()
        context.pages = [page]
        handlers = {}
        context.on.side_effect = lambda name, fn: handlers.update({name: fn})
        def goto(*args, **kwargs):
            handlers['response'](Mock(url='https://api.divar.ir/resource', status=429, headers={'retry-after': '7140'}))
            return Mock(status=200)
        page.goto.side_effect = goto
        driver = MagicMock()
        driver.chromium.launch_persistent_context.return_value = context
        manager = MagicMock()
        manager.__enter__.return_value = driver
        proxy = MagicMock()
        proxy.__enter__.return_value.port = 12345
        output = StringIO()
        with patch.dict("os.environ", {"LOCALAPPDATA": "unused"}), \
             patch("pathlib.Path.is_dir", return_value=True), \
             patch("ellam_agents.browser_session._private_directory", return_value=__import__('pathlib').Path("profile")), \
             patch("ellam_agents.browser_session._lock_profile"), \
             patch("ellam_agents.browser_session.BrowserProxy", return_value=proxy), \
             patch("playwright.sync_api.sync_playwright", return_value=manager), \
             patch("ellam_agents.browser_session.SharedBrowserBudget.defer", return_value=True) as defer, \
             patch("ellam_agents.browser_session._reveal_contact") as reveal, redirect_stdout(output):
            code = fetch("00000000-0000-0000-0000-000000000001", "https://divar.ir", url, True)
        self.assertEqual(code, 1)
        self.assertEqual(json.loads(output.getvalue()), {"status": "failed", "error_code": "BROWSER_RATE_LIMITED"})
        defer.assert_called_once_with(7140)
        reveal.assert_not_called()

    def test_breadcrumb_requires_matching_ad_and_valid_category_routes(self):
        url = 'https://divar.ir/v/example/abc123'
        path = [{'label': 'تهران', 'url': 'https://divar.ir/s/tehran'},
                {'label': 'املاک', 'url': 'https://divar.ir/s/tehran/real-estate'},
                {'label': 'مسکونی', 'url': 'https://divar.ir/s/tehran/buy-residential'}]
        candidate = {'ad_id': 'abc123', 'items': path}
        self.assertEqual([x['name'] for x in visible_category_path([candidate], url)], ['املاک', 'مسکونی'])
        self.assertEqual(visible_category_path([dict(candidate, ad_id='other')], url), [])
        self.assertEqual(visible_category_path([candidate, {'ad_id': 'abc123', 'items': [dict(path[1], label='other')]}], url), [])
        self.assertEqual(visible_category_path([{'ad_id': 'abc123', 'items': [dict(path[1], url='https://evil.example/s/tehran/x')]}], url), [])

    def test_chat_only_requires_explicit_evidence_not_a_failure(self):
        self.assertEqual(contact_state({'status': 'completed', 'phones': ['0123456789']}, True), 'phone')
        self.assertEqual(contact_state({'status': 'failed', 'error_code': 'CONTACT_CONTROL_NOT_FOUND'}, True), 'chat_only')
        self.assertEqual(contact_state({'status': 'failed', 'error_code': 'CONTACT_CONTROL_NOT_FOUND'}, False), 'unavailable')
        self.assertEqual(contact_state({'status': 'failed', 'error_code': 'CONTACT_RATE_LIMITED'}, True), 'unavailable')

    def test_contact_response_is_bound_to_matching_ad_and_post(self):
        response = Mock()
        response.url = "https://api.divar.ir/v8/postcontact/web/contact_info_v2/abc123"
        response.request.method = "POST"
        self.assertTrue(_contact_response_matches(response, "abc123"))
        self.assertFalse(_contact_response_matches(response, "other"))
        response.request.method = "GET"
        self.assertFalse(_contact_response_matches(response, "abc123"))
        response.request.method = "POST"
        response.url = "https://api.divar.ir.evil.invalid/v8/postcontact/web/contact_info_v2/abc123"
        self.assertFalse(_contact_response_matches(response, "abc123"))

    def test_explicit_contact_request_and_failure_are_bounded(self):
        page = MagicMock()
        buttons = page.get_by_role.return_value
        buttons.count.return_value = 1
        buttons.nth.return_value.is_visible.return_value = True
        response = page.expect_response.return_value.__enter__.return_value.value
        response.status = 200
        response.body.return_value = json.dumps({"widget_list": [{"data": {"value": "0123456789", "action": {"type": "CALL_PHONE"}}}]}).encode()
        self.assertEqual(_reveal_contact(page, "abc123"), {"status": "completed", "phones": ["0123456789"]})

        buttons.first.wait_for.assert_called_once_with(state="visible", timeout=30000)
        buttons.nth.return_value.click.assert_called_once()
        response.status = 403
        self.assertEqual(_reveal_contact(page, "abc123")["error_code"], "CONTACT_ACCESS_DENIED")
        response.status = 200
        response.body.return_value = b"x" * 65537
        self.assertEqual(_reveal_contact(page, "abc123")["error_code"], "CONTACT_RESPONSE_TOO_LARGE")

    def test_contact_challenge_detected_even_when_response_times_out(self):
        page = MagicMock()
        buttons = page.get_by_role.return_value
        buttons.count.return_value = 1
        buttons.nth.return_value.is_visible.return_value = True
        page.expect_response.return_value.__exit__.side_effect = TimeoutError()
        page.get_by_text.return_value.count.return_value = 1
        page.get_by_text.return_value.nth.return_value.is_visible.return_value = True
        self.assertEqual(_reveal_contact(page, 'abc123')['error_code'], 'CONTACT_ACCESS_CHALLENGE')

    def test_slow_contact_response_is_reported_as_timeout(self):
        from playwright.sync_api import TimeoutError as PlaywrightTimeoutError
        page = MagicMock()
        buttons = page.get_by_role.return_value
        buttons.count.return_value = 1
        buttons.nth.return_value.is_visible.return_value = True
        page.get_by_text.return_value.count.return_value = 0
        page.expect_response.return_value.__exit__.side_effect = PlaywrightTimeoutError('timeout')
        timings = {}
        result = _reveal_contact(page, 'abc123', timings)
        self.assertEqual(result['error_code'], 'CONTACT_RESPONSE_TIMEOUT')
        self.assertIn('control_ms', timings)
        self.assertIn('response_ms', timings)

    def test_fetch_propagates_contact_challenge_as_stop(self):
        url = "https://divar.ir/v/example/abc123"
        page = MagicMock()
        page.url = url
        page.goto.return_value.status = 200
        page.get_by_text.return_value.count.return_value = 0
        page.title.return_value = "Sample"
        page.evaluate.return_value = []
        page.locator.return_value.evaluate_all.return_value = []
        context = MagicMock()
        context.pages = [page]
        driver = MagicMock()
        driver.chromium.launch_persistent_context.return_value = context
        manager = MagicMock()
        manager.__enter__.return_value = driver
        proxy = MagicMock()
        proxy.__enter__.return_value.port = 12345
        output = StringIO()
        with patch.dict("os.environ", {"LOCALAPPDATA": "unused"}), \
             patch("pathlib.Path.is_dir", return_value=True), \
             patch("ellam_agents.browser_session._private_directory", return_value=__import__('pathlib').Path("profile")), \
             patch("ellam_agents.browser_session._lock_profile"), \
             patch("ellam_agents.browser_session.BrowserProxy", return_value=proxy), \
             patch("ellam_agents.browser_session._reveal_contact", return_value={"status": "failed", "error_code": "CONTACT_ACCESS_CHALLENGE"}), \
             patch("playwright.sync_api.sync_playwright", return_value=manager), redirect_stdout(output):
            code = fetch("00000000-0000-0000-0000-000000000001", "https://divar.ir", url, True)
        self.assertEqual(code, 1)
        self.assertEqual(json.loads(output.getvalue())["error_code"], "BROWSER_ACCESS_CHALLENGE")

    def test_missing_contact_button_times_out_without_clicking(self):
        from playwright.sync_api import TimeoutError as PlaywrightTimeoutError
        page = MagicMock()
        page.get_by_role.return_value.first.wait_for.side_effect = PlaywrightTimeoutError("timed out")
        self.assertEqual(_reveal_contact(page, "abc123")["error_code"], "CONTACT_CONTROL_NOT_FOUND")
        page.expect_response.assert_not_called()


if __name__ == "__main__":
    unittest.main()
