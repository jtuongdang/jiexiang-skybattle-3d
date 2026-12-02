import { useEffect, useRef, useState } from 'react';
import { apiFetch } from '../api';
import { convoyNames, type PatrolPoint } from './SurvivalNpcSettings';
import './survivalMap.css';

type Point = PatrolPoint;
type Raid = { id: string; focus: Point; scoutFlocks: number; endsAtUtc: string; convoy: number; flockIds?: number[] | null };
type Zone = { id: string; name: string; center: Point; radius: number };
type Convoy = { kind: number; enabled: boolean; position: Point | null; speed?: number; patrolRadius?: number;
  name?: string | null; description?: string | null };
type Flock = { id: number; position: Point; alive: number; kind: number; capacity: number; transitSpeed?: number };
const droneLabels = ['Scout', 'A', 'B', 'C'];
type Order = { revision: string; event: Raid | null; fleet?: { kind: number; enabled: boolean }[] | null; sectorRadiusMeters?: number | null };
type Layout = { center: Point; sectorRadius: number; minSectorRadius?: number; maxSectorRadius?: number; focusRadius: number; eventOrbit: number; carrierOrbit: number;
  densityGrid: number; flockOffset: number; flockZOffset: number; homes: Point[]; zones: Zone[];
  patrols: { kind: number; center: Point }[] };
type MapState = { layout: Layout; order: Order | null; status: {
  reportedAtUtc: string; appliedRevision: string | null; event: Raid | null; carrier: Point | null; convoys?: Convoy[];
  layoutVersion: number; botLayers?: { id: number; alive: number; center: Point }[];
  flocks: Flock[]; density: { position: Point; pilots: number }[]; pilots: number;
  room?: { capacity: number; reconnecting: number; connecting: number } | null;
  sectorRadiusMeters?: number | null;
} | null };

const distance = (a: Point, b: Point) => Math.hypot(a.x - b.x, a.z - b.z);

const mapPath = '/api/admin/survival/map';
const mapImage = '/admin/maps/azure-coast.webp';
const width = 640;
const middle = width / 2;
const mapWidth = 128_000;
const mapHeight = 144_000;
const mapOrigin = { x: -64_000, z: -64_000 };
const radiusPresets = [10000, 17000, 32000, 64000] as const;

