import { useEffect, useRef, useState } from 'react';
import { AircraftCatalogRow, AircraftLaserStats, AircraftSimulationStats, HeavyAircraftTuning, apiFetch, StatsVersionFull } from '../api';
import { AircraftIdentity } from '../AircraftIdentity';
import { titanclawCode, titanclawPresets } from '../titanclawPresets';
import { attachDialogLightDismissFallback } from '../a11yForms';
import { useAdminRefresh } from '../commandData';
import { WarshipBalanceEditor, fromLegacy, type LegacyConvoys, type WarshipBalance } from './WarshipBalanceEditor';
import type { PatrolPoint } from './SurvivalNpcSettings';

const laserFields = [
  { key: 'chargeSeconds', label: 'Thời gian nạp (giây)', min: 0.01, max: 5, step: 0.01 },
  { key: 'maxDurationSeconds', label: 'Thời lượng chiếu tối đa (giây)', min: 0.1, max: 10, step: 0.01 },
  { key: 'damagePerSecond', label: 'Sát thương mỗi giây', min: 1, max: 1000, step: 'any' },
  { key: 'maxRangeMeters', label: 'Tầm bắn (m)', min: 1, max: 5000, step: 'any' }
] as const;

const heavyFields = [
  { key: 'lockSeconds', label: 'Thời gian khóa laser (giây)', min: .01, max: 2, step: .01 },
  { key: 'rocketDamageMultiplier', label: 'Sát thương một phát × sát thương rocket', min: .1, max: 10, step: .1 },
  { key: 'cooldownSeconds', label: 'Hồi chiêu laser (giây)', min: .2, max: 30, step: .1 },
  { key: 'pulseSeconds', label: 'Thời lượng tia mỗi phát (giây)', min: .12, max: 2, step: .01 },
  { key: 'rangeMeters', label: 'Tầm khóa và bắn laser (m)', min: 50, max: 5000, step: 10 },
  { key: 'beamScale', label: 'Độ dày tia', min: 1, max: 12, step: .1 },
  { key: 'electricity', label: 'Cường độ tia điện', min: 0, max: 2, step: .1 },
  { key: 'nozzleScale', label: 'Kích thước ống động cơ', min: 1, max: 3, step: .1 },
  { key: 'plumeScale', label: 'Chiều dài lửa động cơ', min: 1, max: 6, step: .1 },
  { key: 'boostMultiplier', label: 'Hệ số lửa khi Boost', min: 1, max: 3, step: .1 }
] as const;

const carrierCode = 'cvn01_colossus';
const titanclawVariants = ['ravager_midnight', 'ravager_reaper_overlord'];

function aircraftGroup(item: AircraftSimulationStats) {
  if (item.aircraftCode === carrierCode) return 'Chiến hạm';
  if (item.aircraftCode === titanclawCode || titanclawVariants.includes(item.aircraftCode)) return 'Dòng TITANCLAW-X Ω';
  return item.laser ? 'Chiến cơ có laser' : 'Chiến cơ tiêu chuẩn';
}

const hullFrom = (item?: AircraftSimulationStats) => item ?
  { health: item.maxHealth, shield: item.maxShield, speed: item.maxThrottleSpeed } : null;

