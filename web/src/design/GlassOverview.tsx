import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import { useQuery } from '@tanstack/react-query';
import { Badge, Button, SegmentedControl } from '@mantine/core';
import { IconAlertTriangle, IconChevronRight, IconClock, IconCpu, IconDatabase, IconDeviceDesktop, IconDeviceDesktopCheck, IconDownload, IconListCheck, IconPlus, IconStack2, IconTemperature, IconUser } from '@tabler/icons-react';
import { get, post, useAction } from '../api';
import { presence } from '../format';
import type { AlertRow, Dashboard, MachineRow, Metric } from '../types';
import { PowerCountdown, RunningLine, useNow } from './activity';
import { KIND, KindIcon, kindOf, type Kind } from './platform';
import { ConnectButton } from './remote';
import { askUpdateAll, type UpdateMode } from './updateAll';
import { LOAD_NAME, coverage, curve, loadTone, plural, range, samples, tightest, toneOf, type Load, type Tone } from './overviewData';

type Week = { day: string; ok: number; failed: number }[];
const NB = '\u00A0';
const HOURS = 12;
const LOADS: { key: Load; Icon: typeof IconCpu }[] = [{ key: 'cpu', Icon: IconCpu }, { key: 'ram', Icon: IconStack2 }, { key: 'disk', Icon: IconDatabase }];
const TONE_TEXT: Record<Tone, string> = { ok: 'Kører fint', warn: 'Kræver et kig', bad: 'Kritisk', off: 'Offline' };

const uptime = (h?: number | null) => {
  if (h == null) return null;
  const d = Math.floor(h / 24), t = Math.floor(h % 24), min = Math.round((h % 1) * 60);
  return d > 0 ? `${d} d ${t} t` : t > 0 ? `${t} t ${min} m` : `${min} m`;
};

const clockOf = (t: number) => new Date(t).toLocaleTimeString('da-DK', { hour: '2-digit', minute: '2-digit' });

/** Målingerne de seneste 12 timer. Agenten måler hvert 5. minut, så svaret genbruges i 5 minutter, også når siden ellers henter alt igen. */
const kept = new Map<number, { at: number; rows: Metric[] }>();
export function clearOverviewCache() {
  kept.clear();
}
function useMetrics(id: number | undefined) {
  return useQuery<Metric[]>({
    queryKey: ['overview-metrics', id], enabled: id !== undefined, refetchInterval: 5 * 60_000,
    queryFn: async () => {
      const old = kept.get(id!);
      if (old && Date.now() - old.at < 290_000) return old.rows;
      const rows = await get<Metric[]>(`/api/machines/${id}/metrics?hours=${HOURS}`);
      kept.set(id!, { at: Date.now(), rows });
      return rows;
    },
  });
}

/** Et tal, der ruller på plads. Skærmlæsere får bare tallet. */
function Rolling({ value }: { value: number }) {
  const [shown, setShown] = useState(0);
  useEffect(() => { const raf = requestAnimationFrame(() => setShown(value)); return () => cancelAnimationFrame(raf); }, [value]);
  const digits = String(Math.abs(shown)).padStart(String(Math.abs(value)).length, '0').split('');
  return (
    <span className="po-roll">
      <span className="po-sr">{value}</span>
      <span aria-hidden>{digits.map((d, i) => <i key={digits.length - i}><b style={{ translate: `0 ${-Number(d) * 10}%`, transitionDelay: `${i * 50}ms` }}>{[0, 1, 2, 3, 4, 5, 6, 7, 8, 9].map((n) => <u key={n}>{n}</u>)}</b></i>)}</span>
    </span>
  );
}

/** Små søjler. Højden er tallet i forhold til det største. */
function Bars({ data, label }: { data: { v: number; tone?: Tone; title: string }[]; label: string }) {
  const max = Math.max(1, ...data.map((x) => x.v));
  return <div className="po-bars" role="img" aria-label={label}>{data.slice(0, 14).map((x, i) => <i key={i} title={x.title} data-tone={x.tone} style={{ height: `${Math.max(9, (x.v / max) * 100)}%` }} />)}</div>;
}

