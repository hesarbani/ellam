import unittest
from unittest.mock import patch
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from ellam_agents.browser_request_guard import BrowserRequestGuard
from ellam_agents.browser_shared_budget import SharedBrowserBudget
from ellam_agents.retry_after import retry_seconds
from ellam_agents.crawler import PolicyError, _get


class RetryAfterTests(unittest.TestCase):
    def test_seconds_and_http_date(self):
        self.assertEqual(retry_seconds(' 123 '), 123)
        self.assertEqual(retry_seconds('Thu, 01 Jan 1970 00:01:00 GMT', 10.1), 50)
        for malformed in (None, '', '-4', 'garbage', '1.2', '0', '٣', '9' * 1000):
            self.assertIsNone(retry_seconds(malformed))

    @patch('ellam_agents.crawler._public_addresses', return_value=['192.0.2.1'])
    @patch('ellam_agents.crawler._PinnedHTTPSConnection')
    def test_http_failure_does_not_read_body(self, connection, addresses):
        response = connection.return_value.getresponse.return_value
        for status in (429, 503):
            response.status = status
            response.getheader.return_value = '120'
            with self.assertRaises(PolicyError) as error:
                _get('example.org', '/')
            self.assertEqual(error.exception.retry_seconds, 120)
            response.read.assert_not_called()

    def test_restart_expiry_and_concurrent_shorter_hold(self):
        with TemporaryDirectory() as directory:
            path = Path(directory) / 'budget.sqlite3'
            now = 100
            budget = SharedBrowserBudget(path, clock=lambda: now)
            guard = BrowserRequestGuard(shared_budget=budget)
            guard.observe_browser_response(SimpleNamespace(url='https://api.divar.ir/', status=429, headers={'retry-after': '120'}))
            self.assertEqual(guard.reason, 'RATE_LIMITED')
            self.assertFalse(guard.allow_request())
            other = SharedBrowserBudget(path, clock=lambda: now)
            self.assertTrue(other.defer(10))
            now = 219
            self.assertEqual(other.reserve(), (False, 'RATE_LIMITED'))
            now = 220
            self.assertTrue(other.reserve()[0])

    def test_external_response_is_ignored(self):
        guard = BrowserRequestGuard()
        guard.observe_response('https://divar.ir.example.org/', 503, '300')
        self.assertTrue(guard.allow_request())
        guard.observe_response('https://divar.ir/', 503, '300')
        self.assertFalse(guard.allow_request())
