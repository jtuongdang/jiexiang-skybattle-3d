import { lazy, Suspense, useEffect, useState } from 'react';
import { apiFetch, type AircraftCatalogRow } from '../api';

type Point = { x: number; y: number; z: number };
type Effects = { color: string; glow: number; smoke: boolean };
export type RocketModel = {
  id: string; name: string; assetHash: string; builtInFile: string | null; enabled: boolean;
  scale: number; rotation: Point; offset: Point; effects: Effects;
};
type Weapon = {
  classId: number; defaultRocketId: string; allowedRocketIds: string[]; mount: Point; scale: number; effects: Effects | null;
};
type Catalog = { version: number; rockets: RocketModel[]; weapons: Weapon[] };
const RocketPreview = lazy(() => import('./RocketPreview'));
const zero = (): Point => ({ x: 0, y: 0, z: 0 });
const defaultEffects = (): Effects => ({ color: '#ffb950', glow: 1.4, smoke: true });
const newRocket = (): RocketModel => ({
  id: '', name: '', assetHash: '', builtInFile: null, enabled: true, scale: .65, rotation: zero(), offset: zero(), effects: defaultEffects()
});

function PointFields({ label, value, limit, step, onChange }: {
  label: string; value: Point; limit: number; step: number; onChange: (point: Point) => void;
}) {
  return <fieldset><legend>{label}</legend><div className="field-grid">
    {(['x', 'y', 'z'] as const).map(axis => <label className="field" key={axis}>
      {axis.toUpperCase()}<input type="number" min={-limit} max={limit} step={step} value={value[axis]}
        onChange={event => onChange({ ...value, [axis]: event.currentTarget.valueAsNumber || 0 })} />
    </label>)}
  </div></fieldset>;
}

function EffectFields({ value, onChange }: { value: Effects; onChange: (effects: Effects) => void }) {
  return <div className="field-grid">
    <label className="field">Màu đuôi lửa<input type="color" value={value.color}
      onChange={event => onChange({ ...value, color: event.currentTarget.value })} /></label>
    <label className="field">Cường độ phát sáng<input type="number" min={0} max={4} step={.1} value={value.glow}
      onChange={event => onChange({ ...value, glow: event.currentTarget.valueAsNumber || 0 })} /></label>
    <label className="checkbox-row"><input type="checkbox" checked={value.smoke}
      onChange={event => onChange({ ...value, smoke: event.currentTarget.checked })} /> Vệt khói</label>
  </div>;
}

