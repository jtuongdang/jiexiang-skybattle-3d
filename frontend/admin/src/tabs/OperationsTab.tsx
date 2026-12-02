import { useEffect, useRef, useState } from 'react';
import { apiFetch, PrivateRoomStatus } from '../api';
import { attachDialogLightDismissFallback } from '../a11yForms';
import { CommandIcon } from '../CommandIcon';
import { SurvivalSettingsPanel } from './SurvivalSettingsPanel';
import { PrivateRoomGovernancePanel } from './PrivateRoomGovernancePanel';
import { CommandData, TelemetrySample } from '../commandData';

function formatDuration(sec: number): string {
  const s = Math.max(0, Math.floor(sec));
  return `${String(Math.floor(s / 3600)).padStart(2, '0')}:${String(Math.floor(s % 3600 / 60)).padStart(2, '0')}:${String(s % 60).padStart(2, '0')}`;
}
const timeLabel = (time: string | null | undefined) => time ? new Date(time).toLocaleTimeString('vi-VN') : '—';
const processHelp = 'API hiện tại chưa hỗ trợ điều khiển tiến trình. Cần khởi động/dừng trên máy chủ.';
const publicModes = [
  ['Domination', 'Domination 4v4'], ['CarrierBattle', 'Chiến hạm 4v4'],
  ['EndlessAirspace', 'Endless Airspace'], ['OpenSurvival', 'Open World Survival'],
] as const;

function Sparkline({ samples }: { samples: TelemetrySample[] }) {
  const values = samples.filter(sample => sample.players !== null);
  if (!values.length) return <span className="sparkline-empty">Chờ telemetry trực tiếp</span>;
  const end = samples.at(-1)!.time;
  const max = Math.max(1, ...values.map(sample => sample.players!));
  const point = (sample: TelemetrySample) => `${(2 + (sample.time - end + 900_000) / 900_000 * 176).toFixed(1)},${(27 - sample.players! / max * 22).toFixed(1)}`;
  const segments: string[][] = [[]];
  for (const sample of samples) {
    if (sample.players === null) { if (segments.at(-1)!.length) segments.push([]); }
    else segments.at(-1)!.push(point(sample));
  }
  return <svg className="sparkline" viewBox="0 0 180 32" role="img" aria-label="Số phi công Domination trực tuyến, cửa sổ 15 phút, thu thập từ lúc mở trang">
    <path d="M2 29H178" stroke="#E2E8F0" fill="none" />
    {segments.filter(segment => segment.length).map((segment, index) => <polyline key={index} points={segment.join(' ')} fill="none" stroke="#0284C7" strokeWidth="1.8" strokeLinejoin="round" />)}
    {samples.at(-1)?.players !== null && <circle cx={178} cy={27 - values.at(-1)!.players! / max * 22} r="2.5" fill="#0284C7" />}
  </svg>;
}

