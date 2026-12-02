import { useState } from 'react';

export type DroneTuning = {
  flocks: number; dronesPerFlock: number; health: number; damage: number; fireInterval: number; speed: number;
  patrolRadius: number; defenseRadius: number; attackRange: number; alertSeconds: number; reward: number; respawnSeconds: number;
};
export type EscortTuning = {
  count: number; model: number; health: number; shield: number; speed: number; defenseRadius: number; alertSeconds: number;
  gunDamage: number; gunRange: number; gunInterval: number; missileCount: number; missileDamage: number;
  missileLockSeconds: number; missileCooldown: number;
};
export type PatrolPoint = { x: number; z: number };
export type ConvoyTuning = {
  name?: string | null; description?: string | null; patrolCenter?: PatrolPoint | null;
  enabled: boolean; health: number; shield: number; speed: number; reward: number; initialDelaySeconds: number;
  respawnSeconds: number; patrolRadius: number; escort: EscortTuning;
};
type DroneKey = 'scoutX1' | 'droneA' | 'droneB' | 'droneC';
export const convoyNames = ['Colossus', 'CT789 Titan Freighter', 'HEMO EC-01'] as const;
type ConvoyKey = 'colossus' | 'titanFreighter' | 'hemoEc01';
export type NpcTuning = Record<DroneKey, DroneTuning> & Record<ConvoyKey, ConvoyTuning>;

type NumericKey<T> = { [K in keyof T]: T[K] extends number ? K : never }[keyof T];
type Fields<T> = ReadonlyArray<readonly [NumericKey<T>, string, number, number, number?]>;

const droneFields: Fields<DroneTuning> = [
  ['flocks', 'Số đàn', 0, 8], ['dronesPerFlock', 'Drone mỗi đàn', 1, 4],
  ['health', 'Máu (HP)', 20, 1600], ['damage', 'Sát thương mỗi phát (0 để tắt bắn)', 0, 200],
  ['fireInterval', 'Giãn cách mỗi phát (giây)', .25, 5, .01], ['speed', 'Tốc độ tối đa (m/s)', 90, 260],
  ['patrolRadius', 'Bán kính tuần tra (m)', 180, 520], ['defenseRadius', 'Bán kính phản kích (m)', 330, 1250],
  ['attackRange', 'Tầm bắn (m)', 150, 800], ['alertSeconds', 'Thời gian phản kích (giây)', 3, 45],
  ['reward', 'Năng lượng mỗi drone', 1, 120], ['respawnSeconds', 'Hồi lại sau khi cả đàn bị hạ (giây)', 10, 300],
];
type ConvoySettings = Omit<ConvoyTuning, 'health' | 'shield' | 'speed'>;
const spawnFields: Fields<ConvoySettings> = [
  ['reward', 'Năng lượng khi tàu vỡ', 20, 2000], ['initialDelaySeconds', 'Xuất hiện lần đầu (giây)', 5, 180],
  ['respawnSeconds', 'Xuất hiện lại (giây)', 25, 600],
];
const escortFields: Fields<EscortTuning> = [
  ['count', 'Số chiến cơ', 0, 3], ['health', 'Máu mỗi chiếc (HP)', 40, 5000], ['shield', 'Khiên mỗi chiếc', 0, 2000],
  ['speed', 'Tốc độ tối đa (m/s)', 170, 400], ['defenseRadius', 'Bán kính bảo vệ tàu (m)', 650, 1600],
  ['alertSeconds', 'Thời gian phản kích (giây)', 5, 60],
  ['gunDamage', 'Sát thương pháo mỗi phát', 0, 300], ['gunRange', 'Tầm pháo (m)', 100, 850],
  ['gunInterval', 'Giãn cách mỗi phát (giây)', .08, 3, .01],
  ['missileCount', 'Số tên lửa (0 để tắt)', 0, 4], ['missileDamage', 'Sát thương tên lửa', 0, 1000],
  ['missileLockSeconds', 'Thời gian khóa tên lửa (giây)', .15, 4, .01],
  ['missileCooldown', 'Giãn cách phóng tên lửa (giây)', 1, 20],
];
const drones = [['scoutX1', 'Scout Drone X1'], ['droneA', 'Drone A'], ['droneB', 'Drone B'], ['droneC', 'Drone C']] as const;
const models = ['Deck Fighter', 'Scout Drone X1', 'Drone A', 'Drone B', 'Drone C', 'Ravager Midnight'];

