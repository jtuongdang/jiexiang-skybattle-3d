import { useEffect, useRef, useState, type FormEvent } from 'react';
import { apiFetch } from '../api';

type BotLayer = {
  id: number; name: string; zone: string; enabled: boolean; count: number; level: number; skill: number;
  skin: number; ability: number; health: number; shield: number; damage: number; fireInterval: number; speed: number;
  engagementRadius: number; missiles: number; missileDamage: number; reward: number; respawnSeconds: number;
};
type BotPlan = { revision: string | null; layers: BotLayer[] };
type BotData = {
  plan: BotPlan; writable: boolean; zones: { id: string; name: string }[];
  worker: { revision: string | null; layers: { id: number; alive: number }[] } | null;
};

const path = '/api/admin/survival/bots';
const skins = ['Falcon X', 'Viper R', 'Phantom V', 'Raven X9 Mk II', 'Raven X9 Mk III', 'Astra S-7', 'VX-97 Lancer', 'Ravager Midnight'];
const abilities = ['Khiên năng lượng', 'Xung kích', 'Tàng hình', 'Loạt đạn hạng nặng'];
const limits = { layers: 8, perLayer: 8, active: 32 };
const fields = [
  ['count', 'Số phi công AI', 1, limits.perLayer, 1], ['level', 'Cấp chiến đấu', 1, 20, 1], ['skill', 'Kỹ năng chiến thuật', 1, 5, 1],
  ['health', 'Máu gốc', 180, 1500, 1], ['shield', 'Khiên gốc', 0, 600, 1], ['damage', 'Sát thương pháo gốc', 5, 90, 1],
  ['fireInterval', 'Giãn cách phát bắn (giây)', .08, 1, .01], ['speed', 'Tốc độ tối đa (m/s)', 105, 245, 1],
  ['engagementRadius', 'Bán kính giao tranh (m)', 850, 2200, 1], ['missiles', 'Số tên lửa', 0, 3, 1],
  ['missileDamage', 'Sát thương tên lửa', 40, 480, 1], ['reward', 'Năng lượng khi bị người chơi hạ', 0, 60, 1],
  ['respawnSeconds', 'Hồi sinh mỗi bot (giây)', 20, 240, 1],
] as const;

function newLayer(id: number, zone: string, count: number): BotLayer {
  return {
    id, name: count === 1 ? `AI Pilot ${id}` : `Patrol ${id}`, zone, enabled: true, count, level: 1, skill: 3,
    skin: 0, ability: 0, health: 600, shield: 120, damage: 28, fireInterval: .18, speed: 150,
    engagementRadius: 1700, missiles: 1, missileDamage: 170, reward: 14, respawnSeconds: 50,
  };
}

