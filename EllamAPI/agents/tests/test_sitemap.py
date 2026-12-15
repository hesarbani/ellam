import gzip
import json
import subprocess
import sys
import unittest
from unittest.mock import patch

from ellam_agents.crawler import PolicyError
from ellam_agents.sitemap import discover_sitemap_urls, fetch_sitemap_batch, MAX_DOCUMENT_BYTES

NS = 'http://www.sitemaps.org/schemas/sitemap/0.9'


def document(root, entries):
    child = 'sitemap' if root == 'sitemapindex' else 'url'
    return (f'<{root} xmlns="{NS}">' + ''.join(f'<{child}><loc>{url}</loc></{child}>' for url in entries) + f'</{root}>').encode()


class SitemapTests(unittest.TestCase):
    def test_namespace_free_sitemap_is_supported_for_discovery_and_batches(self):
        body = b'<urlset><url><loc>https://example.com/a</loc></url><url><loc>https://evil.example/x</loc></url></urlset>'
        with patch('ellam_agents.sitemap._get', return_value=(200, 'application/xml', body)):
            self.assertEqual(discover_sitemap_urls('https://example.com/sitemap.xml', {'example.com'}, True),
                             ['https://example.com/a'])
            batch = fetch_sitemap_batch('https://example.com/sitemap.xml', {'example.com'}, True)
            self.assertEqual(batch['kind'], 'urlset')
            self.assertEqual(batch['urls'], ['https://example.com/a'])

    def test_unknown_sitemap_namespace_is_rejected(self):
        body = b'<urlset xmlns="https://attacker.example/ns"><url><loc>https://example.com/a</loc></url></urlset>'
        with patch('ellam_agents.sitemap._get', return_value=(200, 'application/xml', body)):
            with self.assertRaises(PolicyError):
                discover_sitemap_urls('https://example.com/sitemap.xml', {'example.com'}, True)

    def test_nested_gzip_index_deduplicates_and_filters_external_urls(self):
        responses = {
            '/sitemap.xml': document('sitemapindex', ['https://example.com/nested.xml', 'https://evil.example/x']),
            '/nested.xml': gzip.compress(document('sitemapindex', ['https://example.com/pages.xml', 'https://example.com/sitemap.xml'])),
            '/pages.xml': document('urlset', ['https://example.com/a#x', 'https://example.com/a#y', 'https://example.com/b', 'https://evil.example/c', 'http://example.com/insecure']),
        }
        with patch('ellam_agents.sitemap._get', side_effect=lambda host, path: (200, 'application/xml', responses[path])) as get:
            self.assertEqual(discover_sitemap_urls('https://example.com/sitemap.xml', {'example.com'}, True), ['https://example.com/a', 'https://example.com/b'])
            self.assertEqual(get.call_count, 3)

    def test_no_fetch_without_approval_or_with_wrong_host(self):
        with patch('ellam_agents.sitemap._get') as get:
            for url, approved in [('https://example.com/sitemap.xml', False), ('https://evil.example/sitemap.xml', True)]:
                with self.assertRaises(PolicyError):
                    discover_sitemap_urls(url, {'example.com'}, approved)
            get.assert_not_called()

    def test_rejects_bad_status_entities_and_compression_bomb(self):
        bodies = [(403, b''), (429, b''), (302, b''), (200, b'<!DOCTYPE urlset [<!ENTITY x "test">]><urlset/>'), (200, gzip.compress(b'x' * (MAX_DOCUMENT_BYTES + 1))), (200, b'\x1f\x8binvalid')]
        for status, body in bodies:
            with self.subTest(status=status, body=body[:20]), patch('ellam_agents.sitemap._get', return_value=(status, 'application/xml', body)):
                with self.assertRaises(PolicyError):
                    discover_sitemap_urls('https://example.com/sitemap.xml', {'example.com'}, True)

    def test_rejects_index_depth_limit(self):
        def response(host, path):
            depth = int(path[1:-4])
            return 200, 'application/xml', document('sitemapindex', [f'https://example.com/{depth + 1}.xml'])
        with patch('ellam_agents.sitemap._get', side_effect=response):
            with self.assertRaises(PolicyError):
                discover_sitemap_urls('https://example.com/0.xml', {'example.com'}, True)

    def test_batch_continuation_is_stable_and_filters_invalid_entries(self):
        body = document('urlset', ['https://example.com/a', 'https://evil.example/x', 'https://example.com/b'])
        with patch('ellam_agents.sitemap._get', return_value=(200, 'application/xml', body)):
            first = fetch_sitemap_batch('https://example.com/sitemap.xml', {'example.com'}, True, batch_size=2)
            self.assertEqual(first['urls'], ['https://example.com/a'])
            self.assertEqual(first['next_offset'], 2)
            second = fetch_sitemap_batch('https://example.com/sitemap.xml', {'example.com'}, True,
                                         offset=first['next_offset'], expected_sha256=first['sha256'])
            self.assertEqual(second['urls'], ['https://example.com/b'])
            self.assertIsNone(second['next_offset'])
            with self.assertRaises(PolicyError):
                fetch_sitemap_batch('https://example.com/sitemap.xml', {'example.com'}, True, offset=2)
            with self.assertRaises(PolicyError):
                fetch_sitemap_batch('https://example.com/sitemap.xml', {'example.com'}, True, offset=2, expected_sha256='different')

    def test_batch_gzip_bomb_dtd_status_and_config_validation(self):
        for status, body in [(200, gzip.compress(b'x' * 1025)), (200, b'<!DOCTYPE urlset [<!ENTITY x "x">]><urlset/>'), (403, b''), (429, b'')]:
            with self.subTest(status=status), patch('ellam_agents.sitemap._get', return_value=(status, 'application/xml', body)):
                with self.assertRaises(PolicyError):
                    fetch_sitemap_batch('https://example.com/sitemap.xml', {'example.com'}, True, max_document_bytes=1024)
        with self.assertRaises(PolicyError):
            fetch_sitemap_batch('https://example.com/sitemap.xml', {'example.com'}, True, batch_size=501)

    def test_sitemap_cli_process_contract_and_errors(self):
        code = '''
import sys
from unittest.mock import patch
from ellam_agents.__main__ import main
body = b'<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9"><url><loc>https://example.com/a</loc></url><url><loc>https://example.com/b</loc></url></urlset>'
with patch('ellam_agents.sitemap._get', return_value=(200, 'application/xml', body)):
    sys.exit(main())
'''
        payload = {'mode': 'sitemap_batch', 'source_url': 'https://example.com/sitemap.xml',
                   'allowed_host': 'example.com', 'approved': True, 'batch_size': 1}
        def invoke():
            return subprocess.run([sys.executable, '-c', code], input=json.dumps(payload),
                                  text=True, encoding='utf-8', capture_output=True)
        first = invoke()
        self.assertEqual(first.returncode, 0, first.stderr)
        data = json.loads(first.stdout)
        self.assertEqual(data['urls'], ['https://example.com/a'])
        self.assertEqual(data['kind'], 'urlset')
        self.assertEqual(data['next_offset'], 1)
        payload.update(offset=1, expected_sha256=data['sha256'])
        second = invoke()
        self.assertEqual(second.returncode, 0, second.stderr)
        self.assertEqual(json.loads(second.stdout)['urls'], ['https://example.com/b'])
        payload['approved'] = False
        denied = invoke()
        self.assertNotEqual(denied.returncode, 0)
        self.assertIn('error', json.loads(denied.stderr))