export function StatsVersionsTab({ active = true, vehicle }: { active?: boolean; vehicle: 'aircraft' | 'warships' | 'convoys' }) {
  const [catalog, setCatalog] = useState<AircraftCatalogRow[]>([]);
  const [versions, setVersions] = useState<StatsVersionFull[]>([]);
  const [workingItems, setWorkingItems] = useState<AircraftSimulationStats[]>([]);
  const [survivalConfig, setSurvivalConfig] = useState<{ tuning: LegacyConvoys; patrolCenters: PatrolPoint[] } | null>(null);
  const legacy = survivalConfig?.tuning;
  const [workingWarships, setWorkingWarships] = useState<WarshipBalance | null>(null);
  const [useLegacyWarships, setUseLegacyWarships] = useState(false);
  const [preferredAircraftCode, setPreferredAircraftCode] = useState<string>('falcon_x');
  const [draftTitle, setDraftTitle] = useState<string>('Bản cân bằng thông số mô phỏng');
  const [draftNotes, setDraftNotes] = useState<string>('Điều chỉnh thông số bay & chiến đấu');
  const [busy, setBusy] = useState(false);
  const [banner, setBanner] = useState<{ ok: boolean; text: string } | null>(null);

  const publishDialogRef = useRef<HTMLDialogElement | null>(null);
  const formEdited = useRef(false);

  const loadVersions = async (resetForm = false) => {
    const [res, economy] = await Promise.all([
      apiFetch<{ items: StatsVersionFull[] }>('/api/admin/stats-versions'),
      apiFetch<{ catalog: AircraftCatalogRow[] }>('/api/admin/economy')
    ]);
    setCatalog(economy.catalog);
    setVersions(res.items);
    const existingDraft = res.items.find((v) => v.header.status === 'Draft');
    const activePub = res.items.find((v) => v.header.isActivePublished) ?? res.items[0];
    const base = existingDraft ?? activePub;
    if (base && (resetForm || !formEdited.current)) {
      setWorkingItems(structuredClone(base.items));
      setWorkingWarships(base.warships ?? null);
      setUseLegacyWarships(false);
      formEdited.current = false;
      if (existingDraft) {
        setDraftTitle(existingDraft.header.title);
        setDraftNotes(existingDraft.header.notes);
      }
    }
  };

  useEffect(() => {
    loadVersions().catch((err) => setBanner({ ok: false, text: (err as Error).message }));
  }, []);

  useEffect(() => {
    if (!active || vehicle === 'aircraft' || legacy) return;
    apiFetch<{ tuning: LegacyConvoys; patrolCenters: PatrolPoint[] }>('/api/admin/survival/config')
      .then(setSurvivalConfig)
      .catch(err => setBanner({ ok: false, text: (err as Error).message }));
  }, [active, vehicle, legacy]);

  useEffect(() => attachDialogLightDismissFallback(publishDialogRef.current), []);
  useAdminRefresh(() => loadVersions().catch(() => {}), active);

  const selectable = workingItems.filter(item => (item.aircraftCode === carrierCode) === (vehicle === 'warships'));
  const selectedAircraftCode = selectable.find(item => item.aircraftCode === preferredAircraftCode)?.aircraftCode
    ?? selectable[0]?.aircraftCode;
  const sharesTitanclawProfile = selectedAircraftCode !== undefined && titanclawVariants.includes(selectedAircraftCode);
  const currentAircraft = workingItems.find((i) =>
    i.aircraftCode === (sharesTitanclawProfile ? titanclawCode : selectedAircraftCode));
  const currentLaser = currentAircraft?.laser;
  const currentHeavy = currentAircraft?.heavy;
  const draftVersion = versions.find((v) => v.header.status === 'Draft');
  const activePublished = versions.find((v) => v.header.isActivePublished);
  const publishedHull = hullFrom(activePublished?.items.find(item => item.aircraftCode === carrierCode));
  const workingHull = hullFrom(workingItems.find(item => item.aircraftCode === carrierCode));
  const legacyBalance = legacy && publishedHull ? fromLegacy(legacy, publishedHull) : null;
  const publishedWarships = activePublished?.warships ?? legacyBalance;
  const balance = workingWarships ?? (useLegacyWarships && legacy && workingHull ? fromLegacy(legacy, workingHull) : legacyBalance);
  const carrierBaseChanged = publishedHull && workingHull && (publishedHull.health !== workingHull.health ||
    publishedHull.shield !== workingHull.shield || publishedHull.speed !== workingHull.speed);

  const updateField = <K extends keyof AircraftSimulationStats>(key: K, value: AircraftSimulationStats[K]) => {
    formEdited.current = true;
    setWorkingItems((prev) =>
      prev.map((item) => (item.aircraftCode === selectedAircraftCode ? { ...item, [key]: value } : item))
    );
  };

  const updateLaser = (key: keyof AircraftLaserStats, value: number) => {
    formEdited.current = true;
    setWorkingItems((items) => items.map((item) =>
      item.aircraftCode === selectedAircraftCode && item.laser
        ? { ...item, laser: { ...item.laser, [key]: value } }
        : item));
  };

  const updateHeavy = <K extends keyof HeavyAircraftTuning>(key: K, value: HeavyAircraftTuning[K]) => {
    if (currentHeavy) updateField('heavy', { ...currentHeavy, [key]: value });
  };

  const handleSaveDraft = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setBanner(null);
    try {
      const res = await apiFetch<{ ok: boolean; message: string; draft: StatsVersionFull }>('/api/admin/stats-versions/draft', {
        method: 'POST',
        body: JSON.stringify({
          title: draftTitle,
          notes: draftNotes,
          items: workingItems,
          warships: workingWarships ?? (!useLegacyWarships && carrierBaseChanged ? legacyBalance : null),
          useLegacyWarships,
        })
      });
      setBanner({ ok: true, text: res.message });
      await loadVersions(true);
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const executePublish = async () => {
    const targetVer = draftVersion?.header.versionNumber;
    if (!targetVer) return;
    setBusy(true);
    setBanner(null);
    try {
      const res = await apiFetch<{ ok: boolean; message: string }>(
        `/api/admin/stats-versions/${targetVer}/publish`,
        {
          method: 'POST',
          body: JSON.stringify({ reason: `Công bố phiên bản v${targetVer}: ${draftTitle}` })
        }
      );
      setBanner({ ok: true, text: res.message });
      await loadVersions(true);
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const draftActions = <div className="btn-row">
    <button type="submit" className="btn btn-primary" disabled={busy}>
      Lưu Bản nháp (Draft {draftVersion ? `v${draftVersion.header.versionNumber}` : 'mới'})
    </button>
    <button
      type="button"
      className="btn"
      disabled={busy || !draftVersion || formEdited.current}
      onClick={() => publishDialogRef.current?.showModal()}
    >
      Công bố Bản nháp {draftVersion ? `v${draftVersion.header.versionNumber}` : ''} thành Phiên bản Chính thức...
    </button>
  </div>;

  return (
    <div className="panel-inner">
      {banner && (
        <div role="status" className={`alert-banner ${banner.ok ? 'alert-ok' : 'alert-err'}`}>
          {banner.text}
        </div>
      )}

      {/* Version History Overview */}
      {vehicle !== 'convoys' && versions.length > 0 && !selectedAircraftCode && <section className="card">
        <p>Chưa có thông số cho loại phương tiện này trong phiên bản đang chọn.</p>
      </section>}
      {vehicle !== 'convoys' && selectedAircraftCode && currentAircraft && (
        <section className="card" aria-labelledby="sim-editor-heading">
          <h2 id="sim-editor-heading">{vehicle === 'warships' ? 'Thông số chiến hạm' : 'Thông số máy bay'}</h2>

          <form action="/api/admin/stats-versions/draft" method="POST" onSubmit={handleSaveDraft} aria-labelledby="sim-editor-heading">
            {vehicle === 'warships' && <p className="hint">
              Đây là bộ gốc của CVN-01. Colossus Survival nhận các giá trị theo quy tắc đang đặt ở mục Tàu hàng &amp; Hộ tống.
            </p>}
            <div className="field aircraft-model-field">
              <label htmlFor="sim-aircraft-picker">{vehicle === 'warships' ? 'Chọn chiến hạm' : 'Chọn mẫu máy bay'}</label>
              <select id="sim-aircraft-picker" name="aircraftPicker" value={selectedAircraftCode}
                onChange={e => setPreferredAircraftCode(e.target.value)}>
                {['Chiến cơ tiêu chuẩn', 'Chiến cơ có laser', 'Dòng TITANCLAW-X Ω', 'Chiến hạm'].map(group => {
                  const items = selectable.filter(item => aircraftGroup(item) === group);
                  return items.length > 0 && <optgroup key={group} label={group}>
                    {items.map(item => <option key={item.aircraftCode} value={item.aircraftCode}>
                      {catalog.find(entry => entry.aircraftCode === item.aircraftCode)?.displayName ?? item.aircraftCode}
                    </option>)}
                  </optgroup>;
                })}
              </select>
            </div>
            <div className="field-grid">
              <div className="field">
                <label htmlFor="draft-title-input">Tiêu đề bản nháp</label>
                <input
                  type="text"
                  id="draft-title-input"
                  name="title"
                  required
                  value={draftTitle}
                  onChange={(e) => { formEdited.current = true; setDraftTitle(e.target.value); }}
                />
              </div>
              <div className="field">
                <label htmlFor="draft-notes-input">Ghi chú thay đổi</label>
                <input
                  type="text"
                  id="draft-notes-input"
                  name="notes"
                  value={draftNotes}
                  onChange={(e) => { formEdited.current = true; setDraftNotes(e.target.value); }}
                />
              </div>

            </div>

            <AircraftIdentity code={selectedAircraftCode}
              name={catalog.find((entry) => entry.aircraftCode === selectedAircraftCode)?.displayName} />
            {sharesTitanclawProfile && (
              <div className="btn-row">
                <p className="hint">Mẫu này dùng chung thông số với TITANCLAW-X Ω.</p>
                <button type="button" className="btn" onClick={() => setPreferredAircraftCode(titanclawCode)}>Mở thông số TITANCLAW-X Ω</button>
              </div>
            )}

            {selectedAircraftCode === titanclawCode && (
              <fieldset>
                <legend>Chọn nhanh sức mạnh TITANCLAW-X Ω</legend>
                <div className="preset-grid">
                  {titanclawPresets.map((preset) => (
                    <button key={preset.name} type="button" className="btn preset-card" disabled={busy}
                      onClick={() => {
                        formEdited.current = true;
                        setWorkingItems((items) => items.map((item) =>
                          item.aircraftCode === titanclawCode ? { ...item, ...preset.stats } : item));
                        setDraftTitle(`TITANCLAW-X Ω · ${preset.name}`);
                        setDraftNotes(`Áp dụng mức ${preset.name} cho TITANCLAW-X Ω`);
                        setBanner({ ok: true, text: `Đã điền mức ${preset.name}. Lưu bản nháp và công bố để áp dụng cho trận mới.` });
                      }}>
                      <strong>{preset.name}</strong>
                      <span>{preset.description}</span>
                    </button>
                  ))}
                </div>
                <p className="hint">Có thể chỉnh từng ô sau khi chọn mức. Tụ 20.000 năng lượng và kỹ năng E/R dùng cấu hình của bản game.</p>
              </fieldset>
            )}

            <fieldset disabled={sharesTitanclawProfile}>
              <legend>Chiến đấu, Máu, Khiên &amp; Hồi chiêu Kỹ năng [Q] ({currentAircraft.aircraftCode})</legend>
              <div className="field-grid">
                <div className="field">
                  <label htmlFor="st-hp">Máu tối đa — MaxHealth</label>
                  <input type="number" id="st-hp" name="maxHealth" step="10" min={200} max={['titanclaw_magma_crown', 'cvn01_colossus'].includes(currentAircraft.aircraftCode) ? 50000 : 5000} required value={currentAircraft.maxHealth} onChange={(e) => updateField('maxHealth', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-sh">Khiên tối đa — MaxShield</label>
                  <input type="number" id="st-sh" name="maxShield" step="10" min={0} max={['titanclaw_magma_crown', 'cvn01_colossus'].includes(currentAircraft.aircraftCode) ? 30000 : 3000} required value={currentAircraft.maxShield} onChange={(e) => updateField('maxShield', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-gun">Sát thương pháo — GunDamage (5–500)</label>
                  <input type="number" id="st-gun" name="gunDamage" step="1" min={5} max={500} required value={currentAircraft.gunDamage} onChange={(e) => updateField('gunDamage', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-fireint">Giãn cách bắn pháo — GunFireInterval (0.03–1.50s)</label>
                  <input type="number" id="st-fireint" name="gunFireInterval" step="0.005" min={0.03} max={1.5} required value={currentAircraft.gunFireInterval} onChange={(e) => updateField('gunFireInterval', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-mis">Số tên lửa — MaxMissileCharges (0–8)</label>
                  <input type="number" id="st-mis" name="maxMissileCharges" min={0} max={8} required value={currentAircraft.maxMissileCharges} onChange={(e) => updateField('maxMissileCharges', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-lock">Thời gian khóa mục tiêu — MissileLock (0.25–5.0s)</label>
                  <input type="number" id="st-lock" name="missileLockAcquireSeconds" step="0.05" min={0.25} max={5.0} required value={currentAircraft.missileLockAcquireSeconds} onChange={(e) => updateField('missileLockAcquireSeconds', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-abdur">Thời lượng kỹ năng [Q] (0.2–15.0s)</label>
                  <input type="number" id="st-abdur" name="abilityDurationSeconds" step="0.1" min={0.2} max={15.0} required value={currentAircraft.abilityDurationSeconds} onChange={(e) => updateField('abilityDurationSeconds', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-abcd">Hồi chiêu kỹ năng [Q] (2.0–60.0s)</label>
                  <input type="number" id="st-abcd" name="abilityCooldownSeconds" step="0.5" min={2.0} max={60.0} required value={currentAircraft.abilityCooldownSeconds} onChange={(e) => updateField('abilityCooldownSeconds', Number(e.target.value))} />
                </div>
              </div>
            </fieldset>

            {currentHeavy && (
              <fieldset disabled={sharesTitanclawProfile}>
                <legend>Laser bám mục tiêu và động cơ · {currentAircraft.aircraftCode}</legend>
                <p className="hint">Giữ chuột trái để khóa và bắn một phát. E hoặc chuột phải phóng rocket. Titanclaw dùng F cho Dragon Crown.</p>
                <div className="field-grid">
                  {heavyFields.map(({ key, label, min, max, step }) => (
                    <div className="field" key={key}>
                      <label htmlFor={`heavy-${key}`}>{label}</label>
                      <input id={`heavy-${key}`} name={`heavy.${key}`} type="number" required
                        min={min} max={max} step={step} value={currentHeavy[key]}
                        onChange={event => updateHeavy(key, Number(event.currentTarget.value))} />
                    </div>
                  ))}
                  <div className="field">
                    <label htmlFor="heavy-color">Màu laser và lửa động cơ</label>
                    <input id="heavy-color" name="heavy.color" type="color" value={currentHeavy.color}
                      onChange={event => updateHeavy('color', event.currentTarget.value)} />
                  </div>
                </div>
                <p className="hint">Lưu bản nháp rồi công bố. Trận mới dùng phiên bản đã công bố, với sát thương từng phát tính trên sát thương rocket của máy chủ.</p>
              </fieldset>
            )}
            {currentLaser && !currentHeavy && (
              <fieldset disabled={sharesTitanclawProfile}>
                <legend>Laser trong trận online và Huấn luyện Offline</legend>
                <div className="field-grid">
                  {laserFields.map(({ key, label, min, max, step }) => (
                    <div className="field" key={key}>
                      <label htmlFor={`laser-${key}`}>{label}</label>
                      <input id={`laser-${key}`} name={`laser.${key}`} type="number"
                        min={min} max={max} step={step} required value={currentLaser[key]}
                        onChange={(e) => updateLaser(key, Number(e.target.value))} />
                    </div>
                  ))}
                </div>
                <p className="hint">Lưu bản nháp rồi công bố để áp dụng cho trận online hoặc lượt Huấn luyện mới của máy bay này.</p>
              </fieldset>
            )}

            <fieldset disabled={sharesTitanclawProfile}>
              <legend>Tham số Vật lý Bay &amp; Độ cơ động ({currentAircraft.aircraftCode})</legend>
              <div className="field-grid">
                <div className="field">
                  <label htmlFor="st-minspd">Tốc độ tối thiểu — MinSpeed</label>
                  <input type="number" id="st-minspd" name="minSpeed" step="1" min={currentAircraft.aircraftCode === 'cvn01_colossus' ? 0 : 20} max={120} required value={currentAircraft.minSpeed} onChange={(e) => updateField('minSpeed', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-maxspd">Tốc độ hành trình — MaxThrottleSpeed (m/s)</label>
                  <input type="number" id="st-maxspd" name="maxThrottleSpeed" step="any" min={80} max={['titanclaw_magma_crown', 'cvn01_colossus'].includes(currentAircraft.aircraftCode) ? 500 : 320} required value={currentAircraft.maxThrottleSpeed} onChange={(e) => updateField('maxThrottleSpeed', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-bstspd">Tốc độ Boost — BoostMaxSpeed (m/s)</label>
                  <input type="number" id="st-bstspd" name="boostMaxSpeed" step="any" min={110} max={['titanclaw_magma_crown', 'cvn01_colossus'].includes(currentAircraft.aircraftCode) ? 800 : 420} required value={currentAircraft.boostMaxSpeed} onChange={(e) => updateField('boostMaxSpeed', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-acc">Gia tốc — Acceleration (10–260)</label>
                  <input type="number" id="st-acc" name="acceleration" step="1" min={10} max={260} required value={currentAircraft.acceleration} onChange={(e) => updateField('acceleration', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-pitch">Tốc độ ngóc PitchDeg (20–180)</label>
                  <input type="number" id="st-pitch" name="pitchSpeedDeg" step="1" min={20} max={180} required value={currentAircraft.pitchSpeedDeg} onChange={(e) => updateField('pitchSpeedDeg', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-yaw">Tốc độ liệng YawDeg (15–140)</label>
                  <input type="number" id="st-yaw" name="yawSpeedDeg" step="1" min={currentAircraft.aircraftCode === 'cvn01_colossus' ? 2 : 15} max={140} required value={currentAircraft.yawSpeedDeg} onChange={(e) => updateField('yawSpeedDeg', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-roll">Tốc độ lật cánh RollDeg (40–300)</label>
                  <input type="number" id="st-roll" name="rollSpeedDeg" step="1" min={40} max={300} required value={currentAircraft.rollSpeedDeg} onChange={(e) => updateField('rollSpeedDeg', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="st-bank">Góc nghiêng rẽ chuột BankDeg (5–65)</label>
                  <input type="number" id="st-bank" name="mouseTurnBankAngleDeg" step="1" min={5} max={65} required value={currentAircraft.mouseTurnBankAngleDeg} onChange={(e) => updateField('mouseTurnBankAngleDeg', Number(e.target.value))} />
                </div>
              </div>
            </fieldset>

            {draftActions}
          </form>
        </section>
      )}

      {vehicle === 'convoys' && <section className="card" aria-labelledby="warship-convoy-editor">
        <h2 id="warship-convoy-editor">Tàu mẹ và hộ tống Survival</h2>
        <p className="hint">Thông số áp dụng từ lần xuất hiện tiếp theo. Vào Bản đồ Survival để thêm hoặc thu hồi tàu ngay.</p>
        {balance && legacyBalance && survivalConfig && workingHull && publishedHull
          ? <form onSubmit={handleSaveDraft}>
              <WarshipBalanceEditor balance={balance} defaults={legacyBalance} patrolCenters={survivalConfig.patrolCenters}
                colossus={workingHull} published={publishedWarships} publishedColossus={publishedHull}
                disabled={busy} onChange={value => {
                  formEdited.current = true;
                  setWorkingWarships(value);
                  setUseLegacyWarships(false);
                }} />
              <label className="field aircraft-model-field">Tiêu đề bản nháp
                <input value={draftTitle} required onChange={e => { formEdited.current = true; setDraftTitle(e.target.value); }} />
              </label>
              {draftActions}
            </form>
          : <p role="status">Đang lấy bộ thông số gốc và cấu hình Survival.</p>}
      </section>}

      <details className="card" aria-labelledby="versions-overview-heading">
        <summary id="versions-overview-heading">Lịch sử thông số mô phỏng</summary>
        <div className="btn-row" style={{ justifyContent: 'space-between' }}>
          <span className="badge badge-live">
            Đang áp dụng cho trận mới: v{activePublished?.header.versionNumber ?? 1}
          </span>
        </div>
        <p className="hint">
          Trận online chốt phiên bản thông số khi bắt đầu. Huấn luyện Offline lấy cấu hình laser đã công bố khi vào lượt mới.
        </p>

        <div tabIndex={0} role="region" aria-labelledby="versions-table-caption" className="table-wrapper">
          <table
            style={{
              ['--label-2' as string]: '"Trạng thái"',
              ['--label-3' as string]: '"Tiêu đề"',
              ['--label-4' as string]: '"Người tạo / công bố"',
              ['--label-5' as string]: '"Thao tác"'
            }}
          >
            <caption id="versions-table-caption">Lịch sử phiên bản thông số ({versions.length})</caption>
            <thead>
              <tr>
                <th scope="col">Phiên bản</th>
                <th scope="col">Trạng thái</th>
                <th scope="col">Tiêu đề &amp; Ghi chú</th>
                <th scope="col">Cập nhật bởi</th>
                <th scope="col">Nạp vào trình sửa</th>
              </tr>
            </thead>
            <tbody>
              {versions.map((v) => (
                <tr key={v.header.versionNumber}>
                  <th scope="row">v{v.header.versionNumber}</th>
                  <td>
                    {v.header.isActivePublished
                      ? '● ĐANG CÔNG BỐ (ACTIVE)'
                      : v.header.status === 'Draft'
                      ? '✎ BẢN NHÁP (DRAFT)'
                      : 'Lưu trữ (Archived)'}
                  </td>
                  <td>
                    <strong>{v.header.title}</strong> — {v.header.notes}
                  </td>
                  <td>{v.header.publishedBy ?? v.header.createdBy}</td>
                  <td>
                    <button
                      type="button"
                      className="btn"
                      onClick={() => {
                        formEdited.current = true;
                        setWorkingItems(structuredClone(v.items));
                        setWorkingWarships(v.warships ?? null);
                        setUseLegacyWarships(v.warships == null);
                        setBanner({ ok: true, text: `Đã nạp thông số từ v${v.header.versionNumber} vào trình soạn bản nháp.` });
                      }}
                    >
                      Nạp làm mẫu nháp
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>

      <dialog
        ref={publishDialogRef}
        closedby="any"
        aria-labelledby="publish-dialog-title"
        onClose={(e) => {
          const dlg = e.currentTarget;
          if (dlg.returnValue === 'confirm') {
            executePublish();
          }
          dlg.returnValue = '';
        }}
      >
        <h1 id="publish-dialog-title">Công bố Phiên bản v{draftVersion?.header.versionNumber}?</h1>
        <p>
          Các trận đấu mở mới từ thời điểm công bố sẽ khóa và đồng bộ thông số <strong>v{draftVersion?.header.versionNumber}</strong> giữa Dedicated Server và Godot Client. Trận đang diễn ra giữ phiên bản cũ. Survival dùng thông số mới từ lần tàu xuất hiện tiếp theo sau khi worker nhận bản công bố.
        </p>
        <form method="dialog" className="btn-row" style={{ justifyContent: 'flex-end' }}>
          <button type="submit" value="cancel" className="btn" autoFocus>
            Chưa công bố
          </button>
          <button type="submit" value="confirm" className="btn btn-primary">
            Xác nhận công bố v{draftVersion?.header.versionNumber}
          </button>
        </form>
      </dialog>
    </div>
  );
}
