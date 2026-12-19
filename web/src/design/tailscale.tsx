import { useCallback, useEffect, useState } from 'react';
import { Alert, Badge, Button, Group, Stack, Table, Text, TextInput } from '@mantine/core';
import { api, notifyErr, notifyOk, post } from '../api';
import { Panel } from '../components';

interface TailscaleStatus {
  enabled: boolean;
  available: boolean;
  hostname: string;
  state: string;
  loggedIn: boolean;
  loginUrl: string;
  dnsName: string;
  tailnet: string;
  url: string;
  httpsOk: boolean | null;
  httpsHint: string;
  httpsUrl: string;
  served: boolean;
  message: string;
  requestViaTailscale?: boolean;
  requestTailscaleUser?: string;
}

interface PushDevice {
  id: string;
  label: string;
  host: string;
  createdAt: string;
  lastOkAt?: string | null;
}

interface PushStatus {
  publicKey: string;
  devices: PushDevice[];
  totalDevices: number;
}

const TS_BADGE: Record<string, { label: string; color: string }> = {
  off: { label: 'Fra', color: 'gray' },
  starting: { label: 'Starter…', color: 'blue' },
  needs_login: { label: 'Afventer login', color: 'yellow' },
  needs_approval: { label: 'Afventer godkendelse', color: 'yellow' },
  running: { label: 'Klar (HTTPS)', color: 'teal' },
  missing: { label: 'Ikke i billedet', color: 'gray' },
  error: { label: 'Fejl', color: 'red' },
};

function urlBase64ToUint8Array(base64String: string): Uint8Array {
  const padding = '='.repeat((4 - (base64String.length % 4)) % 4);
  const base64 = (base64String + padding).replace(/-/g, '+').replace(/_/g, '/');
  const raw = window.atob(base64);
  const out = new Uint8Array(raw.length);
  for (let i = 0; i < raw.length; i++) out[i] = raw.charCodeAt(i);
  return out;
}