export function OperationsTab({ command, onOpenAircraft }: { command: CommandData; onOpenAircraft: () => void }) {
  const { data, connected, lastReceived, samples, lines, addLine } = command;
  const [room, setRoom] = useState<PrivateRoomStatus | null>(null);
  const [maxPlayers, setMaxPlayers] = useState(8);
  const [appliedCapacity, setAppliedCapacity] = useState(8);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  const [closeRoomCode, setCloseRoomCode] = useState('');
  const [logSource, setLogSource] = useState('all');
  const closeDialogRef = useRef<HTMLDialogElement | null>(null);
  const consoleRef = useRef<HTMLElement | null>(null);
  const mutationInFlight = useRef(false);
  const latestRoom = useRef<PrivateRoomStatus | null>(null);

  // A dashboard poll started before a room command must not overwrite its response.
  useEffect(() => {
    latestRoom.current = data?.privateRoom ?? null;
    if (!mutationInFlight.current) setRoom(data?.privateRoom ?? null);
  }, [data]);
  useEffect(() => attachDialogLightDismissFallback(closeDialogRef.current), []);

  const runRoomAction = async (action: 'create' | 'start' | 'close' | 'lock' | 'unlock', targetCode?: string) => {
    if (mutationInFlight.current || !connected) return;
    const code = targetCode ?? room?.code;
    if (action !== 'create' && !code) return;
    mutationInFlight.current = true;
    setBusy(true); setNotice(null);
    const changeLock = action === 'lock' || action === 'unlock';
    const path = action === 'create' ? '/api/admin/rooms'
      : `/api/admin/rooms/${encodeURIComponent(code!)}/${changeLock ? 'lock' : action}`;
    const body = action === 'create' ? { maxPlayers: appliedCapacity }
      : changeLock ? { locked: action === 'lock' } : undefined;
    try {
      const result = await apiFetch<PrivateRoomStatus>(path, {
        method: changeLock ? 'PUT' : 'POST',
        body: body ? JSON.stringify(body) : undefined
      });
      setRoom(result);
      const message = action === 'create' ? `Đã tạo phòng ${result.code}, tối đa ${result.capacity} kết nối.` : action === 'close' ? 'Đã đóng phòng và thu hồi mã mời.' : result.message;
      setNotice(message); addLine('UDP 7781', message);
    } catch (error) {
      addLine('UDP 7781', (error as Error).message, 'error');
      setRoom(latestRoom.current);
    } finally {
      mutationInFlight.current = false;
      setBusy(false);
      void command.refreshDashboard(true);
    }
  };

  const copyInviteCode = async () => {
    if (!room?.code) return;
    try {
      await navigator.clipboard.writeText(room.code);
      setCopied(true);
    } catch { setNotice('Không thể sao chép tự động. Bạn có thể chọn và sao chép mã mời trong ô bên dưới.'); }
  };
  useEffect(() => { if (copied) { const timer = window.setTimeout(() => setCopied(false), 2000); return () => window.clearTimeout(timer); } }, [copied]);

  const dom = data?.dominationServer;
  const live = connected && dom?.healthState === 'live';
  const stale = dom?.healthState === 'stale';
  const roomOpen = !!room?.code && room.phase !== 'closed' && room.phase !== 'offline';
  const phaseNames = { closed: 'Chưa có phòng', waiting: 'Sảnh chờ', playing: 'Đang đấu', finished: 'Đã kết thúc', offline: 'Offline' };
  const consoleLines = logSource === 'all' ? lines : lines.filter(line => line.source === logSource);
  const activeProcesses = Number(live) + Number(connected && room?.serverReachable);
  const publicRooms = data?.publicRooms ?? [];

  return <div className="panel-inner operations-panel">
    <div className="workspace-heading">
      <div><span className="eyebrow">ĐIỀU HÀNH / TỔNG QUAN</span><h2>Giám sát & điều phối máy chủ</h2></div>
      <div className="workspace-sync"><span className={`status-dot ${connected ? 'is-live' : 'is-offline'}`} />{connected ? 'Đồng bộ mỗi 3 giây' : 'Đang chờ kết nối'}<span className="separator">/</span><span className="mono">Cập nhật {timeLabel(lastReceived)}</span></div>
    </div>
    {notice && <div className="alert-banner alert-ok compact-notice" role="status"><span>{notice}</span><button type="button" className="btn btn-icon" onClick={() => setNotice(null)} aria-label="Đóng thông báo"><CommandIcon name="close" /></button></div>}

    <section className="kpi-strip" aria-label="Chỉ số vận hành tổng quan">
      <div className="metric-tile"><div className="metric-label"><CommandIcon name="users" size={14} /> Phi công Online <span className="mini-tag">7777</span></div><div className="kpi-with-chart"><strong className="metric-value sky-text">{live ? dom.playersOnline : '—'}</strong><Sparkline samples={samples} /></div><span className="metric-foot">15 phút gần nhất · từ lúc mở trang</span></div>
      <div className="metric-tile"><div className="metric-label"><CommandIcon name="pulse" size={14} /> Handshakes đang chờ</div><strong className="metric-value">{live ? dom.pendingHandshakes : '—'}</strong><span className="metric-foot">Kết nối chưa hoàn tất · UDP 7777</span></div>
      <div className="metric-tile"><div className="metric-label"><CommandIcon name="clock" size={14} /> Uptime máy chủ</div><strong className="metric-value uptime-value">{live ? formatDuration(dom.uptimeSeconds) : '—'}</strong><span className="metric-foot">Domination · {activeProcesses}/2 tiến trình phản hồi</span></div>
      <div className="metric-tile"><div className="metric-label"><CommandIcon name="pulse" size={14} /> Tickrate / Ping TB</div><strong className="metric-value">— <small>Hz / — ms</small></strong><span className="metric-foot">Chưa có telemetry tickrate / ping</span></div>
      <div className="metric-tile"><div className="metric-label">Tự ngắt phòng trống</div><div className="toggle-metric"><strong>{live ? dom.shuttingDown ? 'Đang ngắt' : dom.idleAutoStopEnabled ? 'Đang bật' : 'Đang tắt' : 'Chưa xác định'}</strong><button type="button" className="tactical-toggle" role="switch" aria-label="Tự ngắt phòng trống (chỉ xem)" aria-checked={live && dom.idleAutoStopEnabled} disabled title="API hiện tại chỉ cung cấp trạng thái, chưa hỗ trợ đổi chế độ tự ngắt."><span /></button></div><span className="metric-foot">Chỉ xem{live ? ` · Trống ${formatDuration(dom.idleSeconds)}` : ' · Chờ telemetry'}</span></div>
      <div className="metric-tile database-kpi"><div className="metric-label"><CommandIcon name="database" size={14} /> CSDL {data?.databaseSummary.provider === 'SqlServer' ? 'Azure SQL' : data?.databaseSummary.provider ?? '—'}</div><div className="database-numbers"><div><strong>{data?.databaseSummary.totalPlayers ?? '—'}</strong><span>Tài khoản</span></div><div><strong>{data?.databaseSummary.totalMatches ?? '—'}</strong><span>Trận đấu</span></div><div><strong>{data ? `v${data.databaseSummary.activeConfigVersion}` : '—'}</strong><span>Config</span></div></div><span className="metric-foot">{connected ? 'Dữ liệu truy vấn trực tiếp' : 'Chưa xác nhận kết nối'}</span></div>
    </section>

    <SurvivalSettingsPanel onOpenAircraft={onOpenAircraft} />

    <section className="card" aria-labelledby="public-room-heading">
      <h3 id="public-room-heading">Phân phòng tự động</h3>
      {publicRooms.length === 0 ? <p role="status">{data ? 'Chưa có phòng công khai đăng ký phân phòng tự động.' : 'Đang tải trạng thái phòng…'}</p> :
        <div className="table-wrapper compact-table" tabIndex={0} role="region" aria-label="Sức chứa theo chế độ">
          <table>
            <thead><tr><th scope="col">Chế độ</th><th scope="col">Phòng nhận người</th><th scope="col">Chỗ đang dùng</th>
              <th scope="col">Chờ kết nối</th><th scope="col">Chỗ còn trống</th></tr></thead>
            <tbody>{publicModes.map(([mode, label]) => {
              const rooms = publicRooms.filter(item => item.mode === mode);
              if (rooms.length === 0) return null;
              const open = rooms.filter(item => item.accepting);
              const players = rooms.reduce((sum, item) => sum + item.players, 0);
              const pending = rooms.reduce((sum, item) => sum + item.reservations, 0);
              const available = open.reduce((sum, item) => sum + Math.max(0, item.capacity - item.players - item.reservations), 0);
              return <tr key={mode}><th scope="row">{label}</th><td>{open.length}/{rooms.length}</td>
                <td>{players}</td><td>{pending}</td><td>{available}</td></tr>;
            })}</tbody>
          </table>
        </div>}
    </section>

    <div className="server-grid">
      <section className="card server-card" aria-labelledby="dom-telemetry-heading">
        <div className="server-heading"><span className="server-symbol"><CommandIcon name="pulse" size={21} /></span><div><span className="eyebrow">MÁY CHỦ CÔNG KHAI</span><h3 id="dom-telemetry-heading">Domination Online <span className="port-label">UDP 7777</span></h3></div><span className={`badge ${live ? 'badge-live' : stale && connected ? 'badge-stale' : 'badge-unreachable'}`}>{!data ? 'Đang tải' : live ? 'Online' : stale && connected ? 'Stale' : 'Offline'}</span></div>
        <div className="server-actions"><button className="btn btn-primary" type="button" disabled title={processHelp}><CommandIcon name="play" size={13} /> Khởi động</button><button className="btn" type="button" disabled title={processHelp}><CommandIcon name="refresh" size={13} /> Khởi động lại</button><button className="btn btn-outline-danger" type="button" disabled title={processHelp}><CommandIcon name="stop" size={13} /> Dừng</button><button className="btn" type="button" onClick={() => { setLogSource('UDP 7777'); consoleRef.current?.scrollIntoView({ block: 'nearest' }); consoleRef.current?.focus({ preventScroll: true }); }}><CommandIcon name="terminal" size={14} /> Xem Log</button></div>
        <p className="capability-note">{processHelp}</p>
        <div className="process-stats"><div><span>CPU tiến trình</span><strong>— <small>%</small></strong></div><div><span>Bộ nhớ RAM</span><strong>— <small>MB</small></strong></div><div><span>Telemetry gần nhất</span><strong>{timeLabel(dom?.observedUtc)}</strong></div></div>
        <div className={`server-state-note ${live ? 'healthy-note' : ''}`}><span className={`status-dot ${live ? 'is-live' : stale && connected ? 'is-stale' : 'is-offline'}`} /><span>{!connected && data ? 'Mất kết nối API. Các thông số bên dưới là bản nhận gần nhất.' : dom?.statusMessage ?? 'Đang truy vấn trạng thái máy chủ…'}</span></div>
        <div className="subsection-heading"><h4>Phiên đang giám sát</h4><span className="mono">{live ? '01' : '—'} / UDP 7777</span></div>
        <div className="table-wrapper compact-table" tabIndex={0} role="region" aria-label="Phiên Domination Online"><table><thead><tr><th scope="col">Chế độ</th><th scope="col">Phi công</th><th scope="col">Chờ kết nối</th><th scope="col">Trạng thái</th></tr></thead><tbody>{live ? <tr><th scope="row">Domination 4v4</th><td>{dom.playersOnline}</td><td>{dom.pendingHandshakes}</td><td><span className="badge badge-live">Online</span></td></tr> : <tr><td colSpan={4} className="table-empty"><CommandIcon name="pulse" size={22} /><strong>Chưa có phiên trực tiếp</strong><span>Chờ máy chủ gửi telemetry mới.</span></td></tr>}</tbody></table></div>
        <p className="panel-footnote">CPU/RAM và danh sách phòng chi tiết chưa được cung cấp bởi API.</p>
      </section>

      <section className="card server-card" aria-labelledby="private-room-heading">
        <div className="server-heading"><span className="server-symbol amber-symbol"><CommandIcon name="users" size={21} /></span><div><span className="eyebrow">PHÒNG RIÊNG · MỘT MẠNG</span><h3 id="private-room-heading">Elimination <span className="port-label">UDP {room?.port ?? 7781}</span></h3></div><span className={`badge ${connected && room?.serverReachable ? 'badge-live' : 'badge-unreachable'}`}>{!data ? 'Đang tải' : connected && room?.serverReachable ? 'Online' : 'Offline'}</span></div>
        <div className="server-actions">
          <button className="btn" type="button" disabled title={processHelp}><CommandIcon name="play" size={13} /> Khởi động tiến trình 7781</button>
          <button className="btn btn-primary" type="button" disabled={busy || !connected || !room?.serverReachable || roomOpen || maxPlayers !== appliedCapacity} onClick={() => void runRoomAction('create')}><CommandIcon name="users" size={13} /> Tạo phòng nhanh</button>
          {roomOpen && <button className="btn" type="button"
            disabled={busy || !connected || !room?.serverReachable || room.isLocked == null}
            title={room?.isLocked == null ? 'Tiến trình cần cập nhật để khóa phòng' : 'Giữ người đang chơi và thay đổi quyền vào phòng'}
            onClick={() => void runRoomAction(room?.isLocked ? 'unlock' : 'lock')}>
            {room?.isLocked ? 'Mở khóa' : 'Khóa phòng'}
          </button>}
          <button className="btn btn-outline-danger" type="button" disabled={busy || !connected || !room?.serverReachable || !roomOpen}
            onClick={() => { setCloseRoomCode(room!.code); closeDialogRef.current?.showModal(); }}>
            <CommandIcon name="close" size={13} /> Giải phóng phòng
          </button>
        </div>
        <p className="capability-note">Tiến trình 7781 cần chạy trên máy chủ trước khi tạo phòng.</p>
        <form className="capacity-toolbar" onSubmit={event => { event.preventDefault(); if (maxPlayers < 2 || maxPlayers > 8 || !Number.isInteger(maxPlayers)) return; setAppliedCapacity(maxPlayers); setNotice(`Đã đặt ${maxPlayers} chỗ cho phòng tạo tiếp theo.`); }}>
          <div><label htmlFor="room-max-players">Giới hạn kết nối <span className="hint">(2–8)</span></label><span className="hint">Phi công và người xem · Phòng mới</span></div>
          <input type="number" id="room-max-players" name="maxPlayers" min={2} max={8} step={1} required value={maxPlayers} disabled={busy || roomOpen} onChange={event => setMaxPlayers(Number(event.target.value))} />
          <button type="submit" className="btn" disabled={busy || roomOpen || maxPlayers === appliedCapacity}>Áp dụng</button>
          <span className="capacity-applied mono">{roomOpen ? `${room!.players}/${room!.capacity} kết nối` : `${appliedCapacity} chỗ đã đặt`}</span>
        </form>
        <div className="invite-toolbar"><div><span className="hint">Mã mời</span><code className="code-pill" data-testid="room-invite-code">{roomOpen ? room!.code : '— — — —'}</code></div><span className="badge badge-info">{room ? phaseNames[room.phase] : 'Đang tải'}</span>{roomOpen && room?.isLocked && <span className="badge badge-stale">Đã khóa</span>}<button type="button" className="btn" disabled={!roomOpen} onClick={() => void copyInviteCode()}>{copied ? 'Đã sao chép' : 'Sao chép'}</button><button type="button" className="btn btn-primary" disabled={busy || !connected || !roomOpen || room?.phase !== 'waiting' || room.players < 2} onClick={() => void runRoomAction('start')}><CommandIcon name="play" size={13} /> Bắt đầu trận</button></div>
        <div className="subsection-heading"><h4>{room?.phase === 'playing' || room?.phase === 'finished' ? 'Kết quả & thứ hạng' : 'Phi công / người xem · Lobby'}</h4><span className="mono">{roomOpen ? `${room!.players}/${room!.capacity}` : '—'}</span></div>
        <div tabIndex={0} role="region" aria-label="Danh sách phi công phòng riêng" className="table-wrapper compact-table lobby-table"><table><thead><tr><th scope="col">Callsign</th><th scope="col">Actor ID</th><th scope="col">Trạng thái</th><th scope="col">Hạ / Hạng</th></tr></thead><tbody>{roomOpen && room!.standings.length ? room!.standings.map(player => <tr key={player.actorId}><th scope="row">{player.callsign}</th><td>#{player.actorId}</td><td><span className={`badge ${room!.phase === 'waiting' || player.alive ? 'badge-live' : 'badge-stale'}`}>{room!.phase === 'waiting' ? 'Trong sảnh' : player.alive ? 'Còn sống' : 'Đã bị loại'}</span></td><td>{player.kills} / {player.place > 0 ? `#${player.place}` : '—'}</td></tr>) : <tr><td colSpan={4} className="table-empty"><CommandIcon name="users" size={22} /><strong>{roomOpen ? 'Đang chờ phi công' : 'Sảnh chờ chưa mở'}</strong><span>{roomOpen ? 'Cần ít nhất 2 phi công để bắt đầu trận.' : 'Tạo phòng khi tiến trình 7781 sẵn sàng.'}</span></td></tr>}</tbody></table></div>
        <p className="panel-footnote">{room?.phase === 'playing' || room?.phase === 'finished' ? `${room.secondsLeft}s còn lại · Người thắng: ${room.winnerActorId > 0 ? `#${room.winnerActorId}` : 'Chưa có / hòa'}` : 'Tối đa 1 phòng / tiến trình · API chưa phân biệt vai trò người xem.'}</p>
      </section>
    </div>

    <PrivateRoomGovernancePanel />

    <section className="live-console" ref={consoleRef} tabIndex={-1} aria-labelledby="console-heading"><div className="console-heading"><h3 id="console-heading"><CommandIcon name="terminal" /> Live Server Console <span className="mini-tag">TELEMETRY</span></h3><div className="btn-row"><label className="visually-hidden" htmlFor="console-source">Lọc nguồn console</label><select id="console-source" value={logSource} onChange={event => setLogSource(event.target.value)}><option value="all">Tất cả nguồn</option><option value="UDP 7777">UDP 7777</option><option value="UDP 7781">UDP 7781</option><option value="ADMIN API">Admin API</option></select><span className="hint mono">{consoleLines.length}/5 dòng gần nhất</span></div></div>
      <div className="console-lines" role="log" aria-label="Nhật ký trạng thái từ API" aria-live="off">{consoleLines.length ? consoleLines.map(line => <div className={`console-line log-${line.level}`} key={line.id}><time dateTime={line.time}>{timeLabel(line.time)}</time><span className="console-source">{line.source}</span><span className="log-level">{line.level.toUpperCase()}</span><span className="console-message">{line.text}</span></div>) : <p className="hint">Chưa có thông báo từ nguồn này.</p>}</div>
      <div className="console-footer"><span>Thông báo trạng thái từ API · Chưa có luồng log stdout của tiến trình</span><span className="mono">POLL 3s</span></div>
    </section>
    <footer className="workspace-footer"><span><CommandIcon name="plane" size={13} /> SKYBATTLE 3D / OPERATIONS</span><span>UDP 7777 · 7781 <span className="separator">/</span> {connected ? 'API đang phản hồi' : 'Chờ kết nối API'}</span></footer>

    <dialog ref={closeDialogRef} closedby="any" aria-labelledby="close-room-dialog-title" onClose={event => { const dlg = event.currentTarget; if (dlg.returnValue === 'confirm') void runRoomAction('close', closeRoomCode); dlg.returnValue = ''; }}><h1 id="close-room-dialog-title">Giải phóng phòng {closeRoomCode}?</h1><p>Thu hồi mã mời và đưa toàn bộ phi công trong phòng về Hangar.</p><form method="dialog" className="btn-row dialog-actions"><button type="submit" value="cancel" className="btn" autoFocus>Giữ phòng</button><button type="submit" value="confirm" className="btn btn-danger">Xác nhận giải phóng</button></form></dialog>
  </div>;
}
