import { useCallback, useEffect, useLayoutEffect, useRef, useState, type ComponentType, type PointerEvent, type ReactNode, type SyntheticEvent } from 'react';
import { NavLink, Link, useLocation } from 'react-router';
import { useIsFetching, useQueryClient } from '@tanstack/react-query';
import { spotlight } from '@mantine/spotlight';
import { IconChevronDown, IconChevronLeft, IconChevronRight, IconRefresh, IconSearch } from '@tabler/icons-react';
import { activeGroup, alertOf, badgeText, countOf, groupCount, isActive, type Counts, type NavGroup, type NavPage } from '../nav';
import { browserStorage, railBadge, railLabel } from './navCollapse';
import { readOpen, toggleOpen, writeOpen, type FleetStatus } from './glasNav';
import { LogoMark } from './Logo';

type Icon = ComponentType<{ size?: number; stroke?: number; className?: string }>;
type Group = NavGroup<NavPage<Icon>> & { Icon: Icon };

/** Her er der ikke plads til den brede menu: den ligger som smal bjælke og åbnes oven på siden. */
export const GLAS_NARROW = '(max-width: 900px)';

export function useMedia(query: string): boolean {
  const [on, setOn] = useState(() => window.matchMedia(query).matches);
  useEffect(() => {
    const media = window.matchMedia(query);
    const update = () => setOn(media.matches);
    update();
    media.addEventListener('change', update);
    return () => media.removeEventListener('change', update);
  }, [query]);
  return on;
}

/** Foldede grupper: lukkede som standard, huskes i browseren og deles af sidemenuen og telefonens Mere-ark. */
function useOpenGroups() {
  const [open, setOpen] = useState(() => readOpen(browserStorage()));
  const toggle = (key: string) => setOpen((v) => {
    const next = toggleOpen(v, key);
    writeOpen(browserStorage(), next);
    return next;
  });
  return { open, toggle };
}

/** Tallene ved et punkt: samme regler som i den almindelige sidemenu. */
function Badges({ n, c }: { n: NavPage<Icon>; c: Counts }) {
  const alert = alertOf(n, c);
  const count = countOf(n, c);
  return <>
    {alert !== undefined && <span className="gl-badge" data-red title={`${alert} venter på godkendelse`}>{badgeText(alert)}</span>}
    {count !== undefined && <span className="gl-badge" data-red={n.red || undefined} data-quiet={(!n.red && (n.count === 'machines' || n.count === 'servers')) || undefined}>{badgeText(count)}</span>}
  </>;
}

function GroupBadge({ g, c }: { g: Group; c: Counts }) {
  const gc = groupCount(g, c);
  return gc ? <span className="gl-badge" data-red={gc.red || undefined}>{badgeText(gc.n)}</span> : null;
}

function Ring({ fill, centre }: { fill: number; centre: string }) {
  const length = 2 * Math.PI * 19;
  return (
    <span className="gl-ring" aria-hidden>
      <svg viewBox="0 0 44 44"><circle className="track" cx="22" cy="22" r="19" />
        {fill > 0 && <circle className="value" cx="22" cy="22" r="19" strokeDasharray={`${length * fill} ${length}`} transform="rotate(-90 22 22)" />}</svg>
      <b>{centre}</b>
    </span>
  );
}

export interface GlassSidebarProps {
  groups: Group[]; counts: Counts; status: FleetStatus; version: string;
  collapsed: boolean; setCollapsed: (v: boolean) => void;
  /** brugerens menu nederst (udeladt, når Fleetdeck er indlejret) */ account?: ReactNode;
  /** knappen til Udseende */ look: ReactNode;
}

