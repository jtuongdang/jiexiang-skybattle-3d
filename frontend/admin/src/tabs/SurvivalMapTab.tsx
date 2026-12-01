import { useEffect, useRef, useState } from 'react';
import { apiFetch } from '../api';
import './survivalMap.css';

type Point = { x: number; z: number };
type Raid = { id: string; focus: Point; scoutFlocks: number; endsAtUtc: string };
type Order = { revision: string; event: Raid | null };
type Layout = { center: Point; sectorRadius: number; focusRadius: number; eventOrbit: number; carrierOrbit: number;
  densityGrid: number; flockOffset: number; flockZOffset: number; homes: Point[] };
type MapState = { layout: Layout; order: Order | null; status: {
  reportedAtUtc: string; appliedRevision: string | null; event: Raid | null; carrier: Point | null;
  flocks: { id: number; position: Point; alive: number }[]; density: { position: Point; pilots: number }[]; pilots: number;
} | null };

const mapPath = '/api/admin/survival/map';
const mapImage = '/admin/maps/azure-coast.webp';
const width = 640;
const middle = width / 2;
const mapWidth = 128_000;
const mapHeight = 144_000;
const mapOrigin = { x: -64_000, z: -64_000 };

export function SurvivalMapTab() {
  const [data, setData] = useState<MapState | null>(null);
  const [draft, setDraft] = useState<Point | null>(null);
  const [duration, setDuration] = useState(8);
  const [flocks, setFlocks] = useState(2);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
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
  const current = order?.event;
  const activeEvent = current && Date.parse(current.endsAtUtc) > now ? current : null;
  const focus = activeEvent?.focus ?? draft;
  const flockCount = activeEvent?.scoutFlocks ?? flocks;
  const seconds = activeEvent ? Math.max(0, Math.ceil((Date.parse(activeEvent.endsAtUtc) - now) / 1000)) : 0;
  const scale = width / (layout.sectorRadius * 2 + 1600);
  const x = (point: Point) => middle + (point.x - layout.center.x) * scale;
  const y = (point: Point) => middle + (point.z - layout.center.z) * scale;
  const sources = status?.flocks ?? layout.homes.map((position, i) => ({ id: i + 1, position, alive: 0 }));

  function select(point: Point) {
    if (activeEvent || pending) return;
    if (Math.hypot(point.x - layout.center.x, point.z - layout.center.z) > layout.focusRadius) {
      setNotice('Chọn điểm nằm trong vòng nét đứt.');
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
          ...draft, scoutFlocks: flocks, durationMinutes: duration, revision: order?.revision ?? null
        }) });
      orderMutation.current++;
      setData(previous => previous && ({ ...previous, order: next }));
      if (end) setDraft(null);
      setNotice(end ? 'Đã gửi lệnh quay về tuyến mặc định.' : 'Đã gửi lệnh điều phối cho worker.');
    } catch (error) {
      setNotice((error as Error).message);
    } finally { setBusy(false); }
  }

  return <section className="card survival-map">
    <header className="survival-map-header">
      <div><h2>Bản đồ điều phối Survival</h2><p>Azure Coast · Chọn điểm hội tụ của Colossus và Scout Drone X1</p></div>
      <strong className={`survival-map-state ${live ? 'map-live' : ''}`}>{live ? 'Worker đang phản hồi' : 'Chưa nhận dữ liệu worker'}</strong>
    </header>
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
          <circle cx={middle} cy={middle} r={layout.focusRadius * scale} className="survival-focus-border" />
          <circle cx={middle} cy={middle} r={layout.carrierOrbit * scale} className="survival-home-orbit" />
          {live && status.density.map(({ position, pilots }) =>
            <g key={`${position.x},${position.z}`} transform={`translate(${x(position)} ${y(position)})`}>
              <circle r={9 + Math.sqrt(pilots) * 8} className="survival-density" />
              <text textAnchor="middle" y="4">{pilots}</text>
            </g>)}
          {focus && <g>
            <circle cx={x(focus)} cy={y(focus)} r={1450 * scale} className="survival-raid-area" />
            <circle cx={x(focus)} cy={y(focus)} r={layout.eventOrbit * scale} className="survival-raid-orbit" />
            <text x={x(focus)} y={y(focus) - 1450 * scale - 10} className="survival-raid-label" textAnchor="middle">ĐIỂM HỘI TỤ</text>
            <path d={`M${x(focus) - 7} ${y(focus)}h14m-7 -7v14`} stroke="#ffc27a" strokeWidth="2" />
          </g>}
          {sources.map(source => {
            const aim = focus && source.id <= flockCount ? {
              x: focus.x + (source.id === 1 ? -layout.flockOffset : layout.flockOffset), z: focus.z + layout.flockZOffset
            } : null;
            const sx = x(source.position), sy = y(source.position);
            return <g key={source.id}>
              {aim && <>
                <line x1={sx} y1={sy} x2={x(aim)} y2={y(aim)} className="survival-route" markerEnd="url(#survival-arrow)" />
                <circle cx={x(aim)} cy={y(aim)} r="6" fill="#ffc27a" stroke="#122630" strokeWidth="2" />
              </>}
              <circle cx={sx} cy={sy} r="7" className={source.alive > 0 ? 'survival-flock' : 'survival-flock-empty'} />
              <text x={sx + 12} y={sy + 5}>Scout {source.id}{live ? ` · ${source.alive}/3` : ''}</text>
            </g>;
          })}
          {live && status.carrier && <g>
            {focus && <line x1={x(status.carrier)} y1={y(status.carrier)} x2={x(focus)} y2={y(focus)}
              className="survival-route" markerEnd="url(#survival-arrow)" />}
            <rect x={x(status.carrier) - 6} y={y(status.carrier) - 6} width="12" height="12" rx="2" className="survival-colossus"
              transform={`rotate(45 ${x(status.carrier)} ${y(status.carrier)})`} />
            <text x={x(status.carrier) + 13} y={y(status.carrier) + 5}>Colossus</text>
          </g>}
          <text x="25" y="38" className="survival-map-caption">BẮC ↑</text>
          <path d={`M25 610h${1000 * scale}`} stroke="#d0eff5" strokeWidth="2" />
          <text x="26" y="601" className="survival-map-caption">1 km</text>
        </svg>
        <figcaption><span>⬡ Vùng chơi</span><span>● Scout Drone</span><span>◆ Colossus</span><span>◉ Mật độ phi công</span></figcaption>
      </figure>
      <aside className="survival-map-controls">
        <div className="survival-map-overview">
          <svg viewBox="0 0 128 144" role="img" aria-label="Vị trí vùng Survival trên toàn bản đồ Azure Coast">
            <image href={mapImage} width="128" height="144" />
            <circle cx={(layout.center.x - mapOrigin.x) / 1000} cy={(layout.center.z - mapOrigin.z) / 1000}
              r={layout.sectorRadius / 1000} fill="#ffb66b52" stroke="#ffd6a1" strokeWidth="1.5" />
          </svg>
          <div><h3>Azure Coast</h3><p>Vùng Survival rộng 12,4 km theo đường kính.</p>
            <strong>{live ? `${status.pilots} phi công online` : 'Chưa có số liệu online'}</strong></div>
        </div>
        <div className="survival-map-plan">
          <h3>{activeEvent ? 'Điều phối đang chạy' : 'Lập sự kiện'}</h3>
          {pending && <p role="status">Đang chờ worker áp dụng…</p>}
          {activeEvent ? <p>Còn <strong data-testid="event-countdown">{Math.floor(seconds / 60)}:{String(seconds % 60).padStart(2, '0')}</strong> · {flockCount} đàn hướng về điểm hội tụ</p>
            : <p>Chọn một điểm trong vòng nét đứt để xem trước hướng bay.</p>}
          <p className="survival-map-coords">{focus ? `X ${focus.x.toLocaleString('vi-VN')} m · Z ${focus.z.toLocaleString('vi-VN')} m` : 'Chưa chọn vị trí'}</p>
          {!activeEvent && <>
            <div className="survival-map-directions" aria-label="Chọn hướng">
              {([['Bắc', 0, -1], ['Đông', 1, 0], ['Nam', 0, 1], ['Tây', -1, 0]] as const).map(([label, dx, dz]) =>
                <button key={label} type="button" className="btn" onClick={() => select({
                  x: layout.center.x + dx * 3200, z: layout.center.z + dz * 3200 })}>{label}</button>)}
            </div>
            <label>Số đàn Scout Drone
              <select value={flocks} onChange={event => setFlocks(Number(event.target.value))}>
                <option value="0">0 đàn · Colossus</option><option value="1">1 đàn · 3 drone</option><option value="2">2 đàn · 6 drone</option>
              </select>
            </label>
            <label>Thời lượng (phút)
              <input type="number" min="1" max="15" value={duration} onChange={event => setDuration(event.target.valueAsNumber)} />
            </label>
          </>}
          <button type="button" className="btn btn-primary" onClick={() => void apply(!!activeEvent)}
            disabled={!live || busy || pending || (!activeEvent && (!draft || !Number.isInteger(duration) || duration < 1 || duration > 15))}>
            {activeEvent ? 'Kết thúc sự kiện' : 'Kích hoạt điều phối'}
          </button>
          <p className="survival-map-note" role="status">{readError || notice || 'Colossus và drone bay tới vị trí mới theo tốc độ hiện tại.'}</p>
        </div>
      </aside>
    </div>
  </section>;
}
