import { useCallback, useEffect, useRef, useState } from 'react';
import { apiFetch, PrivateRoomGovernance, PrivateRoomPolicy } from '../api';

export function PrivateRoomGovernancePanel() {
  const [gov, setGov] = useState<PrivateRoomGovernance | null>(null);
  const [allowPlayerCreate, setAllowPlayerCreate] = useState(true);
  const [maxPlayersCap, setMaxPlayersCap] = useState(8);
  const [cooldownSeconds, setCooldownSeconds] = useState(120);
  const [maxPerHour, setMaxPerHour] = useState(5);
  const [allowHostStart, setAllowHostStart] = useState(true);
  const [allowHostLock, setAllowHostLock] = useState(true);
  const [banInput, setBanInput] = useState('');
  const [reason, setReason] = useState('Cập nhật chính sách kiểm soát phòng riêng');

  const [busy, setBusy] = useState(false);
  const [banner, setBanner] = useState<{ ok: boolean; text: string } | null>(null);
  const formDirty = useRef(false);

  const syncFormFromPolicy = useCallback((p: PrivateRoomPolicy) => {
    setAllowPlayerCreate(p.allowPlayerCreate);
    setMaxPlayersCap(p.maxPlayersCap);
    setCooldownSeconds(p.cooldownSeconds);
    setMaxPerHour(p.maxCreationsPerHourPerPlayer);
    setAllowHostStart(p.allowHostStart);
    setAllowHostLock(p.allowHostLock);
  }, []);

  const loadGovernance = useCallback(async (forceSyncForm = false) => {
    try {
      const res = await apiFetch<PrivateRoomGovernance>('/api/admin/rooms/governance');
      setGov(res);
      if (forceSyncForm || !formDirty.current) {
        syncFormFromPolicy(res.policy);
        formDirty.current = false;
      }
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    }
  }, [syncFormFromPolicy]);

  useEffect(() => {
    void loadGovernance(true);
    let inFlight = false;
    const timer = window.setInterval(async () => {
      if (inFlight) return;
      inFlight = true;
      try { await loadGovernance(false); } finally { inFlight = false; }
    }, 5000);
    return () => window.clearInterval(timer);
  }, [loadGovernance]);

  const savePolicy = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setBanner(null);
    try {
      const res = await apiFetch<{ ok: boolean; message: string; policy: PrivateRoomPolicy }>('/api/admin/rooms/policy', {
        method: 'PUT',
        body: JSON.stringify({
          allowPlayerCreate,
          maxPlayersCap,
          cooldownSeconds,
          maxCreationsPerHourPerPlayer: maxPerHour,
          allowHostStart,
          allowHostLock,
          blockedPlayerIds: gov?.policy.blockedPlayerIds ?? [],
          reason
        })
      });
      formDirty.current = false;
      setGov((prev) => prev ? { ...prev, policy: res.policy } : prev);
      syncFormFromPolicy(res.policy);
      setBanner({ ok: true, text: res.message });
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const setBlacklist = async (playerId: string, blocked: boolean) => {
    const clean = playerId.trim();
    if (!clean || busy) return;
    setBusy(true);
    setBanner(null);
    try {
      const res = await apiFetch<{ ok: boolean; message: string; policy: PrivateRoomPolicy }>(
        `/api/admin/rooms/blacklist/${encodeURIComponent(clean)}`,
        { method: blocked ? 'POST' : 'DELETE' }
      );
      setGov((prev) => prev ? { ...prev, policy: res.policy } : prev);
      if (blocked) setBanInput('');
      setBanner({ ok: true, text: res.message });
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const blockedIds = gov?.policy.blockedPlayerIds ?? [];
  const activeHost = gov?.activeHost ?? null;
  const recent = gov?.recentActivity ?? [];

  return (
    <section className="card" aria-labelledby="room-governance-heading">
      <div style={{ display: 'flex', flexWrap: 'wrap', justifyContent: 'space-between', alignItems: 'center', gap: '0.75rem', marginBlockEnd: '0.75rem' }}>
        <div>
          <span className="eyebrow">KIỂM SOÁT CHẶT · PHÒNG RIÊNG NGƯỜI CHƠI</span>
          <h3 id="room-governance-heading" style={{ margin: '0.15rem 0 0' }}>
            Quản trị quyền tự tạo phòng &amp; Chống spam (UDP 7781)
          </h3>
        </div>
        <div style={{ display: 'flex', gap: '0.5rem', flexWrap: 'wrap', alignItems: 'center' }}>
          <span className={`badge ${gov?.policy.allowPlayerCreate ? 'badge-live' : 'badge-unreachable'}`}>
            {gov?.policy.allowPlayerCreate ? 'Người chơi: ĐƯỢC TẠO PHÒNG' : 'Người chơi: ĐANG KHÓA TẠO'}
          </span>
          <span className="badge badge-info">Danh sách cấm: {blockedIds.length}</span>
          {activeHost && (
            <span className="badge badge-stale">
              Chủ phòng {activeHost.code}: {activeHost.hostCallsign} ({activeHost.createdByRole})
            </span>
          )}
        </div>
      </div>

      {banner && (
        <div role="status" className={`alert-banner ${banner.ok ? 'alert-ok' : 'alert-err'}`}>
          {banner.text}
        </div>
      )}

      {/* Active host quick action */}
      {activeHost && activeHost.createdByRole === 'Player' && (
        <div className="server-state-note" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '0.5rem', marginBlockEnd: '0.9rem' }}>
          <span>
            Phòng <strong>{activeHost.code}</strong> do người chơi <strong>{activeHost.hostCallsign}</strong> (<code>{activeHost.hostPlayerId}</code>) tạo lúc {new Date(activeHost.createdAtUtc).toLocaleTimeString('vi-VN')}.
          </span>
          {!blockedIds.includes(activeHost.hostPlayerId) && (
            <button
              type="button"
              className="btn btn-outline-danger"
              disabled={busy}
              onClick={() => void setBlacklist(activeHost.hostPlayerId, true)}
            >
              Cấm tài khoản này tạo phòng
            </button>
          )}
        </div>
      )}

      {/* Policy controls form */}
      <form onSubmit={savePolicy} style={{ marginBlockEnd: '1.1rem' }}>
        <div className="form-grid">
          <div className="field">
            <label style={{ display: 'flex', alignItems: 'center', gap: '0.5rem', cursor: 'pointer' }}>
              <input
                type="checkbox"
                checked={allowPlayerCreate}
                onChange={(e) => { formDirty.current = true; setAllowPlayerCreate(e.target.checked); }}
              />
              <span>Cho phép người chơi tự tạo phòng riêng</span>
            </label>
            <span className="hint">Tắt để lập tức chặn mọi yêu cầu tạo phòng từ phía người chơi.</span>
          </div>
          <div className="field">
            <label htmlFor="pr-max-cap">Trần số người tối đa / phòng (2–8)</label>
            <input
              id="pr-max-cap"
              type="number"
              min={2}
              max={8}
              value={maxPlayersCap}
              onChange={(e) => { formDirty.current = true; setMaxPlayersCap(Number(e.target.value)); }}
            />
          </div>
          <div className="field">
            <label htmlFor="pr-cooldown">Cooldown mỗi lần tạo (giây, 10–3600)</label>
            <input
              id="pr-cooldown"
              type="number"
              min={10}
              max={3600}
              value={cooldownSeconds}
              onChange={(e) => { formDirty.current = true; setCooldownSeconds(Number(e.target.value)); }}
            />
          </div>
          <div className="field">
            <label htmlFor="pr-hourly">Giới hạn tối đa phòng / giờ / tài khoản</label>
            <input
              id="pr-hourly"
              type="number"
              min={1}
              max={30}
              value={maxPerHour}
              onChange={(e) => { formDirty.current = true; setMaxPerHour(Number(e.target.value)); }}
            />
          </div>
          <div className="field">
            <label style={{ display: 'flex', alignItems: 'center', gap: '0.5rem', cursor: 'pointer' }}>
              <input
                type="checkbox"
                checked={allowHostStart}
                onChange={(e) => { formDirty.current = true; setAllowHostStart(e.target.checked); }}
              />
              <span>Cho phép chủ phòng tự bấm Bắt đầu trận</span>
            </label>
            <label style={{ display: 'flex', alignItems: 'center', gap: '0.5rem', cursor: 'pointer', marginBlockStart: '0.4rem' }}>
              <input
                type="checkbox"
                checked={allowHostLock}
                onChange={(e) => { formDirty.current = true; setAllowHostLock(e.target.checked); }}
              />
              <span>Cho phép chủ phòng tự Khóa / Mở khóa phòng</span>
            </label>
          </div>
          <div className="field">
            <label htmlFor="pr-reason">Lý do thay đổi (Audit Log)</label>
            <input
              id="pr-reason"
              type="text"
              required
              value={reason}
              onChange={(e) => setReason(e.target.value)}
            />
          </div>
        </div>
        <div style={{ display: 'flex', gap: '0.5rem', alignItems: 'center', marginBlockStart: '0.6rem', flexWrap: 'wrap' }}>
          <button type="submit" className="btn btn-primary" disabled={busy}>
            {busy ? 'Đang lưu...' : 'Lưu chính sách kiểm soát phòng riêng'}
          </button>
          {gov && (
            <span className="hint">
              Cập nhật lần cuối: {gov.policy.updatedBy} · {new Date(gov.policy.updatedAtUtc).toLocaleString('vi-VN')}
            </span>
          )}
        </div>
      </form>

      {/* Blacklist controls */}
      <div style={{ borderTop: '1px solid var(--line, #1e293b)', paddingBlockStart: '0.9rem', marginBlockEnd: '1rem' }}>
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '0.5rem', marginBlockEnd: '0.5rem' }}>
          <h4 style={{ margin: 0 }}>Danh sách đen cấm tạo phòng ({blockedIds.length})</h4>
          <div style={{ display: 'flex', gap: '0.4rem', alignItems: 'center' }}>
            <input
              type="text"
              placeholder="Nhập PlayerId để cấm..."
              value={banInput}
              onChange={(e) => setBanInput(e.target.value)}
              style={{ width: '210px' }}
            />
            <button
              type="button"
              className="btn btn-outline-danger"
              disabled={busy || banInput.trim().length < 4}
              onClick={() => void setBlacklist(banInput, true)}
            >
              Cấm tạo phòng
            </button>
          </div>
        </div>
        {blockedIds.length === 0 ? (
          <p className="hint" style={{ margin: 0 }}>Chưa có tài khoản nào bị cấm tạo phòng riêng.</p>
        ) : (
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: '0.45rem' }}>
            {blockedIds.map((id) => (
              <span key={id} className="badge badge-unreachable" style={{ display: 'inline-flex', alignItems: 'center', gap: '0.4rem' }}>
                <code>{id}</code>
                <button
                  type="button"
                  className="btn"
                  style={{ padding: '0.1rem 0.4rem', fontSize: '0.75rem' }}
                  disabled={busy}
                  onClick={() => void setBlacklist(id, false)}
                >
                  Gỡ cấm
                </button>
              </span>
            ))}
          </div>
        )}
      </div>

      {/* Recent room creation & action audit table */}
      <div style={{ borderTop: '1px solid var(--line, #1e293b)', paddingBlockStart: '0.9rem' }}>
        <h4 style={{ margin: '0 0 0.5rem' }}>Nhật ký tạo &amp; điều khiển phòng gần nhất ({recent.length}/30)</h4>
        <div tabIndex={0} role="region" aria-label="Nhật ký phòng riêng" className="table-wrapper compact-table" style={{ maxHeight: '240px', overflowY: 'auto' }}>
          <table>
            <thead>
              <tr>
                <th scope="col">Thời gian</th>
                <th scope="col">Hành động</th>
                <th scope="col">Mã phòng</th>
                <th scope="col">Người thực hiện</th>
                <th scope="col">Kết quả</th>
                <th scope="col">Kiểm soát</th>
              </tr>
            </thead>
            <tbody>
              {recent.length === 0 ? (
                <tr>
                  <td colSpan={6} className="table-empty">Chưa có hoạt động tạo phòng nào trong phiên máy chủ này.</td>
                </tr>
              ) : (
                recent.map((row, idx) => {
                  const isPlayer = row.actorRole === 'Player';
                  const isBanned = blockedIds.includes(row.actorId);
                  return (
                    <tr key={`${row.timeUtc}-${row.code}-${idx}`}>
                      <td className="mono">{new Date(row.timeUtc).toLocaleTimeString('vi-VN')}</td>
                      <td><code>{row.action}</code></td>
                      <td className="mono">{row.code || '—'}</td>
                      <td>
                        <strong>{row.actorCallsign}</strong>{' '}
                        <span className={`badge ${isPlayer ? 'badge-info' : 'badge-stale'}`}>{row.actorRole}</span>
                      </td>
                      <td>
                        <span className={`badge ${row.ok ? 'badge-live' : 'badge-unreachable'}`}>
                          {row.ok ? 'OK' : 'Chặn/Lỗi'}
                        </span>{' '}
                        <span className="hint">{row.summary}</span>
                      </td>
                      <td>
                        {isPlayer && (
                          <button
                            type="button"
                            className={`btn ${isBanned ? '' : 'btn-outline-danger'}`}
                            disabled={busy}
                            onClick={() => void setBlacklist(row.actorId, !isBanned)}
                          >
                            {isBanned ? 'Gỡ cấm' : 'Cấm tạo phòng'}
                          </button>
                        )}
                      </td>
                    </tr>
                  );
                })
              )}
            </tbody>
          </table>
        </div>
      </div>
    </section>
  );
}
