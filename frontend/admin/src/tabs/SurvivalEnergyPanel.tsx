import { useEffect, useRef, useState, type FormEvent } from 'react';
import { apiFetch } from '../api';

type EnergyModel = {
  id: string;
  name: string;
  category: string;
  resourcePath: string;
  baseSize: number;
  hasLoopAnimation: boolean;
  accentHex: string;
};

type EnergyPlan = {
  revision: string | null;
  recallSequence: number;
  enabled: boolean;
  naturalModelId: string;
  dropModelId: string;
  targetDiameterMeters: number;
  spinSpeed: number;
  bobAmplitude: number;
  glowMultiplier: number;
  naturalClusters: number;
  naturalClustersPerPilot: number;
  naturalEnergy: number;
  naturalIntervalSeconds: number;
  pickupLifetimeSeconds: number;
  pickupRadius: number;
};

type EnergyWorkerStatus = {
  revision: string | null;
  recallSequence: number;
  activePickups: number;
  naturalPickups: number;
  dropPickups: number;
  pickupRadius?: number | null;
};

type EnergyData = {
  plan: EnergyPlan;
  writable: boolean;
  catalog: EnergyModel[];
  attraction: { minRadius: number; maxRadius: number; defaultRadius: number };
  worker: EnergyWorkerStatus | null;
};

const path = '/api/admin/survival/energy';

const numericFields: readonly [keyof EnergyPlan, string, number, number, number][] = [
  ['targetDiameterMeters', 'Kích thước hiển thị (m)', 4, 32, 0.5],
  ['spinSpeed', 'Tốc độ xoay (rad/s)', 0, 6, 0.1],
  ['bobAmplitude', 'Biên độ nhấp nhô (m)', 0, 10, 0.2],
  ['glowMultiplier', 'Cường độ phát sáng (x)', 0.2, 5, 0.1],
  ['naturalClusters', 'Số cụm năng lượng nền', 0, 120, 1],
  ['naturalClustersPerPilot', 'Cụm thêm mỗi phi công', 0, 12, 1],
  ['naturalEnergy', 'Năng lượng mỗi lõi', 5, 100, 1],
  ['naturalIntervalSeconds', 'Chu kỳ sinh lõi (giây)', 2, 30, 1],
  ['pickupLifetimeSeconds', 'Thời gian tồn tại (giây)', 15, 300, 5],
];

