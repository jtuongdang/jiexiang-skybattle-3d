import { useState } from 'react';
import { convoyNames, SurvivalConvoyFields, type ConvoyTuning, type PatrolPoint } from './SurvivalNpcSettings';

export type WarshipHull = Pick<ConvoyTuning, 'health' | 'shield' | 'speed'>;
type Rule = { scale: number; fixed: number | null };
type SurvivalProfile = Record<keyof WarshipHull, Rule> & Omit<ConvoyTuning, keyof WarshipHull>;
export type WarshipBalance = {
  titanFreighter: WarshipHull;
  colossusSurvival: SurvivalProfile;
  titanFreighterSurvival: SurvivalProfile;
  hemoEc01?: WarshipHull | null;
  hemoEc01Survival?: SurvivalProfile | null;
};
type CompleteBalance = WarshipBalance & { hemoEc01: WarshipHull; hemoEc01Survival: SurvivalProfile };
export type LegacyConvoys = Record<'colossus' | 'titanFreighter' | 'hemoEc01', ConvoyTuning>;
const hullFrom = ({ health, shield, speed }: ConvoyTuning): WarshipHull => ({ health, shield, speed });
const ships = [
  { profileKey: 'colossusSurvival', baseKey: null },
  { profileKey: 'titanFreighterSurvival', baseKey: 'titanFreighter' },
  { profileKey: 'hemoEc01Survival', baseKey: 'hemoEc01' },
] as const;

const hullFields = [
  ['health', 'Máu thân tàu', 300, 10000],
  ['shield', 'Khiên', 0, 5000],
  ['speed', 'Tốc độ (m/s)', 25, 130],
] as const;

function resolve(rule: Rule, base: number) {
  return Math.round(rule.fixed ?? base * rule.scale);
}

export function fromLegacy(legacy: LegacyConvoys, colossus: WarshipHull): CompleteBalance {
  const toRule = (value: number, base: number): Rule => base > 0 && value / base <= 6
    ? { fixed: null, scale: value / base }
    : { fixed: base === 0 && value === 0 ? null : value, scale: 1 };
  const profile = (ship: ConvoyTuning, base: WarshipHull): SurvivalProfile => ({
    ...ship, health: toRule(ship.health, base.health), shield: toRule(ship.shield, base.shield), speed: toRule(ship.speed, base.speed),
  });
  const titanFreighter = hullFrom(legacy.titanFreighter);
  const hemoEc01 = hullFrom(legacy.hemoEc01);
  return { titanFreighter, hemoEc01, colossusSurvival: profile(legacy.colossus, colossus),
    titanFreighterSurvival: profile(legacy.titanFreighter, titanFreighter),
    hemoEc01Survival: profile(legacy.hemoEc01, hemoEc01) };
}

