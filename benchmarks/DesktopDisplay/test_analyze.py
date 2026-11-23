import unittest

from analyze import acceptance, analyze, decode_recorder_log, missed_slot_stages
from summarize import Displayed


class DesktopAnalysisTests(unittest.TestCase):
    def setUp(self):
        # One batch per second, ten seconds of retained signal, one warm-up batch.
        self.data = dict(ready=list(range(0, 15000, 1000)), warmup=1, frames=13,
                         hz=1, rate=100, frequency=1000, render=[])

    def test_skipped_colours_are_counted_only_if_the_entire_batch_survives(self):
        rows = [dict(qpc=14003, id=14)]
        result = analyze(self.data, rows, 'gdi')
        self.assertEqual(result['distinctObserved'], 1)
        self.assertEqual(result['notCovered'], 3)
        self.assertEqual(result['readyToIdenticalP95Ms'], 3)
        self.assertEqual(result['readyToCoveredP95Ms'], 9003)

    def test_duplication_uses_read_completion_and_validates_source_clock(self):
        rows = [dict(qpc=5, id=0, desktopQpc=2, accumulated=1),
                dict(qpc=14040, id=14, desktopQpc=14002, accumulated=2)]
        result = analyze(self.data, rows, 'dxgi-duplication')
        self.assertTrue(result['duplicationCalibrated'])
        self.assertEqual(result['readyToIdenticalP95Ms'], 40)
        for change in (dict(desktopQpc=14041), dict(desktopQpc=13999), dict(accumulated=0)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                analyze(self.data, [rows[0], rows[1] | change], 'dxgi-duplication')

    def test_impossible_or_reversed_batches_are_rejected(self):
        for rows in ([dict(qpc=1999, id=2)], [dict(qpc=3001, id=3), dict(qpc=3100, id=2)]):
            with self.assertRaises(ValueError):
                analyze(self.data, rows, 'gdi')

    def test_invalid_colour_after_last_append_before_last_display_is_counted(self):
        rows = [dict(qpc=13001, id=13), dict(qpc=14001, id=-1), dict(qpc=14002, id=14)]
        self.assertEqual(analyze(self.data, rows, 'gdi')['invalidColourReads'], 1)

    def test_redirected_presentmon_log_preserves_stop_and_event_loss_messages(self):
        text = 'warning: 123 ETW events were lost.\r\nStopped recording.\r\n'
        for encoding in ('utf-8', 'utf-8-sig', 'utf-16'):
            with self.subTest(encoding=encoding):
                self.assertEqual(decode_recorder_log(text.encode(encoding)), text)

    def test_long_gap_accounts_for_each_slot_using_the_next_displayed_frame(self):
        # 频率 1 kHz、刷新 100 Hz。三个截点分别落在提交前、渲染中、就绪后。
        first = Displayed(0, 10, 10, {})
        following = Displayed(25, 50, 25, {'msUntilRenderComplete': '12'})
        result = missed_slot_stages([first, following], [4], 1000, 100)
        self.assertEqual(result['checkpoints'], dict(notPresented=1, submittedNotReady=1,
                                                   readyNotDisplayed=1, unknownReady=0))
        self.assertEqual(result['alreadyReadyLeadMs']['p50'], 3)

    def test_invalid_ready_timestamp_is_not_counted_as_ready(self):
        first = Displayed(0, 10, 10, {})
        following = Displayed(10, 30, 20, {'msUntilRenderComplete': '0'})
        result = missed_slot_stages([first, following], [2], 1000, 100)
        self.assertEqual(result['checkpoints']['unknownReady'], 1)
        self.assertIsNone(result['alreadyReadyLeadMs'])

    def test_formal_acceptance_needs_three_measurements_from_the_same_full_run(self):
        load = dict(width=1920, height=1080, frames=3600, rate=1_000_000, hz=60, channels=4,
                    capacity=10_000_000, envelope=True)
        valid = dict(panelHz=60, method='gdi', invalidColourReads=0, notCovered=0, unobservedPercent=0,
                     distinctObserved=3600, uiRecords=3599, uiRecordP95Ms=12, readyToCoveredP95Ms=50,
                     present={'unknown': 0, 'missedPercent': .99})
        log = 'Stopped recording.'
        self.assertEqual(acceptance(load, valid, load, log), [])
        for change in [dict(present={}), dict(present={'unknown': 0, 'missedPercent': 1}),
                       dict(panelHz=120), dict(notCovered=1), dict(invalidColourReads=1),
                       dict(uiRecords=1), dict(unobservedPercent=96), dict(readyToCoveredP95Ms=50.1)]:
            with self.subTest(change=change):
                self.assertTrue(acceptance(load, valid | change, load, log))
        self.assertTrue(acceptance(load, valid, load, 'warning: 825546 ETW events were lost.\n' + log))
        self.assertTrue(acceptance(load, valid, load, 'Started recording.'))
