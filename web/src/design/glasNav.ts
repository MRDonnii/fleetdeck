// Glasmenuen (stilarten Glas): ren logik uden React, så den kan testes med node (tests/glasNav.test.ts).
// Siderne, rettighederne og tallene kommer fra nav.ts som i de andre menuer.

/** Hvilke grupper der er foldet ud. Alle er lukkede som standard, og valget huskes pr. browser. */
export const GLAS_OPEN_KEY = 'fleetdeck.glas.open';

export function parseOpen(raw: string | null | undefined): string[] {
  try {
    const v: unknown = JSON.parse(raw ?? '[]');
    return Array.isArray(v) ? v.filter((x): x is string => typeof x === 'string') : [];
  } catch { return []; }
}

export const readOpen = (storage: Pick<Storage, 'getItem'> | undefined): string[] => {
  try { return parseOpen(storage?.getItem(GLAS_OPEN_KEY)); } catch { return []; }
};
export const writeOpen = (storage: Pick<Storage, 'setItem'> | undefined, open: string[]): void => {
  try { storage?.setItem(GLAS_OPEN_KEY, JSON.stringify(open)); } catch { /* huskes så bare ikke */ }
};
export const toggleOpen = (open: string[], key: string) => (open.includes(key) ? open.filter((k) => k !== key) : [...open, key]);

export interface FleetInput { machines: { online: boolean }[]; alerts: { severity: string; acknowledged?: unknown }[]; upgrades: number }
export interface FleetStatus { title: string; text: string; centre: string; fill: number; tone: 'ok' | 'info' | 'warn' | 'bad'; to: string }

/** Statuskortet nederst i menuen: hvor mange maskiner der er online, og det vigtigste at vide lige nu (advarsler før opdateringer). */
export function fleetStatus({ machines, alerts, upgrades }: FleetInput): FleetStatus {
  const total = machines.length;
  const online = machines.filter((m) => m.online).length;
  const open = alerts.filter((a) => a.severity !== 'info' && !a.acknowledged);
  const base = { title: total ? `${online} af ${total} online` : 'Ingen maskiner', centre: total ? String(online) : '–', fill: total ? online / total : 0 };
  if (open.length) {
    return { ...base, text: open.length === 1 ? '1 advarsel' : `${open.length} advarsler`, tone: open.some((a) => a.severity === 'critical') ? 'bad' : 'warn', to: '/helbred' };
  }
  if (upgrades > 0) return { ...base, text: upgrades === 1 ? '1 opdatering klar' : `${upgrades} opdateringer klar`, tone: 'info', to: '/opdateringer' };
  return { ...base, text: total ? 'Ingen advarsler' : 'Tilføj den første', tone: 'ok', to: '/maskiner' };
}
