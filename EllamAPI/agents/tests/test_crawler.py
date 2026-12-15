import unittest
import gzip
import io
import json
from unittest.mock import patch
from ellam_agents.crawler import PolicyError, fetch_authorized_html, fetch_authorized_html_response, validate_target, _public_addresses, _get, MAX_HTML_BYTES


class CrawlerPolicyTests(unittest.TestCase):
    def test_requires_approval_and_exact_host(self):
        with self.assertRaises(PolicyError):
            validate_target('https://example.com/a', {'example.com'}, False)
        with self.assertRaises(PolicyError):
            validate_target('https://sub.example.com/a', {'example.com'}, True)

    def test_rejects_url_credentials_and_other_ports(self):
        for url in ('http://example.com/', 'https://user:pass@example.com/', 'https://@example.com/',
                    'https://:pass@example.com/', 'https://example.com:8443/'):
            with self.subTest(url=url), self.assertRaises(PolicyError):
                validate_target(url, {'example.com'}, True)

    def test_unicode_request_target_is_encoded_without_double_escaping(self):
        host, path = validate_target('https://example.com/آگهی/%20?شهر=تهران&x=1', {'example.com'}, True)
        self.assertEqual(host, 'example.com')
        self.assertEqual(path, '/%D8%A2%DA%AF%D9%87%DB%8C/%20?%D8%B4%D9%87%D8%B1=%D8%AA%D9%87%D8%B1%D8%A7%D9%86&x=1')

    def test_control_characters_and_invalid_percent_escapes_are_rejected(self):
        for url in ('https://example.com/a\nb', 'https://example.com/a\tb',
                    'https://example.com/a\x00b', 'https://example.com/a\x7fb',
                    'https://example.com/%', 'https://example.com/%zz'):
            with self.subTest(url=url), self.assertRaises(PolicyError):
                validate_target(url, {'example.com'}, True)

    def test_ambiguous_path_normalization_is_rejected_before_network(self):
        paths = ('/public/../private', '/public/./page', '/public/%2e%2e/private',
                 '/public/%2Fprivate', '/public/%5cprivate', '/public\\private',
                 '/public/%252e%252e/private', '/public/%3fprivate', '/public/%23private')
        with patch('ellam_agents.crawler._get') as get:
            for path in paths:
                with self.subTest(path=path), self.assertRaises(PolicyError):
                    fetch_authorized_html('https://example.com' + path, {'example.com'}, True)
            get.assert_not_called()
        self.assertEqual(validate_target('https://example.com/report.pdf?q=%2F', {'example.com'}, True)[1],
                         '/report.pdf?q=%2F')

    def test_percent_encoded_path_controls_are_rejected_before_network(self):
        with patch('ellam_agents.crawler._get') as get:
            for value in list(range(32)) + [127]:
                for encoded in (f'%{value:02x}', f'%{value:02X}'):
                    with self.subTest(encoded=encoded), self.assertRaises(PolicyError):
                        fetch_authorized_html('https://example.com/public' + encoded + '/private',
                                              {'example.com'}, True)
            get.assert_not_called()


    @patch('ellam_agents.crawler.socket.getaddrinfo')
    def test_private_address_is_rejected(self, resolve):
        resolve.return_value = [(2, 1, 6, '', ('127.0.0.1', 443))]
        with self.assertRaises(PolicyError):
            _public_addresses('example.com')

    @patch('ellam_agents.crawler.socket.getaddrinfo')
    def test_dns_failure_is_controlled_and_does_not_disclose_details(self, resolve):
        resolve.side_effect = OSError('sensitive resolver detail')
        with self.assertRaises(PolicyError) as error:
            _public_addresses('example.com')
        self.assertEqual(str(error.exception), 'Source DNS lookup failed')

    @patch('ellam_agents.crawler._PinnedHTTPSConnection')
    @patch('ellam_agents.crawler._public_addresses', return_value=['8.8.8.8'])
    def test_network_failure_is_controlled_and_connection_is_closed(self, resolve, connection):
        connection.return_value.request.side_effect = OSError('sensitive socket detail')
        with self.assertRaises(PolicyError) as error:
            _get('example.com', '/')
        self.assertEqual(str(error.exception), 'Secure source request failed')
        connection.return_value.close.assert_called_once()

    @patch('ellam_agents.crawler.socket.getaddrinfo')
    def test_multicast_and_mixed_dns_answers_are_rejected(self, resolve):
        for address in ('224.0.0.1', '239.255.255.250', 'ff02::1'):
            with self.subTest(address=address):
                resolve.return_value = [(2, 1, 6, '', ('8.8.8.8', 443)),
                                        (2, 1, 6, '', (address, 443))]
                with self.assertRaises(PolicyError):
                    _public_addresses('example.com')

        resolve.return_value = [(2, 1, 6, '', ('8.8.8.8', 443))]
        self.assertEqual(_public_addresses('example.com'), ['8.8.8.8'])

    @patch('ellam_agents.crawler.socket.getaddrinfo')
    def test_reserved_nat64_addresses_and_mapped_private_addresses_are_rejected(self, resolve):
        for address in ('64:ff9b::7f00:1', '64:ff9b::a00:1', '64:ff9b::808:808',
                        '::ffff:127.0.0.1', '::ffff:10.0.0.1'):
            with self.subTest(address=address):
                resolve.return_value = [(10, 1, 6, '', (address, 443, 0, 0))]
                with self.assertRaises(PolicyError):
                    _public_addresses('example.com')
        resolve.return_value = [(10, 1, 6, '', ('2001:4860:4860::8888', 443, 0, 0))]
        self.assertEqual(_public_addresses('example.com'), ['2001:4860:4860::8888'])













    @patch('ellam_agents.crawler._get')
    def test_fetches_target_directly_without_robots_request(self, get):
        get.return_value = (200, 'text/html; charset=utf-8', b'<html>ok</html>')
        self.assertEqual(fetch_authorized_html('https://example.com/a', {'example.com'}, True), '<html>ok</html>')
        get.assert_called_once_with('example.com', '/a', max_bytes=MAX_HTML_BYTES)

    @patch('ellam_agents.crawler._get')
    def test_redirect_is_not_followed(self, get):
        get.return_value = (302, 'text/html', b'')
        with self.assertRaises(PolicyError):
            fetch_authorized_html('https://example.com/a', {'example.com'}, True)
        get.assert_called_once()

    @patch('ellam_agents.crawler._get')
    def test_bearer_only_reaches_exact_approved_host_and_not_redirect(self, get):
        get.return_value = (302, 'text/html', b'')
        with self.assertRaises(PolicyError) as error:
            fetch_authorized_html_response('https://example.com/a', {'example.com'}, True, bearer_token='secret-token-123456')
        self.assertNotIn('secret-token-123456', str(error.exception))
        get.assert_called_once_with('example.com', '/a', max_bytes=MAX_HTML_BYTES, bearer_token='secret-token-123456')
        get.reset_mock()
        for url, hosts, approved in [('https://other.example.com/', {'example.com'}, True),
                                     ('https://example.com/', {'example.com', 'other.example.com'}, True),
                                     ('https://example.com/', {'example.com'}, False)]:
            with self.subTest(url=url, hosts=hosts), self.assertRaises(PolicyError):
                fetch_authorized_html_response(url, hosts, approved, bearer_token='secret-token-123456')
        get.assert_not_called()

    @patch('ellam_agents.crawler._get')
    def test_invalid_bearer_is_rejected_without_exposing_it(self, get):
        for token in ('', 'bad\r\nAuthorization: stolen', 'has space', 'unicode-توکن', 'x' * 4097, 42):
            with self.subTest(token_type=type(token)), self.assertRaises(PolicyError) as error:
                fetch_authorized_html_response('https://example.com/', {'example.com'}, True, bearer_token=token)
            self.assertEqual(str(error.exception), 'Invalid bearer credential')
        get.assert_not_called()

    @patch('ellam_agents.crawler._PinnedHTTPSConnection')
    @patch('ellam_agents.crawler._public_addresses', return_value=['8.8.8.8'])
    def test_bearer_header_and_sanitized_network_error(self, resolve, connection):
        response = connection.return_value.getresponse.return_value
        response.status = 200
        response.getheader.return_value = 'text/html'
        response.read.return_value = b'ok'
        _get('example.com', '/a', bearer_token='test.token-123456')
        connection.return_value.request.assert_called_once()
        self.assertEqual(connection.return_value.request.call_args.kwargs['headers']['Authorization'], 'Bearer test.token-123456')
        connection.return_value.request.side_effect = OSError('secret in transport error')
        with self.assertRaises(PolicyError) as error:
            _get('example.com', '/a', bearer_token='test.token-123456')
        self.assertEqual(str(error.exception), 'Secure source request failed')

    def test_reflected_credential_is_never_returned(self):
        from ellam_agents.__main__ import main
        token = 'secret-token-123456'
        payload = {'mode': 'fetch', 'source_url': 'https://example.com/', 'allowed_host': 'example.com',
                   'approved': True, 'bearer_token': token}
        stdin = io.TextIOWrapper(io.BytesIO(json.dumps(payload).encode('utf-8')), encoding='utf-8')
        stdout, stderr = io.StringIO(), io.StringIO()
        with patch('sys.stdin', stdin), patch('sys.stdout', stdout), patch('sys.stderr', stderr), \
             patch('ellam_agents.__main__.fetch_authorized_html_response', return_value=(f'<title>{token}</title>', 200, 'text/html')):
            self.assertEqual(main(), 1)
        self.assertNotIn(token, stdout.getvalue())
        self.assertNotIn(token, stderr.getvalue())
        self.assertIn('credential material', stderr.getvalue())

    @patch('ellam_agents.crawler._get')
    def test_response_metadata_is_taken_from_successful_fetch(self, get):
        get.return_value = (200, 'text/html; charset=utf-8', b'<html>ok</html>')
        self.assertEqual(fetch_authorized_html_response('https://example.com/a', {'example.com'}, True), ('<html>ok</html>', 200, 'text/html'))

    @patch('ellam_agents.crawler._get')
    def test_media_type_and_encoding_validation(self, get):
        get.return_value = (200, 'text/html; charset=windows-1256', '<title>فروشگاه</title>'.encode('cp1256'))
        self.assertEqual(fetch_authorized_html('https://example.com/a', {'example.com'}, True), '<title>فروشگاه</title>')
        for content_type, body in [('text/html-malicious', b'html'), ('text/html; charset=unknown', b'html'), ('text/html; charset=utf-8', b'\xff')]:
            with self.subTest(content_type=content_type):
                get.return_value = (200, content_type, body)
                with self.assertRaises(PolicyError):
                    fetch_authorized_html('https://example.com/a', {'example.com'}, True)

    @patch('ellam_agents.crawler._get')
    def test_compressed_html_is_bounded_and_invalid_gzip_rejected(self, get):
        page = '<html>نمونه</html>'.encode('utf-8')
        get.return_value = (200, 'text/html; charset=utf-8', gzip.compress(page))
        self.assertEqual(fetch_authorized_html('https://example.com/a', {'example.com'}, True), page.decode('utf-8'))
        for body in (gzip.compress(b'x' * (MAX_HTML_BYTES + 1)), b'\x1f\x8binvalid'):
            get.return_value = (200, 'text/html; charset=utf-8', body)
            with self.assertRaises(PolicyError):
                fetch_authorized_html('https://example.com/a', {'example.com'}, True)


if __name__ == '__main__':
    unittest.main()
