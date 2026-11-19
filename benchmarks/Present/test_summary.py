import unittest
from summarize import summarize


class PresentWindowTests(unittest.TestCase):
    def test_groups_by_chain_and_keeps_missing_and_dropped_frames_separate(self):
        report = {'processId': 7, 'stopwatchFrequency': 1000, 'feed': {'begin': 100, 'finish': 200}}
        def row(t, delay, dropped='0', pid='7', chain='A'):
            return dict(ProcessID=pid, SwapChainAddress=chain, QPCTime=t, Dropped=dropped, msUntilDisplayed=delay)
        a, b = summarize(report, [row(5, 2), row(180, 5), row(105, 10), row(199, 10), row(140, 'NA'),
            row(150, 0, dropped='1'), row(177, 10, pid='8'), row(160, 2, chain='B')])
        self.assertEqual((5, 1, 1, 2, 1), tuple(a[k] for k in ('presentCalls', 'dropped', 'unknown', 'displayedInWindow', 'displayedAfterWindow')))
        self.assertEqual(70, a['displayIntervalMs']['p95'])
        self.assertIsNone(b['displayIntervalMs'])
        with self.assertRaises(ValueError): summarize(report, [row(99, 2)])


if __name__ == '__main__':
    unittest.main()
