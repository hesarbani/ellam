import unittest
from ellam_agents.structure_sample import MAX_SAMPLE_BYTES, MAX_NODES, prepare_structure_sample, prepare_jsonld_structure_sample
import json


class StructureSampleTests(unittest.TestCase):
    def test_only_safe_structure_and_no_sensitive_data(self):
        html = ('<html><body><main id="content" class="listing secret-abc"><article class="card">'
                '<a href="https://example.com/?token=abc">Private business</a>'
                '<form><div class="inside">password</div><input value="secret"></form>'
                '<script><div class="injected"></div></script>'
                '<p id="customer123456">Text and 09123456789</p></article></main></body></html>')
        sample = prepare_structure_sample(html)
        self.assertIn('<main id="content" class="listing">', sample)
        self.assertIn('<article class="card">', sample)
        for value in ('Private business', 'href=', 'token', 'secret', 'inside', 'injected', '09123456789', 'customer123456'):
            self.assertNotIn(value, sample)

    def test_limits_nodes_and_bytes(self):
        sample = prepare_structure_sample('<main>' + '<div class="card"></div>' * (MAX_NODES + 20) + '</main>')
        self.assertLessEqual(len(sample.splitlines()), MAX_NODES)
        self.assertLessEqual(len(sample.encode('utf-8')), MAX_SAMPLE_BYTES)

    def test_excessive_depth_is_rejected(self):
        with self.assertRaises(ValueError):
            prepare_structure_sample('<div>' * 65)

    def test_jsonld_retains_keys_but_removes_all_values_and_secrets(self):
        html = '<script type="application/ld+json">{"@type":"LocalBusiness","name":"Private","telephone":"09123456789","access_token":"secret","address":{"streetAddress":"A street"}}</script>'
        text = prepare_jsonld_structure_sample(html)
        result = json.loads(text)
        self.assertEqual(result['@type'], 'LocalBusiness')
        self.assertEqual(result['telephone'], '[redacted]')
        self.assertEqual(result['address']['streetAddress'], '[redacted]')
        self.assertNotIn('access_token', result)
        for secret in ('Private', '09123456789', 'A street', 'secret'):
            self.assertNotIn(secret, text)

    def test_duplicate_json_keys_are_rejected(self):
        self.assertEqual(prepare_jsonld_structure_sample('<script type="application/ld+json">{"name":"a","name":"b"}</script>'), '')

    def test_prefers_business_over_breadcrumb_and_redacts_values(self):
        html = ('<script type="application/ld+json">{"@type":"BreadcrumbList","name":"navigation"}</script>'
                '<script type="application/ld+json">{"@type":"LocalBusiness","name":"private","telephone":"12345678"}</script>')
        result = prepare_jsonld_structure_sample(html)
        self.assertEqual(json.loads(result)['@type'], 'LocalBusiness')
        self.assertNotIn('private', result)
        self.assertNotIn('12345678', result)

    def test_prefers_restaurant_subtype_and_rejects_unknown_type_values(self):
        html = ('<script type="application/ld+json">{"@type":"BreadcrumbList"}</script>'
                '<script type="application/ld+json">{"@type":"MiddleEasternRestaurant","name":"private","telephone":"12345678"}</script>')
        result = prepare_jsonld_structure_sample(html)
        self.assertEqual(json.loads(result)['@type'], 'MiddleEasternRestaurant')
        self.assertNotIn('private', result)
        unknown = prepare_jsonld_structure_sample('<script type="application/ld+json">{"@type":"SecretCustomerRestaurant"}</script>')
        self.assertEqual(json.loads(unknown)['@type'], '[redacted]')

    def test_prefers_standard_physician_structure_without_private_values(self):
        html = ('<script type="application/ld+json">{"@type":"WebPage","name":"navigation"}</script>'
                '<script type="application/ld+json">{"@type":"Physician","name":"private","telephone":"12345678"}</script>')
        sample = prepare_jsonld_structure_sample(html)
        self.assertEqual(json.loads(sample)['@type'], 'Physician')
        self.assertNotIn('private', sample)
        self.assertNotIn('12345678', sample)
