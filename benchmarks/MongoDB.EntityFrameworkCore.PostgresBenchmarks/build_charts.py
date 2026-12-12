"""Charts for a multi-provider run, in the style of the LinqTalk deck: a dark 1920x1080 stage.

usage: python build_charts.py <results.csv> <out.html> [<results-async.csv>]      (prepare_data.py writes both csvs)

The page shows the slides stacked and scaled to the window; open it with #s1 .. #s6 to get one slide at 1920x1080 (that is how the
PNGs are taken). MongoDB is the reference: 100% is MongoDB's time (or allocation) on the same query. Colour says who is ahead, never
who is good: green = MongoDB is ahead, blue = the other provider is. A direction (bars right/left of the line) and printed numbers
repeat it, so colour is never the only channel. Queries a provider failed are never averaged in; slide 5 and the table list them.
"""
import csv, collections, html, math, re, statistics as st, sys

BG, FG, DIM, PANEL, GRID = '#0f1b16', '#f2f5f3', '#9db3a8', '#18291f', '#2a4034'
MONGO, OTHER, JSON, WARN = '#00ed64', '#5ec8ff', '#ffb454', '#ffb454'   # the deck's accents, deliberately

NAMES = {'Mongo': 'MongoDB', 'Postgres': 'PostgreSQL', 'PostgresJson': 'PostgreSQL jsonb', 'SqlServer': 'SQL Server', 'Sqlite': 'SQLite',
         'MySql': 'MySQL', 'MariaDb': 'MariaDB', 'Firebird': 'Firebird', 'Cosmos': 'Cosmos DB', 'CockroachDb': 'CockroachDB',
         'Oracle': 'Oracle', 'MySqlOracle': 'MySQL (Oracle)', 'Couchbase': 'Couchbase'}
TIERS = {'headline': 'headline', 'single': 'single row', 'extended': 'wide & deep', 'scalar': 'scalar', 'filter': 'filter',
         'projection': 'projection', 'shaping': 'shaping', 'grouping': 'grouping', 'owned': 'owned types', 'nonscalar': 'non-scalar',
         'relations': 'joins', 'includes': 'includes', 'tracking': 'tracking'}

rows = list(csv.DictReader(open(sys.argv[1], encoding='utf-8')))
for r in rows:
    for k in ('ms', 'sd_ms', 'kb'):
        r[k] = float(r[k]) if r[k] != '' else None

ORDER = [p for p in ['Mongo', 'Postgres', 'CockroachDb', 'SqlServer', 'Oracle', 'MySql', 'MySqlOracle', 'MariaDb', 'Sqlite', 'Firebird', 'Cosmos', 'Couchbase']
         if any(r['provider'] == p for r in rows)]
OTHERS = ORDER[1:]
cell = {(r['provider'], r['shape']): r for r in rows}
shapes = list(dict.fromkeys(r['shape'] for r in rows))
tier_of = {r['shape']: r['tier'] for r in rows}
ok = lambda p, s: (p, s) in cell and cell[(p, s)]['status'] == 'ok'
ran = lambda p, s: (p, s) in cell and cell[(p, s)]['status'] in ('ok', 'not-timed')      # correct, whether or not it was timed
untimed = [p for p in ORDER if any(cell[(p, s)]['status'] == 'not-timed' for s in shapes if (p, s) in cell)]
N = len(shapes)

esc = html.escape
geo = lambda xs: math.exp(st.mean(math.log(x) for x in xs))
ms = lambda v: ('%.2f ms' % v) if v < 10 else (('%.1f ms' % v) if v < 100 else '%.0f ms' % v)
def kb(v): return '%.1f MB' % (v / 1024) if v >= 1024 else '%.0f KB' % v
def times(v): return ('%.1f×' % v) if v < 10 else ('%.0f×' % v)
def tip(s): return ' data-tip="%s"' % esc(s, quote=True)


