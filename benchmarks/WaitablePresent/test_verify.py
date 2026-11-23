import unittest

from verify import match_present


class PresentationCorrelationTests(unittest.TestCase):
    def test_only_a_timestamp_inside_the_actual_call_can_match(self):
        starts = [100, 200]
        frames = [{'presentEnd': 110}, {'presentEnd': 203}]
        self.assertEqual(match_present(starts, frames, 110), 0)
        self.assertEqual(match_present(starts, frames, 200), 1)
        for qpc in (99, 111, 199, 204):
            with self.subTest(qpc=qpc), self.assertRaises(ValueError):
                match_present(starts, frames, qpc)