/** Glasmenuen: en svævende sidemenu med samme punkter, rettigheder og tal som de andre menuer. */
export function GlassSidebar({ groups, counts, status, version, collapsed, setCollapsed, account, look }: GlassSidebarProps) {
  const path = useLocation().pathname;
  const narrow = useMedia(GLAS_NARROW);
  const tight = useMedia('(max-width: 1180px)');   // her er menuen smallere: gruppernes korte navne
  const [peek, setPeek] = useState(false);
  const rail = narrow ? !peek : collapsed;
  const { open, toggle } = useOpenGroups();
  const [tip, setTip] = useState<{ text: string; y: number } | null>(null);
  const client = useQueryClient();
  const fetching = useIsFetching() > 0;
  const [refreshing, setRefreshing] = useState(false);
  const [said, setSaid] = useState('');
  const rootRef = useRef<HTMLElement>(null);
  const listRef = useRef<HTMLElement>(null);
  const shapeRef = useRef<HTMLSpanElement>(null);
  const placed = useRef<string | null>(null);
  const group = activeGroup(groups, path);
  const page = group?.items.find((n) => isActive(n.to, path));
  const [first, ...rest] = groups;

  const toggleRail = () => { setTip(null); if (narrow) setPeek(rail); else setCollapsed(!collapsed); };

  useEffect(() => { setPeek(false); setTip(null); }, [path, narrow]);
  useEffect(() => {
    if (!peek) return;
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setPeek(false); };
    // menuer (Udseende, konto) ligger i en portal uden for menuen: et tryk der lukker den ikke
    const onDown = (e: MouseEvent) => { const t = e.target as Element; if (!rootRef.current?.contains(t) && !t.closest('[data-portal]')) setPeek(false); };
    window.addEventListener('keydown', onKey);
    window.addEventListener('mousedown', onDown);
    return () => { window.removeEventListener('keydown', onKey); window.removeEventListener('mousedown', onDown); };
  }, [peek]);

  /** Lægger den grå form på det valgte punkt. Kun et sideskift animeres; alt andet (rul, grupper, bredde) følges uden forsinkelse. */
  const place = useCallback((animate: boolean) => {
    const list = listRef.current, shape = shapeRef.current;
    if (!list || !shape) return;
    const target = list.querySelector<HTMLElement>('[data-active]:not([data-hidden])');
    shape.hidden = !target;
    if (!target) return;
    const top = target.offsetTop, end = top + target.offsetHeight;
    const previous = parseFloat(shape.style.top);
    shape.dataset.move = !animate || !Number.isFinite(previous) ? 'none' : top >= previous ? 'down' : 'up';
    shape.style.top = `${top}px`;
    shape.style.bottom = `${-end}px`;
  }, []);
  const active = page?.to ?? '';
  useLayoutEffect(() => {
    const moved = placed.current !== null && placed.current !== active;
    placed.current = active;
    place(moved);
    if (moved) listRef.current?.querySelector('[data-active]:not([data-hidden])')?.scrollIntoView({ block: 'nearest' });
  }, [active, rail, open, place, groups]);
  useEffect(() => {
    const list = listRef.current;
    if (!list) return;
    let size = list.offsetHeight;
    const observer = new ResizeObserver(() => {
      if (list.offsetHeight === size) return;
      size = list.offsetHeight;
      place(false);
    });
    observer.observe(list);
    list.querySelector('[data-active]:not([data-hidden])')?.scrollIntoView({ block: 'nearest' });
    return () => observer.disconnect();
  }, [place]);

  // Forstørrelse som i en dock: kun med mus, og kun i den smalle bjælke.
  const items = () => listRef.current?.querySelectorAll<HTMLElement>('.gl-item') ?? [];
  const magnify = (e: PointerEvent<HTMLElement>) => {
    if (!rail || e.pointerType !== 'mouse') return;
    for (const item of items()) {
      const box = item.getBoundingClientRect();
      const distance = Math.abs(e.clientY - (box.top + box.bottom) / 2) / 46;
      const scale = (distance > 2.4 ? 1 : 1 + .2 * Math.exp(-distance * distance)).toFixed(3);
      item.style.setProperty('--gl-m', scale);
      if (item.hasAttribute('data-active')) shapeRef.current?.style.setProperty('--gl-m', scale);
    }
  };
  const settle = () => {
    for (const item of items()) item.style.removeProperty('--gl-m');
    shapeRef.current?.style.removeProperty('--gl-m');
  };
  useEffect(settle, [rail, path]);   // eslint-disable-line react-hooks/exhaustive-deps

  const showTip = (e: SyntheticEvent) => {
    const target = rail ? (e.target as Element).closest<HTMLElement>('[data-tip]') : null;
    const root = rootRef.current;
    if (!target || !root?.contains(target)) { setTip(null); return; }
    const box = target.getBoundingClientRect();
    setTip({ text: target.dataset.tip ?? '', y: box.top + box.height / 2 - root.getBoundingClientRect().top });
  };
  const hideTip = () => setTip(null);

  // Hent nye data: de samme forespørgsler, som siden selv henter løbende. Ændrer intet.
  const refresh = async () => {
    setRefreshing(true);
    setSaid('');
    const started = Date.now();
    try { await client.refetchQueries({ type: 'active' }); setSaid('Data er hentet igen'); }
    finally { window.setTimeout(() => setRefreshing(false), Math.max(0, 600 - (Date.now() - started))); }
  };

  const link = (n: NavPage<Icon>, plain: boolean, hidden = false) => {
    const on = n.to === active;
    const rb = rail ? railBadge(n, counts) : undefined;
    return (
      <NavLink key={n.to} to={n.to} end={n.to === '/'} className="gl-item" data-plain={plain || undefined} data-active={on || undefined} data-hidden={hidden || undefined}
        data-tip={railLabel(n.label, rb)} aria-label={rail ? railLabel(n.label, rb) : undefined}>
        <span className="gl-ico"><n.icon size={19} stroke={1.7} /></span>
        <span className="gl-label">{n.label}</span>
        {rail
          ? rb && <span className="gl-badge" data-red={rb.kind === 'number' || undefined} data-dot={rb.kind === 'dot' || undefined} aria-hidden>{rb.kind === 'number' ? rb.text : ''}</span>
          : <Badges n={n} c={counts} />}
      </NavLink>
    );
  };

  return (
    <aside ref={rootRef} id="fd-sidenav" className="gl" data-rail={rail || undefined} data-peek={(peek && narrow) || undefined} aria-label="Menu"
      onMouseOver={showTip} onMouseLeave={hideTip} onFocus={showTip} onBlur={hideTip} onMouseDown={hideTip}>
      <div className="gl-glass" aria-hidden />
      <div className="gl-strip" aria-hidden={rail || undefined}>
        <button type="button" className="gl-quick" onClick={() => void refresh()} disabled={refreshing || rail} data-busy={refreshing || undefined}
          aria-label="Hent nye data" aria-busy={refreshing && fetching} title="Hent nye data"><IconRefresh size={20} stroke={2} /></button>
        <span className="gl-section" key={page?.label ?? ''} aria-hidden>{page?.label ?? 'Fleetdeck'}</span>
        <span className="gl-sr" role="status">{said}</span>
      </div>
      <div className="gl-col">
        <div className="gl-brand">
          <Link to="/" className="gl-brand-link" aria-label="Fleetdeck, til forsiden" data-tip="Fleetdeck">
            <span className="gl-logo"><LogoMark size={24} /></span><span className="gl-label"><strong>Fleetdeck</strong><small>{version}</small></span>
          </Link>
          <button type="button" className="gl-round gl-toggle" onClick={toggleRail} aria-expanded={!rail} aria-controls="fd-sidenav" aria-label={rail ? 'Fold menuen ud' : 'Klap menuen sammen'} data-tip="Fold menuen ud">
            {rail ? <IconChevronRight size={18} /> : <IconChevronLeft size={18} />}
          </button>
        </div>
        <div className="gl-search">
          <button type="button" onClick={() => spotlight.open()} aria-label="Søg (Ctrl K)" data-tip="Søg (Ctrl K)">
            <span className="gl-ico"><IconSearch size={18} /></span><span className="gl-label">Søg…</span><kbd>Ctrl K</kbd>
          </button>
        </div>
        <div className="gl-scroll" onScroll={hideTip} onPointerMove={magnify} onPointerLeave={settle}>
          <nav ref={listRef} className="gl-list" aria-label="Sider">
            <div className="gl-anchor" aria-hidden><span ref={shapeRef} className="gl-shape" data-move="none"><b /><i /></span></div>
            {first?.items.map((n) => link(n, false))}
            {rest.map((g) => {
              // en gruppe med kun én side er bare siden
              if (g.items.length === 1) return link(g.items[0], false);
              const closed = !rail && !open.includes(g.key);
              const holds = closed && group?.key === g.key;
              return (
                <div key={g.key} className="gl-group" data-closed={closed || undefined}>
                  <button type="button" className="gl-head" aria-expanded={!closed} aria-hidden={rail || undefined} disabled={rail} data-active={holds || undefined} onClick={() => toggle(g.key)}>
                    <i className="gl-ico" aria-hidden><g.Icon size={19} stroke={1.7} /></i><span title={g.label}>{tight || g.label.length > 20 ? g.short : g.label}</span>
                    {closed && <GroupBadge g={g} c={counts} />}
                    <IconChevronDown size={16} />
                  </button>
                  <div className="gl-fold"><div>{g.items.map((n) => link(n, true, closed))}</div></div>
                </div>
              );
            })}
          </nav>
        </div>
        <div className="gl-bottom">
          <Link to={status.to} className="gl-status" data-tone={status.tone} data-tip={`${status.title} · ${status.text}`} aria-label={`${status.title}, ${status.text}`}>
            <Ring fill={status.fill} centre={status.centre} />
            <span className="gl-label"><strong>{status.title}</strong><small><i />{status.text}</small></span>
            <span className="gl-go" aria-hidden><IconChevronRight size={16} /></span>
          </Link>
          <div className="gl-user">{account}{look}</div>
        </div>
      </div>
      {rail && tip && <span className="gl-tip" style={{ top: tip.y }} aria-hidden>{tip.text}</span>}
    </aside>
  );
}