def versus(p, metric, subset=None):
    """provider / MongoDB for the queries both ran correctly: [(ratio, shape)]."""
    return [(cell[(p, s)][metric] / cell[('Mongo', s)][metric], s) for s in (subset or shapes)
            if ok(p, s) and ok('Mongo', s) and cell[(p, s)][metric] and cell[('Mongo', s)][metric]]


def svg(w, h, body, label):
    return '<svg viewBox="0 0 %d %d" width="%d" role="img" aria-label="%s">%s</svg>' % (w, h, w, esc(label), '\n'.join(body))


# ---------------------------------------------------------------------------------------------------------------- slide 1
def coverage():
    tiers = sorted(TIERS, key=lambda t: list(TIERS).index(t))
    per = {t: [s for s in shapes if tier_of[s] == t] for t in tiers}
    W, L, Tp, rowh, colw = 1640, 250, 112, 58, 92
    H = Tp + rowh * len(OTHERS + ['Mongo']) + 10
    g = []
    for j, t in enumerate(tiers):
        x = L + j * colw + colw / 2
        g.append('<text transform="translate(%.1f %d) rotate(-35)" style="fill:%s;font-size:22px">%s</text>' % (x - 8, Tp - 12, DIM, TIERS[t]))
    xr = L + len(tiers) * colw + 24
    g.append('<text x="%d" y="%d" style="fill:%s;font-size:22px">ran correctly</text>' % (xr, Tp - 14, DIM))
    for i, p in enumerate(ORDER):
        cy = Tp + rowh * i
        g.append('<text x="%d" y="%.1f" text-anchor="end" style="fill:%s;font-size:28px">%s</text>' % (L - 16, cy + rowh / 2 + 9, FG, NAMES[p]))
        for j, t in enumerate(tiers):
            good = sum(ran(p, s) for s in per[t]); total = len(per[t]); bad = total - good
            x = L + j * colw
            alpha = 0 if bad == 0 else 0.25 + 0.75 * bad / total
            g.append('<rect x="%.1f" y="%.1f" width="%d" height="%d" rx="6" fill="%s"/>' % (x + 3, cy + 3, colw - 6, rowh - 6, PANEL))
            if bad:
                g.append('<rect x="%.1f" y="%.1f" width="%d" height="%d" rx="6" fill="%s" fill-opacity="%.2f" class="m"%s/>' % (
                    x + 3, cy + 3, colw - 6, rowh - 6, WARN, alpha * .75, tip('%s, %s queries: %d of %d ran correctly' % (NAMES[p], TIERS[t], good, total))))
            g.append('<text x="%.1f" y="%.1f" text-anchor="middle" style="fill:%s;font-size:24px;pointer-events:none">%d/%d</text>' % (
                x + colw / 2, cy + rowh / 2 + 8, FG if bad else DIM, good, total))
        good = sum(ran(p, s) for s in shapes)
        g.append('<text x="%d" y="%.1f" style="fill:%s;font-size:32px;font-weight:700">%d of %d</text>' % (xr, cy + rowh / 2 + 11, FG, good, N))
    return svg(W, H, g, 'Queries that ran correctly, by provider and kind')


slide1 = '''<section class="slide" id="s1"><div class="in">
  <h2>%d EF Core providers: how many of the %d queries ran</h2>
  <p class="tiny">Same LINQ, same data, one provider each · amber = the provider threw, got it wrong, or took over 60 s</p>
  %s
  <p class="tiny foot">Cell = queries that ran correctly / queries of that kind · "correctly" = the same result as the other providers · reasons on slide 5</p>
</div></section>''' % (len(ORDER), N, coverage())

