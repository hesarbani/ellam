import threading
import tempfile
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

from ellam_agents.browser_request_guard import BrowserRequestGuard
from ellam_agents.browser_shared_budget import SharedBrowserBudget
from ellam_agents.browser_session import _request_allowed


class BrowserRequestGuardTests(unittest.TestCase):
    def test_new_observation_preserves_rolling_limit_and_stop(self):
        guard = BrowserRequestGuard(max_requests=1, max_per_minute=2, clock=lambda: 0)
        self.assertTrue(guard.allow_request())
        guard.begin_observation()
        self.assertTrue(guard.allow_request())
        guard.begin_observation()
        self.assertFalse(guard.allow_request())
        self.assertEqual(guard.reason, 'REQUEST_BUDGET_EXHAUSTED')
        guard.begin_observation()
        self.assertFalse(guard.allow_request())

    def test_new_observation_never_clears_challenge(self):
        guard = BrowserRequestGuard()
        guard.observe_challenge()
        guard.begin_observation()
        self.assertEqual(guard.reason, 'ACCESS_CHALLENGE')
        self.assertFalse(guard.allow_request())

    def test_budget_counts_requests_and_fails_closed(self):
        guard = BrowserRequestGuard(max_requests=3, max_per_minute=2, clock=lambda: 0)
        self.assertTrue(guard.allow_request())
        self.assertTrue(guard.allow_request())
        self.assertFalse(guard.allow_request())
        self.assertEqual(guard.reason, 'REQUEST_BUDGET_EXHAUSTED')
        self.assertFalse(guard.allow_request())

    def test_parallel_requests_cannot_exceed_budget(self):
        guard = BrowserRequestGuard(max_requests=20, max_per_minute=20)
        results = []
        threads = [threading.Thread(target=lambda: results.append(guard.allow_request())) for _ in range(50)]
        for thread in threads: thread.start()
        for thread in threads: thread.join()
        self.assertEqual(sum(results), 20)

    def test_foreign_status_does_not_count_and_restriction_stops(self):
        for status, expected in ((401, 'AUTH_REQUIRED'), (403, 'ACCESS_DENIED'), (429, 'RATE_LIMITED')):
            guard = BrowserRequestGuard()
            guard.observe_response('https://unrelated.example/', status)
            self.assertIsNone(guard.reason)
            guard.observe_response('https://api.divar.ir/a', status)
            self.assertEqual(guard.reason, expected)
            self.assertFalse(guard.allow_request())

    def test_challenge_is_sticky(self):
        guard = BrowserRequestGuard()
        guard.observe_challenge()
        guard.observe_response('https://divar.ir/', 429)
        self.assertEqual(guard.reason, 'ACCESS_CHALLENGE')
        self.assertFalse(guard.allow_request())

    def test_routes_share_persistent_budget_and_abort_on_storage_failure(self):
        with tempfile.TemporaryDirectory() as root:
            path = Path(root) / 'budget.sqlite'
            def guard(): return BrowserRequestGuard(shared_budget=SharedBrowserBudget(path, per_minute=1, clock=lambda: 10000))
            first = Mock()
            first.request.url, first.request.resource_type, first.request.method = 'https://divar.ir/a', 'document', 'GET'
            second = Mock()
            second.request.url, second.request.resource_type, second.request.method = 'https://divar.ir/b', 'document', 'GET'
            with patch('ellam_agents.browser_session._public_addresses', return_value=['1.1.1.1']):
                _request_allowed(first, guard())
                second_guard = guard()
                _request_allowed(second, second_guard)
            first.continue_.assert_called_once()
            second.abort.assert_called_once()
            self.assertEqual(second_guard.reason, 'SHARED_BUDGET_EXHAUSTED')
            failing = BrowserRequestGuard(shared_budget=SharedBrowserBudget(Path(root) / 'missing' / 'db'))
            _request_allowed(second, failing)
            self.assertEqual(failing.reason, 'BUDGET_STORAGE_FAILED')


if __name__ == '__main__':
    unittest.main()