function Spark({ d, w = 120, h = 30, tone, fill }: { d: string; w?: number; h?: number; tone?: string; fill?: boolean }) {
  return (
    <svg className="po-spark" data-tone={tone} viewBox={`0 0 ${w} ${h}`} preserveAspectRatio="none" aria-hidden>
      {fill && !d.includes('M', 1) && <path className="area" d={`${d}L${w} ${h}L0 ${h}Z`} />}
      <path className="glow" d={d} vectorEffect="non-scaling-stroke" /><path className="line" d={d} vectorEffect="non-scaling-stroke" />
    </svg>
  );
}

function Kpi({ to, icon, tint, label, value, of, sub, dot, children }: { to: string; icon: ReactNode; tint: string; label: string; value: number; of?: string; sub: string; dot?: Tone; children?: ReactNode }) {
  return (
    <Link to={to} className="po-card po-kpi">
      <span className="po-kpi-head"><span className="po-round" data-tint={tint}>{icon}</span><span>{label}</span></span>
      <span className="po-kpi-mid"><span className="po-kpi-value"><Rolling value={value} />{of && <small>{of}</small>}</span>{children}</span>
      <span className="po-kpi-sub">{dot && <i className="po-dot" data-tone={dot} />}<span>{sub}</span></span>
    </Link>
  );
}

function Ring({ m }: { m: MachineRow }) {
  const top = tightest(m);
  const v = top ? Math.round(top.value) : 0;
  return (
    <div className="po-ring" data-tone={top?.tone ?? 'off'} role="img" aria-label={top ? `${LOAD_NAME[top.key]} ${v} procent` : 'Ingen måling'}>
      <svg viewBox="0 0 100 100" aria-hidden><circle className="track" cx="50" cy="50" r="42" />
        {v > 0 && <circle className="value" cx="50" cy="50" r="42" pathLength={100} strokeDasharray={`${Math.min(100, v)} 100`} transform="rotate(-90 50 50)" />}</svg>
      <span aria-hidden><b>{top ? `${v}%` : '–'}</b><small>{top ? LOAD_NAME[top.key] : 'ingen måling'}</small></span>
    </div>
  );
}

function MachineCard({ m, isAdmin }: { m: MachineRow; isAdmin: boolean }) {
  const now = useNow(!!m.power);
  const kind = kindOf(m);
  const tone = toneOf(m);
  const { data: rows = [] } = useMetrics(m.online ? m.id : undefined);
  const d = useMemo(() => curve(samples(rows, 'cpu'), 120, 30), [rows]);
  const upgrade = useAction((mode: UpdateMode) => post('/api/machines/actions', { machineIds: [m.id], action: 'update_all', params: { mode } }), `Opdatering af ${m.name} er sat i gang`);
  const up = uptime(m.uptimeH);
  return (
    <article className="po-card po-m" data-offline={!m.online || undefined}>
      <header>
        <KindIcon kind={kind} distro={m.distro} size={38} />
        <div><Link to={`/maskiner/${m.id}${kind === 'unraid' ? '/unraid' : ''}`} className="po-link">{m.name}</Link>
          <small>{m.online ? [m.os, m.profile].filter(Boolean).join(' · ') : presence(m)}</small></div>
        <IconChevronRight size={16} className="po-go" aria-hidden />
      </header>
      <div className="po-m-body">
        <Ring m={m} />
        <dl>{LOADS.map(({ key, Icon }) => {
            const v = m.online ? m[key] : null;
            return <div key={key}><dt><Icon size={14} stroke={1.7} aria-hidden />{LOAD_NAME[key]}</dt><dd data-tone={v != null ? loadTone(key, v) : undefined}>{v != null ? <>{Math.round(v)}<small>{NB}%</small></> : '–'}</dd></div>;
        })}</dl>
      </div>
      <div className="po-chips">
        <span className="po-chip" data-tone={tone}><i className="po-dot" data-tone={tone} />{TONE_TEXT[tone]}</span>
        {m.power && <PowerCountdown m={m} now={now} />}
        {m.jobsActive > 0 && !m.running && <Badge size="sm" variant="light" tt="none">{m.jobsActive} job i kø</Badge>}
        {m.upgrades > 0 && <Badge size="sm" variant="light" color="orange" tt="none">{plural(m.upgrades, 'opdatering', 'opdateringer')}</Badge>}
        {m.alerts > 0 && <Badge size="sm" variant="light" color="red" tt="none">{plural(m.alerts, 'alarm', 'alarmer')}</Badge>}
        {!!m.headless && <Badge size="sm" variant="light" color="grape" tt="none" title="Browsere uden vindue (fx fra automatisering). Luk dem fra maskinens side under Strøm">{plural(m.headless, 'hovedløs browser', 'hovedløse browsere')}</Badge>}
      </div>
      <RunningLine m={m} />
      {m.online && <footer>
        <div className="po-facts">
          {up && <span title="Oppetid siden sidste genstart"><IconClock size={13} aria-hidden />{up}</span>}
          {m.temp != null && <span title="CPU-temperatur"><IconTemperature size={13} aria-hidden />{m.temp}{NB}°C</span>}
          {m.user && <span title="Logget ind"><IconUser size={13} aria-hidden />{m.user}</span>}
        </div>
        {d && <div className="po-foot-spark" title={`CPU de seneste ${HOURS} timer`}><Spark d={d} fill tone={tone === 'ok' ? undefined : tone} /></div>}
      </footer>}
      {isAdmin && <div className="po-actions">
        <Button size="xs" variant="light" leftSection={<IconDownload size={14} />} disabled={!m.online || !m.upgrades} loading={upgrade.isPending}
          onClick={() => askUpdateAll([m], (mode) => upgrade.mutate(mode))}>Opdatér{m.upgrades ? ` (${m.upgrades})` : ''}</Button>
        <ConnectButton id={m.id} name={m.name} remote={m.online ? m.remote : null} web={m.webUrl} size="xs" disabledLook compact />
      </div>}
    </article>
  );
}