# ---------------------------------------------------------------------------------------------------------------- slide 2
def draw_bars(data, label, word, sub, W=790, L=190, rowh=54, fonts=(24, 18, 22)):
    """Horizontal bars, 100% = MongoDB. data: sorted [(provider / MongoDB, provider, count or text)]; sub(provider, n) is the grey line."""
    steps = (.05, .1, .2, .5, 1, 2, 5, 10, 20, 50, 100)
    vals = [d[0] for d in data] + [1]
    below = max([t for t in steps if t <= min(vals)] or [steps[0]])
    above = min([t for t in steps if t >= max(vals)] or [steps[-1]])
    lo, hi = math.log(below), math.log(above)
    ticks = [t for t in steps if below <= t <= above and (W >= 600 or t in (.1, .5, 1, 5, 10, 100))]   # fewer labels on a narrow chart
    R, Tp, B = 70, 8, 44
    G = 64 if min(vals) < 1 else 0             # room for the number beside a bar that goes left
    H = Tp + rowh * len(data) + B
    pw = W - L - G - R
    x = lambda v: L + G + pw * (math.log(min(max(v, math.exp(lo)), math.exp(hi))) - lo) / (hi - lo)
    shown = [1]
    for t in ticks:
        if all(abs(x(t) - x(s)) >= 72 for s in shown):
            shown.append(t)
    g = []
    for t in ticks:
        g.append('<line x1="%.1f" x2="%.1f" y1="%d" y2="%d" stroke="%s" stroke-width="2"/>' % (x(t), x(t), Tp, H - B, GRID))
        if t in shown:
            g.append('<text x="%.1f" y="%d" text-anchor="middle" style="fill:%s;font-size:20px">%d%%</text>' % (x(t), H - B + 28, DIM, round(t * 100)))
    for i, (v, p, n) in enumerate(data):
        cy = Tp + rowh * i + rowh / 2
        lead = v > 1                     # MongoDB is ahead
        d = 'M%.1f %.1f H%.1f V%.1f H%.1f z' % (x(1), cy - 12, x(v), cy + 12, x(1))
        g.append('<text x="%d" y="%.1f" text-anchor="end" style="fill:%s;font-size:%dpx">%s</text>' % (L - 14, cy + 1, FG, fonts[0], NAMES[p]))
        g.append('<text x="%d" y="%.1f" text-anchor="end" style="fill:%s;font-size:%dpx">%s</text>' % (L - 14, cy + 21, DIM, fonts[1], esc(sub(p, n))))
        g.append('<path d="%s" fill="%s" class="m"%s/>' % (d, MONGO if lead else OTHER, tip(
            '%s: %s of MongoDB\'s %s (%s; %s is %s %s)' % (
                NAMES[p], '%.0f%%' % (v * 100), label.lower(), sub(p, n), 'MongoDB' if lead else NAMES[p], times(v if lead else 1 / v), word))))
        tx = x(v) + 8 if lead else x(v) - 8
        g.append('<text x="%.1f" y="%.1f" text-anchor="%s" style="fill:%s;font-size:%dpx">%s</text>' % (tx, cy + 8, 'start' if lead else 'end', FG, fonts[2], times(v if lead else 1 / v)))
    g.append('<line x1="%.1f" x2="%.1f" y1="%d" y2="%d" stroke="%s" stroke-width="2" stroke-dasharray="8 6"/>' % (x(1), x(1), Tp - 4, H - B, FG))
    return svg(W, H, g, '%s by provider, relative to MongoDB' % label)


def provider_bars(metric, unit_fmt, label, word):
    data = sorted(((geo([v for v, _ in versus(p, metric)]), p, len(versus(p, metric))) for p in OTHERS if versus(p, metric)))
    return draw_bars(data, label, word, lambda p, n: '%d queries ran' % n), data


t_svg, t_data = provider_bars('ms', ms, 'Execution time', 'faster')
m_svg, m_data = provider_bars('kb', kb, 'Memory allocated', 'less')
legend = '<div class="legend"><span><i style="background:%s"></i>MongoDB is ahead (bar to the right)</span><span><i style="background:%s"></i>the other provider is ahead (bar to the left)</span></div>' % (MONGO, OTHER)
t_ahead = [d for d in t_data if d[0] < 1]

