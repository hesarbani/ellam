import json
import unittest
from ellam_agents.categories import discover_category_paths
from ellam_agents.extraction import extract_observation


class CategoryTests(unittest.TestCase):
    def test_behtarino_uses_localbusiness_identified_as_requested_page(self):
        url = 'https://behtarino.com/p/abcdefghij~shop'
        business = {'@type': 'LocalBusiness', '@id': url, 'name': 'فروشگاه', 'telephone': '02112345678',
                    'url': 'https://business.example/', 'address': {'addressRegion': 'تهران', 'streetAddress': 'خیابان'},
                    'geo': {'latitude': 35.7, 'longitude': 51.4}, 'image': ['https://business.example/p.jpg']}
        other = {'@type': 'Organization', 'name': 'سایت'}
        script = lambda x: '<script type="application/ld+json">' + json.dumps(x) + '</script>'
        result = extract_observation(script(business) + script(other), url)
        self.assertTrue(result['is_business_detail'])
        self.assertEqual(result['business_name'], 'فروشگاه')
        self.assertEqual(result['address'], 'تهران، خیابان')
        self.assertEqual(result['website'], 'https://business.example/')
        self.assertEqual(result['phones'], ['02112345678'])
        self.assertEqual(result['latitude'], 35.7)
        self.assertEqual(result['image_url'], 'https://business.example/p.jpg')
        self.assertFalse(extract_observation(script(business), 'https://behtarino.com/p/abcdefghij~other')['is_business_detail'])
        self.assertFalse(extract_observation(script(business) + script(business), url)['is_business_detail'])

    def test_behtarino_uses_only_selected_record_for_phones_and_category(self):
        url = 'https://behtarino.com/p/abcdefghij~shop'
        record = {'@type': 'LocalBusiness', '@id': url, 'name': 'Shop', 'category': 'Cafe',
                  'telephone': {'invalid': True}}
        html = '<script type="application/ld+json">' + json.dumps(record) + '</script>'
        result = extract_observation(html + '<a href="tel:02112345678">Directory</a>', url)
        self.assertEqual(result['phones'], [])
        self.assertEqual(result['category_evidence'], [{'name': 'Cafe', 'kind': 'structured'}])

    def test_asnafyab_labeled_contact_fields_are_scoped_to_listing(self):
        html = '''<h1><a href="/66538077">کلینیک تصویربرداری میلاد غرب</a></h1>
        <div><div class="row"><div class="col-sm-3">آدرس:</div><div class="col-sm-9">نامربوط</div></div></div>
        <div class="job-desc job-contact">
        <div class="row"><div class="col-sm-3">شهر: </div><div class="col-sm-9">تهران</div></div>
        <div class="row"><div class="col-sm-3">آدرس: </div><div class="col-sm-9">تهران، ستارخان</div></div>
        <div class="row"><div class="col-sm-3">وب سایت رسمی: </div><div class="col-sm-9"><a href="http://miladgharb.com/">سایت</a></div></div>
        <div class="row"><div class="col-sm-3">ایمیل: </div><div class="col-sm-9"><a href="mailto:test@example.com">test@example.com</a></div></div>
        <div hidden><div class="row"><div class="col-sm-3">آدرس:</div><div class="col-sm-9">مخفی</div></div></div>
        </div>'''
        result = extract_observation(html, 'https://asnafyab.ir/66538077')
        self.assertEqual(result['address'], 'تهران، ستارخان')
        self.assertEqual(result['city'], 'تهران')
        self.assertEqual(result['website'], 'http://miladgharb.com/')
        self.assertEqual(result['email'], 'test@example.com')

    def test_asnafyab_conflicting_and_unsafe_fields_are_not_guessed(self):
        html = '''<h1><a href="/123">کسب و کار</a></h1><div class="job-contact">
        <div class="row"><div class="col-sm-3">آدرس:</div><div class="col-sm-9">الف</div></div>
        <div class="row"><div class="col-sm-3">آدرس:</div><div class="col-sm-9">ب</div></div>
        <div class="row"><div class="col-sm-3">وب سایت رسمی:</div><div class="col-sm-9"><a href="https://user:pass@example.com/">سایت</a></div></div>
        </div>'''
        result = extract_observation(html, 'https://asnafyab.ir/123')
        self.assertNotIn('address', result)
        self.assertNotIn('website', result)

    def test_asnafyab_phone_path_requires_identified_detail_and_preserves_digits(self):
        html = '<h1><a href="/66538077">مرکز تصویربرداری</a></h1>'
        result = extract_observation(html, 'https://asnafyab.ir/66538077')
        self.assertIn('66538077', result['phones'])
        self.assertNotIn('02166538077', result['phones'])
        self.assertEqual(extract_observation('<h1>بدون نشانی تطبیق‌یافته</h1>', 'https://asnafyab.ir/66538077')['phones'], [])
        self.assertEqual(extract_observation('<h1><a href="/123">نام</a></h1>', 'https://asnafyab.ir/123')['phones'], [])

    def test_asnafyab_explicit_hierarchy_and_group_boundaries(self):
        html = '''<div class="categories"><div><a href="/job/list/1">پزشکی</a></div>
        <div><a class="sub-category" href="/job/list/37">آزمایشگاه</a></div></div>
        <a class="sub-category" href="/job/list/999">خارج از گروه</a>
        <div class="categories"><a href="/job/list/2">صنعت</a>
        <a class="sub-category" href="/job/list/3">قطعات</a></div>'''
        paths = discover_category_paths(html, 'https://asnafyab.ir/')
        self.assertEqual([[x['name'] for x in p] for p in paths],
                         [['پزشکی'], ['پزشکی', 'آزمایشگاه'], ['صنعت'], ['صنعت', 'قطعات']])

    def test_source_and_url_scoping(self):
        html = '<a href="/Cat22/22.html">صنعت</a><a href="https://evil.example/Cat1/1.html">خارجی</a><a href="/Cat12/99.html">نامعتبر</a>'
        paths = discover_category_paths(html, 'https://iran-tejarat.com/')
        self.assertEqual(paths, [[{'name': 'صنعت', 'url': 'https://iran-tejarat.com/Cat22/22.html'}]])
        self.assertEqual(discover_category_paths(html, 'https://iran-tejarat.com/other'), [])
        self.assertEqual(discover_category_paths(html, 'https://unknown.example/'), [])

    def test_behtarino_single_category_not_location(self):
        html = '<a href="/r/cafe">کافه</a><a href="/r/cafe/tehran">کافه تهران</a>'
        self.assertEqual(discover_category_paths(html, 'https://behtarino.com/'),
                         [[{'name': 'کافه', 'url': 'https://behtarino.com/r/cafe'}]])

    def test_behtarino_detail_breadcrumb_category_is_identity_scoped(self):
        url = 'https://behtarino.com/p/abcdefghij~shop'
        nodes = [
            {'name': 'خانه', 'item': 'https://behtarino.com/'},
            {'name': 'کافه در نزدیکی من', 'item': 'https://behtarino.com/r/cafe'},
            {'name': 'کافه در تهران', 'item': 'https://behtarino.com/r/cafe/tehran'},
            {'name': 'فروشگاه', 'item': url},
        ]
        def doc(items):
            return '<script type="application/ld+json">' + json.dumps({'@type': 'BreadcrumbList', 'itemListElement': items}) + '</script>'
        self.assertEqual(discover_category_paths(doc(nodes), url), [[{'name': 'کافه', 'url': 'https://behtarino.com/r/cafe'}]])
        self.assertEqual(discover_category_paths(doc(nodes), url + '-other'), [])
        other = [*nodes[:1], {'name': 'فروشگاه', 'item': 'https://behtarino.com/r/shop'}, *nodes[2:]]
        self.assertEqual(discover_category_paths(doc(nodes) + doc(other), url), [])
        nodes[1]['item'] = 'https://evil.example/r/cafe'
        self.assertEqual(discover_category_paths(doc(nodes), url), [])

    def test_balad_heading_is_category_label_not_city_or_more_link(self):
        html = '<header><h3>رستوران</h3><a href="/city-tehran/cat-restaurant">مشاهده موارد بیشتر</a></header>'
        self.assertEqual(discover_category_paths(html, 'https://balad.ir/'),
                         [[{'name': 'رستوران', 'url': 'https://balad.ir/city-tehran/cat-restaurant'}]])

    def test_iran_ad_uses_only_explicit_category_breadcrumbs(self):
        url = 'https://iran-tejarat.com/Ads1813/2650029.html'
        data = {'@type': 'BreadcrumbList', 'itemListElement': [
            {'name': 'خانه', 'item': 'https://iran-tejarat.com/'},
            {'name': 'خدمات', 'item': 'https://iran-tejarat.com/Cat18/18.html'},
            {'name': 'خدمات مسافرتی', 'item': 'https://iran-tejarat.com/Ads1813/Sub1813.html'},
            {'name': 'عنوان آگهی', 'item': url}]}
        html = '<script type="application/ld+json">' + json.dumps(data, ensure_ascii=False) + '</script>'
        paths = discover_category_paths(html, url)
        self.assertEqual([[x['name'] for x in p] for p in paths], [['خدمات', 'خدمات مسافرتی']])
        data['itemListElement'][-1]['item'] = 'https://iran-tejarat.com/Ads1813/other.html'
        self.assertEqual(discover_category_paths('<script type="application/ld+json">' + json.dumps(data) + '</script>', url), [])

    def test_balad_detail_category_is_explicit_not_geographical_breadcrumb(self):
        html = '<p class="DetailsHeader_category__123">فست‌فود</p><a href="/maps/tehran">تهران</a>'
        self.assertEqual(discover_category_paths(html, 'https://balad.ir/p/item'), [[{'name': 'فست‌فود', 'url': None}]])
        self.assertEqual(discover_category_paths(html, 'https://asnafyab.ir/22277502'), [])

    def test_observations_are_bounded(self):
        html = ''.join(f'<a href="/Cat{i}/{i}.html">{i}'+('a'*140)+'</a>' for i in range(1000))
        paths = discover_category_paths(html, 'https://iran-tejarat.com/')
        self.assertLessEqual(len(paths), 500)
        self.assertLessEqual(len(json.dumps(paths, ensure_ascii=False).encode('utf-8')), 82000)

    def test_business_detail_requires_scoped_structured_record(self):
        html = '<script type="application/ld+json">{"@type":"LocalBusiness","name":"کسب و کار"}</script>'
        self.assertTrue(extract_observation(html, 'https://balad.ir/p/item')['is_business_detail'])
        for url in ('https://balad.ir/', 'https://balad.ir/search', 'https://example.com/p/item'):
            self.assertFalse(extract_observation(html, url)['is_business_detail'])
        self.assertFalse(extract_observation(html + html, 'https://balad.ir/p/item')['is_business_detail'])

    def test_asnafyab_detail_requires_numeric_path_and_self_linked_h1(self):
        html = '<h1><a href="/22277502">آزمایشگاه شایان</a></h1><a href="tel:02122277502">تماس</a>'
        result = extract_observation(html, 'https://asnafyab.ir/22277502')
        self.assertTrue(result['is_business_detail'])
        self.assertEqual(result['business_name'], 'آزمایشگاه شایان')
        self.assertFalse(extract_observation(html, 'https://asnafyab.ir/job/list/37')['is_business_detail'])
        self.assertFalse(extract_observation(html, 'https://asnafyab.ir/123')['is_business_detail'])

    def test_iran_ad_uses_advertiser_not_ad_title(self):
        html = '<h1>تور مشهد</h1><span id="FirstNameLabel2">آژانس سفر</span><a id="WebSiteLink" href="https://example.org">سایت</a>'
        result = extract_observation(html, 'https://iran-tejarat.com/Ads1813/2650029.html')
        self.assertTrue(result['is_business_detail'])
        self.assertEqual(result['business_name'], 'آژانس سفر')
        self.assertEqual(result['website'], 'https://example.org')
        self.assertFalse(extract_observation(html, 'https://iran-tejarat.com/')['is_business_detail'])
        self.assertFalse(extract_observation(html + '<span id="FirstNameLabel2">دیگری</span>', 'https://iran-tejarat.com/Ads1813/2650029.html')['is_business_detail'])
        hidden = '<div hidden><span id="FirstNameLabel2">تله مخفی</span></div>'
        self.assertFalse(extract_observation(hidden, 'https://iran-tejarat.com/Ads1813/2650029.html')['is_business_detail'])
