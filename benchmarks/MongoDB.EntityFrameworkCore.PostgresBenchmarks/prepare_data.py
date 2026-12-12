"""Merge the BenchmarkDotNet reports and probe results of one or more runs into tidy CSVs, one row per (provider, shape).

usage: python prepare_data.py <out prefix> <BenchmarkDotNet.Artifacts dir>...

A run that covers only some providers (BENCH_PROVIDERS) can be merged with others: where two directories hold the same provider and
shape, the later one wins.

Writes <prefix>.csv         every (provider, shape): status, and for status ok the mean/sd (ms) and allocation (KB)
       <prefix>-async.csv   the same for the async operations
       <prefix>-failures.csv the rows whose status is not ok, with the reason

Status comes from the probe (Probe.cs): ok | error | wrong-result | timeout | unavailable | not-applicable. A shape that passed the
probe but has no timing is "bench-failed" if the provider's other shapes were timed, and "not-timed" if the provider was not timed at
all. The probe compares results only between the providers of one run, so they are compared again here, across all of them.
"""
import collections, csv, io, os, re, sys

PREFIX = 'MongoDB.EntityFrameworkCore.Benchmarks.'
here = __file__.rsplit('\\', 1)[0].rsplit('/', 1)[0] if ('\\' in __file__ or '/' in __file__) else '.'

TIME = {'ns': 1e-6, 'us': 1e-3, 'μs': 1e-3, 'ms': 1, 's': 1000}
SIZE = {'B': 1 / 1024, 'KB': 1, 'MB': 1024, 'GB': 1048576}


def number(text, units):
    m = re.match(r'([\d.,]+)\s*(\S+)', text.replace('"', '').strip())
    return float(m.group(1).replace(',', '')) * units[m.group(2)]


def read(path):
    return list(csv.DictReader(io.open(path, encoding='utf-8-sig')))


def abbreviate(name):
    # BenchmarkDotNet shows a long parameter as first5(...)last5 [length]; the report has no other copy of the name.
    return name if len(name) <= 20 else f'{name[:5]}(...){name[-5:]} [{len(name)}]'


def timings(rows, key):
    out = {}
    for r in rows:
        out[(r['provider'], key(r))] = (number(r['Mean'], TIME), number(r['StdDev'], TIME), number(r['Allocated'], SIZE))
    return out


def write(path, columns, rows):
    with open(path, 'w', newline='', encoding='utf-8') as f:
        w = csv.DictWriter(f, columns, restval='')
        w.writeheader()
        for r in rows:
            w.writerow({k: (round(v, 4) if isinstance(v, float) else v) for k, v in r.items()})


def key_of(row):
    return (row['Provider'], row['Shape'])


def load(dirs, probe_file, report, shape_of):
    """The probe rows and timings of all the directories, later ones winning."""
    probe, time = {}, {}
    for d in dirs:
        if os.path.exists(f'{d}/{probe_file}'):
            probe.update({key_of(r): r for r in read(f'{d}/{probe_file}')})
        path = f'{d}/results/{PREFIX}{report}-report.csv'
        if os.path.exists(path):
            time.update(timings(read(path), shape_of))
    return probe, time


def merge(probe, time, column):
    values = collections.defaultdict(collections.Counter)
    for (provider, shape), p in probe.items():
        if p['Status'] == 'ok':
            values[shape][p['Value']] += 1
    timed = {provider for provider, _ in time}

    out = []
    for (provider, shape), p in probe.items():
        row = {'provider': provider, column: shape, 'tier': p['Tier'], 'status': p['Status'], 'detail': p['Detail']}
        if p['Status'] == 'ok':
            reference = values[shape].most_common(1)[0][0]
            if p['Value'] != reference:
                row['status'], row['detail'] = 'wrong-result', f"returned {p['Value']}; most providers returned {reference}"
            elif (provider, shape) in time:
                row['ms'], row['sd_ms'], row['kb'] = time[(provider, shape)]
            elif provider in timed:
                row['status'], row['detail'] = 'bench-failed', 'passed the probe, but BenchmarkDotNet produced no result'
            else:
                row['status'], row['detail'] = 'not-timed', 'ran correctly, but was not timed'
        out.append(row)
    return out


def main(prefix, dirs):
    shapes = io.open(f'{here}/Shapes.cs', encoding='utf-8-sig').read()
    catalogue = re.findall(r'new\("(\w+)", "(\w+)"', shapes)
    names = {abbreviate(n): n for _, n in catalogue}
    assert len(names) == len(catalogue), 'abbreviated shape names collide'

    out = merge(*load(dirs, 'probe.csv', 'ComparisonBenchmarks', lambda r: names[r['shape']]), 'shape')
    cols = ['provider', 'shape', 'tier', 'status', 'ms', 'sd_ms', 'kb', 'detail']
    not_failures = ('ok', 'not-applicable', 'not-timed')
    write(f'{prefix}.csv', cols, out)
    write(f'{prefix}-failures.csv', cols, [r for r in out if r['status'] not in not_failures])
    print(len(out), 'rows ->', f'{prefix}.csv', collections.Counter(r['status'] for r in out))

    asyncs = merge(*load(dirs, 'probe-async.csv', 'AsyncComparisonBenchmarks', lambda r: r['operation']), 'operation')
    write(f'{prefix}-async.csv', ['provider', 'operation', 'status', 'ms', 'sd_ms', 'kb', 'detail'],
          [{k: v for k, v in r.items() if k != 'tier'} for r in asyncs])
    print(len(asyncs), 'rows ->', f'{prefix}-async.csv', collections.Counter(r['status'] for r in asyncs))


main(sys.argv[1], sys.argv[2:])