slide2 = '''<section class="slide" id="s2"><div class="in">
  <h2>The typical query, against MongoDB</h2>
  %s
  <div class="two">
    <div class="r"><div class="lbl">Execution time</div><p class="tiny">100%% = MongoDB's time · geometric mean over the queries both ran correctly</p>%s</div>
    <div class="r"><div class="lbl">Memory allocated</div><p class="tiny">same queries, same scale</p>%s</div>
  </div>
  <p class="tiny foot">Each number says how many times the leader is ahead · log scale · a provider's bar covers only the queries it ran, so compare bars with their query counts%s</p>
</div></section>''' % (legend, t_svg, m_svg, ''.join(' · %s: not timed' % NAMES[p] for p in untimed))

# ---------------------------------------------------------------------------------------------------------------- slide 3
def heat():
    tiers = sorted(TIERS, key=lambda t: list(TIERS).index(t))
    W, L, Tp, rowh = 1640, 230, 72, 55
    colw = (W - L) / len(OTHERS)
    H = Tp + rowh * len(tiers) + 8
    g = []
    for j, p in enumerate(OTHERS):
        words = NAMES[p].split(' ', 1)
        for k, word in enumerate(words):
            g.append('<text x="%.1f" y="%d" text-anchor="middle" style="fill:%s;font-size:21px">%s</text>' % (
                L + j * colw + colw / 2, Tp - 16 - 24 * (len(words) - 1 - k), FG, word))
    for i, t in enumerate(tiers):
        cy = Tp + rowh * i
        members = [s for s in shapes if tier_of[s] == t]
        g.append('<text x="%d" y="%.1f" text-anchor="end" style="fill:%s;font-size:24px">%s <tspan style="fill:%s">%d</tspan></text>' % (
            L - 16, cy + rowh / 2 + 8, FG, TIERS[t], DIM, len(members)))
        for j, p in enumerate(OTHERS):
            v = versus(p, 'ms', members)
            x = L + j * colw
            if not v:
                g.append('<rect x="%.1f" y="%.1f" width="%.1f" height="%d" rx="6" fill="%s"/>' % (x + 3, cy + 3, colw - 6, rowh - 6, PANEL))
                g.append('<text x="%.1f" y="%.1f" text-anchor="middle" style="fill:%s;font-size:22px">%s</text>' % (
                    x + colw / 2, cy + rowh / 2 + 8, DIM, 'not timed' if any(ran(p, s) for s in members) else 'none ran'))
                continue
            gm = geo([a for a, _ in v])
            lead = gm > 1
            strength = min(1, abs(math.log(gm)) / math.log(8))     # 8x on the log scale is the full colour
            g.append('<rect x="%.1f" y="%.1f" width="%.1f" height="%d" rx="6" fill="%s"/>' % (x + 3, cy + 3, colw - 6, rowh - 6, PANEL))
            g.append('<rect x="%.1f" y="%.1f" width="%.1f" height="%d" rx="6" fill="%s" fill-opacity="%.2f" class="m"%s/>' % (
                x + 3, cy + 3, colw - 6, rowh - 6, MONGO if lead else OTHER, .12 + .6 * strength, tip(
                    '%s, %s: %d of %d queries ran · %s is %s %s on them (geometric mean)' % (
                        NAMES[p], TIERS[t], len(v), len(members), 'MongoDB' if lead else NAMES[p], times(gm if lead else 1 / gm), 'faster'))))
            partial = '' if len(v) == len(members) else ' <tspan style="fill:%s;font-size:17px">%d/%d</tspan>' % (DIM, len(v), len(members))
            g.append('<text x="%.1f" y="%.1f" text-anchor="middle" style="fill:%s;font-size:25px;pointer-events:none">%s%s</text>' % (
                x + colw / 2, cy + rowh / 2 + 9, FG, times(gm if lead else 1 / gm), partial))
    return svg(W, H, g, 'Time relative to MongoDB, by provider and kind of query')


