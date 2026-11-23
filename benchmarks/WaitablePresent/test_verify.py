import unittest

from verify import cursor_stats, column_stats, first_visible_sample, match_present


class PresentationCorrelationTests(unittest.TestCase):
    def test_only_a_timestamp_inside_the_actual_call_can_match(self):
        starts = [100, 200]
        frames = [{'presentEnd': 110}, {'presentEnd': 203}]
        self.assertEqual(match_present(starts, frames, 110), 0)
        self.assertEqual(match_present(starts, frames, 200), 1)
        for qpc in (99, 111, 199, 204):
            with self.subTest(qpc=qpc), self.assertRaises(ValueError):
                match_present(starts, frames, qpc)

    def test_scroll_counts_repair_previous_tail_after_skipped_frame(self):
        data = dict(width=4, capacity=10, rate=1, hz=1, warmup=0, transport='columns-scroll')
        frames = [dict(id=0, shift=0, rebuilt=4, copied=4, hr=0),
                  dict(id=1, shift=1, rebuilt=1, copied=1, hr=0),
                  dict(id=4, shift=1, rebuilt=2, copied=2, hr=0)]
        self.assertEqual(column_stats(data, frames)['copiedColumnsHistogram'], {1: 1, 2: 1})
        # 第四批原始缓冲保留 [4, 14)，四个完整屏幕列从第 5 个样本开始。
        self.assertEqual(first_visible_sample(data, 4), 5 - 10)
        frames[-1]['copied'] = 1
        with self.assertRaises(ValueError):
            column_stats(data, frames)

    def test_cursor_cannot_be_carried_over_from_an_older_viewport(self):
        data = dict(hz=1, rate=10, capacity=100, width=100, height=80, channels=4)
        cursor = dict(scenario='mouse', inputs=[dict(seq=1, received=12, x=118, y=50)],
                      readings=[dict(batch=1, seq=1, sampled=20, x=3, sampleX=3, values=[0, 1, 2, 3])])
        frames = [dict(id=1, snapshot=15, drawn=25)]
        with self.assertRaisesRegex(ValueError, 'viewport'):
            cursor_stats(data, frames, [], cursor)