function Machines({ machines, onAdd }: { machines: MachineRow[]; onAdd?: () => void }) {
  const [filter, setFilter] = useState<'all' | Kind>('all');
  const kinds = useMemo(() => [...new Set(machines.map(kindOf))], [machines]);
  const list = machines.filter((m) => filter === 'all' || kindOf(m) === filter)
    .sort((a, b) => Number(b.online) - Number(a.online) || b.alerts - a.alerts || a.name.localeCompare(b.name));
  return (
    <section aria-label="Maskiner">
      <div className="po-head">
        <h3>Maskiner <em>lige nu</em></h3>
        {kinds.length > 1 && <SegmentedControl size="xs" value={filter} onChange={(v) => setFilter(v as 'all' | Kind)} aria-label="Vis"
            data={[{ value: 'all', label: `Alle ${machines.length}` }, ...kinds.map((k) => ({ value: k, label: `${KIND[k].label} ${machines.filter((m) => kindOf(m) === k).length}` }))]} />}
        {onAdd && <Button size="xs" className="fd-primary" leftSection={<IconPlus size={15} />} onClick={onAdd}>Tilføj</Button>}
      </div>
      {list.length ? <div className="po-machines">{list.map((m) => <MachineCard key={m.id} m={m} isAdmin={!!onAdd} />)}</div>
        : <div className="po-card po-empty">Ingen maskiner endnu.</div>}
    </section>
  );
}