export function WarshipBalanceEditor({ balance, defaults, colossus, published, publishedColossus, patrolCenters, disabled, onChange }:
  { balance: WarshipBalance; defaults: CompleteBalance; colossus: WarshipHull; published: WarshipBalance | null;
    publishedColossus: WarshipHull; patrolCenters: PatrolPoint[]; disabled: boolean; onChange: (value: WarshipBalance) => void }) {
  const [ship, selectShip] = useState(0);
  const { baseKey, profileKey } = ships[ship];
  const name = convoyNames[ship];
  const profile = balance[profileKey] ?? defaults[profileKey];
  const base = baseKey ? balance[baseKey] ?? defaults[baseKey] : colossus;
  const publishedBase = baseKey ? published?.[baseKey] ?? defaults[baseKey] : publishedColossus;
  const publishedProfile = published?.[profileKey] ?? defaults[profileKey];
  const update = (next: SurvivalProfile) => onChange({
    ...balance, [profileKey]: next, ...(baseKey && { [baseKey]: base }),
  });

  return <div className="npc-editor">
    <div className="npc-models" role="group" aria-label="Đoàn tàu Survival">
      {convoyNames.map((label, index) => <button type="button" key={label}
        className={ship === index ? 'btn btn-primary' : 'btn'} aria-pressed={ship === index}
        onClick={() => selectShip(index)}>{label}</button>)}
    </div>
    <div className="npc-editor-fields">
      <fieldset disabled={disabled}>
        <legend>Thông tin tàu mẹ</legend>
        <div className="field-grid">
          <label className="field">Tên hiển thị
            <input value={profile.name ?? ''} placeholder={name} maxLength={40}
              onChange={e => update({ ...profile, name: e.target.value || null })} />
          </label>
          <label className="field">Mô tả
            <textarea value={profile.description ?? ''} maxLength={300} rows={2}
              onChange={e => update({ ...profile, description: e.target.value || null })} />
          </label>
        </div>
      </fieldset>
      {baseKey && <fieldset disabled={disabled}>
        <legend>Thông số gốc {name}</legend>
        <div className="field-grid">
          {hullFields.map(([key, label, min, max]) => <label key={key} className="field">{label}
            <input type="number" min={min} max={max} step="1" required value={base[key]} onChange={e => {
              if (Number.isFinite(e.target.valueAsNumber)) onChange({
                ...balance, [baseKey]: { ...base, [key]: e.target.valueAsNumber }, [profileKey]: profile,
              });
            }} />
          </label>)}
        </div>
      </fieldset>}
      <fieldset disabled={disabled}>
        <legend>Thông số áp dụng cho {name}</legend>
        {!baseKey && <p className="hint">Thông số gốc lấy từ CVN-01 trong mục Chiến hạm người chơi.</p>}
        <div className="field-grid">
          {hullFields.map(([key, label, min, max]) => {
            const rule = profile[key];
            const effective = resolve(rule, base[key]);
            const live = publishedProfile && publishedBase ? resolve(publishedProfile[key], publishedBase[key]) : null;
            return <div className="field" key={key}>
              <label className="field">{label}
                <select value={rule.fixed == null ? (rule.scale === 1 ? 'inherit' : 'scale') : 'fixed'}
                  onChange={e => update({ ...profile, [key]: e.target.value === 'fixed' ? { scale: 1, fixed: effective } :
                    { scale: e.target.value === 'inherit' ? 1 : rule.scale === 1 ? 0.5 : rule.scale, fixed: null } })}>
                  <option value="inherit">Kế thừa gốc</option>
                  <option value="scale">Nhân hệ số</option>
                  <option value="fixed">Đặt giá trị riêng</option>
                </select>
              </label>
              {rule.fixed != null && <label className="field">Giá trị riêng
                <input type="number" min={min} max={max} step="1" value={rule.fixed} required onChange={e => {
                  if (Number.isFinite(e.target.valueAsNumber)) update({ ...profile, [key]: { ...rule, fixed: e.target.valueAsNumber } });
                }} />
              </label>}
              {rule.fixed == null && rule.scale !== 1 && <label className="field">Hệ số
                <input type="number" min="0" max="6" step="any" value={rule.scale} required
                  onChange={e => {
                    if (Number.isFinite(e.target.valueAsNumber)) update({ ...profile, [key]: { scale: e.target.valueAsNumber, fixed: null } });
                  }} />
              </label>}
              <small>Gốc {base[key]} · {live == null ? '' : `Đang công bố ${live} → `}Bản nháp <strong>{effective}</strong></small>
              {(effective < min || effective > max) && <small className="hint">Giá trị Survival phải nằm trong khoảng {min}–{max}.</small>}
            </div>;
          })}
        </div>
      </fieldset>
      <SurvivalConvoyFields disabled={disabled} value={profile} defaultCenter={patrolCenters[ship]}
        onChange={settings => update({ ...profile, ...settings })} />
      <button type="button" className="btn" disabled={disabled} onClick={() => onChange({
        ...balance, colossusSurvival: { ...balance.colossusSurvival, reward: 120 },
        titanFreighterSurvival: { ...balance.titanFreighterSurvival, reward: 180 },
      })}>Điền mức thưởng thử nghiệm 120 / 180</button>
    </div>
  </div>;
}
