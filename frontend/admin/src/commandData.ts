import { useCallback, useEffect, useRef, useState } from 'react';
import { AircraftCatalogRow, apiFetch, DashboardPayload, StatsVersionFull } from './api';

export const REFRESH_EVENT = 'sb3d:refresh';
export interface TelemetrySample { time: number; players: number | null }
export interface ConsoleLine { id: number; time: string; source: string; text: string; level: 'info' | 'warn' | 'error' }

export function useAdminRefresh(callback: () => unknown, active = true) {
  const callbackRef = useRef(callback);
  callbackRef.current = callback;
  useEffect(() => {
    if (!active) return;
    const refresh = () => { void callbackRef.current(); };
    window.addEventListener(REFRESH_EVENT, refresh);
    return () => window.removeEventListener(REFRESH_EVENT, refresh);
  }, [active]);
}

export function useCommandData(enabled: boolean) {
  const [data, setData] = useState<DashboardPayload | null>(null);
  const [samples, setSamples] = useState<TelemetrySample[]>([]);
  const [lines, setLines] = useState<ConsoleLine[]>([]);
  const [latency, setLatency] = useState<number | null>(null);
  const [connected, setConnected] = useState(false);
  const [refreshing, setRefreshing] = useState(false);
  const [lastReceived, setLastReceived] = useState<string | null>(null);
  const [counts, setCounts] = useState<{ aircraft?: number; versions?: number }>({});
  const generation = useRef(0);
  const dashboardRequest = useRef<AbortController | null>(null);
  const metadataFlight = useRef(false);
  const lineId = useRef(0);

  const addLine = useCallback((source: string, text: string, level: ConsoleLine['level'] = 'info') => {
    const line = { id: ++lineId.current, time: new Date().toISOString(), source, text, level };
    setLines(previous => [...previous, line].slice(-5));
  }, []);

  const refreshDashboard = useCallback(async (replacePending = false) => {
    if (!enabled || (dashboardRequest.current && !replacePending)) return;
    dashboardRequest.current?.abort();
    const request = new AbortController();
    dashboardRequest.current = request;
    const current = generation.current;
    setRefreshing(true);
    const start = performance.now();
    try {
      const result = await apiFetch<DashboardPayload>('/api/admin/dashboard', { signal: request.signal });
      if (request.signal.aborted || current !== generation.current) return;
      const time = Date.now();
      setData(result);
      setLatency(Math.round(performance.now() - start));
      setConnected(true);
      setLastReceived(new Date(time).toISOString());
      setSamples(previous => [...previous.filter(sample => sample.time >= time - 15 * 60_000),
        { time, players: result.dominationServer.healthState === 'live' ? result.dominationServer.playersOnline : null }]);
      addLine('UDP 7777', result.dominationServer.statusMessage,
        result.dominationServer.healthState === 'live' ? 'info' : result.dominationServer.healthState === 'stale' ? 'warn' : 'error');
      addLine('UDP 7781', result.privateRoom.message, result.privateRoom.serverReachable ? 'info' : 'warn');
    } catch (error) {
      if (request.signal.aborted || current !== generation.current) return;
      setConnected(false);
      setLatency(null);
      setSamples(previous => [...previous.filter(sample => sample.time >= Date.now() - 15 * 60_000), { time: Date.now(), players: null }]);
      addLine('ADMIN API', (error as Error).message, 'error');
    } finally {
      if (dashboardRequest.current === request) {
        dashboardRequest.current = null;
        if (current === generation.current) setRefreshing(false);
      }
    }
  }, [enabled, addLine]);

  const refreshCounts = useCallback(async () => {
    if (!enabled || metadataFlight.current) return;
    metadataFlight.current = true;
    const current = generation.current;
    try {
      const results = await Promise.allSettled([
        apiFetch<{ catalog: AircraftCatalogRow[] }>('/api/admin/economy'),
        apiFetch<{ items: StatsVersionFull[] }>('/api/admin/stats-versions')
      ]);
      if (current !== generation.current) return;
      setCounts(previous => ({
        aircraft: results[0].status === 'fulfilled' ? results[0].value.catalog.length : previous.aircraft,
        versions: results[1].status === 'fulfilled' ? results[1].value.items.length : previous.versions
      }));
    } finally { metadataFlight.current = false; }
  }, [enabled]);

  useEffect(() => {
    generation.current++;
    if (!enabled) {
      setData(null);
      setConnected(false);
      setLatency(null);
      setRefreshing(false);
      setCounts({});
      setSamples([]);
      setLines([]);
      setLastReceived(null);
      return;
    }
    void refreshDashboard(true);
    void refreshCounts();
    const timer = window.setInterval(() => void refreshDashboard(), 3000);
    return () => {
      generation.current++;
      dashboardRequest.current?.abort();
      dashboardRequest.current = null;
      window.clearInterval(timer);
    };
  }, [enabled, refreshDashboard, refreshCounts]);

  const refreshAll = useCallback(() => {
    void refreshDashboard(true);
    void refreshCounts();
    window.dispatchEvent(new Event(REFRESH_EVENT));
  }, [refreshDashboard, refreshCounts]);
  return { data, samples, lines, latency, connected, refreshing, lastReceived, counts, refresh: refreshAll, refreshDashboard, addLine };
}

export type CommandData = ReturnType<typeof useCommandData>;
