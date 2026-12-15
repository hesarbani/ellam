import unittest
import json
import subprocess
import sys
from ellam_agents.extraction import extract_observation, normalize_phone


class ExtractionTests(unittest.TestCase):
    def test_balad_visible_address_preferred_to_short_structured_address(self):
        business = {'@type': 'Restaurant', 'name': 'غذاخوری', 'address': 'شهر زنجان، شهرک گلشهر'}
        html = '<script type="application/ld+json">' + json.dumps(business) + '</script>'
        html += '<div class="DynamicFields_item__test"><span class="balad-icons-gps"></span><p>زنجان، شهرک گلشهر، خ اندیشه شمالی بین فردوس جنوبی و بلوار سردار سلیمانی</p></div>'
        result = extract_observation(html, 'https://balad.ir/p/example')
        self.assertEqual(result['address'], 'زنجان، شهرک گلشهر، خ اندیشه شمالی بین فردوس جنوبی و بلوار سردار سلیمانی')

    def test_balad_ambiguous_or_hidden_address_does_not_override(self):
        from ellam_agents.balad_detail import extract_balad_contact_fields
        def field(address, extra=''):
            return f'<div class="DynamicFields_item__test" {extra}><span class="balad-icons-gps"></span><p>{address}</p></div>'
        self.assertNotIn('address', extract_balad_contact_fields(field('نشانی یک') + field('نشانی دو')))
        self.assertEqual(extract_balad_contact_fields(field('نشانی معتبر') + field('نشانی پنهان', 'hidden'))['address'], 'نشانی معتبر')

    def test_balad_multiple_phones_and_website_are_from_labeled_fields(self):
        business = {'@type': 'FastFoodRestaurant', 'name': 'کسب‌وکار', 'telephone': '02122297061'}
        html = '<script type="application/ld+json">' + json.dumps(business) + '</script>'
        def field(icon, link):
            return f'<div class="DynamicFields_item__test"><span class="balad-icons-{icon}"></span><a href="{link}">x</a></div>'
        html += field('phone', 'tel://02122297061') + field('phone', 'tel://02122825551')
        html += field('web', 'http://www.chamanpizza.ir')
        html += '<a href="tel:02128426480">unrelated</a><footer>' + field('phone', 'tel:02128426480') + '</footer>'
        result = extract_observation(html, 'https://balad.ir/p/example')
        self.assertEqual(result['phones'], ['02122297061', '02122825551'])
        self.assertEqual(result['website'], 'http://www.chamanpizza.ir')

    def test_structured_business_metadata_and_coordinates(self):
        node = {'@type': 'FastFoodRestaurant', 'name': 'Shop', 'address': {'addressLocality': 'Tehran', 'streetAddress': 'Street 1'}, 'geo': {'latitude': 35.65, 'longitude': 51.4}, 'image': 'https://example.com/photo.png'}
        html = '<script type="application/ld+json">' + json.dumps(node) + '</script>'
        result = extract_observation(html, 'https://example.com/ad')
        self.assertEqual(result['business_name'], 'Shop')
        self.assertEqual(result['address'], 'Tehran، Street 1')
        self.assertEqual((result['latitude'], result['longitude']), (35.65, 51.4))
        node['geo']['latitude'] = 999
        invalid = extract_observation('<script type="application/ld+json">' + json.dumps(node) + '</script>', 'https://example.com/ad')
        self.assertIsNone(invalid['latitude'])
        duplicate = extract_observation(html + html, 'https://example.com/ad')
        self.assertNotIn('latitude', duplicate)
    def test_tel_slashes_and_footer_support_are_not_confused(self):
        html = '<a href="tel://09123456789">contact</a><footer><a href="tel:02112345678">support</a></footer>'
        result = extract_observation(html, 'https://balad.ir/p/example')
        # An unlabelled link on a place page could belong to a different POI.
        self.assertEqual(result['phones'], [])
        self.assertEqual(extract_observation(html, 'https://example.com/p/example')['phones'], ['09123456789'])

    def test_iran_tejarat_ad_phone_label_is_scoped_and_split(self):
        html = '<span id="PhoneLabel">021-12345678 , <b>۰۹۱۲۳۴۵۶۷۸۹</b></span><a href="tel:09121111111">other ad</a><footer><a href="tel:02187654321">support</a></footer>'
        result = extract_observation(html, 'https://iran-tejarat.com/Ads1813/123.html')
        self.assertEqual(result['phones'], ['02112345678', '09123456789'])
        self.assertEqual(extract_observation(html, 'https://example.com/Ads1813/123.html')['phones'], ['09121111111'])
        self.assertEqual(extract_observation(html, 'https://iran-tejarat.com/')['phones'], ['09121111111'])
    def test_explicit_telephone_only_and_no_assumed_consent(self):
        result = extract_observation('<title>فروشگاه نمونه</title><a href="tel:۰۲۱-۱۲۳۴۵۶۷۸">تماس</a><script><a href="tel:123456789">', 'https://example.com/ad')
        self.assertEqual(result['title'], 'فروشگاه نمونه')
        self.assertEqual(result['phones'], ['02112345678'])
        self.assertIsNone(result['category'])
        self.assertEqual(result['contact_permission'], 'unknown')

    def test_cli_rejects_invalid_and_oversized_input_without_traceback(self):
        for payload in (b'[]', b'{broken', b' ' * 6_500_001):
            with self.subTest(size=len(payload)):
                completed = subprocess.run([sys.executable, '-m', 'ellam_agents'], input=payload,
                                           capture_output=True, timeout=15)
                self.assertEqual(completed.returncode, 1)
                self.assertEqual(completed.stdout, b'')
                error = json.loads(completed.stderr.decode('utf-8'))
                self.assertIn('error', error)
                self.assertNotIn('Traceback', completed.stderr.decode('utf-8'))

    def test_cli_rejects_wrong_field_types_and_unknown_mode(self):
        invalid = (
            {'source_url': 'https://example.com', 'html': None},
            {'source_url': None, 'html': ''},
            {'source_url': 'https://example.com', 'mode': 'fetch', 'allowed_host': [], 'approved': True},
            {'source_url': 'https://example.com', 'mode': 'unknown', 'html': ''},
        )
        for payload in invalid:
            with self.subTest(payload=payload):
                completed = subprocess.run([sys.executable, '-m', 'ellam_agents'],
                                           input=json.dumps(payload).encode(), capture_output=True, timeout=15)
                self.assertEqual(completed.returncode, 1)
                self.assertEqual(completed.stdout, b'')
                self.assertIn('error', json.loads(completed.stderr.decode('utf-8')))
                self.assertNotIn(b'Traceback', completed.stderr)
    def test_invalid_phone_is_rejected(self):
        self.assertIsNone(normalize_phone('extension 12345'))

    def test_source_provenance_rejects_silently_stripped_controls_and_bad_ports(self):
        for url in ('https://example.com/\nother', '\thttps://example.com/',
                    'https://example.com/\x7f', 'https://example.com:bad/',
                    'https://example.com:65536/', 'https://example.com:0/'):
            with self.subTest(url=url), self.assertRaises(ValueError):
                extract_observation('<title>عنوان</title>', url)
        self.assertEqual(extract_observation('', 'https://example.com:443/')['source_url'],
                         'https://example.com:443/')

    def test_explicitly_hidden_subtrees_are_not_observations(self):
        script = '<script type="application/ld+json">{"@type":"Organization","telephone":"09120000009"}</script>'
        html = ('<div hidden><div><a href="tel:09120000001">trap</a></div>' + script + '</div>'
                '<a aria-hidden="TRUE" href="tel:09120000002">trap</a>'
                '<section style="color:red; display: none !important;">'
                '<a href="tel:09120000003">trap</a></section>'
                '<div style="visibility: hidden"><a href="tel:09120000004">trap</a></div>'
                '<input hidden><a href="tel:09120000005">visible</a>')
        self.assertEqual(extract_observation(html, 'https://example.com')['phones'], ['09120000005'])

    def test_visible_styles_do_not_hide_links(self):
        html = '<div style="display:block; visibility:visible"><a href="tel:09121234567">visible</a></div>'
        self.assertEqual(extract_observation(html, 'https://example.com')['phones'], ['09121234567'])

    def test_json_ld_business_phones_are_observations_not_consent(self):
        structured = {'@graph': [
            {'@type': ['LocalBusiness', 'Thing'], 'telephone': ['۰۲۱-۱۲۳۴۵۶۷۸', '+98 912 123 4567', 'bad']},
            {'@type': 'WebPage', 'telephone': '09999999999'},
            {'@type': 'WebPage', 'nested': {'@type': 'LocalBusiness', 'telephone': '08888888888'}}]}
        html = '<script type="application/ld+json">' + json.dumps(structured, ensure_ascii=False) + '</script>'
        html += '<a href="tel:02112345678">duplicate</a>'
        result = extract_observation(html, 'https://example.com/ad')
        self.assertEqual(result['phones'], ['+989121234567', '02112345678'])
        self.assertEqual(result['contact_permission'], 'unknown')
        self.assertEqual(result['storage_permission'], 'requires_policy_check')

    def test_multiple_json_ld_businesses_do_not_merge_phones_or_categories(self):
        structured = {'@graph': [
            {'@type': 'LocalBusiness', 'telephone': '02112345678', 'category': 'فروشگاه'},
            {'@type': 'Organization', 'telephone': '09121234567', 'category': 'فروشگاه'}]}
        html = '<script type="application/ld+json">' + json.dumps(structured, ensure_ascii=False) + '</script>'
        html += '<a href="tel:09351234567">explicit page link</a>'
        result = extract_observation(html, 'https://example.com/ad')
        self.assertEqual(result['phones'], ['09351234567'])
        self.assertIsNone(result['category'])

    def test_json_ld_invalid_or_hidden_blocks_are_not_observations(self):
        script = '<script type="application/ld+json">{"@type":"Organization","telephone":"09121234567"}</script>'
        for html in ('<script type="application/ld+json">{invalid</script>',
                     '<script type="application/json">{"@type":"Organization","telephone":"09121234567"}</script>',
                     '<template>' + script + '</template>'):
            with self.subTest(html=html):
                self.assertEqual(extract_observation(html, 'https://example.com')['phones'], [])

    def test_business_category_must_be_explicit_unambiguous_and_bounded(self):
        def parse_category(nodes):
            html = '<script type="application/ld+json">' + json.dumps({'@graph': nodes}, ensure_ascii=False) + '</script>'
            return extract_observation(html, 'https://example.com')['category']
        self.assertEqual(parse_category([{'@type': 'LocalBusiness', 'category': ' فروشگاه   قطعات '}]), 'فروشگاه قطعات')
        self.assertEqual(parse_category([{'@type': 'Organization', 'category': ['فروشگاه', 'فروشگاه']}]), 'فروشگاه')
        self.assertIsNone(parse_category([{'@type': 'Organization', 'category': ['فروشگاه', 'خدمات']}]))
        self.assertIsNone(parse_category([{'@type': 'WebPage', 'category': 'فروشگاه'}]))
        self.assertIsNone(parse_category([{'@type': 'LocalBusiness', 'category': 'https://example.com/category'}]))
        self.assertIsNone(parse_category([{'@type': 'LocalBusiness', 'category': 'x' * 201}]))
        self.assertIsNone(parse_category([{'@type': 'LocalBusiness', 'category': ['فروشگاه', 'x' * 201]}]))
        self.assertIsNone(parse_category([{'@type': 'Organization', 'category': ['فروشگاه', {'name': 'خدمات'}]}]))
        self.assertIsNone(parse_category([{'@type': 'Organization', 'category': ['فروشگاه', 42]}]))
        self.assertIsNone(parse_category([{'@type': 'Organization', 'category': None}]))

    def test_json_ld_work_and_output_are_bounded(self):
        oversized = '<script type="application/ld+json">' + (' ' * 64001) + '</script>'
        with self.assertRaisesRegex(ValueError, 'JSON-LD exceeds size'):
            extract_observation(oversized, 'https://example.com')
        nodes = '<script type="application/ld+json">' + json.dumps([{}] * 1001) + '</script>'
        with self.assertRaisesRegex(ValueError, 'too many nodes'):
            extract_observation(nodes, 'https://example.com')
        phones = {'@type': 'Organization', 'telephone': [f'0912{i:07d}' for i in range(101)]}
        html = '<script type="application/ld+json">' + json.dumps(phones) + '</script>'
        with self.assertRaisesRegex(ValueError, 'too many distinct phone'):
            extract_observation(html, 'https://example.com')

    def test_phone_observation_limit_is_bounded_and_deduplicated(self):
        links = ''.join(f'<a href="tel:0912{i:07d}">تماس</a>' for i in range(100))
        duplicate = '<a href="tel:09120000000">تکراری</a>' * 200
        result = extract_observation(links + duplicate, 'https://example.com/ad')
        self.assertEqual(len(result['phones']), 100)
        with self.assertRaisesRegex(ValueError, 'too many distinct phone'):
            extract_observation(links + '<a href="tel:09120000100">اضافی</a>', 'https://example.com/ad')

    def test_phone_limit_cli_returns_controlled_error_without_partial_result(self):
        links = ''.join(f'<a href="tel:0912{i:07d}">تماس</a>' for i in range(101))
        payload = json.dumps({'html': links, 'source_url': 'https://example.com/ad'}).encode()
        completed = subprocess.run([sys.executable, '-m', 'ellam_agents'], input=payload,
                                   capture_output=True, timeout=15)
        self.assertEqual(completed.returncode, 1)
        self.assertEqual(completed.stdout, b'')
        self.assertIn('too many distinct phone', json.loads(completed.stderr.decode('utf-8'))['error'])

    def test_persian_direction_marks_and_nonbreaking_spaces_in_tel_links(self):
        html = ('<title>فروشگاه نمونه</title>'
                '<a href="tel:\u200f۰۹۱۲\u00a0۱۲۳\u202f۴۵۶۷">تماس</a>'
                '<a href="tel:۰۹۱۲\u200c۱۲۳۴۵۶۷">دوباره</a>'
                '<a href="tel:۰۹۱۲داخلی۱۲۳۴۵۶۷">داخلی</a>')
        result = extract_observation(html, 'https://example.com/ad')
        self.assertEqual(result['phones'], ['09121234567'])
        self.assertEqual(result['contact_permission'], 'unknown')
        self.assertEqual(result['storage_permission'], 'requires_policy_check')

    def test_open_graph_title_only_used_when_page_title_missing(self):
        html = '<meta property="og:title" content="فروشگاه   نمونه &amp; همکاران">'
        result = extract_observation(html, 'https://example.com/ad')
        self.assertEqual(result['title'], 'فروشگاه نمونه & همکاران')
        self.assertEqual(result['contact_permission'], 'unknown')
        self.assertEqual(result['storage_permission'], 'requires_policy_check')
        result = extract_observation(html + '<title>عنوان اصلی</title>', 'https://example.com/ad')
        self.assertEqual(result['title'], 'عنوان اصلی')
        hidden = '<template><meta property="og:title" content="مخفی"></template>'
        self.assertEqual(extract_observation(hidden, 'https://example.com/ad')['title'], '')

    def test_non_http_source_is_rejected(self):
        with self.assertRaises(ValueError):
            extract_observation('', 'file:///secret')

    def test_source_urls_with_userinfo_are_rejected_even_if_empty(self):
        for url in ('https://@example.com/', 'https://:secret@example.com/', 'https://user@example.com/'):
            with self.subTest(url=url), self.assertRaises(ValueError):
                extract_observation('', url)

    def test_cli_returns_unicode_observation_without_network(self):
        payload = json.dumps({'html': '<title>فروشگاه نمونه</title><a href="tel:۰۲۱۱۲۳۴۵۶۷۸">تماس</a>', 'source_url': 'https://example.com/ad'}, ensure_ascii=False)
        completed = subprocess.run([sys.executable, '-m', 'ellam_agents'], input=payload.encode('utf-8'), capture_output=True, check=True, timeout=5, env={**__import__('os').environ, 'PYTHONIOENCODING': 'utf-8'})
        result = json.loads(completed.stdout.decode('utf-8'))
        self.assertEqual(result['title'], 'فروشگاه نمونه')
        self.assertEqual(result['phones'], ['02112345678'])


if __name__ == '__main__':
    unittest.main()