/** Det mørke panel: én maskine ad gangen med dens egne målinger. Skifter kun, når man vælger en anden. */
function Monitor({ machines }: { machines: MachineRow[] }) {
  const online = useMemo(() => machines.filter((m) => m.online).sort((a, b) => b.alerts - a.alerts || a.name.localeCompare(b.name)), [machines]);
  const [picked, setPicked] = useState<number>();
  const m = online.find((x) => x.id === picked) ?? online[0];
  const { data: rows, isLoading } = useMetrics(m?.id);
  const lanes = useMemo(() => [{ key: 'cpu' as const, label: 'CPU' }, { key: 'ram' as const, label: 'RAM' }].map((l) => {
    const s = samples(rows ?? [], l.key);
    return { ...l, d: curve(s, 300, 60, 12, 6), r: range(s), from: s[0]?.t, to: s[s.length - 1]?.t };
  }), [rows]);
  if (!m) return <section className="po-monitor" aria-label="Overvågning"><h3>Maskine under lup</h3><p>Ingen maskiner er online.</p></section>;
  const tone = toneOf(m);
  const read: [string, string, string | null, string][] = [
    ['cpu', 'CPU', m.cpu != null ? String(Math.round(m.cpu)) : null, '%'], ['ram', 'RAM', m.ram != null ? String(Math.round(m.ram)) : null, '%'],
    ['disk', 'Disk', m.disk != null ? String(Math.round(m.disk)) : null, '%'], ['temp', 'CPU-temp.', m.temp != null ? String(Math.round(m.temp)) : null, '°C'],
  ];
  const up = uptime(m.uptimeH);
  return (
    <section className="po-monitor" aria-label={`Målinger fra ${m.name}`}>
      <div className="po-mon-top"><div><small><i />Lige nu</small><h3>Maskine under <em>lup</em></h3></div>
        <span className="po-chip" data-tone={tone}><i className="po-dot" data-tone={tone} />{TONE_TEXT[tone]}</span></div>
      {online.length > 1 && <div className="po-tabs" role="group" aria-label="Vælg maskine">{online.map((x) => (
        <button key={x.id} type="button" aria-pressed={x.id === m.id} onClick={() => setPicked(x.id)}><i className="po-dot" data-tone={toneOf(x)} />{x.name}</button>))}</div>}
      <div className="po-mon-who"><span aria-hidden><IconDeviceDesktop size={18} stroke={1.7} /></span><div><strong>{m.name}</strong><small>{[m.os, m.user && `logget ind: ${m.user}`].filter(Boolean).join(' · ')}</small></div></div>
      <div className="po-screen" key={m.id}>
        {lanes.map((l) => (
          <div key={l.key} data-lane={l.key}>
            <small><b>{l.label}</b>{l.r && <span>{Math.round(l.r.min)} til {Math.round(l.r.max)}{NB}%</span>}</small>
            <div className="po-lane">{l.d ? <Spark d={l.d} w={300} h={60} tone={l.key} /> : <em>{isLoading ? 'Henter målinger' : 'Ingen målinger endnu'}</em>}</div>
          </div>
        ))}
        {lanes[0].d && <small className="po-axis"><span>kl. {clockOf(lanes[0].from)}</span><span>kl. {clockOf(lanes[0].to)}</span></small>}
      </div>
      <dl className="po-reads">{read.map(([key, label, v, unit]) => <div key={key} data-read={key}><dt>{label}</dt><dd>{v !== null ? <>{v}<small>{unit}</small></> : <span>–</span>}</dd></div>)}</dl>
      <div className="po-mon-foot">{[up && `Oppe i ${up}`, m.ip].filter(Boolean).join(' · ')}</div>
      <Link to={`/maskiner/${m.id}`} className="po-mon-open">Åbn {m.name}<IconChevronRight size={15} aria-hidden /></Link>
    </section>
  );
}

function Coverage({ machines, health }: { machines: MachineRow[]; health: number | null }) {
  const parts = coverage(machines);
  const total = machines.length;
  let at = 0;
  return (
    <section className="po-card po-cover" aria-label="Status på maskinerne">
      <div className="po-cover-head"><h3>Status på <em>maskinerne</em></h3>{health != null && <span className="po-chip" data-tone={health >= 85 ? 'ok' : health >= 65 ? 'warn' : 'bad'}>Sundhed {health}/100</span>}</div>
      <div className="po-donut">
        <svg viewBox="0 0 120 120" aria-hidden><circle className="track" cx="60" cy="60" r="48" />
          {parts.filter((p) => p.n).map((p, i, shown) => {
            const len = (p.n / total) * 100, gap = shown.length > 1 ? 2.4 : 0, start = at;
            at += len;
            return <circle key={p.key} data-tone={p.key} cx="60" cy="60" r="48" pathLength={100} strokeDasharray={`${Math.max(0.5, len - gap)} 200`} strokeDashoffset={-(start + gap / 2)} transform="rotate(-90 60 60)" style={{ animationDelay: `${i * 90}ms` }} />;
          })}</svg>
        <span aria-hidden><b><Rolling value={total} /></b><small>{total === 1 ? 'maskine' : 'maskiner'}</small></span>
      </div>
      <ul>{parts.map((p) => <li key={p.key}><span><i className="po-dot" data-tone={p.key} />{p.label}</span><b>{p.n}</b><i className="po-share" data-tone={p.key} aria-hidden><u style={{ width: `${total ? (p.n / total) * 100 : 0}%` }} /></i></li>)}</ul>
    </section>
  );
}

