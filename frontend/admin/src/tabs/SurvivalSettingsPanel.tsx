import { useCallback, useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { apiFetch } from '../api';
import { SurvivalNpcSettings, type NpcTuning } from './SurvivalNpcSettings';

const groups = [
  { title: 'Tiến hóa và chiến lợi phẩm', fields: [
    ['tier2Energy', 'Năng lượng lên cấp 2', 10, 2000],
    ['tier3Energy', 'Năng lượng lên cấp 3', 11, 10000],
    ['tier3Bounty', 'Thưởng săn phi cơ cấp 3', 1, 2000],
    ['deathDropPercent', 'Năng lượng rơi khi bị hạ (%)', 1, 60],
  ] },
  { title: 'Năng lượng tự nhiên', fields: [
    ['naturalClusters', 'Số cụm cơ bản', 12, 96],
    ['naturalClustersPerPilot', 'Cụm thêm mỗi phi công', 0, 4],
    ['naturalEnergy', 'Năng lượng mỗi cụm', 5, 100],
    ['naturalIntervalSeconds', 'Nhịp bổ sung (giây)', 2, 30],
  ] },
] as const;

type Field = (typeof groups)[number]['fields'][number][0];
type SurvivalConfig = { writable: boolean; tuning: Record<Field, number> & NpcTuning };
const path = '/api/admin/survival/config';

export function SurvivalSettingsPanel({ section = 'general', active = false, onOpenAircraft }: {
  section?: 'general' | 'drones'; active?: boolean; onOpenAircraft?: () => void;
}) {
  const [config, setConfig] = useState<SurvivalConfig | null>(null);
  const [saved, setSaved] = useState<SurvivalConfig['tuning'] | null>(null);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const headingId = useId();
  const requested = useRef(false);
  const edits = config && saved ? Object.fromEntries(Object.entries(config.tuning).filter(([key, value]) =>
    value !== saved[key as keyof SurvivalConfig['tuning']])) : {};
  const changed = Object.keys(edits).length > 0;

  const accept = useCallback((next: SurvivalConfig) => {
    setConfig(next);
    setSaved(next.tuning);
  }, []);

  const load = useCallback(async () => {
    setBusy(true); setNotice('');
    try {
      accept(await apiFetch<SurvivalConfig>(path));
    } catch (error) {
      setNotice((error as Error).message);
    } finally {
      setBusy(false);
    }
  }, [accept]);

  useEffect(() => {
    if (!active || requested.current) return;
    requested.current = true;
    void load();
  }, [active, load]);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!config?.writable || !changed) return;
    setBusy(true); setNotice('');
    try {
      // Preserve unrelated settings changed from the separate Survival operations panel.
      const latest = await apiFetch<SurvivalConfig>(path);
      accept(await apiFetch<SurvivalConfig>(path, { method: 'PUT', body: JSON.stringify({ ...latest.tuning, ...edits }) }));
      setNotice('Đã lưu. Worker sẽ áp dụng thông số mới khi khởi động lại.');
    } catch (error) {
      setNotice((error as Error).message);
    } finally {
      setBusy(false);
    }
  }

  const general = section === 'general';
  return <section className={general ? 'card server-card' : 'card'} aria-labelledby={headingId}>
    <h3 id={headingId}>{general ? 'Open World Survival' : 'Drone theo loại'}
      {general && <> <span className="port-label">UDP 7783</span></>}</h3>
    <p className="hint">Thay đổi có hiệu lực sau khi khởi động lại worker Survival.</p>
    {notice && <p role="status">{notice}</p>}
    {(!config || onOpenAircraft) && <div className="server-actions">
      {!config && <button className="btn" type="button" onClick={() => void load()} disabled={busy}>Tải cấu hình</button>}
      {onOpenAircraft && <button className="btn" type="button" onClick={onOpenAircraft}>Mở quản lý máy bay, drone & chiến hạm</button>}
    </div>}
    {config && <form onSubmit={save}>
        {!config.writable && <p>Máy chủ đang dùng thông số mặc định. Chưa cấu hình đường dẫn lưu từ Admin.</p>}
        {general ? groups.map(group => <fieldset key={group.title} disabled={busy || !config.writable} className="process-stats">
          <legend>{group.title}</legend>
          {group.fields.map(([key, label, min, max]) => <label key={key}>
            {label}
            <input type="number" min={min} max={max} value={config.tuning[key]} required onChange={event => {
              const value = event.currentTarget.valueAsNumber;
              if (Number.isFinite(value))
                setConfig(current => current && ({ ...current, tuning: { ...current.tuning, [key]: value } }));
            }} />
          </label>)}
        </fieldset>) : <SurvivalNpcSettings value={config.tuning} disabled={busy || !config.writable}
          onChange={tuning => setConfig(current => current && { ...current, tuning })} />}
        <div className="server-actions">
          <button className="btn btn-primary" type="submit" disabled={busy || !config.writable || !changed}>Lưu cấu hình</button>
          <button className="btn" type="button" onClick={() => void load()} disabled={busy}>Đọc lại</button>
        </div>
      </form>}
  </section>;
}
