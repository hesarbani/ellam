import os
import unittest
from unittest.mock import Mock, patch

from ellam_agents.divar_listing_browser import listing_url, observe_listing, _guard_error, _listing_request_allowed


class ListingUrlTests(unittest.TestCase):
    def test_listing_blocks_decorative_downloads_before_budget(self):
        guard = Mock()
        with patch('ellam_agents.divar_listing_browser._request_allowed') as allowed:
            for kind in ('image', 'font', 'media'):
                route = Mock()
                route.request.resource_type = kind
                _listing_request_allowed(route, guard)
                route.abort.assert_called_once_with()
            allowed.assert_not_called()
            for kind in ('script', 'stylesheet', 'fetch', 'xhr', 'document'):
                route = Mock()
                route.request.resource_type = kind
                _listing_request_allowed(route, guard)
                allowed.assert_called_with(route, guard)
                route.abort.assert_not_called()
            self.assertEqual(allowed.call_count, 5)

    def test_request_guard_errors_do_not_report_success(self):
        self.assertEqual(_guard_error('REQUEST_BUDGET_EXHAUSTED'), 'LISTING_REQUEST_BUDGET_EXHAUSTED')
        self.assertEqual(_guard_error('RATE_LIMITED'), 'LISTING_RATE_LIMITED')
        self.assertEqual(_guard_error('ACCESS_CHALLENGE'), 'LISTING_ACCESS_CHALLENGE')

    def test_only_safe_listing_routes(self):
        self.assertTrue(listing_url('https://divar.ir/s/tehran/real-estate'))
        for value in ('https://evil.test/s/tehran/a', 'http://divar.ir/s/tehran/a',
                      'https://divar.ir/v/a/id', 'https://divar.ir/s/tehran/a?token=x',
                      'https://divar.ir/s/tehran/%2Fprivate', 'https://divar.ir/s/../help'):
            self.assertFalse(listing_url(value))


@unittest.skipUnless(os.environ.get('ELLAM_BROWSER_FIXTURE') == '1', 'explicit offline browser fixture')
class ListingBrowserFixtureTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        from playwright.sync_api import sync_playwright
        cls.playwright = sync_playwright().start()
        cls.browser = cls.playwright.chromium.launch(channel='msedge', headless=True)

    @classmethod
    def tearDownClass(cls):
        cls.browser.close()
        cls.playwright.stop()

    def setUp(self):
        self.page = self.browser.new_page()
        self.page.route('**/*', lambda route: route.abort())

    def tearDown(self):
        self.page.close()

    def test_dynamic_visible_links_and_hidden_exclusion(self):
        self.page.set_content('''<main><script>
            setTimeout(() => {document.querySelector('main').insertAdjacentHTML('beforeend',
              `<a href="/v/item/abc">ad</a><a href="/s/tehran/car">cat</a>
               <a style="display:none" href="/v/hidden/xyz">hidden</a>`);}, 100);
            </script></main>''')
        result = observe_listing(self.page)
        self.assertEqual(result['status'], 'completed')
        self.assertEqual(result['coverage'], 'visible_only')
        self.assertEqual(result['links']['advertisements'], ['https://divar.ir/v/item/abc'])
        self.assertEqual(result['links']['listings'], ['https://divar.ir/s/tehran/car'])

    def test_access_challenge_is_not_a_completed_page(self):
        self.page.set_content('<main><div>کد امنیتی</div><a href="/v/a/id">ad</a></main>')
        self.assertEqual(observe_listing(self.page)['error_code'], 'LISTING_ACCESS_CHALLENGE')

    def test_scrolling_collects_virtualized_cards_without_claiming_full_coverage(self):
        self.page.set_content('''<main style="height:5000px"><a href="/v/a/first">first</a></main>
            <script>let n = 0; window.addEventListener('scroll', () => {
              if (n++ === 0) document.querySelector('main').innerHTML =
                '<a href="/v/b/second">second</a><a href="/s/tehran/cars">cars</a>';
            });</script>''')
        result = observe_listing(self.page)
        self.assertEqual(result['coverage'], 'visible_only')
        self.assertEqual(result['links']['advertisements'],
                         ['https://divar.ir/v/a/first', 'https://divar.ir/v/b/second'])
        self.assertEqual(result['links']['listings'], ['https://divar.ir/s/tehran/cars'])

    def test_challenge_after_scroll_does_not_return_partial_success(self):
        self.page.set_content('''<main style="height:5000px"><a href="/v/a/first">first</a></main>
            <script>window.addEventListener('scroll', () => {
              document.querySelector('main').insertAdjacentHTML('beforeend', '<div>کد امنیتی</div>');
            }, {once: true});</script>''')
        self.assertEqual(observe_listing(self.page)['error_code'], 'LISTING_ACCESS_CHALLENGE')


if __name__ == '__main__':
    unittest.main()
