import unittest
from stage_summary import diagnose


class PresentStageTests(unittest.TestCase):
    report = {'processId': 12, 'stopwatchFrequency': 10_000, 'feed': {'begin': 100, 'finish': 3000}}

    @staticmethod
    def frame(present, display_ms, ready_ms, dropped='0', chain='one', pid='12'):
        return dict(ProcessID=pid, SwapChainAddress=chain, QPCTime=present, Dropped=dropped,
                    msUntilDisplayed=display_ms, msUntilRenderComplete=ready_ms, msGPUActive='NA')

    def test_display_order_boundaries_and_eventwise_differences(self):
        # display=20,80,120 ms：只有 60 ms 的间隔严格大于 40。首个慢帧 Present=45、Ready=60 ms。
        rows = [self.frame(1150, 5, 1), self.frame(450, 35, 15), self.frame(100, 10, 4),
                self.frame(300, 0, 0, dropped='1'), self.frame(2950, 6, 1), self.frame(2110, 4, 3, pid='99')]
        [chain] = diagnose(self.report, rows)
        gaps = chain['displayGapsOver40Ms']; self.assertEqual(1, gaps['count']); self.assertEqual(2, gaps['intervals'])
        checkpoints = gaps['checkpointMsAfterPreviousDisplay']
        self.assertEqual(1, checkpoints['20']['notPresented'])
        self.assertEqual(1, checkpoints['30']['submittedNotReady'])
        self.assertEqual(1, checkpoints['40']['readyNotDisplayed'])  # 截点恰好等于 ready。
        self.assertEqual(20, chain['presentToDisplayOver30Ms']['ms']['readyToDisplay']['p95'])
        self.assertEqual(1, chain['dropped']); self.assertEqual(1, chain['displayedAfterWindow'])
        self.assertIsNone(chain['all']['ms']['gpuActive'])

    def test_unknown_display_never_bridges_a_hole_and_chains_stay_independent(self):
        x, y = diagnose(self.report, [self.frame(100, 5, 3), self.frame(300, 'NA', 4), self.frame(700, 8, 2),
                                      self.frame(100, 5, 3, chain='two'), self.frame(101, 90, 2, chain='two')])
        self.assertIsNone(x['displayGapsOver40Ms']); self.assertEqual(2, x['all']['frames'])
        self.assertEqual(1, y['displayGapsOver40Ms']['count'])
        self.assertEqual(1, y['displayGapsOver40Ms']['checkpointMsAfterPreviousDisplay']['20']['readyNotDisplayed'])

    def test_pointer_report_uses_only_time_spent_sweeping(self):
        report = {k: v for k, v in self.report.items() if k != 'feed'}
        report['measurement'] = {'begin': 120, 'finish': 300}
        [chain] = diagnose(report, [self.frame(100, 3, 1), self.frame(120, 5, 1), self.frame(290, 4, 3)])
        self.assertEqual((2, 1, 1), (chain['presentCalls'], chain['displayedInWindow'], chain['displayedAfterWindow']))

    def test_pointer_events_count_only_before_the_next_present(self):
        d = {'measurement': self.report['feed'], 'processId': 12, 'stopwatchFrequency': 10000,
             'moveQpc': [199, 200, 399, 500], 'uiRecordQpc': [], 'requestQpc': [185], 'renderBeginQpc': [120, 665]}
        [chain] = diagnose(d, [self.frame(100, 10, 4), self.frame(500, 35, 6)])
        [gap] = chain['displayGapsOver40Ms']['pointerExamples']
        self.assertEqual(30, gap['nextPresentAfterPreviousDisplayMs'])
        self.assertEqual({'requestedBeforePreviousDisplayMs': 1.5, 'requestToNextRenderBeginMs': 48}, gap['outstandingUiRequest'])
        self.assertEqual({'countBeforePresent': 2, 'longestSilenceMs': 19.9}, gap['moveQpc'])
        self.assertEqual({'countBeforePresent': 0, 'longestSilenceMs': 30}, gap['uiRecordQpc'])

    def test_invalid_ready_does_not_become_zero_wait(self):
        for missing in ('NA', 'nan', 'inf', 0, -2, 55):
            with self.subTest(missing=missing):
                [item] = diagnose(self.report, [self.frame(100, 5, 2), self.frame(220, 50, missing)])
                g = item['displayGapsOver40Ms']; self.assertEqual(1, g['count'])
                self.assertEqual(1, g['checkpointMsAfterPreviousDisplay']['20']['unknownReady'])
                self.assertEqual(1, g['nextDisplayedFrame']['readyUnavailable'])
                self.assertIsNone(g['nextDisplayedFrame']['ms']['readyToDisplay'])


if __name__ == '__main__':
    unittest.main()