export function RocketManagementTab({ active }: { active: boolean }) {
  const [catalog, setCatalog] = useState<Catalog | null>(null);
  const [aircraft, setAircraft] = useState<AircraftCatalogRow[]>([]);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [model, setModel] = useState<RocketModel>(newRocket);
  const [file, setFile] = useState<File | null>(null);
  const [motion, setMotion] = useState(false);
  const [classId, setClassId] = useState(0);
  const sharesTitanclawProfile = classId === 12 || classId === 16;
  const [weapon, setWeapon] = useState<Weapon | null>(null);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<{ ok: boolean; text: string } | null>(null);

  const select = (entry: RocketModel | null) => {
    setEditingId(entry?.id ?? null);
    setModel(entry ?? newRocket());
    setFile(null);
  };

  useEffect(() => {
    if (!active) return;
    const abort = new AbortController();
    Promise.all([
      apiFetch<Catalog>('/api/rockets/catalog', { signal: abort.signal }),
      apiFetch<{ catalog: AircraftCatalogRow[] }>('/api/admin/economy', { signal: abort.signal })
    ]).then(([next, result]) => {
      setCatalog(next);
      setAircraft(result.catalog);
      select(next.rockets[0] ?? null);
      setNotice(null);
    }).catch(error => {
      if (!abort.signal.aborted) setNotice({ ok: false, text: error.message });
    });
    return () => abort.abort();
  }, [active]);

  useEffect(() => {
    setWeapon(catalog?.weapons.find(item => item.classId === (sharesTitanclawProfile ? 10 : classId)) ?? null);
  }, [catalog, classId, sharesTitanclawProfile]);

  const removeAssignment = (entry: Weapon, id: string): Weapon => {
    const remaining = entry.allowedRocketIds.filter(item => item !== id);
    return { ...entry, defaultRocketId: entry.defaultRocketId === id ? (remaining[0] ?? '') : entry.defaultRocketId, allowedRocketIds: remaining };
  };

  async function save(change: () => Promise<Catalog>, selectedId: string | null) {
    setNotice(null);
    setBusy(true);
    try {
      const request = await change();
      const result = await apiFetch<Catalog>('/api/admin/rockets/catalog', { method: 'PUT', body: JSON.stringify(request) });
      setCatalog(result);
      select(result.rockets.find(item => item.id === selectedId) ?? result.rockets[0] ?? null);
      setNotice({ ok: true, text: `Đã công bố cấu hình rocket v${result.version} cho các trận mới.` });
    } catch (error) {
      setNotice({ ok: false, text: error instanceof Error ? error.message : 'Không lưu được cấu hình.' });
    } finally {
      setBusy(false);
    }
  }

  const uploadFile = (asset: File) => apiFetch<{ assetHash: string }>('/api/admin/rockets/assets', {
    method: 'POST', headers: { 'Content-Type': 'application/octet-stream' }, body: asset
  });

  const previewFile = async () => {
    if (!file) return;
    setBusy(true);
    setNotice(null);
    try {
      const asset = await uploadFile(file);
      setModel(previous => ({ ...previous, ...asset }));
      setFile(null);
      setNotice({ ok: true, text: 'GLB hợp lệ. Lưu mẫu để công bố.' });
    } catch (error) {
      setNotice({ ok: false, text: error instanceof Error ? error.message : 'Không tải được mô hình.' });
    } finally {
      setBusy(false);
    }
  };

  const saveModel = async () => {
    if (!catalog) return;
    if (!file && !model.assetHash) {
      setNotice({ ok: false, text: 'Chọn tệp GLB trước khi lưu mẫu mới.' });
      return;
    }
    await save(async () => {
      const asset = file ? await uploadFile(file) : { assetHash: model.assetHash };
      const next = { ...model, ...asset };
      const rockets = editingId == null ? [...catalog.rockets, next] : catalog.rockets.map(item => item.id === editingId ? next : item);
      const weapons = editingId == null ? catalog.weapons : catalog.weapons.map(item =>
        !next.enabled ? removeAssignment(item, editingId) : {
          ...item, defaultRocketId: item.defaultRocketId === editingId ? next.id : item.defaultRocketId,
          allowedRocketIds: item.allowedRocketIds.map(id => id === editingId ? next.id : id)
        });
      return { ...catalog, rockets, weapons };
    }, model.id);
  };

  const deleteModel = async () => {
    if (!catalog || !editingId || !window.confirm('Xóa mẫu này khỏi danh mục và các máy bay ở những trận mới?')) return;
    await save(async () => ({
      ...catalog, rockets: catalog.rockets.filter(item => item.id !== editingId),
      weapons: catalog.weapons.map(item => removeAssignment(item, editingId))
    }), null);
  };

  const available = catalog?.rockets.filter(item => item.enabled) ?? [];
  const previewAllowed = !file || (file.name.toLowerCase().endsWith('.glb') && file.size <= 4 * 1024 * 1024);

  return <div className="panel-inner">
    {notice && <div role="status" className={`alert-banner ${notice.ok ? 'alert-ok' : 'alert-err'}`}>{notice.text}</div>}
    <section className="card"><h2>Rocket Management</h2>
      <p className="hint">Thay đổi có hiệu lực ở trận mới. Tải GLB 2.0 tĩnh, khép kín, tối đa 4 MB.</p>
      <div className="btn-row">
        <label className="field">Mẫu rocket
          <select value={editingId ?? ''} disabled={busy} onChange={event => select(catalog?.rockets.find(item => item.id === event.currentTarget.value) ?? null)}>
            <option value="">Mẫu mới</option>
            {catalog?.rockets.map(item => <option key={item.id} value={item.id}>{item.name}{item.enabled ? '' : ' (đã tắt)'}</option>)}
          </select>
        </label>
      </div>
      {catalog && <div className="rocket-editor">
        <form onSubmit={event => { event.preventDefault(); void saveModel(); }}>
          <fieldset disabled={busy}>
            <div className="field-grid">
              <label className="field">Tên mẫu<input required maxLength={80} value={model.name}
                onChange={event => setModel({ ...model, name: event.currentTarget.value })} /></label>
              <label className="field">Mã mẫu<input required pattern="[a-z0-9][a-z0-9\x2d]{0,39}" value={model.id}
                onChange={event => setModel({ ...model, id: event.currentTarget.value })} /></label>
              <label className="field">Mô hình GLB<input key={editingId ?? 'new'} type="file" accept=".glb,model/gltf-binary"
                onChange={event => setFile(event.currentTarget.files?.[0] ?? null)} /></label>
              <label className="field">Tỷ lệ mô hình<input type="number" min={.15} max={2} step={.01} value={model.scale}
                onChange={event => setModel({ ...model, scale: event.currentTarget.valueAsNumber || 0 })} /></label>
            </div>
            <PointFields label="Góc xoay (độ)" value={model.rotation} limit={360} step={1} onChange={rotation => setModel({ ...model, rotation })} />
            <PointFields label="Độ lệch mô hình (m)" value={model.offset} limit={4} step={.05} onChange={offset => setModel({ ...model, offset })} />
            <EffectFields value={model.effects} onChange={effects => setModel({ ...model, effects })} />
            <label className="checkbox-row"><input type="checkbox" checked={model.enabled}
              onChange={event => setModel({ ...model, enabled: event.currentTarget.checked })} /> Cho phép gán vào máy bay</label>
            <div className="btn-row">
              {file && <button className="btn" type="button" disabled={!previewAllowed} onClick={() => void previewFile()}>Kiểm tra và xem GLB</button>}
              <button className="btn btn-primary" type="submit" disabled={!previewAllowed}>Lưu mẫu rocket</button>
              {editingId && <button className="btn" type="button" onClick={() => void deleteModel()}>Xóa mẫu</button>}
            </div>
            {!previewAllowed && <p className="hint">Hãy chọn file .glb tối đa 4 MB.</p>}
          </fieldset>
        </form>
        <div>
          {active && previewAllowed && <Suspense fallback={<p>Đang mở trình xem 3D…</p>}><RocketPreview model={model} motion={motion} /></Suspense>}
          <label className="checkbox-row"><input type="checkbox" checked={motion} onChange={event => setMotion(event.currentTarget.checked)} /> Xem hiệu ứng chuyển động</label>
        </div>
      </div>}
    </section>

    <section className="card"><h2>Weapon Configuration</h2>
      <label className="field">Máy bay
        <select value={classId} disabled={busy} onChange={event => setClassId(Number(event.currentTarget.value))}>
          {aircraft.map(item => <option value={item.classId} key={item.classId}>{item.displayName}</option>)}
        </select>
      </label>
      {sharesTitanclawProfile && <p className="hint">Mẫu này dùng rocket của TITANCLAW-X Ω. Chọn TITANCLAW-X Ω để chỉnh cấu hình chung.</p>}
      {weapon && catalog && <form onSubmit={event => {
        event.preventDefault();
        if (sharesTitanclawProfile) return;
        void save(async () => ({ ...catalog, weapons: catalog.weapons.map(item => item.classId === classId ? weapon : item) }), editingId);
      }}>
        <fieldset disabled={busy || sharesTitanclawProfile}>
          <fieldset><legend>Mẫu được phép sử dụng</legend><div className="field-grid">
            {available.map(item => <label className="checkbox-row" key={item.id}>
              <input type="checkbox" checked={weapon.allowedRocketIds.includes(item.id)} onChange={event => {
                const ids = event.currentTarget.checked ? [...weapon.allowedRocketIds, item.id] : weapon.allowedRocketIds.filter(id => id !== item.id);
                setWeapon({ ...weapon, allowedRocketIds: ids, defaultRocketId: ids.includes(weapon.defaultRocketId) ? weapon.defaultRocketId : (ids[0] ?? '') });
              }} /> {item.name}
            </label>)}
          </div></fieldset>
          <div className="field-grid">
            <label className="field">Mẫu mặc định<select value={weapon.defaultRocketId}
              onChange={event => setWeapon({ ...weapon, defaultRocketId: event.currentTarget.value })}>
              {weapon.allowedRocketIds.length === 0 && <option value="">Hiệu ứng dự phòng</option>}
              {available.filter(item => weapon.allowedRocketIds.includes(item.id)).map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
            </select></label>
            <label className="field">Tỷ lệ theo máy bay<input type="number" min={.25} max={1.5} step={.01} value={weapon.scale}
              onChange={event => setWeapon({ ...weapon, scale: event.currentTarget.valueAsNumber || 0 })} /></label>
          </div>
          <PointFields label="Độ lệch vị trí phóng (m, trục cục bộ)" value={weapon.mount} limit={12} step={.05} onChange={mount => setWeapon({ ...weapon, mount })} />
          <label className="checkbox-row"><input type="checkbox" checked={weapon.effects !== null}
            onChange={event => setWeapon({ ...weapon, effects: event.currentTarget.checked ? available.find(item => item.id === weapon.defaultRocketId)?.effects ?? defaultEffects() : null })} /> Dùng hiệu ứng riêng cho máy bay</label>
          {weapon.effects && <EffectFields value={weapon.effects} onChange={effects => setWeapon({ ...weapon, effects })} />}
          <button className="btn btn-primary" type="submit">Lưu cấu hình vũ khí</button>
        </fieldset>
      </form>}
    </section>
  </div>;
}
