import unittest

from verify_plot import earliest_display


class PlotLatencyBoundsTests(unittest.TestCase):
    def test_merged_batches_use_same_first_eligible_display(self):
        data = dict(warmup=0, frames=3, hz=1, rate=1, capacity=10, frequency=1000, ready=[0, 10, 20, 30])
        views = [dict(id=2, qpc=28), dict(id=3, qpc=40)]
        # 第一条提交过早。后提交的帧可能先显示；末视口无候选时只能用其记录时间。
        submissions = [(27, 80), (28, 70), (32, 50)]
        self.assertEqual(earliest_display(views, submissions, data), 40)

    def test_never_assign_a_dropped_viewport_to_expired_samples(self):
        data = dict(warmup=0, frames=3, hz=1, rate=1, capacity=2, frequency=1000, ready=[0, 10, 20, 30])
        with self.assertRaises(ValueError):
            earliest_display([dict(id=3, qpc=55)], [(56, 70)], data)
