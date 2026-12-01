import test from 'node:test';
import assert from 'node:assert/strict';
import { coverage, curve, loadTone, samples, tightest, toneOf } from '../src/design/overviewData.ts';

const m = (o: object = {}) => ({ online: true, healthState: 'ok', alerts: 0, cpu: 10, ram: 40, disk: 50, ...o });

test('tilstanden følger de samme regler som de almindelige kort', () => {
  assert.equal(toneOf(m()), 'ok');
  assert.equal(toneOf(m({ alerts: 1 })), 'warn');
  assert.equal(toneOf(m({ healthState: 'critical' })), 'bad');
  assert.equal(toneOf(m({ healthState: 'critical', online: false })), 'off');
  assert.deepEqual(coverage([m(), m({ online: false }), m()]).map((x) => x.n), [2, 0, 0, 1]);
});

test('ringen viser det, der er tættest på sin grænse, og aldrig noget for en slukket maskine', () => {
  assert.deepEqual(tightest(m({ disk: 93 })), { key: 'disk', value: 93, tone: 'bad' });
  assert.equal(tightest(m({ ram: 85 }))?.tone, 'warn');
  assert.equal(tightest(m({ online: false })), undefined);
  assert.equal(tightest(m({ cpu: null, ram: null, disk: null })), undefined);
  assert.equal(loadTone('cpu', 50), 'ok');
});

test('kurven bruger kun rigtige målinger og brydes ved huller', () => {
  const at = (min: number, cpu: number | null) => ({ ts: new Date(Date.UTC(2026, 11, 1, 0, min)).toISOString(), cpu });
  const s = samples([at(0, 10), at(5, null), at(10, 20), at(15, 30), at(240, 12)], 'cpu');
  assert.equal(s.length, 4);
  const d = curve(s, 100, 40);
  assert.equal(d.match(/M/g)?.length, 2);
  assert.ok(!/NaN|Infinity/.test(d));
  assert.equal(curve(s.slice(0, 1), 100, 40), '');
  assert.equal(samples([{ ts: '2026-12-01T10:00:00', cpu: 1 }], 'cpu')[0].t, Date.UTC(2026, 11, 1, 10));
});
