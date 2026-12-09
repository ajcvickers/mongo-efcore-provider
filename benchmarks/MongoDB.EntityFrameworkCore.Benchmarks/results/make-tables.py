"""Build tables.md for a results folder from the BenchmarkDotNet CSVs in its raw/ directory.

Usage (from the repo root):
    python -I benchmarks/MongoDB.EntityFrameworkCore.Benchmarks/results/make-tables.py <results-folder>/raw <results-folder>/tables.md \
        benchmarks/MongoDB.EntityFrameworkCore.Benchmarks/QueryShapeBenchmarks.cs

BenchmarkDotNet shortens long parameter values ("Proje(...)elect [28]"). The shape catalogue in QueryShapeBenchmarks.cs is read to
restore the full names and the tier of each shape, so pass the copy of that file that produced the run (check it out at the commit
recorded in the folder's README if the catalogue has changed since).
"""
import csv, re, sys, statistics
src_dir, out_file, source_cs = sys.argv[1], sys.argv[2], sys.argv[3]
P = 'MongoDB.EntityFrameworkCore.Benchmarks.'
def load(name):
    return list(csv.DictReader(open(f'{src_dir}/{P}{name}-report.csv', encoding='utf-8-sig')))
def ms(s):
    m = re.match(r'([\d,\.]+)\s*(ns|us|μs|ms|s)', s); v = float(m[1].replace(',', ''))
    return v * {'ns': 1e-6, 'us': 1e-3, 'μs': 1e-3, 'ms': 1, 's': 1000}[m[2]]
def kb(s):
    m = re.match(r'([\d,\.]+)\s*(B|KB|MB|GB)', s); v = float(m[1].replace(',', ''))
    return v * {'B': 1 / 1024, 'KB': 1, 'MB': 1024, 'GB': 1048576}[m[2]]
def fmt_t(v): return f'{v*1000:,.0f} µs' if v < 1 else f'{v:,.2f} ms'
def fmt_a(v): return f'{v:,.0f} KB' if v < 10240 else f'{v/1024:,.1f} MB'

out = []
def simple_table(title, name, groups):
    rows = load(name)
    out.append(f'## {title}\n')
    out.append('| Shape | Config | Mean | Allocated |\n|---|---|---:|---:|')
    by = {r['Method']: r for r in rows}
    for shape, cfg, method in groups:
        r = by[method]; out.append(f'| {shape} | {cfg} | {fmt_t(ms(r["Mean"]))} | {fmt_a(kb(r["Allocated"]))} |')
    out.append('')
def derive(name):
    rows = load(name); res = []
    for r in rows:
        m = r['Method']; mm = re.match(r'(.+?)_(DriverOnly|EF_DriverLinq|EF_Native)(.*)$', m)
        res.append((mm[1], mm[2] + mm[3], m))
    return res
for title, name in [('Headline (N = 10,000)', 'HeadlineBenchmarks'), ('Single result', 'SingleResultBenchmarks'),
                    ('Extended (ACCOUNT_N=200, ORDER_N=10,000, WIDE_N=5,000)', 'ExtendedBenchmarks')]:
    simple_table(title, name, derive(name))

# shapes
text = open(source_cs, encoding='utf-8-sig').read()
decl = re.findall(r'new\("([a-z]+)", "(\w+)"', text)
tier_of = {n: t for t, n in decl}
def resolve(disp):
    m = re.match(r'(.{5})\(\.\.\.\)(.{5}) \[(\d+)\]$', disp)
    if not m: return disp
    c = [n for t, n in decl if len(n) == int(m[3]) and n.startswith(m[1]) and n.endswith(m[2])]
    assert len(c) == 1, (disp, c)
    return c[0]
d = {}
for r in load('QueryShapeBenchmarks'):
    d.setdefault(resolve(r['shape']), {})[r['Method']] = (ms(r['Mean']), kb(r['Allocated']))
order = []
for t, n in decl:
    if n in d and n not in order: order.append(n)
assert len(order) == len(d), (len(order), len(d))
out.append(f'## Query shapes ({len(d)} shapes x 3 configs, N = 10,000)\n')
out.append('"Native/DL" is EF_Native divided by EF_DriverLinq (below 1 means native is faster or smaller). Shapes are in the order of the catalogue in `QueryShapeBenchmarks.cs`.\n')
out.append('| Tier | Shape | DriverOnly | EF_DriverLinq | EF_Native | Native/DL time | Native/DL alloc |\n|---|---|---:|---:|---:|---:|---:|')
for n in order:
    v = d[n]; f = lambda k: f'{fmt_t(v[k][0])} / {fmt_a(v[k][1])}' if k in v else '–'
    out.append(f'| {tier_of[n]} | {n} | {f("DriverOnly")} | {f("EF_DriverLinq")} | {f("EF_Native")} | {v["EF_Native"][0]/v["EF_DriverLinq"][0]:.2f} | {v["EF_Native"][1]/v["EF_DriverLinq"][1]:.2f} |')
out.append('\nCells are `Mean / Allocated`.\n')
rat = [d[n]['EF_Native'][0] / d[n]['EF_DriverLinq'][0] for n in order]
al = [d[n]['EF_Native'][1] / d[n]['EF_DriverLinq'][1] for n in order]
out.append('### Shapes summary\n')
out.append(f'- Time, EF_Native / EF_DriverLinq: median {statistics.median(rat):.2f}, min {min(rat):.2f}, max {max(rat):.2f}. Faster by more than 5% in {sum(r<0.95 for r in rat)} shapes, within +/-5% in {sum(0.95<=r<=1.05 for r in rat)}, slower by more than 5% in {sum(r>1.05 for r in rat)}.')
out.append(f'- Allocated, EF_Native / EF_DriverLinq: median {statistics.median(al):.2f}; native allocates more in {sum(a>1 for a in al)} shapes.')
open(out_file, 'w', encoding='utf-8').write('\n'.join(['# Tables\n', 'Generated from the BenchmarkDotNet CSVs in `raw/` (Mean and Allocated only; the CSVs have the error, deviation and GC columns).\n'] + out) + '\n')
print('ok', len(d), 'shapes')
