import json
import unittest
from ellam_agents.extraction import extract_observation


def document(node):
    return '<script type="application/ld+json">' + json.dumps(node) + '</script>'


class IdentifiedBusinessTests(unittest.TestCase):
    def setUp(self):
        self.url = 'https://directory.example/profile/123/name'
        self.node = {'@type': 'LocalBusiness', '@id': self.url + '#Restaurant', 'name': 'Shop',
                     'telephone': ['02112345678', '02112345679'],
                     'address': {'streetAddress': 'Example street', 'addressRegion': 'Tehran province', 'addressLocality': 'Tehran'}, 'url': self.url}

    def test_ordered_images_are_valid_distinct_and_bounded(self):
        items = ['https://u@a.example/a', 'javascript:1', 'https://x.example:90000/', 'https://a.example/ bad',
                 'https://i.example/first', {'@type': 'ImageObject', 'url': 'https://i.example/first'},
                 {'@type': 'ImageObject', 'contentUrl': 'https://i.example/second'},
                 {'@type': 'Thing', 'url': 'https://i.example/unbound'}]
        self.node['image'] = items + ['https://i.example/' + str(i) for i in range(20)]
        result = extract_observation(document(self.node), self.url)
        self.assertEqual(result['image_url'], 'https://i.example/first')
        self.assertEqual(result['image_urls'], ['https://i.example/first', 'https://i.example/second']
                         + ['https://i.example/' + str(i) for i in range(10)])

    def test_unrelated_directory_data_does_not_fill_listing(self):
        site = {'@type': 'Organization', 'name': 'Directory', 'telephone': '02100000000',
                'category': 'Directory', 'image': 'https://i.example/logo', 'address': 'Site office'}
        ad = '<span id="FirstNameLabel2">Seller</span><span id="PhoneLabel">02112345678</span>'
        result = extract_observation(document(site) + ad, 'https://iran-tejarat.com/Ads1813/123.html')
        self.assertEqual(result['phones'], ['02112345678'])
        self.assertEqual(result['phone_evidence'], [{'phone': '02112345678', 'kind': 'detail'}])
        self.assertFalse(result.get('image_url'))
        self.assertFalse(result.get('address'))
        self.assertFalse(result.get('category'))
        listing = '<h1><a href="/66538077">Shop</a></h1>'
        result = extract_observation(document(site) + listing, 'https://asnafyab.ir/66538077')
        self.assertEqual(result['phone_evidence'], [{'phone': '66538077', 'kind': 'source_path'}])

    def test_evidence_from_selected_entity_only(self):
        self.node['category'] = 'Bakery'
        result = extract_observation(document(self.node) + '<a href="tel:09999999999">Other</a>', self.url)
        self.assertEqual(result['category_evidence'], [{'name': 'Bakery', 'kind': 'structured'}])
        self.assertEqual(result['phone_evidence'],
                         [{'phone': phone, 'kind': 'structured'} for phone in self.node['telephone']])
        self.node['serviceType'] = 'Cafe'
        result = extract_observation(document(self.node), self.url)
        self.assertFalse(result['category_evidence'])
        self.assertIsNone(result['category'])

    def test_extracts_only_identified_business_contacts(self):
        html = document(self.node) + '<a href="tel:09999999999">other</a>'
        result = extract_observation(html, self.url)
        self.assertTrue(result['is_business_detail'])
        self.assertEqual(result['business_name'], 'Shop')
        self.assertEqual(result['phones'], ['02112345678', '02112345679'])
        self.assertIn('Example street', result['address'])
        self.assertEqual(result['province'], 'Tehran province')
        self.assertEqual(result['city'], 'Tehran')
        self.assertEqual(result['website'], '')

    def test_explicit_category_is_importable_and_ambiguous_values_are_not_guessed(self):
        node = dict(self.node, serviceType=['Bakery'])
        result = extract_observation(document(node), self.url)
        self.assertEqual(result['category'], 'Bakery')
        self.assertEqual(result['category_paths'], [[{'name': 'Bakery', 'url': None}]])
        for value in (['Bakery', 'Cafe'], ['Bakery', {'name': 'Other'}], ['https://example.com/category']):
            result = extract_observation(document(dict(self.node, serviceType=value)), self.url)
            self.assertNotIn('category_paths', result)

    def test_does_not_infer_listing_or_ambiguous_identity(self):
        self.assertFalse(extract_observation(document(self.node), 'https://directory.example/list')['is_business_detail'])
        self.assertFalse(extract_observation(document(self.node) * 2, self.url)['is_business_detail'])
        other = dict(self.node, **{'@id': 'https://other.example/profile/123/name'})
        self.assertFalse(extract_observation(document(other), self.url)['is_business_detail'])

    def test_physician_url_identity_without_id_and_conflicts(self):
        node = {'@type': 'Physician', 'url': self.url, 'name': 'Doctor', 'medicalSpecialty': 'ENT'}
        result = extract_observation(document(node), self.url)
        self.assertTrue(result['is_business_detail'])
        self.assertEqual(result['business_name'], 'Doctor')
        self.assertEqual(result['category'], 'ENT')
        self.assertTrue(extract_observation(document(dict(node, url='/profile/123/name')), self.url)['is_business_detail'])
        for bad in (dict(node, url='https://other.example/profile/123/name'),
                    dict(node, url='//other.example/profile/123/name'),
                    dict(node, url='\n/profile/123/name'),
                    dict(node, url='https://directory.example/other'),
                    dict(node, **{'@id': 'https://other.example/profile/123/name'}),
                    dict(node, **{'@id': None})):
            self.assertFalse(extract_observation(document(bad), self.url)['is_business_detail'])
        self.assertFalse(extract_observation(document(node) * 2, self.url)['is_business_detail'])
        homepage = dict(node, url='https://directory.example/')
        self.assertFalse(extract_observation(document(homepage), homepage['url'])['is_business_detail'])

    def test_physician_variant_uses_same_origin_canonical_identity(self):
        canonical = 'https://directory.example/doctor/123/'
        variant = canonical + 'visit-1'
        node = {'@type': 'Physician', '@id': canonical, 'url': canonical, 'name': 'Doctor',
                'medicalSpecialty': 'ENT', 'telephone': ['02112345678', '02112345679'],
                'address': {'addressLocality': 'Tehran', 'streetAddress': 'Office'},
                'geo': {'latitude': '35.7', 'longitude': '51.4'}}
        html = '<link rel="canonical" href="' + canonical + '">' + document(node)
        result = extract_observation(html, variant)
        self.assertTrue(result['is_business_detail'])
        self.assertEqual(result['business_identity_url'], canonical)
        self.assertEqual(result['category'], 'ENT')
        self.assertEqual(result['phones'], ['02112345678', '02112345679'])
        self.assertEqual(result['city'], 'Tehran')
        self.assertEqual(result['website'], '')
        self.assertEqual(result['latitude'], 35.7)
        self.assertFalse(extract_observation(document(node), variant)['is_business_detail'])
        self.assertFalse(extract_observation('<link rel="canonical" href="https://other.example/doctor/123/">' + document(node), variant)['is_business_detail'])
        self.assertFalse(extract_observation(html + '<link rel="canonical" href="' + canonical + '">', variant)['is_business_detail'])

    def test_graph_physician_with_multiple_types_and_image_object(self):
        node = {'@type': ['Physician', 'MedicalBusiness'], '@id': self.url,
                'url': self.url, 'name': 'Doctor', 'medicalSpecialty': 'Cardiology',
                'address': {'addressLocality': 'City', 'streetAddress': 'Office'},
                'telephone': '02112345678',
                'image': {'@type': 'ImageObject', 'url': 'https://images.example/doctor.jpg'}}
        html = document([{'@type': 'BreadcrumbList'}, {'@graph': [node]}])
        result = extract_observation(html, self.url)
        self.assertTrue(result['is_business_detail'])
        self.assertEqual(result['business_name'], 'Doctor')
        self.assertEqual(result['category'], 'Cardiology')
        self.assertEqual(result['address'], 'City، Office')
        self.assertEqual(result['phones'], ['02112345678'])
        self.assertEqual(result['image_url'], 'https://images.example/doctor.jpg')
        self.assertFalse(extract_observation(html, 'https://directory.example/other')['is_business_detail'])
        node['image']['contentUrl'] = 'https://images.example/other.jpg'
        self.assertEqual(extract_observation(document(node), self.url)['image_url'], '')
        node['image'] = {'@type': 'ImageObject', 'url': 'javascript:alert(1)'}
        self.assertEqual(extract_observation(document(node), self.url)['image_url'], '')
        node['medicalSpecialty'] = ['Cardiology', 'Surgery']
        self.assertNotIn('category_paths', extract_observation(document(node), self.url))


if __name__ == '__main__':
    unittest.main()