/** Telefonens Mere-ark i Glas: grupperne er lukkede som standard og foldes ud ved tryk. */
export function GlassSheetNav({ groups, counts, onClick }: { groups: Group[]; counts: Counts; onClick: () => void }) {
  const path = useLocation().pathname;
  const { open, toggle } = useOpenGroups();
  const current = activeGroup(groups, path);
  const link = (n: NavPage<Icon>, sub: boolean) => (
    <Link key={n.to} to={n.to} className="gl-m-item" data-sub={sub || undefined} data-active={isActive(n.to, path) || undefined} aria-current={isActive(n.to, path) ? 'page' : undefined} onClick={onClick}>
      <n.icon size={20} stroke={1.7} /><span>{n.label}</span><Badges n={n} c={counts} />
    </Link>
  );
  return (
    <nav className="gl-m" aria-label="Menu">
      {groups.map((g, i) => {
        if (i === 0 || g.items.length === 1) return g.items.map((n) => link(n, false));
        const shown = open.includes(g.key);
        return (
          <div key={g.key} className="gl-m-group">
            <button type="button" className="gl-m-item" aria-expanded={shown} data-active={(!shown && current?.key === g.key) || undefined} onClick={() => toggle(g.key)}>
              <g.Icon size={20} stroke={1.7} /><span>{g.label}</span>{!shown && <GroupBadge g={g} c={counts} />}<IconChevronDown size={17} className="gl-m-chev" />
            </button>
            {shown && <div className="gl-m-sub">{g.items.map((n) => link(n, true))}</div>}
          </div>
        );
      })}
    </nav>
  );
}
