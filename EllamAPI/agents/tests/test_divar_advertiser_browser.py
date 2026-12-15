import unittest

from playwright.sync_api import sync_playwright
from ellam_agents.browser_session import visible_advertiser


class DivarAdvertiserBrowserTests(unittest.TestCase):
    def test_only_visible_semantic_pairs_are_classified(self):
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel='msedge', headless=True)
            try:
                page = browser.new_page()
                page.set_content('''<main><dl>
                  <dt>نوع آگهی‌دهنده</dt><dd>شخصی</dd>
                  <dt style="display:none">نوع حساب</dt><dd style="display:none">تجاری</dd>
                  <dt style="visibility:hidden">نوع حساب</dt><dd style="visibility:hidden">تجاری</dd>
                  <dt style="opacity:0">نوع حساب</dt><dd style="opacity:0">تجاری</dd>
                  <dt>عنوان</dt><dd>فروشگاه آزمایشی</dd>
                </dl></main>''')
                self.assertEqual(visible_advertiser(page), {
                    'kind': 'person', 'reason': 'explicit_advertiser_type', 'evidence': ['explicit_person_type']})
                page.set_content('''<main><table>
                  <tr><th>نوع فروشنده</th><td>شخصی</td></tr>
                  <tr><th>نوع حساب</th><td>تجاری</td></tr>
                </table></main>''')
                self.assertEqual(visible_advertiser(page)['reason'], 'conflicting_evidence')
                page.set_content('<main><h1>فروشگاه آزمایشی</h1><p>آگهی تجاری</p></main>')
                self.assertEqual(visible_advertiser(page)['kind'], 'unknown')
            finally:
                browser.close()


if __name__ == '__main__':
    unittest.main()
