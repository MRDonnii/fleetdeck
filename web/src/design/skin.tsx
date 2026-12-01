import { createContext, useContext, useEffect, useLayoutEffect, useState, type ReactNode } from 'react';
import { createTheme, type MantineColorsTuple, type MantineThemeOverride } from '@mantine/core';

/** Fleetdecks stilarter. Command: rolig og skarp. Aurora: farveovergange, glas og større runding. Glas: blåt glas, piller og svævende sidemenu. */
export type Skin = 'command' | 'aurora' | 'glas';
export const SKIN_KEY = 'fd-skin';
/** Den gemte stilart; alt andet end de kendte navne er Command. */
export const parseSkin = (raw: string | null | undefined): Skin => (raw === 'aurora' || raw === 'glas' ? raw : 'command');

const indigo: MantineColorsTuple = ['#eef0ff', '#dde0ff', '#b9bdfb', '#9399f6', '#7378f1', '#5f63ee', '#5459ee', '#4549d4', '#3c40be', '#3036a8'];
const fleet: MantineColorsTuple = ['#e8f1ff', '#d2e0ff', '#a3bffa', '#719cf6', '#4a7ff2', '#3270f0', '#2563eb', '#1854d1', '#0c4abc', '#003fa6'];

const FONT = '"Inter Variable", Inter, "Segoe UI Variable", "Segoe UI", system-ui, -apple-system, sans-serif';

/** Glas: større runding og runde knapper. Farver og flader står i glas.css. */
const glasTheme = createTheme({
  primaryColor: 'fleet',
  colors: { fleet, indigo },
  primaryShade: { light: 6, dark: 6 },
  defaultRadius: 'md',
  fontFamily: FONT,
  fontFamilyMonospace: '"JetBrains Mono", "Cascadia Code", Consolas, monospace',
  headings: { fontFamily: '"Inter Variable", Inter, system-ui, sans-serif', fontWeight: '700' },
  radius: { xs: '8px', sm: '12px', md: '16px', lg: '22px', xl: '28px' },
  defaultGradient: { from: 'fleet.5', to: 'fleet.7', deg: 160 },
  components: {
    Paper: { defaultProps: { withBorder: true } },
    Card: { defaultProps: { withBorder: true } },
    Button: { defaultProps: { radius: 'xl' } },
    ActionIcon: { defaultProps: { radius: 'xl' } },
    SegmentedControl: { defaultProps: { radius: 'xl' } },
    Badge: { defaultProps: { radius: 'xl' } },
    Pagination: { defaultProps: { radius: 'xl' } },
    Checkbox: { defaultProps: { radius: 6 } },
    Code: { defaultProps: { radius: 'xs' } },
    Tooltip: { defaultProps: { radius: 'sm' } },
    ThemeIcon: { defaultProps: { radius: 'md' } },
    Modal: { defaultProps: { radius: 'xl' } },
  },
});

export function buildTheme(skin: Skin): MantineThemeOverride {
  if (skin === 'glas') return glasTheme;
  const aurora = skin === 'aurora';
  return createTheme({
    primaryColor: aurora ? 'indigo' : 'fleet',
    colors: { fleet, indigo },
    primaryShade: { light: 6, dark: 5 },
    defaultRadius: aurora ? 'lg' : 'md',
    fontFamily: FONT,
    fontFamilyMonospace: '"JetBrains Mono", "Cascadia Code", Consolas, monospace',
    headings: { fontFamily: '"Inter Variable", Inter, system-ui, sans-serif', fontWeight: '700' },
    radius: aurora ? { xs: '6px', sm: '8px', md: '12px', lg: '16px', xl: '22px' } : { xs: '4px', sm: '6px', md: '8px', lg: '12px', xl: '16px' },
    defaultGradient: aurora ? { from: 'cyan.5', to: 'indigo.5', deg: 135 } : { from: 'fleet.5', to: 'fleet.7', deg: 135 },
    components: {
      Paper: { defaultProps: { withBorder: true } },
      Card: { defaultProps: { withBorder: true } },
      Button: { defaultProps: { radius: aurora ? 'md' : 'sm' } },
      Badge: { defaultProps: { radius: 'sm' } },
    },
  });
}

export type NavPos = 'side' | 'top';
const Ctx = createContext<{ skin: Skin; setSkin: (s: Skin) => void; nav: NavPos; setNav: (n: NavPos) => void }>(
  { skin: 'command', setSkin: () => {}, nav: 'side', setNav: () => {} });
export const useSkin = () => useContext(Ctx);

const storedSkin = (): Skin => { try { return parseSkin(localStorage.getItem(SKIN_KEY)); } catch { return 'command'; } };
const storedNav = (): NavPos => { try { return localStorage.getItem('fd-nav') === 'top' ? 'top' : 'side'; } catch { return 'side'; } };
const store = (key: string, value: string) => { try { localStorage.setItem(key, value); } catch { /* huskes så bare ikke */ } };

/** Husker stilarten i browseren og sætter data-skin på <html>, så CSS'en kan skifte flader og farver. */
export function SkinProvider({ children }: { children: (skin: Skin) => ReactNode }) {
  const [skin, setSkinState] = useState<Skin>(storedSkin);
  // før første billede, så siden ikke blinker i en anden stilart
  useLayoutEffect(() => { document.documentElement.dataset.skin = skin; }, [skin]);
  const setSkin = (s: Skin) => { store(SKIN_KEY, s); setSkinState(s); };
  const [nav, setNavState] = useState<NavPos>(storedNav);
  const setNav = (n: NavPos) => { store('fd-nav', n); setNavState(n); };
  // valgt i et andet faneblad (eller i Kontrolrum): følg med
  useEffect(() => {
    const onStorage = (e: StorageEvent) => { if (e.key === SKIN_KEY) setSkinState(parseSkin(e.newValue)); };
    window.addEventListener('storage', onStorage);
    return () => window.removeEventListener('storage', onStorage);
  }, []);
  return <Ctx.Provider value={{ skin, setSkin, nav, setNav }}>{children(skin)}</Ctx.Provider>;
}
