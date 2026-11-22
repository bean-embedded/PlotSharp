"""Validate a continuous eight-hour acquisition and report per-hour memory medians."""
import argparse
import json
import statistics
from pathlib import Path


SECONDS = 8 * 60 * 60
RATE = 1_000_000
CAPACITY = 10 * RATE
BATCH = 20_000


def verify(rows):
    if not rows or rows[0]['phase'] != 'begin' or rows[-1]['phase'] != 'complete':
        raise ValueError('Both begin and complete records are required')
    first, last = rows[0], rows[-1]
    if (last['elapsedSeconds'] < SECONDS or first['acceptedPerChannel'] != CAPACITY
            or last['acceptedPerChannel'] != CAPACITY + SECONDS * RATE):
        raise ValueError('Eight-hour duration or final sequence mismatch')
    minutes = rows[1:-1]
    # The writer can finish just before the renderer emits the 480th minute; complete closes that interval.
    if len(minutes) not in (479, 480):
        raise ValueError('Missing minute records')
    previous = first
    max_lag = 0
    for i, row in enumerate(rows):
        counts = row['acceptedPerChannel']
        if (tuple(row[k] for k in ('requestedSeconds', 'rate', 'capacity', 'channels', 'batch', 'envelope'))
                != (SECONDS, RATE, CAPACITY, 4, BATCH, True)):
            raise ValueError('Unexpected acquisition parameters')
        if (row['retainedPerChannel'] != CAPACITY or counts != CAPACITY + row['evictedPerChannel']
                or counts % BATCH or counts < previous['acceptedPerChannel'] or row['elapsedSeconds'] < previous['elapsedSeconds']
                or row['totalFrames'] - previous['totalFrames'] != row['intervalFrames']):
            raise ValueError(f'Invalid retention, timing or sampling at {row["utc"]}')
        if 0 < i < len(rows) - 1:
            late = row['elapsedSeconds'] - i * 60
            if (row['phase'] != 'minute' or not 0 <= late < 60 or row['rawChecks'] <= previous['rawChecks']
                    or not row['intervalFrames'] or row['renderP95Ms'] is None):
                raise ValueError(f'Missing heartbeat or raw-sample check at minute {i}')
            max_lag = max(max_lag, row['elapsedSeconds'] - (counts - CAPACITY) / RATE)
        previous = row

    def median_mb(records, field):
        return round(statistics.median(r[field] for r in records) / 1_000_000, 3)

    return {'startedUtc': first['utc'], 'endedUtc': last['utc'], 'seconds': last['elapsedSeconds'],
            'samplesPerChannel': last['acceptedPerChannel'], 'retainedPerChannel': CAPACITY,
            'evictedPerChannel': last['evictedPerChannel'], 'rawChecks': last['rawChecks'],
            'totalFrames': last['totalFrames'], 'minuteRecords': len(minutes),
            'maximumMinuteProducerLagMs': round(max_lag * 1000, 3),
            'peakWorkingSetMB': last['peakWorkingSetBytes'] / 1_000_000, 'gcCollections': last['gcCollections'],
            'hourlyMedianMB': [{key: median_mb(minutes[i:i+60], key) for key in
                                ('workingSetBytes', 'privateBytes', 'managedBytes')} for i in range(0, len(minutes), 60)],
            'medianMinuteRenderP95Ms': statistics.median(r['renderP95Ms'] for r in minutes)}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('report', type=Path)
    args = parser.parse_args()
    with args.report.open(encoding='utf-8-sig') as f:
        text = json.dumps(verify([json.loads(line) for line in f]), indent=2)
    args.report.with_suffix('.summary.json').write_text(text + '\n', encoding='utf-8')
    print(text)
