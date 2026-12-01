import { useState } from 'react';
import { SurvivalConvoyFields, type ConvoyTuning } from './SurvivalNpcSettings';

export type WarshipHull = Pick<ConvoyTuning, 'health' | 'shield' | 'speed'>;
type Rule = { scale: number; fixed: number | null };
type SurvivalProfile = Record<keyof WarshipHull, Rule> & Omit<ConvoyTuning, keyof WarshipHull>;
export type WarshipBalance = {
  titanFreighter: WarshipHull;
  colossusSurvival: SurvivalProfile;
  titanFreighterSurvival: SurvivalProfile;
};
export type LegacyConvoys = Record<'colossus' | 'titanFreighter', ConvoyTuning>;

const hullFields = [
  ['health', 'Máu thân tàu', 300, 10000],
  ['shield', 'Khiên', 0, 5000],
  ['speed', 'Tốc độ (m/s)', 25, 130],
] as const;

function resolve(rule: Rule, base: number) {
  return Math.round(rule.fixed ?? base * rule.scale);
}

export function fromLegacy(legacy: LegacyConvoys, colossus: WarshipHull): WarshipBalance {
  const toRule = (value: number, base: number): Rule => base > 0 && value / base <= 6
    ? { fixed: null, scale: value / base }
    : { fixed: base === 0 && value === 0 ? null : value, scale: 1 };
  const profile = (ship: ConvoyTuning, base: WarshipHull): SurvivalProfile => ({
    ...ship, health: toRule(ship.health, base.health), shield: toRule(ship.shield, base.shield), speed: toRule(ship.speed, base.speed),
  });
  const titanFreighter = { health: legacy.titanFreighter.health, shield: legacy.titanFreighter.shield, speed: legacy.titanFreighter.speed };
  return { titanFreighter, colossusSurvival: profile(legacy.colossus, colossus),
    titanFreighterSurvival: profile(legacy.titanFreighter, titanFreighter) };
}

export function WarshipBalanceEditor({ balance, colossus, published, publishedColossus, disabled, onChange }:
  { balance: WarshipBalance; colossus: WarshipHull; published: WarshipBalance | null; publishedColossus: WarshipHull;
    disabled: boolean; onChange: (value: WarshipBalance) => void }) {
  const [ship, selectShip] = useState<'colossusSurvival' | 'titanFreighterSurvival'>('colossusSurvival');
  const isColossus = ship === 'colossusSurvival';
  const name = isColossus ? 'Colossus Survival' : 'CT789 Titan Freighter';
  const profile = balance[ship];
  const base = isColossus ? colossus : balance.titanFreighter;
  const publishedBase = isColossus ? publishedColossus : published?.titanFreighter;
  const publishedProfile = published?.[ship];
  const update = (next: SurvivalProfile) => onChange({ ...balance, [ship]: next });

  return <div className="npc-editor">
    <div className="npc-models" role="group" aria-label="Đoàn tàu Survival">
      <button type="button" className={isColossus ? 'btn btn-primary' : 'btn'} aria-pressed={isColossus}
        onClick={() => selectShip('colossusSurvival')}>Colossus Survival</button>
      <button type="button" className={isColossus ? 'btn' : 'btn btn-primary'} aria-pressed={!isColossus}
        onClick={() => selectShip('titanFreighterSurvival')}>CT789 Titan Freighter</button>
    </div>
    <div className="npc-editor-fields">
      {!isColossus && <fieldset disabled={disabled}>
        <legend>Thông số gốc CT789</legend>
        <div className="field-grid">
          {hullFields.map(([key, label, min, max]) => <label key={key} className="field">{label}
            <input type="number" min={min} max={max} step="1" required value={base[key]} onChange={e => {
              if (Number.isFinite(e.target.valueAsNumber)) onChange({ ...balance, titanFreighter: { ...base, [key]: e.target.valueAsNumber } });
            }} />
          </label>)}
        </div>
      </fieldset>}
      <fieldset disabled={disabled}>
        <legend>Thông số áp dụng cho {name}</legend>
        {isColossus && <p className="hint">Thông số gốc lấy từ CVN-01 trong mục Chiến hạm người chơi.</p>}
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
      <SurvivalConvoyFields disabled={disabled} value={profile} onChange={settings => update({ ...profile, ...settings })} />
      <button type="button" className="btn" disabled={disabled} onClick={() => onChange({
        ...balance, colossusSurvival: { ...balance.colossusSurvival, reward: 120 },
        titanFreighterSurvival: { ...balance.titanFreighterSurvival, reward: 180 },
      })}>Điền mức thưởng thử nghiệm 120 / 180</button>
    </div>
  </div>;
}
