import json
import re
import subprocess
import sys
import unittest
from ellam_agents.structured_entities import extract_structured_entities


def script(value):
    return '<script type="application/ld+json">' + json.dumps(value, ensure_ascii=False) + '</script>'


class StructuredEntityTests(unittest.TestCase):
    def test_explicit_entity_with_verbatim_evidence(self):
        node = {'@type': 'LocalBusiness', '@id': '#shop', 'name': 'فروشگاه نمونه', 'category': ['خوراک', 'کالا'], 'telephone': '02112345678', 'email': 'personal@example.com'}
        found = extract_structured_entities(script(node), 'https://example.com/place/1')
        self.assertEqual(len(found), 1)
        self.assertEqual(found[0]['source_entity_key'], 'https://example.com/place/1#shop')
        self.assertEqual(found[0]['entity_type'], 'organization')
        self.assertEqual([x['name'] for x in found[0]['fields']], ['name', 'category', 'category', 'telephone', 'email'])
        for field in found[0]['fields']:
            self.assertEqual(field['raw_value'], field['evidence'])
            self.assertIn(field['evidence'], script(node))

    def test_non_person_and_unambiguous_page_association(self):
        page = 'https://example.com/place/1'
        for node in [
            {'@type': 'Person', '@id': '#p', 'name': 'Person'},
            {'@type': ['Person', 'Organization'], '@id': '#p', 'name': 'Person'},
            {'@type': 'Organization', 'name': 'No stable id'},
            {'@type': 'Organization', '@id': 'https://other.example/place/1', 'name': 'Other'},
            {'@type': 'Organization', '@id': 'https://example.com/place/2', 'name': 'Other'},
            {'@type': 'Organization', '@id': '#a', 'url': 'https://example.com/place/2', 'name': 'Ambiguous'},
            {'@type': 'Organization', '@id': '#a', 'name': 'secret: abcdefgh'},
        ]:
            self.assertEqual(extract_structured_entities(script(node), page), [])
        self.assertEqual(extract_structured_entities(script({'@type':'Organization','@id':'#org','name':'Example'}), 'https://example.com/'), [])

    def test_only_direct_valid_contacts_and_postal_components(self):
        node = {'@type': 'LocalBusiness', '@id': '#shop', 'name': 'Shop',
                'telephone': ['۰۲۱۱۲۳۴۵۶۷۸', '+98 21 1234 5678', 'secret: 1234567'],
                'email': ['info@example.com', 'invalid', 'token: abc@example.com'],
                'address': {'@type': 'PostalAddress', 'streetAddress': 'Main Street',
                            'addressLocality': 'Tehran', 'postalCode': '1234567890'},
                'contactPoint': {'telephone': '02199999999'},
                'review': {'author': {'telephone': '02188888888'}}}
        fields = extract_structured_entities(script(node), 'https://example.com/shop')[0]['fields']
        values = [(f['name'], f['raw_value']) for f in fields]
        self.assertIn(('telephone', '۰۲۱۱۲۳۴۵۶۷۸'), values)
        self.assertIn(('email', 'info@example.com'), values)
        self.assertIn(('postal_code', '1234567890'), values)
        self.assertIn(('street_address', 'Main Street'), values)
        self.assertIn(('address_locality', 'Tehran'), values)
        self.assertTrue(all(re.fullmatch(r'[a-z_]+', name) for name, _ in values))
        self.assertNotIn(('telephone', '02199999999'), values)
        self.assertNotIn(('telephone', '02188888888'), values)
        self.assertFalse(any('secret' in v or 'token:' in v for _, v in values))

    def test_unrelated_address_object_is_ignored(self):
        node = {'@type': 'Organization', '@id': '#org', 'name': 'Example',
                'address': {'@type': 'Person', 'streetAddress': 'Some street'}}
        fields = extract_structured_entities(script(node), 'https://example.com/org')[0]['fields']
        self.assertEqual([f['name'] for f in fields], ['name'])

    def test_json_duplicate_keys_and_encoded_evidence_rejected(self):
        page = 'https://example.com/item'
        self.assertEqual(extract_structured_entities('<script type="application/ld+json">{"@type":"Person","@type":"Organization","@id":"#a","name":"Name"}</script>', page), [])
        encoded = '<script type="application/ld+json">{"@type":"Product","@id":"#a","name":"\\u0633"}</script>'
        self.assertEqual(extract_structured_entities(encoded, page), [])

    def test_graph_duplicates_and_output_limits(self):
        nodes = [{'@type': 'Product', '@id': f'#product-{i}', 'name': f'Product {i}'} for i in range(25)]
        found = extract_structured_entities(script({'@graph': nodes + [nodes[0]]}), 'https://example.com/item')
        self.assertLessEqual(len(found), 8)
        self.assertEqual(len({x['source_entity_key'] for x in found}), len(found))

    def test_cli_returns_proposals_without_fetch(self):
        payload = {'mode':'extract', 'source_url':'https://example.com/item', 'html':script({'@type':'Service','@id':'#service','name':'Consulting'})}
        result = subprocess.run([sys.executable, '-m', 'ellam_agents'], input=json.dumps(payload, ensure_ascii=False).encode(), capture_output=True, timeout=15, check=True)
        self.assertEqual(json.loads(result.stdout)['structured_entities'][0]['entity_type'], 'service')


if __name__ == '__main__':
    unittest.main()