export function TailscaleCard() {
  const [st, setSt] = useState<TailscaleStatus | null>(null);
  const [hostname, setHostname] = useState('fleetdeck');
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    try {
      const data = await api<TailscaleStatus>('GET', '/api/tailscale/status');
      setSt(data);
      if (data.hostname) setHostname((prev) => (prev === 'fleetdeck' ? data.hostname : prev));
    } catch {
      /* ignore */
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  const shouldPoll = !!st?.enabled && (
    ['starting', 'needs_login', 'needs_approval'].includes(st.state) ||
    (st.state === 'running' && st.httpsOk !== true)
  );

  useEffect(() => {
    if (!shouldPoll) return;
    const id = window.setInterval(() => void load(), 3000);
    return () => window.clearInterval(id);
  }, [shouldPoll, load]);

  const run = async (path: string, body?: unknown, okMsg?: string) => {
    setBusy(true);
    try {
      const data = await post<TailscaleStatus>(path, body);
      setSt(data);
      if (okMsg) notifyOk(okMsg);
    } catch (e) {
      notifyErr(e);
    } finally {
      setBusy(false);
    }
  };

  const badge = st?.state === 'running' && st.httpsOk === false
    ? { label: 'Mangler HTTPS', color: 'yellow' }
    : TS_BADGE[st?.state ?? 'off'] ?? { label: st?.state ?? 'Fra', color: 'gray' };

  return (
    <Panel title="Indbygget Tailscale HTTPS" right={<Badge variant="light" color={badge.color}>{badge.label}</Badge>}>
      <Stack gap="sm">
        <Text size="sm" c="dimmed">
          Giver automatisk en krypteret <CodeInline>https://…ts.net</CodeInline>-adresse uden port-åbning – så 2FA og push-notifikationer til telefonen virker direkte.
        </Text>

        {st?.requestViaTailscale && (
          <Alert color="teal" variant="light">
            Du er forbundet krypteret via Tailscale HTTPS{st.requestTailscaleUser ? ` (${st.requestTailscaleUser})` : ''}.
          </Alert>
        )}

        {st?.message && <Text size="sm">{st.message}</Text>}

        {st?.loginUrl && (
          <Group>
            <Button component="a" href={st.loginUrl} target="_blank" rel="noopener noreferrer">
              Log ind i Tailscale
            </Button>
          </Group>
        )}

        {st?.httpsHint && (
          <Alert color="yellow" variant="light" title="HTTPS-certifikat mangler">
            <Stack gap="xs">
              <Text size="sm">{st.httpsHint}</Text>
              {st.httpsUrl && (
                <Group>
                  <Button size="xs" component="a" href={st.httpsUrl} target="_blank" rel="noopener noreferrer">
                    Slå HTTPS til i Tailscale
                  </Button>
                </Group>
              )}
            </Stack>
          </Alert>
        )}

        {st?.url && (
          <Group>
            <Button color="teal" component="a" href={st.url} target="_blank" rel="noopener noreferrer">
              Åbn over sikker HTTPS ({st.url})
            </Button>
          </Group>
        )}

        {!st?.enabled ? (
          <Group align="flex-end" wrap="wrap">
            <TextInput
              label="Tailscale-værtsnavn"
              placeholder="fleetdeck"
              value={hostname}
              onChange={(e) => setHostname(e.currentTarget.value)}
              style={{ flex: 1, minWidth: 180 }}
            />
            <Button loading={busy} onClick={() => void run('/api/tailscale/enable', { hostname }, 'Tailscale starter…')}>
              Slå Tailscale HTTPS til
            </Button>
          </Group>
        ) : (
          <Group gap="xs">
            <Button size="xs" variant="default" loading={busy} onClick={() => void load()}>Opdatér</Button>
            <Button size="xs" variant="default" loading={busy} onClick={() => void run('/api/tailscale/disable', undefined, 'Tailscale slået fra')}>
              Slå fra
            </Button>
            <Button
              size="xs"
              variant="subtle"
              color="red"
              loading={busy}
              onClick={() => {
                if (window.confirm('Log Fleetdeck helt ud af Tailscale og slet enhedsdata?')) {
                  void run('/api/tailscale/logout', undefined, 'Logget ud af Tailscale');
                }
              }}
            >
              Log ud og glem
            </Button>
          </Group>
        )}
      </Stack>
    </Panel>
  );
}

function CodeInline({ children }: { children: string }) {
  return <code style={{ fontSize: '0.9em' }}>{children}</code>;
}

export function WebPushCard() {
  const [st, setSt] = useState<PushStatus | null>(null);
  const [busy, setBusy] = useState(false);

  const isSecure = typeof window !== 'undefined' && window.isSecureContext;
  const supported = typeof window !== 'undefined' && 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window;

  const load = useCallback(async () => {
    try {
      setSt(await api<PushStatus>('GET', '/api/push/status'));
    } catch {
      /* ignore */
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  const subscribe = async () => {
    setBusy(true);
    try {
      if (!isSecure) throw new Error('Push kræver HTTPS – åbn Fleetdeck over Tailscale HTTPS først.');
      if (!supported) throw new Error('Denne browser understøtter ikke Web Push (på iPhone: føj først til hjemmeskærm).');
      if (!st?.publicKey) throw new Error('Mangler VAPID-nøgle fra serveren.');
      const perm = await Notification.requestPermission();
      if (perm !== 'granted') throw new Error('Notifikationer blev ikke tilladt.');
      const reg = await navigator.serviceWorker.register('/sw.js', { scope: '/' });
      await navigator.serviceWorker.ready;
      const existing = await reg.pushManager.getSubscription();
      const sub = existing ?? await reg.pushManager.subscribe({
        userVisibleOnly: true,
        applicationServerKey: urlBase64ToUint8Array(st.publicKey) as BufferSource,
      });
      const json = sub.toJSON();
      const ua = navigator.userAgent;
      const label = /iPhone|iPad/.test(ua) ? 'iPhone / iPad' : /Android/.test(ua) ? 'Android' : /Mac/.test(ua) ? 'Mac' : /Windows/.test(ua) ? 'Windows' : 'Browser';
      const next = await post<PushStatus>('/api/push/subscribe', {
        endpoint: json.endpoint,
        keys: { p256dh: json.keys?.p256dh, auth: json.keys?.auth },
        label,
      });
      setSt(next);
      notifyOk('Push-notifikationer slået til på denne enhed');
    } catch (e) {
      notifyErr(e);
    } finally {
      setBusy(false);
    }
  };

  const remove = async (id: string) => {
    setBusy(true);
    try {
      setSt(await post<PushStatus>('/api/push/unsubscribe', { id }));
      notifyOk('Enhed fjernet');
    } catch (e) {
      notifyErr(e);
    } finally {
      setBusy(false);
    }
  };

  const sendTest = async () => {
    setBusy(true);
    try {
      const res = await post<{ sent: number; failed: number }>('/api/push/test');
      if (res.sent > 0) notifyOk(`Testbesked sendt til ${res.sent} enhed(er)`);
      else notifyErr(new Error('Ingen enheder modtog testbeskeden'));
    } catch (e) {
      notifyErr(e);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Panel title="Push-notifikationer til telefonen" right={<Badge variant="light" color={st && st.devices.length > 0 ? 'teal' : 'gray'}>{st ? `${st.devices.length} enhed(er)` : '—'}</Badge>}>
      <Stack gap="sm">
        <Text size="sm" c="dimmed">
          Modtag alarmer fra Fleetdeck (nedetid, disk, temperatur, adgangsanmodninger, certifikater m.m.) direkte som mobil-push uden ekstern tjeneste.
        </Text>

        {!isSecure && (
          <Alert color="yellow" variant="light">
            Du bruger HTTP lige nu. Slå <strong>Indbygget Tailscale HTTPS</strong> til under <em>Brugere og sikkerhed</em> og åbn HTTPS-adressen – så kan du aktivere push (på iPhone: Del → Føj til hjemmeskærm).
          </Alert>
        )}

        <Group gap="xs">
          <Button loading={busy} disabled={!isSecure} onClick={() => void subscribe()}>
            Aktivér på denne enhed
          </Button>
          <Button variant="default" loading={busy} disabled={!st?.devices.length} onClick={() => void sendTest()}>
            Send testbesked
          </Button>
        </Group>

        {st && st.devices.length > 0 && (
          <Table>
            <Table.Tbody>
              {st.devices.map((d) => (
                <Table.Tr key={d.id}>
                  <Table.Td><Text size="sm" fw={500}>{d.label}</Text></Table.Td>
                  <Table.Td><Text size="xs" c="dimmed">{d.host}</Text></Table.Td>
                  <Table.Td ta="right">
                    <Button size="compact-xs" variant="subtle" color="red" loading={busy} onClick={() => void remove(d.id)}>
                      Fjern
                    </Button>
                  </Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        )}
      </Stack>
    </Panel>
  );
}
