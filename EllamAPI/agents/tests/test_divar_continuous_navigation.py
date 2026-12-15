import unittest
import json
from contextlib import redirect_stdout
from io import StringIO
from unittest.mock import MagicMock, patch

from ellam_agents.divar_continuous_navigation import ContinuousNavigation


class ContinuousNavigationTests(unittest.TestCase):
    def setUp(self):
        self.page = MagicMock()
        self.guard = MagicMock()
        self.guard.reason = None
        self.listing = 'https://divar.ir/s/tehran/real-estate'
        self.ad = 'https://divar.ir/v/home/abc123'
        self.page.url = self.listing
        self.page.goto.return_value.status = 200
        self.navigator = ContinuousNavigation(self.page, self.guard)

    def test_listing_then_ad_use_the_same_page(self):
        with patch('ellam_agents.divar_continuous_navigation.observe_listing', return_value={'status': 'completed'}):
            self.assertEqual(self.navigator.open_listing(self.listing)['status'], 'completed')
        links = self.page.locator.return_value
        links.evaluate_all.return_value = ['/v/home/abc123']
        with patch('ellam_agents.divar_continuous_navigation.observe_ad_page', return_value=0) as observe:
            self.assertEqual(self.navigator.open_ad(self.ad), 0)
            self.assertIs(observe.call_args.args[0], self.page)
            self.assertTrue(observe.call_args.kwargs['already_navigated'])
        links.nth.return_value.click.assert_called_once()
        self.assertIsNone(self.navigator.current_listing)

    def test_rejects_missing_ambiguous_and_external_ads(self):
        self.navigator.current_listing = self.listing
        links = self.page.locator.return_value
        for hrefs in ([], ['/v/home/abc123', '/v/home/abc123']):
            links.evaluate_all.return_value = hrefs
            with self.assertRaises(ValueError):
                self.navigator.open_ad(self.ad)
        with self.assertRaises(ValueError):
            self.navigator.open_ad('https://evil.example/v/home/abc123')
        links.nth.return_value.click.assert_not_called()

    def test_preflight_observes_exactly_one_visible_link_without_navigation(self):
        self.navigator.current_listing = self.listing
        links = self.page.locator.return_value
        with patch('ellam_agents.divar_continuous_navigation._visible_verification_challenge', return_value=False):
            for hrefs, visible in (([], False), (['/v/home/abc123'], True),
                                   (['/v/home/abc123', '/v/other/abc123'], False)):
                links.evaluate_all.return_value = hrefs
                self.assertEqual(self.navigator.preflight_ad(self.ad), {'status': 'completed', 'visible': visible})
            self.assertEqual(self.navigator.preflight_ad('https://evil.example/v/a/id')['error_code'], 'URL_NOT_ALLOWED')
        links.nth.return_value.click.assert_not_called()
        self.page.goto.assert_not_called()
        self.page.go_back.assert_not_called()

    def test_preflight_fails_closed_on_challenge_or_stale_listing(self):
        self.assertEqual(self.navigator.preflight_ad(self.ad)['error_code'], 'CONTINUOUS_INVALID_NAVIGATION')
        self.navigator.current_listing = self.listing
        with patch('ellam_agents.divar_continuous_navigation._visible_verification_challenge', return_value=True):
            self.assertEqual(self.navigator.preflight_ad(self.ad)['error_code'], 'BROWSER_ACCESS_CHALLENGE')
        self.guard.observe_challenge.assert_called_once()
        self.page.locator.assert_not_called()
        self.guard.reason = 'RATE_LIMITED'
        self.assertEqual(self.navigator.preflight_ad(self.ad)['error_code'], 'BROWSER_RATE_LIMITED')

    def test_preflight_finds_card_after_bounded_scroll_without_click(self):
        self.navigator.current_listing = self.listing
        links = self.page.locator.return_value
        links.evaluate_all.side_effect = [[], [], ['/v/home/abc123']]
        with patch('ellam_agents.divar_continuous_navigation._visible_verification_challenge', return_value=False):
            self.assertEqual(self.navigator.preflight_ad(self.ad), {'status': 'completed', 'visible': True})
        self.assertEqual(self.page.evaluate.call_count, 2)
        links.nth.return_value.click.assert_not_called()
        self.page.goto.assert_not_called()

    def test_preflight_stops_if_challenge_appears_while_scrolling(self):
        self.navigator.current_listing = self.listing
        self.page.locator.return_value.evaluate_all.return_value = []
        with patch('ellam_agents.divar_continuous_navigation._visible_verification_challenge', side_effect=[False, False, True]):
            self.assertEqual(self.navigator.preflight_ad(self.ad)['error_code'], 'BROWSER_ACCESS_CHALLENGE')
        self.guard.observe_challenge.assert_called_once()
        self.assertIsNone(self.navigator.current_listing)
        self.page.locator.return_value.nth.return_value.click.assert_not_called()

    def test_preflight_stops_if_rate_limit_arrives_during_scroll(self):
        self.navigator.current_listing = self.listing
        self.page.locator.return_value.evaluate_all.return_value = []
        self.page.wait_for_timeout.side_effect = lambda _: setattr(self.guard, 'reason', 'RATE_LIMITED')
        with patch('ellam_agents.divar_continuous_navigation._visible_verification_challenge', return_value=False):
            self.assertEqual(self.navigator.preflight_ad(self.ad)['error_code'], 'BROWSER_RATE_LIMITED')
        self.assertEqual(self.page.evaluate.call_count, 1)
        self.page.locator.return_value.nth.return_value.click.assert_not_called()

    def test_challenge_stops_listing(self):
        self.guard.reason = 'ACCESS_CHALLENGE'
        self.assertEqual(self.navigator.open_listing(self.listing)['error_code'], 'BROWSER_ACCESS_CHALLENGE')
        self.page.goto.assert_not_called()

    def test_failed_or_interrupted_navigation_revokes_previous_listing(self):
        self.navigator.current_listing = self.listing
        self.page.goto.return_value.status = 503
        self.assertEqual(self.navigator.open_listing(self.listing)['error_code'], 'LISTING_NAVIGATION_FAILED')
        self.assertIsNone(self.navigator.current_listing)
        self.navigator.current_listing = self.listing
        self.page.goto.side_effect = TimeoutError()
        with self.assertRaises(TimeoutError):
            self.navigator.open_listing(self.listing)
        self.assertIsNone(self.navigator.current_listing)

    def test_click_failure_revokes_previous_listing(self):
        self.navigator.current_listing = self.listing
        links = self.page.locator.return_value
        links.evaluate_all.return_value = ['/v/home/abc123']
        links.nth.return_value.click.side_effect = TimeoutError()
        with self.assertRaises(TimeoutError):
            self.navigator.open_ad(self.ad)
        self.assertIsNone(self.navigator.current_listing)

    def test_visible_challenge_sets_guard_and_never_opens_ad(self):
        self.navigator.current_listing = self.listing
        with patch('ellam_agents.divar_continuous_navigation._visible_verification_challenge', return_value=True):
            output = StringIO()
            with redirect_stdout(output):
                self.assertEqual(self.navigator.open_ad(self.ad), 1)
        self.assertEqual(json.loads(output.getvalue())['error_code'], 'BROWSER_ACCESS_CHALLENGE')
        self.guard.observe_challenge.assert_called_once()
        self.assertIsNone(self.navigator.current_listing)
        self.page.locator.assert_not_called()

    def test_back_http_error_revokes_listing(self):
        self.navigator.current_listing = self.listing
        self.page.go_back.return_value.status = 403
        self.assertEqual(self.navigator.return_to_listing(self.listing)['error_code'], 'LISTING_NAVIGATION_FAILED')
        self.assertIsNone(self.navigator.current_listing)

    def test_listing_challenge_stops_guard(self):
        with patch('ellam_agents.divar_continuous_navigation._visible_verification_challenge', return_value=False), \
             patch('ellam_agents.divar_continuous_navigation.observe_listing', return_value={'status': 'failed', 'error_code': 'LISTING_ACCESS_CHALLENGE'}):
            self.assertEqual(self.navigator.open_listing(self.listing)['error_code'], 'LISTING_ACCESS_CHALLENGE')
        self.guard.observe_challenge.assert_called_once()
        self.assertIsNone(self.navigator.current_listing)