export function SurvivalBotPanel({ active }: { active: boolean }) {
  const [data, setData] = useState<BotData | null>(null);
  const [draft, setDraft] = useState<BotPlan | null>(null);
  const [selected, setSelected] = useState(1);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const updateNumber = useRef(0);

  useEffect(() => {
    if (!active) return;
    let cancelled = false;
    let pending = false;
    async function refresh() {
      if (pending) return;
      pending = true;
      const number = updateNumber.current;
      try {
        const fresh = await apiFetch<BotData>(path);
        if (!cancelled && number === updateNumber.current) setData(fresh);
      } catch (error) {
        if (!cancelled) setNotice((error as Error).message);
      } finally { pending = false; }
    }
    void refresh();
    const timer = window.setInterval(() => void refresh(), 2700);
    return () => { cancelled = true; window.clearInterval(timer); };
  }, [active]);

  if (!data) return <section className="card"><h3>Phi công AI Survival</h3><p role="status">{notice || 'Đang tải layer…'}</p></section>;
  const plan = draft ?? data.plan;
  const layer = plan.layers.find(item => item.id === selected) ?? plan.layers[0];
  const count = plan.layers.reduce((sum, item) => sum + (item.enabled ? item.count : 0), 0);
  const workerReady = data.worker != null && data.worker.revision === data.plan.revision;
  const nextId = Array.from({ length: limits.layers }, (_, index) => index + 1).find(id => !plan.layers.some(item => item.id === id));

  function change(item: BotLayer) {
    setDraft({ ...plan, layers: plan.layers.map(old => old.id === item.id ? item : old) });
  }

  function add(amount: number) {
    if (nextId == null || !data || count + amount > limits.active) return;
    const item = newLayer(nextId, layer?.zone ?? data.zones[0].id, amount);
    setDraft({ ...plan, layers: [...plan.layers, item] });
    setSelected(item.id);
  }

  async function save(event: FormEvent) {
    event.preventDefault();
    if (!data?.writable || count > limits.active) return;
    setBusy(true);
    setNotice('');
    try {
      const saved = await apiFetch<BotPlan>(path, { method: 'PUT', body: JSON.stringify(plan) });
      updateNumber.current++;
      setData(previous => previous && { ...previous, plan: saved });
      setDraft(null);
      setNotice('Đã lưu. Worker Survival sẽ áp dụng cấu hình khi nhận được bản mới.');
    } catch (error) {
      setNotice((error as Error).message);
    } finally { setBusy(false); }
  }

  return <section className="card" aria-labelledby="survival-ai-heading">
    <h3 id="survival-ai-heading">Layer phi công AI · Azure Coast</h3>
    <p><strong>{count}/{limits.active} bot đã bật</strong> · {plan.layers.length}/{limits.layers} layer ·
      {workerReady ? ' Worker đã nhận cấu hình' : data.worker ? ' Đang chờ worker áp dụng' : ' Chưa có trạng thái worker'}</p>
    <p className="hint">Cấp chiến đấu tăng chỉ số. Kỹ năng chiến thuật chỉnh độ chính xác và cách ứng chiến. Skin là ngoại hình của bot.</p>
    <div className="btn-row">
      <button type="button" className="btn" disabled={busy || !data.writable || nextId == null || count >= limits.active}
        onClick={() => add(1)}>Thêm 1 bot</button>
      <button type="button" className="btn" disabled={busy || !data.writable || nextId == null || count + 4 > limits.active}
        onClick={() => add(4)}>Thêm layer 4 bot</button>
    </div>
    <form onSubmit={save}>
      <div className="npc-editor">
        <div className="npc-models" role="group" aria-label="Layer phi công AI">
          {plan.layers.map(item => {
            const live = data.worker?.layers.find(status => status.id === item.id);
            return <button type="button" key={item.id} className={item.id === layer?.id ? 'btn btn-primary' : 'btn'}
              aria-pressed={item.id === layer?.id} onClick={() => setSelected(item.id)}>
              <strong>{item.name}</strong>
              <small>Cấp {item.level} · {item.enabled ? `${item.count} bot` : 'Đã thu hồi'}
                {workerReady && live ? ` · ${live.alive} đang bay` : ''}</small>
            </button>;
          })}
        </div>
        {layer && <fieldset key={layer.id} disabled={busy || !data.writable} className="npc-editor-fields">
          <legend>{layer.name}</legend>
          <div className="field-grid">
            <label className="field">Tên layer
              <input value={layer.name} maxLength={32} required onChange={e => change({ ...layer, name: e.target.value })} />
            </label>
            <label className="field">Khu vực
              <select value={layer.zone} onChange={e => change({ ...layer, zone: e.target.value })}>
                {data.zones.map(zone => <option key={zone.id} value={zone.id}>{zone.name}</option>)}
              </select>
            </label>
            <label className="field">Skin
              <select value={layer.skin} onChange={e => change({ ...layer, skin: Number(e.target.value) })}>
                {skins.map((name, i) => <option value={i} key={name}>{name}</option>)}
              </select>
            </label>
            <label className="field">Kỹ năng chủ động
              <select value={layer.ability} onChange={e => change({ ...layer, ability: Number(e.target.value) })}>
                {abilities.map((name, i) => <option value={i} key={name}>{name}</option>)}
              </select>
            </label>
            {fields.map(([key, title, min, max, step]) => <label className="field" key={key}>{title}
              <input type="number" value={layer[key]} min={min} max={max} step={step} required onChange={e => {
                if (Number.isFinite(e.target.valueAsNumber)) change({ ...layer, [key]: e.target.valueAsNumber });
              }} />
            </label>)}
          </div>
          <p className="hint">Chỉ số hiệu lực · {Math.round(layer.health * (1 + (layer.level - 1) * .10))} HP ·
            {' '}{Math.round(layer.shield * (1 + (layer.level - 1) * .08))} khiên ·
            {' '}{Math.round(layer.damage * (1 + (layer.level - 1) * .065))} sát thương pháo</p>
          <div className="btn-row">
            <button type="button" className="btn" onClick={() => change({ ...layer, enabled: !layer.enabled })}>
              {layer.enabled ? 'Thu hồi layer' : 'Bật lại layer'}
            </button>
            {!layer.enabled && <button type="button" className="btn" onClick={() =>
              setDraft({ ...plan, layers: plan.layers.filter(item => item.id !== layer.id) })}>Bỏ layer đã thu hồi</button>}
          </div>
        </fieldset>}
      </div>
      <div className="server-actions">
        <button type="submit" className="btn btn-primary" disabled={busy || !draft || !data.writable || count > limits.active}>
          Lưu và áp dụng
        </button>
        <button type="button" className="btn" disabled={busy || !draft} onClick={() => { setDraft(null); setNotice(''); }}>Bỏ thay đổi chưa lưu</button>
      </div>
      <p role="status">{count > limits.active ? `Vượt giới hạn ${limits.active} bot đang bật.` : notice}</p>
    </form>
  </section>;
}
