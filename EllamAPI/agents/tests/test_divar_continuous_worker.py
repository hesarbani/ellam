import json
import unittest
from unittest.mock import MagicMock

from ellam_agents.divar_continuous_worker import execute


class WorkerProtocolTests(unittest.TestCase):
    def test_listing_result_and_close(self):
        nav = MagicMock()
        nav.guard.reason = None
        nav.open_listing.return_value = {'status': 'completed', 'links': {'advertisements': []}}
        result, stop = execute(nav, {'op': 'listing', 'url': 'https://divar.ir/s/tehran'})
        self.assertEqual(result['status'], 'completed')
        self.assertFalse(stop)
        self.assertEqual(execute(nav, {'op': 'close'}), ({'status': 'closed'}, True))

    def test_invalid_input_never_reaches_browser(self):
        nav = MagicMock()
        for value in (None, {}, {'op': 'ad', 'url': 'x', 'extra': 1}, {'op': 'ad', 'url': 'x', 'reveal_contact': 'true'}):
            self.assertEqual(execute(nav, value)[0]['status'], 'failed')
        nav.open_ad.assert_not_called()
        nav.open_listing.assert_not_called()

    def test_guard_challenge_stops_worker(self):
        nav = MagicMock()
        nav.guard.reason = 'ACCESS_CHALLENGE'
        nav.open_listing.return_value = {'status': 'failed', 'error_code': 'BROWSER_ACCESS_CHALLENGE'}
        result, stop = execute(nav, {'op': 'listing', 'url': 'https://divar.ir/s/tehran'})
        self.assertTrue(stop)
        self.assertEqual(result['error_code'], 'BROWSER_ACCESS_CHALLENGE')

    def test_guard_challenge_overrides_completed_or_invalid_result(self):
        nav = MagicMock()
        nav.guard.reason = None
        def late_challenge(_):
            nav.guard.reason = 'ACCESS_CHALLENGE'
            return {'status': 'completed', 'links': {'advertisements': []}}
        nav.open_listing.side_effect = late_challenge
        result, stop = execute(nav, {'op': 'listing', 'url': 'https://divar.ir/s/tehran'})
        self.assertEqual(result, {'status': 'failed', 'error_code': 'BROWSER_ACCESS_CHALLENGE'})
        self.assertTrue(stop)
        nav.open_listing.side_effect = ValueError('invalid result')
        result, stop = execute(nav, {'op': 'listing', 'url': 'https://divar.ir/s/tehran'})
        self.assertEqual(result, {'status': 'failed', 'error_code': 'BROWSER_ACCESS_CHALLENGE'})
        self.assertTrue(stop)

    def test_ad_result_is_returned_without_logging(self):
        nav = MagicMock()
        nav.guard.reason = None
        nav.open_ad.side_effect = lambda *args: print(json.dumps({'status': 'completed', 'observation': {}}))
        result, stop = execute(nav, {'op': 'ad', 'url': 'https://divar.ir/v/a/id'})
        self.assertEqual(result['status'], 'completed')
        self.assertFalse(stop)

    def test_preflight_returns_observation_and_never_opens_ad(self):
        nav = MagicMock()
        nav.guard.reason = None
        nav.preflight_ad.return_value = {'status': 'completed', 'visible': True}
        command = {'op': 'preflight', 'url': 'https://divar.ir/v/a/id'}
        self.assertEqual(execute(nav, command), ({'status': 'completed', 'visible': True}, False))
        self.assertEqual(execute(nav, {**command, 'reveal_contact': True})[0]['status'], 'failed')
        nav.open_ad.assert_not_called()
        nav.open_listing.assert_not_called()

    def test_preflight_challenge_stops_worker(self):
        nav = MagicMock()
        nav.guard.reason = 'ACCESS_CHALLENGE'
        nav.preflight_ad.return_value = {'status': 'failed', 'error_code': 'BROWSER_ACCESS_CHALLENGE'}
        self.assertEqual(execute(nav, {'op': 'preflight', 'url': 'https://divar.ir/v/a/id'}),
                         ({'status': 'failed', 'error_code': 'BROWSER_ACCESS_CHALLENGE'}, True))


if __name__ == '__main__':
    unittest.main()
