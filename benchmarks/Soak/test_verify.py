import unittest

from verify import BATCH, CAPACITY, RATE, SECONDS, verify


def row(minute, phase):
    count = RATE * minute * 60
    return dict(phase=phase, requestedSeconds=SECONDS, channels=4, rate=RATE, capacity=CAPACITY,
                batch=BATCH, envelope=True, elapsedSeconds=minute*60, utc=f't{minute}', retainedPerChannel=CAPACITY,
                acceptedPerChannel=count+CAPACITY, evictedPerChannel=count, totalFrames=minute, rawChecks=minute,
                intervalFrames=int(phase != 'begin'), renderP95Ms=6, workingSetBytes=275_000_000,
                privateBytes=238_000_000, managedBytes=180_000_000, peakWorkingSetBytes=311_000_000,
                gcCollections=[10, 2, 1])


class SoakTests(unittest.TestCase):
    def setUp(self):
        self.rows = [row(0, 'begin')] + [row(n, 'minute') for n in range(1, 480)] + [row(480, 'complete')]

    def test_complete_can_close_the_last_interval(self):
        self.assertEqual(verify(self.rows)['samplesPerChannel'], 28_810_000_000)
        self.rows.insert(-1, row(480, 'minute'))
        self.rows[-1]['intervalFrames'] = 0
        self.assertEqual(len(verify(self.rows)['hourlyMedianMB']), 8)

    def test_interrupted_run_or_missing_heartbeat_is_rejected(self):
        with self.assertRaises(ValueError):
            verify(self.rows[:-1])
        self.rows[120]['elapsedSeconds'] += 60
        with self.assertRaises(ValueError):
            verify(self.rows)