slide3 = '''<section class="slide" id="s3"><div class="in">
  <h2>Where each provider is ahead of MongoDB, and where it is not</h2>
  <div class="legend"><span><i style="background:%s"></i>MongoDB is faster</span><span><i style="background:%s"></i>the other provider is faster</span><span class="dim">number = how many times faster the leader is · small grey n/m = only n of the m queries ran</span></div>
  %s
  <p class="tiny foot">Geometric mean of the time ratio over the queries of each kind that MongoDB and the provider both ran correctly · colour deepens up to 8×</p>
</div></section>''' % (MONGO, OTHER, heat())

# ---------------------------------------------------------------------------------------------------------------- slide 4
VAR = ['Mongo', 'Postgres', 'PostgresJson']
orders = sorted((s for s in shapes if all(ok(p, s) for p in VAR)), key=lambda s: cell[('Postgres', s)]['ms'] / cell[('Mongo', s)]['ms'])
g_tables = geo([cell[('Mongo', s)]['ms'] / cell[('Postgres', s)]['ms'] for s in orders])
g_json = geo([cell[('Mongo', s)]['ms'] / cell[('PostgresJson', s)]['ms'] for s in orders])


def dot_plot():
    W, L, R, Tp, B, rowh = 1640, 380, 30, 12, 50, 36
    H = Tp + rowh * len(orders) + B
    allv = [cell[(p, s)]['ms'] for s in orders for p in VAR]
    lo, hi = math.log(min(allv) * .8), math.log(max(allv) * 1.25)
    pw = W - L - R
    x = lambda v: L + pw * (math.log(v) - lo) / (hi - lo)
    g = []
    for t in (1, 2, 5, 10, 20, 50, 100, 200, 500):
        if math.exp(lo) <= t <= math.exp(hi):
            g.append('<line x1="%.1f" x2="%.1f" y1="%d" y2="%d" stroke="%s" stroke-width="2"/>' % (x(t), x(t), Tp, H - B, GRID))
            g.append('<text x="%.1f" y="%d" text-anchor="middle" style="fill:%s;font-size:22px">%d ms</text>' % (x(t), H - B + 30, DIM, t))
    for i, s in enumerate(orders):
        cy = Tp + rowh * i + rowh / 2
        vals = [cell[(p, s)]['ms'] for p in VAR]
        g.append('<text x="%d" y="%.1f" text-anchor="end" style="fill:%s;font-size:23px">%s</text>' % (L - 16, cy + 8, FG, esc(s)))
        g.append('<line x1="%.1f" x2="%.1f" y1="%.1f" y2="%.1f" stroke="%s" stroke-width="2"/>' % (x(min(vals)), x(max(vals)), cy, cy, DIM))
        t = '%s: Mongo %s · Postgres tables %s · Postgres jsonb %s' % (s, ms(vals[0]), ms(vals[1]), ms(vals[2]))
        # a 2px surface ring keeps overlapping markers apart; shape repeats the colour for readers who cannot tell the hues apart
        g.append('<circle cx="%.1f" cy="%.1f" r="8" fill="%s" stroke="%s" stroke-width="2" class="m"%s/>' % (x(vals[0]), cy, MONGO, BG, tip(t)))
        g.append('<path d="M%.1f %.1f l11 11 l-11 11 l-11 -11 z" fill="%s" stroke="%s" stroke-width="2" class="m"%s/>' % (x(vals[1]), cy - 11, OTHER, BG, tip(t)))
        g.append('<rect x="%.1f" y="%.1f" width="13" height="13" rx="2" fill="%s" stroke="%s" stroke-width="2" class="m"%s/>' % (x(vals[2]) - 6.5, cy - 6.5, JSON, BG, tip(t)))
    return svg(W, H, g, 'Order queries, time per database')


def key(color, shape, text):
    mark = {'c': '<svg width="20" height="20"><circle cx="10" cy="10" r="8" fill="%s"/></svg>',
            'd': '<svg width="20" height="20"><path d="M10 1 l9 9 l-9 9 l-9 -9 z" fill="%s"/></svg>',
            's': '<svg width="20" height="20"><rect x="2" y="2" width="16" height="16" rx="2" fill="%s"/></svg>'}[shape] % color
    return '<span>%s%s</span>' % (mark, text)


