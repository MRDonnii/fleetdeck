import test from 'node:test';
import assert from 'node:assert/strict';
import { GLAS_OPEN_KEY, fleetStatus, parseOpen, readOpen, toggleOpen, writeOpen } from '../src/design/glasNav.ts';

test('grupperne er lukkede som standard, og ugyldige værdier ignoreres', () => {
  assert.deepEqual(parseOpen(null), []);
  assert.deepEqual(parseOpen('ikke json'), []);
  assert.deepEqual(parseOpen('{"a":1}'), []);
  assert.deepEqual(parseOpen('["maskiner",3]'), ['maskiner']);
});

test('en gruppe foldes ud og ind og huskes', () => {
  const box = new Map<string, string>();
  const storage = { getItem: (k: string) => box.get(k) ?? null, setItem: (k: string, v: string) => { box.set(k, v); } };
  const open = toggleOpen([], 'system');
  writeOpen(storage, open);
  assert.ok(box.has(GLAS_OPEN_KEY));
  assert.deepEqual(readOpen(storage), ['system']);
  assert.deepEqual(toggleOpen(readOpen(storage), 'system'), []);
});

test('uden adgang til lageret fejler menuen ikke', () => {
  assert.deepEqual(readOpen(undefined), []);
  assert.deepEqual(readOpen({ getItem: () => { throw new Error('nej'); } }), []);
  assert.doesNotThrow(() => writeOpen({ setItem: () => { throw new Error('nej'); } }, ['a']));
});

test('statuskortet: advarsler går forud for opdateringer, og kvitterede og info tæller ikke', () => {
  const machines = [{ online: true }, { online: true }, { online: false }];
  const ok = fleetStatus({ machines, alerts: [{ severity: 'info' }, { severity: 'critical', acknowledged: '2026-01-01' }], upgrades: 0 });
  assert.equal(ok.title, '2 af 3 online');
  assert.equal(ok.tone, 'ok');
  assert.equal(ok.to, '/maskiner');
  assert.equal(fleetStatus({ machines, alerts: [], upgrades: 1 }).text, '1 opdatering klar');
  const warn = fleetStatus({ machines, alerts: [{ severity: 'warning' }], upgrades: 4 });
  assert.deepEqual([warn.tone, warn.text, warn.to], ['warn', '1 advarsel', '/helbred']);
  assert.equal(fleetStatus({ machines, alerts: [{ severity: 'critical' }, { severity: 'warning' }], upgrades: 0 }).tone, 'bad');
  assert.deepEqual([fleetStatus({ machines: [], alerts: [], upgrades: 0 }).fill, fleetStatus({ machines: [], alerts: [], upgrades: 0 }).centre], [0, '–']);
});