export interface GlassOverviewProps {
  d: Dashboard & { week?: Week }; attention: AlertRow[]; health: number | null; /** svarer serveren? */ live: boolean; onAdd?: () => void;
  /** linjen om app-opdateringer, aktiviteten og de øvrige kort er de samme som på den almindelige oversigt */
  notice: ReactNode; activity: ReactNode; below: ReactNode;
}

/** Oversigten i stilarten Glas. Samme data som den almindelige oversigt plus de målinger, serveren gemmer for hver maskine. */
export function GlassOverview({ d, attention, health, live, onAdd, notice, activity, below }: GlassOverviewProps) {
  const t = d.totals;
  const week = d.week ?? [];
  const off = t.machines - t.online;
  const withUpdates = d.machines.filter((m) => m.upgrades > 0).sort((a, b) => b.upgrades - a.upgrades);
  const worst: Tone | undefined = attention.some((a) => a.severity === 'critical') ? 'bad' : attention.length ? 'warn' : undefined;
  const line = [`${t.online} af ${t.machines} online`, t.upgrades ? `${plural(t.upgrades, 'opdatering', 'opdateringer')} klar` : 'alt er opdateret', t.jobsActive ? `${plural(t.jobsActive, 'job', 'jobs')} i gang` : null, attention.length ? `${plural(attention.length, 'ting', 'ting')} kræver et kig` : 'ingen advarsler'].filter(Boolean).join(' · ');
  return (
    <div className="po">
      <div className="po-grid">
        <div className="po-a">
          <div className="po-line">
            <h2 className="po-sr">Oversigt</h2>
            <span className="po-chip" data-tone={live ? 'ok' : 'bad'}><i className="po-dot" data-tone={live ? 'ok' : 'bad'} />{live ? 'Live' : 'Ingen forbindelse'}</span>
            <p>{line}</p>
          </div>
          {notice}
          <div className="po-kpis">
            <Kpi to="/maskiner" icon={<IconDeviceDesktopCheck size={18} stroke={1.7} />} tint="blue" label="Online" value={t.online} of={`/ ${t.machines}`} dot={off ? 'off' : 'ok'} sub={off ? `${off} offline` : 'alle er tændt'}>
              <Bars label={`${t.online} online, ${off} offline`} data={d.machines.map((m) => ({ v: m.online ? 1 : 0.35, tone: m.online ? undefined : 'off' as Tone, title: `${m.name}: ${m.online ? 'online' : 'offline'}` }))} />
            </Kpi>
            <Kpi to="/opdateringer" icon={<IconDownload size={18} stroke={1.7} />} tint="amber" label="Opdateringer" value={t.upgrades} dot={t.upgrades ? 'warn' : 'ok'} sub={t.upgrades ? `på ${plural(withUpdates.length, 'maskine', 'maskiner')}` : 'alt er opdateret'}>
              {withUpdates.length > 0 && <Bars label="Opdateringer på hver maskine" data={withUpdates.map((m) => ({ v: m.upgrades, title: `${m.name}: ${m.upgrades}` }))} />}
            </Kpi>
            <Kpi to="/helbred" icon={<IconAlertTriangle size={18} stroke={1.7} />} tint="red" label="Kræver et kig" value={attention.length} dot={worst ?? 'ok'} sub={attention[0] ? `${attention[0].machine}: ${attention[0].title}` : 'intet lige nu'} />
            <Kpi to="/jobs" icon={<IconListCheck size={18} stroke={1.7} />} tint="green" label="Jobs i gang" value={t.jobsActive} dot={t.jobsFailed24h ? 'bad' : 'ok'}
              sub={d.queued.length ? `${d.queued.length} i kø` : `${t.jobsOk24h} ok${t.jobsFailed24h ? `, ${t.jobsFailed24h} fejlet` : ''} seneste døgn`}>
              {week.some((w) => w.ok + w.failed > 0) && <Bars label="Gennemførte installationer pr. dag de seneste 7 dage" data={week.map((w) => ({ v: w.ok, title: `${w.ok} gennemført, ${w.failed} fejlet` }))} />}
            </Kpi>
          </div>
        </div>
        <div className="po-side"><Monitor machines={d.machines} /><Coverage machines={d.machines} health={health} />{activity}</div>
        <div className="po-b"><Machines machines={d.machines} onAdd={onAdd} />{below}</div>
      </div>
    </div>
  );
}