export function SurvivalMapTab() {
  const [data, setData] = useState<MapState | null>(null);
  const [draft, setDraft] = useState<Point | null>(null);
  const [duration, setDuration] = useState(8);
  const [flocks, setFlocks] = useState(2);
  const [convoy, setConvoy] = useState(0);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const [fleetNotice, setFleetNotice] = useState('');
  const [radiusDraft, setRadiusDraft] = useState<number | null>(null);
  const [radiusNotice, setRadiusNotice] = useState('');
  const [readError, setReadError] = useState('');
  const [now, setNow] = useState(Date.now());
  const orderMutation = useRef(0);

  useEffect(() => {
    let mounted = true;
    let inFlight = false;
    async function refresh() {
      setNow(Date.now());
      if (inFlight) return;
      inFlight = true;
      const generation = orderMutation.current;
      try {
        const latest = await apiFetch<MapState>(mapPath);
        if (mounted && generation === orderMutation.current) { setData(latest); setReadError(''); }
      } catch (error) {
        if (mounted) setReadError((error as Error).message);
      } finally { inFlight = false; }
    }
    void refresh();
    const timer = window.setInterval(() => void refresh(), 1600);
    return () => { mounted = false; window.clearInterval(timer); };
  }, []);

  if (!data) return <section className="card"><h2>Bản đồ Survival</h2><p role="status">{readError || 'Đang tải bản đồ…'}</p></section>;
  const { layout, order, status } = data;
  const live = !readError && status != null && now - Date.parse(status.reportedAtUtc) < 8000;
  const pending = live && order != null && order.revision !== status.appliedRevision;
  const current = live && !pending ? status.event : order?.event;
  const activeEvent = current && Date.parse(current.endsAtUtc) > now ? current : null;
  const focus = activeEvent?.focus ?? draft;
  const convoyKind = activeEvent?.convoy ?? convoy;
  const maxFlocks = Math.min(2, status?.flocks.length ?? 2);
  const selectedFlocks = Math.min(flocks, maxFlocks);
  const flockCount = activeEvent?.scoutFlocks ?? selectedFlocks;
  const seconds = activeEvent ? Math.max(0, Math.ceil((Date.parse(activeEvent.endsAtUtc) - now) / 1000)) : 0;
  const scale = width / (layout.sectorRadius * 2 + 1600);
  const x = (point: Point) => middle + (point.x - layout.center.x) * scale;
  const y = (point: Point) => middle + (point.z - layout.center.z) * scale;
  const sources: Flock[] = status?.flocks ?? layout.homes.map((position, i) => ({ id: i + 1, position, alive: 0, kind: 0, capacity: 3 }));
  const convoys: Convoy[] = status?.convoys ?? [{ kind: 0, enabled: true, position: status?.carrier ?? null }];
  const shipName = (kind: number) => convoys.find(ship => ship.kind === kind)?.name ?? convoyNames[kind];
  const selectedShip = convoys.find(item => item.kind === convoy);
  const zone = focus && layout.zones.find(item => distance(item.center, focus) <= item.radius);
  const distant = !!zone && zone.id !== 'lighthouse';
  const flockIds = activeEvent?.flockIds ?? (distant && focus ? [...sources]
    .sort((a, b) => Number(b.alive > 0) - Number(a.alive > 0) || distance(a.position, focus) - distance(b.position, focus) || a.id - b.id)
    .slice(0, flockCount).map(item => item.id) : sources.slice(0, flockCount).map(item => item.id));
  const flockTarget = (point: Point, rank: number) => ({
    x: point.x + (rank === 0 ? -layout.flockOffset : layout.flockOffset),
    z: point.z + layout.flockZOffset,
  });
  let travelSeconds: number | null = null;
  if (distant && focus && selectedShip?.position && selectedShip.speed) {
    travelSeconds = Math.max(0, distance(selectedShip.position, focus) - layout.eventOrbit) / selectedShip.speed + 15;
    flockIds.forEach((id, rank) => {
      const source = sources.find(item => item.id === id);
      if (source && source.alive > 0)
        travelSeconds = Math.max(travelSeconds ?? 0, distance(source.position, flockTarget(focus, rank)) /
          Math.max(1, source.transitSpeed ?? 60));
    });
  }
  const minimumDuration = travelSeconds == null ? 1 : Math.ceil((travelSeconds + 60) / 60);
  const origin = layout.zones[0]?.center ?? layout.center;

  function select(point: Point) {
    if (activeEvent || pending) return;
    if (!layout.zones.some(zone => distance(zone.center, point) <= zone.radius)) {
      setNotice('Chọn điểm trong một vùng điều phối có nét đứt.');
      return;
    }
    setDraft(point);
    setNotice('');
  }

  async function apply(end: boolean) {
    if (!live || pending || busy || (!end && !draft)) return;
    setBusy(true);
    setNotice('');
    try {
      const next = end
        ? await apiFetch<Order>(`${mapPath}/event?revision=${encodeURIComponent(order?.revision ?? '')}`, { method: 'DELETE' })
        : await apiFetch<Order>(`${mapPath}/event`, { method: 'POST', body: JSON.stringify({
          ...draft, scoutFlocks: selectedFlocks, convoy, durationMinutes: duration, revision: order?.revision ?? null
        }) });
      orderMutation.current++;
      setData(previous => previous && ({ ...previous, order: next }));
      if (end) setDraft(null);
      setNotice(end ? 'Đã gửi lệnh quay về tuyến mặc định.' : 'Đã gửi lệnh điều phối cho worker.');
    } catch (error) {
      setNotice((error as Error).message);
    } finally { setBusy(false); }
  }

  async function updateFleet(kind: number, enabled: boolean | null) {
    if (!live || status.layoutVersion < 3 || pending || busy) return;
    setBusy(true);
    setFleetNotice('');
    try {
      const next = await apiFetch<Order>(`${mapPath}/fleet`, {
        method: 'PUT', body: JSON.stringify({ kind, enabled, revision: order?.revision ?? null })
      });
      orderMutation.current++;
      setData(previous => previous && ({ ...previous, order: next }));
      setFleetNotice(enabled == null ? 'Đã gửi lệnh dùng lại cấu hình tàu.' :
        enabled ? 'Đã gửi lệnh thêm tàu.' : 'Đã gửi lệnh thu hồi tàu.');
    } catch (error) {
      setFleetNotice((error as Error).message);
    } finally { setBusy(false); }
  }

  const previewRadius = radiusDraft ?? layout.sectorRadius;
  const minRadius = layout.minSectorRadius ?? 4000;
  const maxRadius = layout.maxSectorRadius ?? 64000;
  const areaKm2 = Math.round(Math.PI * (previewRadius / 1000) * (previewRadius / 1000));
  const coveragePct = Math.min(100, (areaKm2 / 16384) * 100);

  async function saveSectorRadius() {
    if (busy) return;
    setBusy(true);
    setRadiusNotice('');
    try {
      const next = await apiFetch<Order>(`${mapPath}/sector-radius`, {
        method: 'PUT',
        body: JSON.stringify({
          revision: order?.revision ?? null,
          sectorRadiusMeters: Math.round(previewRadius)
        })
      });
      orderMutation.current++;
      setData(previous => previous && ({
        ...previous,
        layout: { ...previous.layout, sectorRadius: Math.round(previewRadius) },
        order: next
      }));
      setRadiusDraft(null);
      setRadiusNotice(`Đã áp dụng bán kính ${(previewRadius / 1000).toLocaleString('vi-VN')} km (đường kính ${(previewRadius * 2 / 1000).toLocaleString('vi-VN')} km).`);
    } catch (error) {
      setRadiusNotice((error as Error).message);
    } finally { setBusy(false); }
  }

  return <section className="card survival-map">
    <header className="survival-map-header">
      <div><h2>Bản đồ điều phối Survival</h2><p>Azure Coast · Chọn điểm hội tụ của đoàn tàu và các đàn drone</p></div>
      <strong className={`survival-map-state ${live ? 'map-live' : ''}`}>{live ? 'Worker đang phản hồi' : 'Chưa nhận dữ liệu worker'}</strong>
    </header>
    {live && status.room && <p role="status">
      {status.pilots}/{status.room.capacity} đang chơi · {status.room.reconnecting} giữ chỗ để vào lại · {status.room.connecting} đang kết nối
    </p>}
    <div className="survival-map-layout">
      <figure className="survival-map-figure">
        <svg viewBox={`0 0 ${width} ${width}`} aria-label="Bản đồ vùng chơi Survival. Chọn điểm bằng chuột hoặc dùng các nút chọn hướng."
          className="survival-map-board" onClick={event => {
            const matrix = event.currentTarget.getScreenCTM();
            if (!matrix) return;
            const at = new DOMPoint(event.clientX, event.clientY).matrixTransform(matrix.inverse());
            select({ x: Math.round(layout.center.x + (at.x - middle) / scale),
              z: Math.round(layout.center.z + (at.y - middle) / scale) });
          }}>
          <defs>
            <pattern id="survival-grid" width={1000 * scale} height={1000 * scale} patternUnits="userSpaceOnUse">
              <path d={`M 0 ${1000 * scale} V 0 H ${1000 * scale}`} fill="none" stroke="#9bd9e0" strokeOpacity=".19" />
            </pattern>
            <marker id="survival-arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="6" markerHeight="6" orient="auto-start-reverse">
              <path d="M0 0 L10 5 L0 10 Z" fill="#ffc27a" />
            </marker>
          </defs>
          <image href={mapImage} x={x(mapOrigin)} y={y(mapOrigin)} width={mapWidth * scale} height={mapHeight * scale} />
          <rect width={width} height={width} fill="#041723" opacity=".36" />
          <rect width={width} height={width} fill="url(#survival-grid)" />
          <circle cx={middle} cy={middle} r={layout.sectorRadius * scale} className="survival-boundary" />
          {layout.patrols.map(patrol => {
            const ship = convoys.find(item => item.kind === patrol.kind);
            return ship?.enabled && <circle key={patrol.kind} cx={x(patrol.center)} cy={y(patrol.center)}
              r={(ship.patrolRadius || layout.carrierOrbit) * scale} className="survival-home-orbit" />;
          })}
          {layout.zones.map(item => <g key={item.id}>
            <circle cx={x(item.center)} cy={y(item.center)} r={item.radius * scale} className="survival-focus-border" />
            <text x={x(item.center)} y={y(item.center) - item.radius * scale - 8} textAnchor="middle"
              className="survival-map-caption">{item.name}</text>
          </g>)}
          {live && status.density.map(({ position, pilots }) =>
            <g key={`${position.x},${position.z}`} transform={`translate(${x(position)} ${y(position)})`}>
              <circle r={9 + Math.sqrt(pilots) * 8} className="survival-density" />
              <text textAnchor="middle" y="4">{pilots}</text>
            </g>)}
          {live && status.botLayers?.filter(layer => layer.alive > 0).map(layer => <g key={layer.id}
            transform={`translate(${x(layer.center)} ${y(layer.center)})`}>
            <path d="M0 -7L7 6H-7Z" fill="#b7edff" stroke="#122630" strokeWidth="2" />
            <text x="10" y="4">AI · {layer.alive}</text>
          </g>)}
          {focus && <g>
            <circle cx={x(focus)} cy={y(focus)} r={1450 * scale} className="survival-raid-area" />
            <circle cx={x(focus)} cy={y(focus)} r={layout.eventOrbit * scale} className="survival-raid-orbit" />
            <text x={x(focus)} y={y(focus) - 1450 * scale - 10} className="survival-raid-label" textAnchor="middle">ĐIỂM HỘI TỤ</text>
            <path d={`M${x(focus) - 7} ${y(focus)}h14m-7 -7v14`} stroke="#ffc27a" strokeWidth="2" />
          </g>}
          {sources.map(source => {
            const rank = flockIds.indexOf(source.id);
            const aim = focus && rank >= 0 ? flockTarget(focus, rank) : null;
            const sx = x(source.position), sy = y(source.position);
            return <g key={source.id}>
              {aim && <>
                <line x1={sx} y1={sy} x2={x(aim)} y2={y(aim)} className="survival-route" markerEnd="url(#survival-arrow)" />
                <circle cx={x(aim)} cy={y(aim)} r="6" fill="#ffc27a" stroke="#122630" strokeWidth="2" />
              </>}
              <circle cx={sx} cy={sy} r="7" className={source.alive > 0 ? 'survival-flock' : 'survival-flock-empty'} />
              <text x={sx + 12} y={sy + 5}>{droneLabels[source.kind]} · {source.id}{live ? ` · ${source.alive}/${source.capacity}` : ''}</text>
            </g>;
          })}
          {live && convoys.map(ship => {
            if (!ship.position) return null;
            const sx = x(ship.position), sy = y(ship.position);
            return <g key={ship.kind}>
              {focus && ship.kind === convoyKind && <line x1={sx} y1={sy} x2={x(focus)} y2={y(focus)}
                className="survival-route" markerEnd="url(#survival-arrow)" />}
              <rect x={sx - 6} y={sy - 6} width="12" height="12" rx="2" className="survival-colossus"
                transform={`rotate(45 ${sx} ${sy})`} />
              <text x={sx + 13} y={sy + 5}>{shipName(ship.kind)}</text>
            </g>;
          })}
          <text x="25" y="38" className="survival-map-caption">BẮC ↑</text>
          <path d={`M25 610h${1000 * scale}`} stroke="#d0eff5" strokeWidth="2" />
          <text x="26" y="601" className="survival-map-caption">1 km</text>
        </svg>
        <figcaption><span>⬡ Vùng chơi</span><span>● Đàn drone</span><span>▲ Phi công AI</span><span>◆ Tàu mẹ</span><span>◉ Mật độ người chơi</span></figcaption>
      </figure>
      <aside className="survival-map-controls">
        <div className="survival-map-overview">
          <svg viewBox="0 0 128 144" role="img" aria-label="Vị trí vùng Survival trên toàn bản đồ Azure Coast">
            <image href={mapImage} width="128" height="144" />
            <circle cx={(layout.center.x - mapOrigin.x) / 1000} cy={(layout.center.z - mapOrigin.z) / 1000}
              r={previewRadius / 1000} fill="#ffb66b52" stroke="#ffd6a1" strokeWidth="1.5" />
          </svg>
          <div><h3>Azure Coast</h3>
            <p>Bán kính <strong>{(previewRadius / 1000).toLocaleString('vi-VN')} km</strong> · Đường kính {(previewRadius * 2 / 1000).toLocaleString('vi-VN')} km (~{areaKm2.toLocaleString('vi-VN')} km², {coveragePct.toFixed(1)}% map).</p>
            <strong>{live ? `${status.pilots} phi công online` : 'Chưa có số liệu online'}</strong></div>
        </div>
        <section className="survival-map-plan" aria-labelledby="survival-radius-heading">
          <h3 id="survival-radius-heading">Bán kính vùng chơi Online</h3>
          <label style={{ display: 'block', marginBlockEnd: '0.45rem' }}>
            <span>Bán kính: <strong>{(previewRadius / 1000).toLocaleString('vi-VN')} km</strong> ({Math.round(previewRadius).toLocaleString('vi-VN')} m)</span>
            <input
              type="range"
              min={minRadius}
              max={maxRadius}
              step={500}
              value={previewRadius}
              onChange={(e) => setRadiusDraft(Number(e.target.value))}
              style={{ width: '100%', marginBlockStart: '0.35rem' }}
            />
          </label>
          <div className="survival-map-directions" role="group" aria-label="Mức bán kính nhanh" style={{ marginBlockEnd: '0.5rem' }}>
            {radiusPresets.map((preset) => (
              <button
                key={preset}
                type="button"
                className="btn"
                aria-pressed={Math.round(previewRadius) === preset}
                onClick={() => setRadiusDraft(preset)}
              >
                {preset === 64000 ? '64 km (Toàn map)' : `${preset / 1000} km`}
              </button>
            ))}
          </div>
          <div className="survival-fleet-actions">
            <button
              type="button"
              className="btn btn-primary"
              disabled={busy || Math.round(previewRadius) === Math.round(layout.sectorRadius)}
              onClick={() => void saveSectorRadius()}
            >
              {busy ? 'Đang áp dụng…' : 'Áp dụng bán kính'}
            </button>
            {radiusDraft !== null && (
              <button type="button" className="btn" disabled={busy} onClick={() => setRadiusDraft(null)}>
                Hủy xem trước
              </button>
            )}
          </div>
          {radiusNotice && <p role="status" style={{ marginBlockStart: '0.4rem' }}>{radiusNotice}</p>}
        </section>
        <section className="survival-map-plan" aria-labelledby="survival-fleet">
          <h3 id="survival-fleet">Tàu mẹ trên bản đồ</h3>
          {live && status.layoutVersion < 3 && <p>Cần cập nhật worker để điều khiển đội tàu.</p>}
          {convoys.map(ship => {
            const override = order?.fleet?.find(item => item.kind === ship.kind);
            const locked = !live || status.layoutVersion < 3 || pending || busy;
            return <div className="survival-fleet-ship" key={ship.kind}>
              <strong>{shipName(ship.kind)}</strong>
              {ship.description && <p>{ship.description}</p>}
              <p className="survival-map-coords">{!live ? 'Chưa có trạng thái' : ship.position
                ? `Đang có mặt · X ${Math.round(ship.position.x).toLocaleString('vi-VN')} · Z ${Math.round(ship.position.z).toLocaleString('vi-VN')}`
                : ship.enabled ? 'Chờ xuất hiện' : 'Đã thu hồi'} · {override ? 'Điều khiển thủ công' : 'Theo cấu hình'}</p>
              <div className="survival-fleet-actions" role="group" aria-label={shipName(ship.kind)}>
                {!ship.position && <button type="button" className="btn btn-primary" disabled={locked}
                  onClick={() => void updateFleet(ship.kind, true)}>Thêm vào bản đồ</button>}
                {ship.enabled && <button type="button" className="btn" disabled={locked}
                  onClick={() => void updateFleet(ship.kind, false)}>Thu hồi</button>}
                {override && <button type="button" className="btn" disabled={locked}
                  onClick={() => void updateFleet(ship.kind, null)}>Dùng cấu hình</button>}
              </div>
            </div>;
          })}
          {(pending || fleetNotice) && <p role="status">{pending ? 'Đang chờ worker áp dụng…' : fleetNotice}</p>}
        </section>
        <div className="survival-map-plan">
          <h3>{activeEvent ? 'Điều phối đang chạy' : 'Lập sự kiện'}</h3>
          {activeEvent ? <p>Còn <strong data-testid="event-countdown">{Math.floor(seconds / 60)}:{String(seconds % 60).padStart(2, '0')}</strong> · {shipName(convoyKind)} + {flockCount} đàn</p>
            : <p>Chọn vùng điều phối để xem trước hướng bay và thời gian tiếp cận.</p>}
          <p className="survival-map-coords">{focus ? `X ${focus.x.toLocaleString('vi-VN')} m · Z ${focus.z.toLocaleString('vi-VN')} m` : 'Chưa chọn vị trí'}</p>
          {!activeEvent && <>
            <div className="survival-map-directions" aria-label="Chọn vùng điều phối">
              {layout.zones.map(item => <button type="button" className="btn" key={item.id}
                aria-pressed={zone?.id === item.id} onClick={() => select(item.center)}>{item.name}</button>)}
            </div>
            <div className="survival-map-directions" aria-label="Chọn hướng tại Lighthouse Reach">
              {([['Bắc', 0, -1], ['Đông', 1, 0], ['Nam', 0, 1], ['Tây', -1, 0]] as const).map(([label, dx, dz]) =>
                <button key={label} type="button" className="btn" onClick={() => select({
                  x: origin.x + dx * 3200, z: origin.z + dz * 3200 })}>{label}</button>)}
            </div>
            <label>Đoàn tàu điều phối
              <select value={convoy} onChange={event => setConvoy(Number(event.target.value))}>
                {convoys.map(item => <option key={item.kind} value={item.kind} disabled={!item.enabled}>{shipName(item.kind)}</option>)}
              </select>
            </label>
            <label>Số đàn drone
              <select value={selectedFlocks} onChange={event => setFlocks(Number(event.target.value))}>
                {Array.from({ length: maxFlocks + 1 }, (_, index) => <option key={index} value={index}>{index} đàn</option>)}
              </select>
            </label>
            <label>Thời lượng (phút)
              <input type="number" min={Math.min(15, minimumDuration)} max="15" value={duration} onChange={event => setDuration(event.target.valueAsNumber)} />
            </label>
            {distant && <p className="hint">{travelSeconds == null
              ? 'Chờ đoàn tàu xuất hiện để ước tính thời gian bay.'
              : `Bay khoảng ${Math.ceil(travelSeconds)} giây · cần ít nhất ${minimumDuration} phút.`}</p>}
          </>}
          <button type="button" className="btn btn-primary" onClick={() => void apply(!!activeEvent)}
            disabled={!live || busy || pending || (!activeEvent && (!selectedShip?.enabled || !draft || (distant && travelSeconds == null) ||
              !Number.isInteger(duration) || duration < minimumDuration || duration > 15))}>
            {activeEvent ? 'Kết thúc sự kiện' : 'Kích hoạt điều phối'}
          </button>
          <p className="survival-map-note" role="status">{readError || notice || 'Đoàn tàu và các đàn được chọn bay tới điểm hội tụ.'}</p>
        </div>
      </aside>
    </div>
  </section>;
}