slide4 = '''<section class="slide" id="s4"><div class="in">
  <h2>Over a document graph, MongoDB and PostgreSQL trade blows</h2>
  <div class="legend">%s%s%s</div>
  %s
  <p class="tiny foot">%d queries over Order and its owned types · mean time per query, log scale · top: PostgreSQL furthest ahead, bottom: furthest behind · hover a row</p>
</div></section>''' % (
    key(MONGO, 'c', 'MongoDB'), key(OTHER, 'd', 'PostgreSQL, owned types as tables'), key(JSON, 's', 'PostgreSQL, owned types as jsonb'),
    dot_plot(), len(orders))

# ---------------------------------------------------------------------------------------------------------------- slide 5
def reason(r):
    d, s = r['detail'], r['status']
    if s == 'timeout':
        m = re.search(r'finished after (\d+)s', d)
        return 'over 60 s' + (' (took %ss)' % m.group(1) if m else '')
    if s == 'wrong-result':
        return 'wrong result'
    if s == 'unavailable':
        return 'could not set up'
    if s == 'bench-failed':
        return 'failed while timed'
    if 'Command Timeout' in d:
        return 'command timeout (30 s)'
    if 'could not be translated' in d:
        if 'GroupBy(' in d: return 'GroupBy not translated'
        if '.Join(' in d: return 'join / reference Include not translated'
        return 'LINQ not translated'
    if 'Including navigation' in d:
        return 'collection Include not supported'
    if 'BadRequest' in d:
        return 'rejected by the server (400)'
    return d.split(':')[0]


failed = [r for r in rows if r['status'] not in ('ok', 'not-applicable', 'not-timed')]
by_provider = collections.defaultdict(lambda: collections.defaultdict(list))
for r in failed:
    by_provider[r['provider']][reason(r)].append(r['shape'])


def failure_cards():
    out = []
    for p in ORDER + ['PostgresJson']:
        if p not in by_provider:
            continue
        reasons = sorted(by_provider[p].items(), key=lambda kv: -len(kv[1]))
        n = sum(len(v) for _, v in reasons)
        lines = []
        for why, names in reasons[:6]:
            shown = ', '.join(names[:3]) + (', …' if len(names) > 3 else '')
            lines.append('<p><b>%d</b> %s <span class="dim">%s</span></p>' % (len(names), esc(why), esc(shown)))
        if len(reasons) > 6:
            lines.append('<p class="dim">+ %d more kinds of failure</p>' % (len(reasons) - 6))
        out.append('<div class="card"><div class="cname">%s <span class="dim">%d did not run</span></div>%s</div>' % (NAMES[p], n, ''.join(lines)))
    clean = [NAMES[p] for p in ORDER if p not in by_provider]
    return ''.join(out), clean


cards, clean = failure_cards()
slide5 = '''<section class="slide" id="s5"><div class="in">
  <h2>What did not run, and why</h2>
  <p class="tiny">Every failure is recorded with the provider's own message (the table below, and failures.csv) · none of them is averaged into a bar</p>
  <div class="cards">%s</div>
  <p class="tiny foot">%s ran every query · counts are queries · names are examples</p>
</div></section>''' % (cards, ', '.join(clean) if clean else 'No provider')

# ---------------------------------------------------------------------------------------------------------------- slide 6
arows = []
if len(sys.argv) > 3:
    arows = list(csv.DictReader(open(sys.argv[3], encoding='utf-8')))
    for r in arows:
        r['ms'] = float(r['ms']) if r.get('ms') else None
acell = {(r['provider'], r['operation']): r for r in arows}
OPS = list(dict.fromkeys(r['operation'] for r in arows))
aok = lambda p, o: (p, o) in acell and acell[(p, o)]['status'] == 'ok' and acell[(p, o)]['ms']


