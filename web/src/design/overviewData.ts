// Oversigten i Glas: ren logik uden React, så den kan testes med node (tests/overviewData.test.ts).
// Alt regnes ud fra det, serveren allerede sender (/api/dashboard og /api/machines/{id}/metrics). Mangler en måling, vises den ikke.

export type Tone = 'ok' | 'warn' | 'bad' | 'off';
interface Machine { online: boolean; healthState: string; alerts: number; cpu?: number | null; ram?: number | null; disk?: number | null }

/** Samme regler som kortene på den almindelige oversigt. */
export const toneOf = (m: Machine): Tone => (!m.online ? 'off' : m.healthState === 'critical' ? 'bad' : m.healthState === 'warning' || m.alerts ? 'warn' : 'ok');

export const TONES: { key: Tone; label: string }[] = [
  { key: 'ok', label: 'Kører fint' }, { key: 'warn', label: 'Kræver et kig' }, { key: 'bad', label: 'Kritisk' }, { key: 'off', label: 'Offline' },
];
export const coverage = (machines: Machine[]) => TONES.map((t) => ({ ...t, n: machines.filter((m) => toneOf(m) === t.key).length }));

/** Hvor meget der er brugt, før det er højt (orange) og kritisk (rødt). */
const LIMITS = { cpu: [75, 92], ram: [80, 90], disk: [75, 85] } as const;
export type Load = keyof typeof LIMITS;
export const LOAD_NAME: Record<Load, string> = { cpu: 'CPU', ram: 'RAM', disk: 'Disk' };
export const loadTone = (key: Load, v: number): 'ok' | 'warn' | 'bad' => (v > LIMITS[key][1] ? 'bad' : v > LIMITS[key][0] ? 'warn' : 'ok');

/** Det, der er tættest på sin grænse (til ringen). Ingen målinger: undefined. */
export function tightest(m: Machine): { key: Load; value: number; tone: 'ok' | 'warn' | 'bad' } | undefined {
  if (!m.online) return undefined;
  let best: { key: Load; value: number; score: number } | undefined;
  for (const key of ['disk', 'ram', 'cpu'] as Load[]) {
    const value = m[key];
    if (value == null) continue;
    const score = value / LIMITS[key][1];
    if (!best || score > best.score) best = { key, value, score };
  }
  return best && { key: best.key, value: best.value, tone: loadTone(best.key, best.value) };
}

export interface Sample { t: number; v: number }
/** Målingerne for ét felt i tidsrækkefølge, uden huller. */
export function samples<T extends { ts: string }>(rows: T[], field: keyof T): Sample[] {
  return rows.flatMap((r) => {
    const v = r[field];
    const t = Date.parse(/[zZ]|[+-]\d\d:\d\d$/.test(r.ts) ? r.ts : `${r.ts}Z`);
    return typeof v === 'number' && Number.isFinite(v) && Number.isFinite(t) ? [{ t, v }] : [];
  });
}
export const range = (s: Sample[]): { min: number; max: number } | undefined =>
  (s.length ? { min: Math.min(...s.map((x) => x.v)), max: Math.max(...s.map((x) => x.v)) } : undefined);

/** En SVG-sti i et felt på w × h. Skalaen er målingernes egen (mindst `span` bred), og linjen brydes, hvor der mangler målinger. */
export function curve(s: Sample[], w: number, h: number, span = 10, pad = 3): string {
  if (s.length < 2) return '';
  const r = range(s)!;
  const mid = (r.min + r.max) / 2, half = Math.max(span, r.max - r.min) / 2;
  const t0 = s[0].t, dt = s[s.length - 1].t - t0 || 1;
  const steps = s.slice(1).map((x, i) => x.t - s[i].t).sort((a, b) => a - b);
  const hole = Math.max(20 * 60_000, steps[steps.length >> 1] * 3);
  return s.map((x, i) => {
    const px = ((x.t - t0) / dt) * w, py = pad + (1 - (x.v - mid + half) / (2 * half)) * (h - 2 * pad);
    return `${i === 0 || x.t - s[i - 1].t > hole ? 'M' : 'L'}${px.toFixed(1)} ${py.toFixed(1)}`;
  }).join('');
}

export const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;
