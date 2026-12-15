import unittest

from ellam_agents.divar_listing import discover_visible_links


class DivarListingTests(unittest.TestCase):
    def test_extracts_unique_in_scope_links(self):
        result = discover_visible_links([
            '/v/example/abc123', 'https://divar.ir/v/example/abc123/', '/v/other-slug/abc123',
            '/s/tehran/real-estate', '/s/tehran/real-estate/',
            'https://divar.ir/help', 'https://evil.example/v/example/abc123',
        ])
        self.assertEqual(result['advertisements'], ['https://divar.ir/v/example/abc123'])
        self.assertEqual(result['listings'], ['https://divar.ir/s/tehran/real-estate'])

    def test_rejects_credentials_queries_fragments_and_cross_origin(self):
        links = ['//divar.ir/v/a/id', 'https://divar.ir@evil.test/v/a/id',
                 'https://evil.test@divar.ir/v/a/id', 'http://divar.ir/v/a/id',
                 '/v/a/id?token=secret', '/v/a/id#fragment', '/v/a/id/extra',
                 'https://divar.ir:444/v/a/id']
        self.assertEqual(discover_visible_links(links), {'advertisements': [], 'listings': []})

    def test_limits_unique_links_and_rejects_invalid_limit(self):
        self.assertEqual(len(discover_visible_links(['/v/a/1', '/v/a/1', '/v/b/2'], 1)['advertisements']), 1)
        for limit in (0, 1001):
            with self.assertRaises(ValueError):
                discover_visible_links([], limit)


if __name__ == '__main__':
    unittest.main()