def async_panel(op):
    data = sorted((acell[(p, op)]['ms'] / acell[('Mongo', op)]['ms'], p, acell[(p, op)]['ms'])
                  for p in OTHERS if aok(p, op) and aok('Mongo', op))
    failed = [NAMES[p] for p in OTHERS if (p, op) in acell and not aok(p, op)]
    note = ('<p class="tiny" style="font-size:22px">did not run: %s</p>' % ', '.join(failed)) if failed else ''
    chart = draw_bars(data, 'Time, ' + op, 'faster', lambda p, ms_: ms(ms_), W=540, L=175, rowh=62, fonts=(22, 18, 21))
    return '<div class="r"><div class="lbl" style="font-size:24px">%s</div><p class="tiny" style="font-size:22px">MongoDB: %s</p>%s%s</div>' % (
        op, ms(acell[('Mongo', op)]['ms']), chart, note)


slide6 = '''<section class="slide" id="s6"><div class="in">
  <h2>The same, with ToListAsync</h2>
  %s
  <div class="three">%s</div>
  <p class="tiny foot">Async: what most applications call, and the only form Couchbase accepts · 100%% = MongoDB's time · %d providers ran all three</p>
</div></section>''' % (legend, ''.join(async_panel(op) for op in OPS), len([p for p in ORDER if all(aok(p, o) for o in OPS)])) if arows else ''

# ---------------------------------------------------------------------------------------------------------------- page
table = ['<table><thead><tr><th>Query</th><th>Kind</th>%s</tr></thead><tbody>' % ''.join('<th>%s ms</th>' % NAMES[p] for p in ORDER + ['PostgresJson'])]
for s in shapes:
    tds = []
    for p in ORDER + ['PostgresJson']:
        r = cell.get((p, s))
        if r is None or r['status'] == 'not-applicable': tds.append('<td></td>')
        elif r['status'] == 'ok': tds.append('<td>%.2f</td>' % r['ms'])
        elif r['status'] == 'not-timed': tds.append('<td class="dim">not timed</td>')
        else: tds.append('<td class="bad" title="%s">%s</td>' % (esc(r['detail'], quote=True), esc(reason(r))))
    table.append('<tr><td>%s</td><td>%s</td>%s</tr>' % (esc(s), tier_of[s], ''.join(tds)))
table.append('</tbody></table>')