export function SurvivalEnergyPanel({ active }: { active: boolean }) {
  const [data, setData] = useState<EnergyData | null>(null);
  const [draft, setDraft] = useState<EnergyPlan | null>(null);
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
        const fresh = await apiFetch<EnergyData>(path);
        if (!cancelled && number === updateNumber.current) setData(fresh);
      } catch (error) {
        if (!cancelled) setNotice((error as Error).message);
      } finally { pending = false; }
    }
    void refresh();
    const timer = window.setInterval(() => void refresh(), 2500);
    return () => { cancelled = true; window.clearInterval(timer); };
  }, [active]);

  if (!data) {
    return <section className="card"><h3>Lõi năng lượng 3D · Survival</h3><p role="status">{notice || 'Đang tải cấu hình…'}</p></section>;
  }

  const plan = draft ?? data.plan;
  const { minRadius, maxRadius, defaultRadius } = data.attraction;
  const appliedRadius = data.worker?.pickupRadius;
  const workerReady = data.worker != null &&
    data.worker.revision === data.plan.revision &&
    data.worker.recallSequence >= data.plan.recallSequence;

  function patch(next: Partial<EnergyPlan>) {
    setDraft({ ...plan, ...next });
  }

  async function save(event: FormEvent) {
    event.preventDefault();
    if (!data?.writable) return;
    setBusy(true);
    setNotice('');
    try {
      const saved = await apiFetch<EnergyPlan>(path, { method: 'PUT', body: JSON.stringify(plan) });
      updateNumber.current++;
      setData(previous => previous && { ...previous, plan: saved });
      setDraft(null);
      setNotice('Đã lưu cấu hình. Trạng thái bên trên sẽ cập nhật khi worker áp dụng.');
    } catch (error) {
      setNotice((error as Error).message);
    } finally { setBusy(false); }
  }

  async function recall(disableSpawning: boolean) {
    if (!data?.writable) return;
    setBusy(true);
    setNotice('');
    try {
      const saved = await apiFetch<EnergyPlan>(`${path}/recall`, {
        method: 'POST',
        body: JSON.stringify({ disableSpawning }),
      });
      updateNumber.current++;
      setData(previous => previous && { ...previous, plan: saved });
      setDraft(null);
      setNotice(disableSpawning
        ? `Đã thu hồi toàn bộ lõi năng lượng đang nổi và tạm dừng sinh mới (Recall #${saved.recallSequence}).`
        : `Đã gửi lệnh thu hồi toàn bộ lõi năng lượng đang nổi (Recall #${saved.recallSequence}).`);
    } catch (error) {
      setNotice((error as Error).message);
    } finally { setBusy(false); }
  }

  return <section className="card" aria-labelledby="survival-energy-heading">
    <h3 id="survival-energy-heading">Lõi năng lượng 3D · Survival</h3>
    <p>
      <strong>{plan.enabled ? 'Đang bật sinh lõi' : 'Đã tạm dừng sinh lõi'}</strong> ·
      {' '}{data.worker ? `${data.worker.activePickups} lõi đang nổi (${data.worker.naturalPickups} tự nhiên · ${data.worker.dropPickups} rơi ra)` : 'Chưa có trạng thái worker'} ·
      {' '}Recall #{plan.recallSequence} ·
      {workerReady ? ' Worker đã đồng bộ' : data.worker ? ' Đang chờ worker áp dụng' : ' Chưa kết nối worker'}
    </p>
    <div className="btn-row">
      <button type="button" className="btn" disabled={busy || !data.writable} onClick={() => void recall(false)}>
        Thu hồi toàn bộ lõi đang nổi
      </button>
      <button type="button" className="btn btn-danger" disabled={busy || !data.writable} onClick={() => void recall(true)}>
        Thu hồi &amp; Tạm dừng sinh lõi
      </button>
    </div>

    <form onSubmit={save}>
      <fieldset disabled={busy || !data.writable} className="npc-editor-fields">
        <legend>Hút lõi năng lượng</legend>
        <p className="hint">Chiến cơ tự hút lõi tự nhiên và lõi rơi khi bay vào vùng hình cầu quanh mình. Bán kính dùng chung cho phi công trong Survival.</p>
        <div className="field-grid">
          <label className="field">
            Bán kính hút (m)
            <input type="number" required min={minRadius} max={maxRadius} step={1}
              value={Number.isFinite(plan.pickupRadius) ? plan.pickupRadius : ''}
              onChange={e => patch({ pickupRadius: e.currentTarget.valueAsNumber })}
              aria-describedby="energy-attraction-range" />
            <small id="energy-attraction-range">Cho phép {minRadius}–{maxRadius} m.</small>
          </label>
          <div className="field">
            <p>
              {appliedRadius == null ? 'Chưa có báo cáo bán kính từ worker.' :
                <>Worker đang áp dụng <strong>{appliedRadius} m</strong>.</>}
              {appliedRadius != null && appliedRadius !== data.plan.pickupRadius &&
                <> Đã lưu {data.plan.pickupRadius} m, đang chờ áp dụng.</>}
            </p>
            <button type="button" className="btn" disabled={plan.pickupRadius === defaultRadius}
              onClick={() => patch({ pickupRadius: defaultRadius })}>Dùng mặc định {defaultRadius} m</button>
          </div>
        </div>
      </fieldset>

      <div className="server-actions">
        <button type="submit" className="btn btn-primary" disabled={busy || !draft || !data.writable}>
          Lưu và áp dụng
        </button>
        <button type="button" className="btn" disabled={busy || !draft} onClick={() => { setDraft(null); setNotice(''); }}>
          Bỏ thay đổi chưa lưu
        </button>
      </div>
      <p role="status">{notice}</p>

      <fieldset disabled={busy || !data.writable} className="npc-editor-fields">
        <legend>Mô hình &amp; Thông số vận hành</legend>
        <div className="field-grid">
          <label className="field">
            Trạng thái sinh lõi tự nhiên
            <select value={plan.enabled ? 'on' : 'off'} onChange={e => patch({ enabled: e.target.value === 'on' })}>
              <option value="on">Đang bật (tự động sinh theo chu kỳ)</option>
              <option value="off">Tạm dừng (chỉ còn lõi rơi khi hạ mục tiêu)</option>
            </select>
          </label>
          <label className="field">
            Mô hình lõi tự nhiên
            <select value={plan.naturalModelId} onChange={e => patch({ naturalModelId: e.target.value })}>
              <option value="mixed">Đa lõi (xoay vòng 6 Energy Particles có animation)</option>
              <option value="mixed_all">Đa lõi toàn bộ (xoay vòng cả 12 mô hình)</option>
              {data.catalog.map(m => <option key={m.id} value={m.id}>{m.name} ({m.category})</option>)}
            </select>
          </label>
          <label className="field">
            Mô hình lõi rơi ra (khi hạ bot/tàu)
            <select value={plan.dropModelId} onChange={e => patch({ dropModelId: e.target.value })}>
              <option value="mixed">Đa lõi (xoay vòng 6 Energy Particles có animation)</option>
              <option value="mixed_all">Đa lõi toàn bộ (xoay vòng cả 12 mô hình)</option>
              {data.catalog.map(m => <option key={m.id} value={m.id}>{m.name} ({m.category})</option>)}
            </select>
          </label>
          {numericFields.map(([key, title, min, max, step]) => (
            <label className="field" key={key}>
              {title}
              <input
                type="number"
                value={plan[key] as number}
                min={min}
                max={max}
                step={step}
                required
                onChange={e => {
                  if (Number.isFinite(e.target.valueAsNumber)) patch({ [key]: e.target.valueAsNumber } as Partial<EnergyPlan>);
                }}
              />
            </label>
          ))}
        </div>
      </fieldset>

      <div className="npc-models" role="group" aria-label="Thư viện 12 mô hình lõi năng lượng 3D">
        {data.catalog.map(model => {
          const isNatural = plan.naturalModelId === model.id;
          const isDrop = plan.dropModelId === model.id;
          return (
            <button
              type="button"
              key={model.id}
              className={isNatural || isDrop ? 'btn btn-primary' : 'btn'}
              disabled={busy || !data.writable}
              onClick={() => patch({ naturalModelId: model.id })}
              title={`Chọn ${model.name} làm lõi tự nhiên (${model.resourcePath})`}
            >
              <strong style={{ color: isNatural || isDrop ? undefined : model.accentHex }}>{model.name}</strong>
              <small>
                {model.hasLoopAnimation ? 'Animated 4s' : 'Static Core'} · {model.baseSize.toFixed(1)}u
                {isNatural ? ' · [Tự nhiên]' : ''}{isDrop ? ' · [Rơi]' : ''}
              </small>
            </button>
          );
        })}
      </div>

    </form>
  </section>;
}
