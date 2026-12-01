import { useState, type FormEvent } from 'react';
import { apiFetch } from '../api';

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
  { title: 'Nhiệm vụ 2 · Scout Drone X1', fields: [
    ['scoutDroneDamage', 'Sát thương phản kích mỗi phát (0 để tắt bắn)', 0, 200],
  ] },
  { title: 'Tàu tiếp tế', fields: [
    ['supplyHealth', 'Máu', 300, 10000],
    ['supplyEnergy', 'Năng lượng rơi', 20, 2000],
    ['supplySpeed', 'Tốc độ (m/s)', 25, 130],
    ['initialSupplyDelaySeconds', 'Xuất hiện lần đầu (giây)', 5, 180],
    ['supplyCooldownSeconds', 'Xuất hiện lại sau khi bị hạ (giây)', 25, 600],
  ] },
] as const;

type Field = (typeof groups)[number]['fields'][number][0];
type SurvivalConfig = { writable: boolean; tuning: Record<Field, number> };

export function SurvivalSettingsPanel() {
  const [config, setConfig] = useState<SurvivalConfig | null>(null);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const path = '/api/admin/survival/config';

  async function load() {
    setBusy(true); setNotice('');
    try {
      setConfig(await apiFetch<SurvivalConfig>(path));
    } catch (error) {
      setNotice((error as Error).message);
    } finally {
      setBusy(false);
    }
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!config?.writable) return;
    setBusy(true); setNotice('');
    try {
      setConfig(await apiFetch<SurvivalConfig>(path, { method: 'PUT', body: JSON.stringify(config.tuning) }));
      setNotice('Đã lưu. Worker sẽ áp dụng thông số mới khi khởi động lại.');
    } catch (error) {
      setNotice((error as Error).message);
    } finally {
      setBusy(false);
    }
  }

  return <section className="card server-card" aria-labelledby="survival-config-heading">
    <h3 id="survival-config-heading">Open World Survival <span className="port-label">UDP 7783</span></h3>
    <p>Azure Coast · Ba cấp tiến hóa. Thay đổi có hiệu lực sau khi khởi động lại worker.</p>
    {notice && <p role="status">{notice}</p>}
    {!config
      ? <button className="btn" type="button" onClick={() => void load()} disabled={busy}>Tải cấu hình</button>
      : <form onSubmit={save}>
        {!config.writable && <p>Máy chủ đang dùng thông số mặc định. Chưa cấu hình đường dẫn lưu từ Admin.</p>}
        {groups.map(group => <fieldset key={group.title} disabled={busy || !config.writable} className="process-stats">
          <legend>{group.title}</legend>
          {group.fields.map(([key, label, min, max]) => <label key={key}>
            {label}
            <input type="number" min={min} max={max} value={config.tuning[key]} required onChange={event => {
              const value = event.currentTarget.valueAsNumber;
              if (Number.isFinite(value))
                setConfig(current => current && ({ ...current, tuning: { ...current.tuning, [key]: value } }));
            }} />
          </label>)}
        </fieldset>)}
        <div className="server-actions">
          <button className="btn btn-primary" type="submit" disabled={busy || !config.writable}>Lưu cấu hình</button>
          <button className="btn" type="button" onClick={() => void load()} disabled={busy}>Đọc lại</button>
        </div>
      </form>}
  </section>;
}
