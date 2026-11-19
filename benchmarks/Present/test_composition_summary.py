import unittest
from composition_summary import analyze


class CompositionTests(unittest.TestCase):
    def report(self, requests, renders, states=None, batches=(), spans=()):
        return dict(measurement={'begin': 100, 'finish': 500}, stopwatchFrequency=1000, moveQpc=[100, 139, 140],
                    requestQpc=requests, renderBeginQpc=renders, composition=None if states is None else
                    {'requests': states, 'batches': batches, 'renderPasses': spans})

    def test_boundaries_and_coalescing(self):
        r = analyze(self.report([90, 100, 111, 120, 155, 180, 250, 499], [95, 110, 154, 179, 210, 310, 501]))
        self.assertEqual((7, 2, 1), (r['requests'], r['ambiguousRequests'], r['unpairedAtEnd']))
        self.assertEqual(4, r['requestToRenderMs']['count'])
        self.assertEqual([60], [s['waitMs'] for s in r['slow']])  # 恰等于阈值不算慢。

    def test_pending_splits_only_at_observed_completion_and_clips_pass(self):
        d = self.report([100], [140], [dict(requestQpc=100, batchId=1, processed=False, rendered=False)],
                        [dict(id=1, processedObservedQpc=134)], [dict(endQpc=131, durationMs=50)])
        [s] = analyze(d)['slow']
        self.assertEqual((34, 6, 31, 2), (s['requestToProcessedObservedMs'], s['processedObservedToRenderMs'],
                                          s['longestRenderPassOverlapMs'], s['moves']))
        for t, completed in [(None, False), (145, False), (98, False), (100, True)]:
            d['composition']['requests'][0]['processed'] = completed
            d['composition']['batches'][0]['processedObservedQpc'] = t
            [s] = analyze(d)['slow']
            self.assertIsNone(s['requestToProcessedObservedMs'])
            self.assertIsNone(s['processedObservedToRenderMs'])
            self.assertIs(s['processedAtRequest'], completed)

    def test_thread_counters_are_for_whole_pass_not_prorated_by_overlap(self):
        d = self.report([100], [145], [], [], [dict(endQpc=120, durationMs=32,
                        cpu=dict(updateEndQpc=85, cpu100ns=156250, cycles=12000))])
        [s] = analyze(d)['slow']
        self.assertEqual(20, s['longestRenderPassOverlapMs'])
        self.assertEqual({'drawWallMs': 32, 'bracketWallMs': 35, 'threadCpuMs': 15.625, 'cycles': 12000}, s['overlappingPass'])
        d['composition']['renderPasses'][0]['endQpc'] = 95  # 没有重叠就不挑一个“最近”的区间。
        self.assertNotIn('overlappingPass', analyze(d)['slow'][0])

    def test_missing_first_batch_does_not_mean_processed(self):
        [s] = analyze(self.report([100], [145], [dict(requestQpc=100, batchId=None)], [], []))['slow']
        self.assertIsNone(s['processedAtRequest']); self.assertIsNone(s['longestRenderPassOverlapMs'])


if __name__ == '__main__':
    unittest.main()
