import unittest
import json

from ellam_agents.divar_location import exact_widget_points, extract_visible_location, navigation_location, visible_location


class DivarLocationTests(unittest.TestCase):
    def test_yesterday_location_saved_as_approximate_when_no_address(self):
        value = extract_visible_location(['دیروز در تهران، نعمت‌آباد، خ نور'], [], [], [])
        self.assertEqual(value['location_text'], 'تهران، نعمت‌آباد، خ نور')
        self.assertEqual(value['address'], 'موقعیت تقریبی: تهران، نعمت‌آباد، خ نور')
        value = extract_visible_location(['پریروز در تهران، نعمت‌آباد'], [{'label': 'آدرس', 'value': 'تهران، خیابان نور، پلاک ۱۰'}], [], [])
        self.assertEqual(value['address'], 'تهران، خیابان نور، پلاک ۱۰')

    def test_explicit_address_in_ad_description(self):
        value = extract_visible_location([], [], [], [], ['فروش حضوری\nآدرس: تهران، خیابان آزادی، پلاک ۱۲'])
        self.assertEqual(value['address'], 'تهران، خیابان آزادی، پلاک ۱۲')
        value = extract_visible_location([], [], [], [], ['نشانی:\nتهران، خیابان آزادی'])
        self.assertEqual(value['address'], 'تهران، خیابان آزادی')

    def test_description_address_requires_explicit_unambiguous_value(self):
        for text in ('آدرس و لوکیشن در اطلاعات فروشگاه درج شده است.',
                     'آدرس: در اطلاعات فروشگاه درج شده است',
                     'آدرس: تهران، خیابان آزادی\nنشانی: شیراز، خیابان دیگر',
                     'آدرس: برای اطلاعات تماس بگیرید'):
            self.assertIsNone(extract_visible_location([], [], [], [], [text])['address'])
        self.assertIsNone(extract_visible_location([], [{'label': 'آدرس', 'value': 'تهران'}], [], [], ['آدرس: شیراز، خیابان دیگر'])['address'])

    def test_observed_area_and_explicit_point(self):
        result = extract_visible_location(['۵ روز پیش در هادی شهر، خ مهراب'],
            [{'label': 'آدرس', 'value': 'خیابان مهراب'}],
            [{'lat': '۳۵.۷', 'lng': '۵۱.۴'}], [])
        self.assertEqual(result, {'location_text': 'هادی شهر، خ مهراب', 'address': 'خیابان مهراب',
                                  'latitude': 35.7, 'longitude': 51.4})

    def test_google_point_but_not_map_viewport(self):
        result = extract_visible_location([], [], [], ['https://maps.google.com/?q=35.7,51.4'])
        self.assertEqual((result['latitude'], result['longitude']), (35.7, 51.4))
        for value in ['https://maps.google.com/?center=35.7,51.4',
                      'https://www.google.com/maps/@35.7,51.4,14z',
                      'https://evil.example/?q=35.7,51.4']:
            self.assertIsNone(extract_visible_location([], [], [], [value])['latitude'])

    def test_ambiguity_and_bad_coordinates_are_not_guessed(self):
        result = extract_visible_location(['۱ روز پیش در تهران', '۲ روز پیش در کرج'],
            [{'label': 'آدرس', 'value': 'نشانی الف'}, {'label': 'آدرس', 'value': 'نشانی ب'}],
            [{'lat': '35.7', 'lng': '51.4'}, {'lat': '36', 'lng': '52'},
             {'lat': 'NaN', 'lng': '51'}, {'lat': 91, 'lng': 51}], [])
        self.assertTrue(all(value is None for value in result.values()))

    def test_fake_visible_page_reads_dom_without_navigation(self):
        class FakePage:
            url = 'https://divar.ir/v/test/xyz'
            def evaluate(self, script, wanted_id):
                self.script = script
                self.wanted_id = wanted_id
                return {'metadata': ['لحظاتی پیش در تهران، ونک'], 'labeledAddresses': [],
                        'points': [], 'mapLinks': [], 'mapWidgets': [
                            {'@type': 'type.googleapis.com/widgets.MapRowData', 'location':
                             {'type': 'EXACT', 'exact_data': {'point': {'latitude': 35.7, 'longitude': 51.4}}}}]}
        page = FakePage()
        result = visible_location(page, 'https://divar.ir/v/test/xyz')
        self.assertEqual(result['location_text'], 'تهران، ونک')
        self.assertEqual((result['latitude'], result['longitude']), (35.7, 51.4))
        self.assertEqual(page.wanted_id, 'xyz')
        self.assertIn('main', page.script)
        self.assertIn('post_token', page.script)
        page.url = 'https://divar.ir/v/another/other'
        self.assertIsNone(visible_location(page, 'https://divar.ir/v/test/xyz')['latitude'])

    def test_exact_widget_rejects_approximate_and_invalid(self):
        widget = {'@type': 'type.googleapis.com/widgets.MapRowData',
                  'location': {'type': 'EXACT', 'exact_data': {'point': {'latitude': 35.7, 'longitude': 51.4}}}}
        self.assertEqual(exact_widget_points([widget]), [{'lat': 35.7, 'lng': 51.4}])
        widget['location']['type'] = 'APPROXIMATE'
        self.assertEqual(exact_widget_points([widget]), [])
        widget['location']['type'] = 'EXACT'
        widget['location']['exact_data']['point']['latitude'] = 'NaN'
        self.assertEqual(exact_widget_points([widget]), [])

    def test_hydration_path_and_post_identity_in_browser(self):
        try:
            from playwright.sync_api import sync_playwright
        except ImportError:
            self.skipTest('Playwright unavailable')
        token = 'gah-2Zzd'
        state = {'currentPost': {'post': {'token': token, 'sections': {'MAP': [{'dto': {
            'data': {'@type': 'type.googleapis.com/widgets.MapRowData', 'location':
                     {'type': 'EXACT', 'exact_data': {'point': {'latitude': 35.7, 'longitude': 51.4}}}},
            'action_log': {'server_side_info': {'info': {'post_token': token}}}}}]}}}}
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(channel='msedge', headless=True)
            try:
                page = browser.new_page()
                page.route('https://divar.ir/**', lambda route: route.fulfill(
                    status=200, content_type='text/html', body='<main><p>۵ روز پیش در تهران، ونک</p></main>'))
                url = 'https://divar.ir/v/sample/' + token
                page.goto(url)
                page.evaluate('(state) => window.__PRELOADED_STATE__ = state', state)
                result = visible_location(page, url)
                self.assertEqual((result['latitude'], result['longitude']), (35.7, 51.4))
                page.evaluate("() => window.__PRELOADED_STATE__.currentPost.post.token = 'other'")
                self.assertIsNone(visible_location(page, url)['latitude'])
                page.evaluate("(token) => {const post = window.__PRELOADED_STATE__.currentPost.post; post.token = token; post.sections.MAP[0].dto.action_log.server_side_info.info.post_token = 'other'}", token)
                self.assertIsNone(visible_location(page, url)['latitude'])
            finally:
                browser.close()

    def test_initial_html_hydration_requires_ad_and_widget_identity(self):
        token = 'gah-2Zzd'
        url = 'https://divar.ir/v/sample/' + token
        data = {'currentPost': {'post': {'token': token, 'sections': {'MAP': [{'dto': {
            'data': {'@type': 'type.googleapis.com/widgets.MapRowData', 'location':
                     {'type': 'EXACT', 'exact_data': {'point': {'latitude': 35.7, 'longitude': 51.4}}}},
            'action_log': {'server_side_info': {'info': {'post_token': token}}}}}]}}}}
        def html():
            return '<html><script>window.__PRELOADED_STATE__ = ' + json.dumps(data) + ';</script></html>'
        self.assertEqual(navigation_location(html(), url, url), {'latitude': 35.7, 'longitude': 51.4})
        self.assertIsNone(navigation_location(html(), url, 'https://divar.ir/v/a/other')['latitude'])
        data['currentPost']['post']['token'] = 'other'
        self.assertIsNone(navigation_location(html(), url, url)['latitude'])
        data['currentPost']['post']['token'] = token
        dto = data['currentPost']['post']['sections']['MAP'][0]['dto']
        dto['action_log']['server_side_info']['info']['post_token'] = 'other'
        self.assertIsNone(navigation_location(html(), url, url)['latitude'])
        dto['action_log']['server_side_info']['info']['post_token'] = token
        dto['data']['location']['type'] = 'APPROXIMATE'
        self.assertIsNone(navigation_location(html(), url, url)['latitude'])
        self.assertIsNone(navigation_location(html() + html(), url, url)['latitude'])
        self.assertIsNone(navigation_location('x' * 8_000_001, url, url)['latitude'])
if __name__ == '__main__':
    unittest.main()
