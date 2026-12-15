import concurrent.futures
import tempfile
import unittest
import os
import sqlite3
from contextlib import closing
from pathlib import Path
from unittest.mock import patch

from ellam_agents.browser_shared_budget import SharedBrowserBudget


def _process_reservation(path):
    return SharedBrowserBudget(Path(path), per_minute=5, per_day=10, clock=lambda: 10000).reserve()[0]


class SharedBrowserBudgetTests(unittest.TestCase):
    def test_default_daily_budget_allows_over_1000_but_stops_at_20000(self):
        with tempfile.TemporaryDirectory() as root:
            path = Path(root) / 'budget.sqlite'
            budget = SharedBrowserBudget(path, clock=lambda: 10000)
            self.assertTrue(budget.reserve()[0])
            with closing(sqlite3.connect(path)) as db, db:
                db.executemany('INSERT INTO budget_requests(at) VALUES(?)', [(9900,)] * 1000)
            self.assertTrue(budget.reserve()[0])
            with closing(sqlite3.connect(path)) as db, db:
                db.executemany('INSERT INTO budget_requests(at) VALUES(?)', [(9900,)] * 18998)
            self.assertEqual(budget.reserve(), (False, 'SHARED_BUDGET_EXHAUSTED'))

    def test_budget_survives_reconstruction_and_clock_rollback(self):
        with tempfile.TemporaryDirectory() as root:
            path = Path(root) / 'budget.sqlite'
            first = SharedBrowserBudget(path, per_minute=2, per_day=3, clock=lambda: 10000)
            self.assertTrue(first.reserve()[0])
            self.assertTrue(first.reserve()[0])
            recreated = SharedBrowserBudget(path, per_minute=2, per_day=3, clock=lambda: 10000)
            self.assertEqual(recreated.reserve(), (False, 'SHARED_BUDGET_EXHAUSTED'))
            self.assertEqual(SharedBrowserBudget(path, clock=lambda: 9999).reserve(), (False, 'BUDGET_CLOCK_ROLLBACK'))
            self.assertTrue(SharedBrowserBudget(path, per_minute=2, per_day=3, clock=lambda: 10061).reserve()[0])
            self.assertEqual(SharedBrowserBudget(path, per_minute=2, per_day=3, clock=lambda: 10122).reserve(), (False, 'SHARED_BUDGET_EXHAUSTED'))

    def test_simultaneous_connections_cannot_exceed_budget(self):
        with tempfile.TemporaryDirectory() as root:
            path = Path(root) / 'budget.sqlite'
            def attempt(_):
                return SharedBrowserBudget(path, per_minute=8, per_day=20, clock=lambda: 10000).reserve()[0]
            with concurrent.futures.ThreadPoolExecutor(max_workers=20) as pool:
                results = list(pool.map(attempt, range(40)))
            self.assertEqual(sum(results), 8)

    def test_storage_errors_fail_closed(self):
        with tempfile.TemporaryDirectory() as root:
            self.assertEqual(SharedBrowserBudget(Path(root) / 'missing' / 'db').reserve(), (False, 'BUDGET_STORAGE_FAILED'))
            self.assertEqual(SharedBrowserBudget(Path(root)).reserve(), (False, 'BUDGET_STORAGE_FAILED'))

    def test_budget_is_shared_by_separate_processes(self):
        with tempfile.TemporaryDirectory() as root:
            path = str(Path(root) / 'budget.sqlite')
            with concurrent.futures.ProcessPoolExecutor(max_workers=4) as pool:
                results = list(pool.map(_process_reservation, [path] * 12))
            self.assertEqual(sum(results), 5)

    @unittest.skipUnless(os.name == 'nt', 'Windows private profile ACL')
    def test_secured_profile_allows_budget_reopen(self):
        from ellam_agents.browser_session import _private_directory
        source_id = '00000000-0000-0000-0000-000000000001'
        with tempfile.TemporaryDirectory() as root, patch.dict(os.environ, {'LOCALAPPDATA': root}):
            profile = _private_directory(source_id)
            path = profile / 'browser-budget.sqlite3'
            self.assertTrue(SharedBrowserBudget(path, per_minute=1).reserve()[0])
            reopened = _private_directory(source_id)
            self.assertEqual(SharedBrowserBudget(reopened / path.name, per_minute=1).reserve()[1], 'SHARED_BUDGET_EXHAUSTED')


if __name__ == '__main__':
    unittest.main()