class ContinuousBrowserFixtureTests(unittest.TestCase):
    def test_preflight_returns_to_virtualized_card_without_opening_it(self):
        from playwright.sync_api import sync_playwright
        from ellam_agents.browser_request_guard import BrowserRequestGuard
        listing = 'https://divar.ir/s/tehran/real-estate'
        ad = 'https://divar.ir/v/home/abc123'
        html = '''<main style="height:5000px"><div class="cards"><a href="/v/home/abc123">first</a></div></main>
        <script>window.addEventListener('scroll', () => {
          document.querySelector('.cards').innerHTML = window.scrollY > 200
            ? '<a href="/v/home/later">later</a>' : '<a href="/v/home/abc123">first</a>';
        });</script>'''
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel='msedge', headless=True)
            try:
                page = browser.new_page()
                page.route('**/*', lambda route: route.fulfill(status=200, content_type='text/html; charset=utf-8', body=html))
                navigator = ContinuousNavigation(page, BrowserRequestGuard())
                result = navigator.open_listing(listing)
                self.assertIn(ad, result['links']['advertisements'])
                self.assertEqual(navigator.preflight_ad(ad), {'status': 'completed', 'visible': True})
                self.assertEqual(page.url, listing)
            finally:
                browser.close()

    def test_single_page_application_navigation_and_return(self):
        from playwright.sync_api import sync_playwright
        from ellam_agents.browser_request_guard import BrowserRequestGuard
        listing = 'https://divar.ir/s/tehran/real-estate'
        ad = 'https://divar.ir/v/home/abc123'
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel='msedge', headless=True)
            page = browser.new_page()
            html = '''<title>آگهی نمونه</title><main><a href="/v/home/abc123">آگهی</a></main>
            <script>
            const listing = '<a href="/v/home/abc123">آگهی</a>';
            document.addEventListener('click', e => {
              if (e.target.closest('a')) { e.preventDefault(); history.pushState({}, '', e.target.closest('a').href);
                document.querySelector('main').innerHTML = '<article><h1>آگهی نمونه</h1></article>'; }
            });
            addEventListener('popstate', () => document.querySelector('main').innerHTML = listing);
            </script>'''
            page.route('**/*', lambda route: route.fulfill(status=200, content_type='text/html; charset=utf-8', body=html))
            navigator = ContinuousNavigation(page, BrowserRequestGuard())
            self.assertEqual(navigator.open_listing(listing)['status'], 'completed')
            self.assertEqual(navigator.preflight_ad(ad), {'status': 'completed', 'visible': True})
            self.assertEqual(navigator.preflight_ad('https://divar.ir/v/home/notpresent'), {'status': 'completed', 'visible': False})
            self.assertEqual(page.url, listing)
            output = StringIO()
            with redirect_stdout(output):
                self.assertEqual(navigator.open_ad(ad, False), 0)
            self.assertEqual(navigator.return_to_listing(listing)['status'], 'completed')
            self.assertEqual(navigator.current_listing, listing)
            browser.close()

    def test_listing_and_ad_share_real_browser_page(self):
        from playwright.sync_api import sync_playwright
        from ellam_agents.browser_request_guard import BrowserRequestGuard
        listing = 'https://divar.ir/s/tehran/real-estate'
        ad = 'https://divar.ir/v/home/abc123'
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel='msedge', headless=True)
            page = browser.new_page()
            def serve(route):
                if route.request.url == listing:
                    html = '<main><a href="/v/home/abc123">آگهی</a></main>'
                else:
                    html = '<title>آگهی نمونه</title><main><article><h1>آگهی نمونه</h1></article></main>'
                route.fulfill(status=200, content_type='text/html; charset=utf-8', body=html)
            page.route('**/*', serve)
            navigator = ContinuousNavigation(page, BrowserRequestGuard())
            self.assertEqual(navigator.open_listing(listing)['status'], 'completed')
            output = StringIO()
            with redirect_stdout(output):
                self.assertEqual(navigator.open_ad(ad, False), 0)
            self.assertEqual(json.loads(output.getvalue())['observation']['source_url'], ad)
            self.assertEqual(page.url, ad)
            self.assertEqual(navigator.return_to_listing(listing)['status'], 'completed')
            self.assertEqual(page.url, listing)
            browser.close()


if __name__ == '__main__':
    unittest.main()