function Numbers<T>({ value, fields, onChange }: { value: T; fields: Fields<T>; onChange: (value: T) => void }) {
  return <>{fields.map(([key, label, min, max, step]) => <label className="field" key={String(key)}>
    {label}
    <input type="number" min={min} max={max} step={step ?? 1} required value={Number(value[key])} onChange={event => {
      const next = event.currentTarget.valueAsNumber;
      if (Number.isFinite(next)) onChange({ ...value, [key]: next });
    }} />
  </label>)}</>;
}

export function SurvivalConvoyFields({ value, onChange, disabled, defaultCenter }:
  { value: ConvoySettings; onChange: (value: ConvoySettings) => void; disabled: boolean; defaultCenter: PatrolPoint }) {
  return <>
    <fieldset disabled={disabled}>
      <legend>Xuất hiện và chiến lợi phẩm</legend>
      <label><input type="checkbox" checked={value.enabled} onChange={event => onChange({ ...value, enabled: event.target.checked })} /> Tự động xuất hiện theo cấu hình</label>
      <div className="field-grid">
        <Numbers value={value} fields={spawnFields} onChange={onChange} />
      </div>
    </fieldset>
    <fieldset disabled={disabled}>
      <legend>Phạm vi hoạt động trên Azure Coast</legend>
      <label><input type="checkbox" checked={value.patrolCenter != null}
        onChange={event => onChange({ ...value, patrolCenter: event.target.checked ? defaultCenter : null })} /> Đặt tâm tuần tra riêng</label>
      {value.patrolCenter == null && <p className="hint">Tâm mặc định · X {defaultCenter.x.toLocaleString('vi-VN')} m · Z {defaultCenter.z.toLocaleString('vi-VN')} m</p>}
      <div className="field-grid">
        {value.patrolCenter && <Numbers value={value.patrolCenter}
          fields={[[ 'x', 'Tâm tuần tra X (m)', 13000, 47000 ], [ 'z', 'Tâm tuần tra Z (m)', 35000, 69000 ]]}
          onChange={patrolCenter => onChange({ ...value, patrolCenter })} />}
        <Numbers value={value} fields={[["patrolRadius", "Bán kính tuần tra (m)", 1000, 3600]]} onChange={onChange} />
        <Numbers value={value.escort} fields={[["defenseRadius", "Bán kính bảo vệ tàu (m)", 650, 1600]]}
          onChange={escort => onChange({ ...value, escort })} />
      </div>
    </fieldset>
    <fieldset disabled={disabled}>
      <legend>Chiến cơ hộ tống</legend>
      <div className="field-grid">
        <label className="field">Mô hình
          <select value={value.escort.model} onChange={event => onChange({ ...value, escort: { ...value.escort, model: Number(event.target.value) } })}>
            {models.map((label, index) => <option key={label} value={index}>{label}</option>)}
          </select>
        </label>
        <Numbers value={value.escort} fields={escortFields.filter(([key]) => key !== 'defenseRadius')}
          onChange={escort => onChange({ ...value, escort })} />
      </div>
    </fieldset>
  </>;
}

export function SurvivalNpcSettings<T extends NpcTuning>({ value, onChange, disabled }:
  { value: T; onChange: (value: T) => void; disabled: boolean }) {
  const [droneKey, setDroneKey] = useState<DroneKey>('scoutX1');
  const flocks = drones.reduce((sum, [key]) => sum + value[key].flocks, 0);
  const aircraft = drones.reduce((sum, [key]) => sum + value[key].flocks * value[key].dronesPerFlock, 0);
  const name = drones.find(([key]) => key === droneKey)?.[1];
  return <>
    <p aria-live="polite"><strong>{flocks}/12 đàn · {aircraft}/36 drone</strong>. Đặt số đàn về 0 để tắt loại tương ứng.
      {(flocks > 12 || aircraft > 36) && ' Đang vượt giới hạn worker.'}</p>
    <div className="npc-editor">
      <div className="npc-models" role="group" aria-label="Loại drone">
        {drones.map(([key, label]) => <button type="button" key={key}
          className={`btn${key === droneKey ? ' btn-primary' : ''}`}
          aria-pressed={key === droneKey} onClick={() => setDroneKey(key)}>
          <strong>{label}</strong>
          <small>{value[key].flocks ? `${value[key].flocks} đàn × ${value[key].dronesPerFlock} chiếc` : 'Đang tắt'}</small>
        </button>)}
      </div>
      <fieldset disabled={disabled} className="npc-editor-fields">
        <legend>Thông số {name}</legend>
        <div className="field-grid">
          <Numbers value={value[droneKey]} fields={droneFields} onChange={next => onChange({ ...value, [droneKey]: next })} />
        </div>
      </fieldset>
    </div>
  </>;
}
