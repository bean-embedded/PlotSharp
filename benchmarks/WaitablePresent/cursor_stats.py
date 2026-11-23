"""Check each native cursor sample against the producer and its viewport, then correlate displayed frames."""
import math

from analyze import p95


def cursor_stats(data, frames, displayed, cursor):
    inputs, reads = cursor['inputs'], cursor['readings']
    if len(reads) != len(frames):
        raise ValueError('Each frame must carry one cursor snapshot')
    for seq, event in enumerate(inputs, 1):
        if event['seq'] != seq or (seq > 1 and inputs[seq-2]['received'] > event['received']):
            raise ValueError('Input order is invalid')
    rate, hz, capacity, width = (data[k] for k in ('rate', 'hz', 'capacity', 'width'))
    by_batch = {}
    previous = 0
    for f, r in zip(frames, reads):
        seq = r['seq']
        if (not previous <= seq <= len(inputs) or r['batch'] != f['id'] or
                not f['snapshot'] <= r['sampled'] <= f['drawn']):
            raise ValueError('Cursor sampled outside its waveform frame')
        previous = seq
        by_batch[f['id']] = r
        if not seq:
            if r['x'] is not None or r['values']:
                raise ValueError('Unexpected cursor before first input')
            continue
        event = inputs[seq-1]
        if event['received'] > r['sampled']:
            raise ValueError('Rendered a future input')
        if not (68 <= event['x'] <= 68+width and 26 <= event['y'] <= 26+data['height']):
            if r['x'] is not None or r['values']:
                raise ValueError('Cursor remained after leaving the plot')
            continue
        right = (capacity + f['id'] * rate // hz - 1) / rate
        x = right + ((event['x'] - 68) / width - 1) * capacity / rate
        if abs(r['x'] - x) > 1e-10:
            raise ValueError('Cursor and waveform viewport differ')
        if cursor['scenario'] != 'sweep' and not r['values']:
            continue  # 手动输入可以命中已经滚出原始缓冲的左边界。
        if r['sampleX'] is None or abs(r['sampleX'] - x) * rate > .500001:
            raise ValueError('Cursor does not point to the nearest raw sample')
        index = round(r['sampleX'] * rate)
        if index < capacity:
            offset = index % ((rate + hz - 1) // hz)
        else:
            producing_batch = ((index + 1 - capacity) * hz + rate - 1) // rate
            offset = index - capacity - (producing_batch - 1) * rate // hz
        expected = [c + .38 * math.sin(offset * (.01 + .002*c)) for c in range(data['channels'])]
        if len(r['values']) != len(expected) or any(not math.isclose(a, b, abs_tol=1e-6) for a, b in zip(r['values'], expected)):
            raise ValueError('Wrong four-channel cursor values')
    if cursor['scenario'] != 'sweep':
        return {'pointerMode': 'mouse', 'pointerInputs': len(inputs)}
    begin, end = data['ready'][data['warmup']+1], data['ready'][-1]
    ms = 1000 / data['frequency']
    active = [e for e in inputs if begin <= e['received'] <= end]
    if not active or max(e['x'] for e in active) - min(e['x'] for e in active) < width * .75:
        raise ValueError('Incomplete sweep')
    times = [begin, *[e['received'] for e in active], end]
    if max(b-a for a,b in zip(times,times[1:])) * ms > 1000:
        raise ValueError('Sweep interrupted')
    i = 0
    ages, exact, stamps = [], [], []
    prev_seq = 0
    for batch, display in sorted(displayed, key=lambda pair: pair[1]):
        seq = by_batch[batch]['seq']
        if seq <= prev_seq:
            continue
        prev_seq = seq
        if active[0]['seq'] <= seq <= active[-1]['seq']:
            exact.append((display - inputs[seq-1]['received']) * ms)
            if begin <= display <= end:
                stamps.append(display)
        while i < len(active) and active[i]['seq'] <= seq:
            ages.append((display - active[i]['received']) * ms)
            i += 1
    if i != len(active) or not exact or not stamps or min(ages) < 0:
        raise ValueError('Incomplete displayed cursor timeline')
    boundaries = [begin, *stamps, end]
    return dict(pointerMode='sweep', pointerInputs=len(active), displayedCursorUpdates=len(stamps),
                pointerDisplayedGapP95Ms=p95([(b-a)*ms for a,b in zip(boundaries,boundaries[1:])]),
                latestPointerToDisplayP95Ms=p95(exact), inputToCoveringCursorP95Ms=p95(ages))