page = '''<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><title>EF Core query benchmarks: MongoDB against other EF Core providers</title>
<meta name="viewport" content="width=device-width, initial-scale=1">
<style>
  :root { --bg:%(BG)s; --fg:%(FG)s; --dim:%(DIM)s; --accent:#00ed64; --panel:%(PANEL)s; }
  * { box-sizing: border-box; }
  html, body { margin: 0; overflow-x: hidden; background: #000; font-family: "Segoe UI", system-ui, -apple-system, Helvetica, Arial, sans-serif; color: var(--fg); }
  #deck { display: flex; flex-direction: column; align-items: center; gap: 24px; padding: 24px 0 8px; }
  .slide { width: 1920px; height: 1080px; background: var(--bg); position: relative; overflow: hidden; flex: none; }
  .slide .in { position: absolute; inset: 0; padding: 56px 140px 44px; display: flex; flex-direction: column; gap: 22px; font-size: 44px; }
  h2 { margin: 0; font-size: 52px; font-weight: 600; color: var(--accent); }
  .tiny { font-size: 28px; color: var(--dim); margin: 0; }
  .foot { text-align: center; margin-top: auto; font-size: 26px; }
  .lbl { font-size: 28px; color: var(--dim); text-transform: uppercase; letter-spacing: .08em; margin-bottom: 8px; }
  .two { display: grid; grid-template-columns: 1fr 1fr; gap: 60px; align-items: start; }
  .two svg { width: 100%%; height: auto; display: block; margin-top: 14px; }
  .in > svg { width: 100%%; height: auto; display: block; }
  .three { display: grid; grid-template-columns: 1fr 1fr 1fr; gap: 36px; align-items: start; }
  .three svg { width: 100%%; height: auto; display: block; margin-top: 10px; }
  .legend { display: flex; gap: 44px; font-size: 26px; color: var(--fg); align-items: center; flex-wrap: wrap; }
  .legend span { display: inline-flex; align-items: center; gap: 12px; }
  .legend i { display: inline-block; width: 18px; height: 18px; border-radius: 4px; flex: none; }
  .cards { display: grid; grid-template-columns: 1fr 1fr; gap: 22px 30px; align-content: start; }
  .card { background: var(--panel); border-radius: 10px; padding: 16px 22px; }
  .cname { font-size: 32px; font-weight: 600; margin-bottom: 6px; }
  .card p { font-size: 22px; line-height: 1.35; margin: 0; }
  .card b { display: inline-block; min-width: 34px; color: %(WARN)s; }
  .dim { color: var(--dim); font-weight: 400; }
  .m:hover { filter: brightness(1.25); }
  #tip { position: fixed; pointer-events: none; background: #000; color: var(--fg); border: 1px solid var(--dim); border-radius: 6px; padding: 6px 10px;
         font-size: 14px; max-width: 380px; display: none; z-index: 9; }
  details { max-width: 1500px; margin: 8px auto 40px; padding: 0 16px; color: var(--fg); }
  summary { cursor: pointer; color: var(--dim); }
  table { border-collapse: collapse; font-size: 12px; margin-top: 12px; width: 100%%; }
  th, td { text-align: right; padding: 3px 8px; border-bottom: 1px solid %(GRID)s; }
  th:first-child, td:first-child, th:nth-child(2), td:nth-child(2) { text-align: left; }
  td.bad { color: %(WARN)s; text-align: left; font-size: 11px; }
  body.single #deck { padding: 0; gap: 0; } body.single details { display: none; }
  @media (forced-colors: active) { .m { stroke: CanvasText; stroke-width: 1px; } }
</style></head>
<body><div id="deck">
%(slides)s
</div>
<details><summary>Data table: mean time in ms per query; amber = did not run (hover for the provider's message)</summary>%(table)s</details>
<div id="tip"></div>
<script>
  // #s1 .. #s6: one slide at full size (for screenshots). Otherwise every slide, scaled to the window.
  const hash = location.hash.slice(1), slides = [...document.querySelectorAll('.slide')];
  if (hash) { document.body.classList.add('single'); slides.forEach(s => s.style.display = s.id === hash ? '' : 'none'); }
  else { const fit = () => { const z = Math.min(1, innerWidth / 1920); slides.forEach(s => s.style.zoom = z); }; fit(); addEventListener('resize', fit); }
  const tip = document.getElementById('tip');
  document.addEventListener('mousemove', e => {
    const t = e.target.closest('[data-tip]');
    if (!t) { tip.style.display = 'none'; return; }
    tip.textContent = t.dataset.tip; tip.style.display = 'block';
    tip.style.left = Math.min(e.clientX + 14, innerWidth - 400) + 'px'; tip.style.top = (e.clientY + 14) + 'px';
  });
</script></body></html>
''' % dict(BG=BG, FG=FG, DIM=DIM, PANEL=PANEL, GRID=GRID, WARN=WARN, slides='\n\n'.join(x for x in [slide1, slide2, slide3, slide4, slide5, slide6] if x), table=''.join(table))

open(sys.argv[2], 'w', encoding='utf-8').write(page)

print('ran:', {p: sum(ran(p, s) for s in shapes) for p in ORDER}, 'of', N)
print('time vs Mongo (geo mean, n):', [(NAMES[p], round(v, 2), n) for v, p, n in t_data])
print('memory vs Mongo:', [(NAMES[p], round(v, 2), n) for v, p, n in m_data])
print('orders gm Mongo/PG tables %.3f jsonb %.3f (%d)' % (g_tables, g_json, len(orders)))
