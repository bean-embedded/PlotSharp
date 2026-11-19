import unittest
from marker_summary import marker_stats


class MarkerSummaryTests(unittest.TestCase):
    def test_startup_is_relative_to_measurement_and_not_a_display_frame(self):
        report = dict(measurement={'begin': 200, 'finish': 1200}, stopwatchFrequency=1000,
                      moveQpc=[], requestQpc=[201, 1190], renderBeginQpc=[210], geometryMs=[1, 2],
                      composition=dict(batches=[], requests=[], renderPasses=[
                          {'endQpc': end, 'durationMs': cost} for end, cost in [(199, 99), (200, 4), (699, 7), (700, 12), (1201, 80)]]),
                      uiAllocatedBytes=1024, moves=10, readouts=3, cursorP95Ms=20)
        s = marker_stats(report)
        self.assertEqual(7, s['first500msMaxDrawPassMs']); self.assertEqual(12, s['drawPassMs']['max'])
        self.assertEqual(1, s['unpairedAtEnd']); self.assertIsNone(s['present'])
