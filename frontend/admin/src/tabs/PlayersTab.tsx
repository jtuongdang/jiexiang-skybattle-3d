import { useEffect, useRef, useState } from 'react';
import {
  AircraftCatalogRow,
  apiFetch,
  PlayerDetailResponse,
  AdminPlayerSummary
} from '../api';
import { attachDialogLightDismissFallback } from '../a11yForms';
import { useAdminRefresh } from '../commandData';
import { DeviceAccessPanel } from './DeviceAccessPanel';
import { EmailLoginPanel } from './EmailLoginPanel';

const dateLabel = (value: string | null | undefined) => value
  ? new Date(value).toLocaleString('vi-VN')
  : 'Chưa đặt tên phi công';

export function PlayersTab({ active = true }: { active?: boolean }) {
  const [query, setQuery] = useState('');
  const [appliedQuery, setAppliedQuery] = useState('');
  const [page, setPage] = useState(1);
  const [hasMore, setHasMore] = useState(false);
  const [players, setPlayers] = useState<AdminPlayerSummary[]>([]);
  const [catalog, setCatalog] = useState<AircraftCatalogRow[]>([]);
  const [detail, setDetail] = useState<PlayerDetailResponse | null>(null);

  const [coinAmount, setCoinAmount] = useState<number>(500);
  const [coinReason, setCoinReason] = useState('');
  const [diamondAmount, setDiamondAmount] = useState<number>(500);
  const [diamondReason, setDiamondReason] = useState('');
  const [grantCode, setGrantCode] = useState('kitty_neon');
  const [grantReason, setGrantReason] = useState('');

  const [revokeCode, setRevokeCode] = useState('viper_r');
  const [revokeReason, setRevokeReason] = useState('');
  const [refundCoins, setRefundCoins] = useState(false);
  const [refundAmount, setRefundAmount] = useState<number>(300);
  const [refundDiamonds, setRefundDiamonds] = useState(false);
  const [refundDiamondAmount, setRefundDiamondAmount] = useState<number>(680);

  const [busy, setBusy] = useState(false);
  const [banner, setBanner] = useState<{ ok: boolean; text: string } | null>(null);

  const revokeDialogRef = useRef<HTMLDialogElement | null>(null);
  const playerRequest = useRef(0);

  const searchPlayers = async (q = appliedQuery, requestedPage = page) => {
    const request = ++playerRequest.current;
    const params = new URLSearchParams({ q, page: String(requestedPage) });
    const res = await apiFetch<{ items: AdminPlayerSummary[]; hasMore: boolean }>(`/api/admin/players?${params}`);
    if (request !== playerRequest.current) return;
    setPlayers(res.items);
    setHasMore(res.hasMore);
    setAppliedQuery(q);
    setPage(requestedPage);
  };

  useAdminRefresh(async () => {
    try {
      await searchPlayers();
      if (detail) await loadDetail(detail.player.playerId);
    } catch { /* The shared API error banner supplies details and retry. */ }
  }, active);

  const loadDetail = async (playerId: string) => {
    const d = await apiFetch<PlayerDetailResponse>(`/api/admin/players/${playerId}`);
    setDetail(d);
    const revocable = d.ownedAircraftCodes.find((c) => c !== 'falcon_x');
    if (revocable) {
      setRevokeCode(revocable);
      const catItem = catalog.find((c) => c.aircraftCode === revocable);
      if (catItem) {
        setRefundAmount(catItem.coinPrice || 300);
        setRefundDiamondAmount(catItem.diamondPrice || 680);
      }
    }
  };

  useEffect(() => {
    Promise.all([
      searchPlayers(''),
      apiFetch<{ catalog: AircraftCatalogRow[] }>('/api/admin/economy').then((r) => setCatalog(r.catalog))
    ]).catch((err) => setBanner({ ok: false, text: (err as Error).message }));
  }, []);

  useEffect(() => attachDialogLightDismissFallback(revokeDialogRef.current), []);

  const handleSearchSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    try { await searchPlayers(query.trim(), 1); } catch { /* Shared API error banner. */ }
  };

  const handleGrantSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!detail) return;
    setBusy(true);
    setBanner(null);
    try {
      const res = await apiFetch<{ ok: boolean; message: string }>(
        `/api/admin/players/${detail.player.playerId}/grant-aircraft`,
        {
          method: 'POST',
          body: JSON.stringify({ aircraftCode: grantCode, reason: grantReason })
        }
      );
      setBanner({ ok: true, text: res.message });
      setGrantReason('');
      await Promise.all([loadDetail(detail.player.playerId), searchPlayers()]);
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const handleCoinsSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!detail) return;
    setBusy(true);
    setBanner(null);
    try {
      const res = await apiFetch<{ ok: boolean; message: string }>(
        `/api/admin/players/${detail.player.playerId}/grant-coins`,
        {
          method: 'POST',
          body: JSON.stringify({ amount: coinAmount, reason: coinReason })
        }
      );
      setBanner({ ok: true, text: res.message });
      setCoinReason('');
      await Promise.all([loadDetail(detail.player.playerId), searchPlayers()]);
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const handleDiamondsSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!detail) return;
    setBusy(true);
    setBanner(null);
    try {
      const idem = typeof crypto !== 'undefined' && 'randomUUID' in crypto
        ? crypto.randomUUID()
        : `${Date.now()}-${Math.random().toString(36).slice(2, 10)}`;
      const res = await apiFetch<{ ok: boolean; message: string }>(
        `/api/admin/players/${detail.player.playerId}/grant-diamonds`,
        {
          method: 'POST',
          body: JSON.stringify({ amount: diamondAmount, reason: diamondReason, idempotencyKey: idem })
        }
      );
      setBanner({ ok: true, text: res.message });
      setDiamondReason('');
      await Promise.all([loadDetail(detail.player.playerId), searchPlayers()]);
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const executeRevoke = async () => {
    if (!detail) return;
    setBusy(true);
    setBanner(null);
    try {
      const res = await apiFetch<{ ok: boolean; message: string }>(
        `/api/admin/players/${detail.player.playerId}/revoke-aircraft`,
        {
          method: 'POST',
          body: JSON.stringify({
            aircraftCode: revokeCode,
            reason: revokeReason,
            refundCoins,
            refundAmount: refundCoins ? refundAmount : null,
            refundDiamonds,
            refundDiamondAmount: refundDiamonds ? refundDiamondAmount : null
          })
        }
      );
      setBanner({ ok: true, text: res.message });
      setRevokeReason('');
      await Promise.all([loadDetail(detail.player.playerId), searchPlayers()]);
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const revocableOwned = detail?.ownedAircraftCodes.filter((c) => c !== 'falcon_x') ?? [];

  return (
    <div className="panel-inner">
      <EmailLoginPanel active={active} />
      <DeviceAccessPanel active={active} />
      {banner?.ok && (
        <div role="status" className={`alert-banner ${banner.ok ? 'alert-ok' : 'alert-err'}`}>
          {banner.text}
        </div>
      )}

      {/* Search Accounts */}
      <section className="card" aria-labelledby="player-search-heading">
        <h2 id="player-search-heading">Tra cứu Tài khoản Phi công &amp; Kho Máy bay</h2>
        <search>
          <form action="/api/admin/players" method="GET" onSubmit={handleSearchSubmit} className="btn-row">
            <div className="field" style={{ flex: '1 1 280px', marginBlockEnd: 0 }}>
              <label htmlFor="player-search-q">Tìm theo tên phi công, email hoặc mã tài khoản</label>
              <input
                type="search"
                id="player-search-q"
                name="q"
                value={query}
                autoCorrect="off"
                autoCapitalize="none"
                spellCheck={false}
                onChange={(e) => setQuery(e.target.value)}
              />
            </div>
            <button type="submit" className="btn btn-primary" style={{ alignSelf: 'flex-end' }}>
              Tìm kiếm
            </button>
          </form>
        </search>

        <div tabIndex={0} role="region" aria-labelledby="players-list-caption" className="table-wrapper" style={{ marginBlockStart: '1rem' }}>
          <table
            style={{
              ['--label-2' as string]: '"Quyền desktop"',
              ['--label-3' as string]: '"Hoạt động gần nhất"',
              ['--label-4' as string]: '"Số dư xu"',
              ['--label-5' as string]: '"Đang chọn"',
              ['--label-6' as string]: '"Xem hồ sơ"'
            }}
          >
            <caption id="players-list-caption">Danh sách tài khoản ({players.length})</caption>
            <thead>
              <tr>
                <th scope="col">Tài khoản phi công</th>
                <th scope="col">Quyền desktop</th>
                <th scope="col">Hoạt động gần nhất</th>
                <th scope="col">Ví Xu &amp; Kim Cương</th>
                <th scope="col">Máy bay đang chọn</th>
                <th scope="col">Chi tiết</th>
              </tr>
            </thead>
            <tbody>
              {players.length === 0 ? (
                <tr><td colSpan={6}>Chưa có tài khoản phù hợp.</td></tr>
              ) : (
                players.map((p) => (
                  <tr key={p.playerId}>
                    <th scope="row">
                      {p.callsign || 'Chưa đặt tên'}
                      <div className="hint">{p.email ?? 'Chưa có email'}{p.authProvider && ` · ${p.authProvider === 'EmailOtp' ? 'Email OTP' : 'Google'}`}</div>
                      <code>{p.playerId}</code>
                    </th>
                    <td>
                      <div>{p.desktopApproved} đã duyệt · {p.desktopPending} chờ</div>
                      {p.desktopBlocked > 0 && <div className="hint">{p.desktopBlocked} bị chặn</div>}
                    </td>
                    <td><time dateTime={p.lastSeenAtUtc}>{dateLabel(p.lastSeenAtUtc)}</time></td>
                    <td className="mono">
                      <div>🪙 {p.coinBalance.toLocaleString('vi-VN')} xu</div>
                      <div style={{ color: 'var(--accent-text)', fontWeight: 700 }}>💎 {(p.diamondBalance ?? 0).toLocaleString('vi-VN')} KC</div>
                    </td>
                    <td><code>{p.selectedAircraftCode}</code></td>
                    <td>
                      <button
                        type="button"
                        className={`btn ${detail?.player.playerId === p.playerId ? 'btn-primary' : ''}`}
                        onClick={() => void loadDetail(p.playerId).catch(() => {})}
                      >
                        Mở hồ sơ &amp; kho
                      </button>
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
        {(page > 1 || hasMore) && <div className="btn-row">
          <button type="button" className="btn" disabled={page === 1}
            onClick={() => void searchPlayers(appliedQuery, page - 1).catch(() => {})}>Trang trước</button>
          <span>Trang {page}</span>
          <button type="button" className="btn" disabled={!hasMore}
            onClick={() => void searchPlayers(appliedQuery, page + 1).catch(() => {})}>Trang sau</button>
        </div>}
      </section>

      {/* Player Inventory, Grant/Revoke & Wallet Ledger */}
      {detail && (
        <section className="card" aria-labelledby="selected-player-heading">
          <div className="btn-row" style={{ justifyContent: 'space-between', marginBottom: 8 }}>
            <h2 id="selected-player-heading" style={{ margin: 0 }}>
              {detail.player.callsign || 'Chưa đặt tên phi công'} (<code>{detail.player.playerId}</code>)
              {' · '}🪙 {detail.player.coinBalance.toLocaleString('vi-VN')} xu
              {' · '}<span style={{ color: 'var(--accent-text)' }}>💎 {(detail.player.diamondBalance ?? 0).toLocaleString('vi-VN')} KC</span>
            </h2>
            {detail.diamondIntegrity && (
              <span className={`badge ${detail.diamondIntegrity.valid ? 'badge-live' : 'badge-unreachable'}`}
                title={detail.diamondIntegrity.failureReason ?? `Hash đầu chuỗi: ${detail.diamondIntegrity.latestHash}`}>
                {detail.diamondIntegrity.valid
                  ? `✓ Sổ cái SHA-256 Toàn vẹn (${detail.diamondIntegrity.totalEntries} GD)`
                  : `⚠ Sai lệch Sổ cái Kim Cương!`}
              </span>
            )}
          </div>
          {detail.diamondIntegrity && !detail.diamondIntegrity.valid && (
            <div role="alert" className="alert-banner alert-err" style={{ marginBottom: 10 }}>
              {detail.diamondIntegrity.failureReason}
            </div>
          )}
          <div className="field-grid" aria-label="Thông tin tài khoản">
            <div className="field">
              <strong>Tài khoản</strong>
              {detail.googleProfile ? (
                <>
                  <span>{detail.googleProfile.googleName || 'Phi công'}</span>
                  <span>{detail.googleProfile.email || 'Chưa có email'}</span>
                  <span className="badge badge-info">{detail.googleProfile.authProvider === 'EmailOtp' ? 'Email OTP' : 'Google'} · {detail.googleProfile.emailVerified ? 'Email đã xác minh' : 'Email chưa xác minh'}</span>
                </>
              ) : <span className="hint">Tài khoản cũ chưa đăng nhập bằng Google</span>}
            </div>
            <div className="field">
              <strong>Ngày tạo · Hoạt động gần nhất</strong>
              <time dateTime={detail.player.createdAtUtc}>{dateLabel(detail.player.createdAtUtc)}</time>
              <time dateTime={detail.player.lastSeenAtUtc}>{dateLabel(detail.player.lastSeenAtUtc)}</time>
            </div>
            {detail.googleProfile && <div className="field">
              <strong>Đăng nhập Google gần nhất</strong>
              <time dateTime={detail.googleProfile.lastSignInAtUtc}>{dateLabel(detail.googleProfile.lastSignInAtUtc)}</time>
              <strong>Đổi tên tiếp từ</strong>
              <span>{dateLabel(detail.googleProfile.nextCallsignChangeAtUtc)}</span>
            </div>}
          </div>
          {!!detail.callsignHistory?.length && <details className="field">
            <summary>Lịch sử đặt và đổi tên ({detail.callsignHistory.length})</summary>
            <ul>
              {detail.callsignHistory.map(change => <li key={change.changedAtUtc}>
                <time dateTime={change.changedAtUtc}>{dateLabel(change.changedAtUtc)}</time>{' · '}
                {change.previousCallsign ? `${change.previousCallsign} → ` : 'Đặt tên · '}{change.callsign}
              </li>)}
            </ul>
          </details>}
          <p className="hint">
            Đang chọn trong Hangar: <code>{detail.player.selectedAircraftCode}</code> · Máy bay đang sở hữu ({detail.ownedAircraftCodes.length}):{' '}
            {detail.ownedAircraftCodes.join(', ')}
          </p>

          <div className="field-grid">
            {/* Grant / Deduct Diamonds Form */}
            <form
              action={`/api/admin/players/${detail.player.playerId}/grant-diamonds`}
              method="POST"
              onSubmit={handleDiamondsSubmit}
              aria-labelledby="diamonds-legend"
            >
              <fieldset style={{ borderColor: 'rgba(56, 189, 248, 0.45)' }}>
                <legend id="diamonds-legend">💎 Cấp / Trừ Kim Cương (Sổ cái SHA-256)</legend>
                <div className="field">
                  <label htmlFor="diamond-amount-input">Số Kim Cương (dương = nạp/cấp, âm = trừ)</label>
                  <input
                    type="number"
                    id="diamond-amount-input"
                    name="diamondAmount"
                    min={-1000000}
                    max={1000000}
                    step={1}
                    required
                    value={diamondAmount}
                    onChange={(e) => setDiamondAmount(Number(e.target.value))}
                  />
                </div>
                <div className="field">
                  <label htmlFor="diamond-reason-input">Mã GD nạp / Lý do (bắt buộc)</label>
                  <input
                    type="text"
                    id="diamond-reason-input"
                    name="diamondReason"
                    required
                    minLength={3}
                    placeholder="VD: Nạp gói 980 + 180 Bonus #VN10294"
                    value={diamondReason}
                    onChange={(e) => setDiamondReason(e.target.value)}
                  />
                </div>
                <button type="submit" className="btn btn-primary" disabled={busy}>
                  Xác nhận Cấp / Trừ Kim Cương
                </button>
              </fieldset>
            </form>

            {/* Grant / Deduct Coins Form */}
            <form
              action={`/api/admin/players/${detail.player.playerId}/grant-coins`}
              method="POST"
              onSubmit={handleCoinsSubmit}
              aria-labelledby="coins-legend"
            >
              <fieldset>
                <legend id="coins-legend">Cấp / Trừ Xu cho Phi công</legend>
                <div className="field">
                  <label htmlFor="coin-amount-input">Số xu (dương = cấp, âm = trừ)</label>
                  <input
                    type="number"
                    id="coin-amount-input"
                    name="amount"
                    min={-1000000}
                    max={1000000}
                    step={1}
                    required
                    value={coinAmount}
                    onChange={(e) => setCoinAmount(Number(e.target.value))}
                  />
                </div>
                <div className="field">
                  <label htmlFor="coin-reason-input">Lý do (bắt buộc)</label>
                  <input
                    type="text"
                    id="coin-reason-input"
                    name="reason"
                    required
                    minLength={3}
                    value={coinReason}
                    data-error="coin-reason-err"
                    onChange={(e) => setCoinReason(e.target.value)}
                  />
                  <div id="coin-reason-err" className="error-msg">
                    <span role="img" aria-label="Lỗi">❌</span> Nhập lý do tối thiểu 3 ký tự.
                  </div>
                </div>
                <button type="submit" className="btn btn-primary" disabled={busy || coinAmount === 0}>
                  {coinAmount >= 0 ? `Cấp ${coinAmount} xu` : `Trừ ${Math.abs(coinAmount)} xu`}
                </button>
              </fieldset>
            </form>

            {/* Grant Form */}
            <form
              action={`/api/admin/players/${detail.player.playerId}/grant-aircraft`}
              method="POST"
              onSubmit={handleGrantSubmit}
              aria-labelledby="grant-legend"
            >
              <fieldset>
                <legend id="grant-legend">Cấp Máy bay cho Phi công</legend>
                <div className="field">
                  <label htmlFor="grant-aircraft-select">Chọn máy bay cần cấp (6+ lựa chọn)</label>
                  <select
                    id="grant-aircraft-select"
                    name="aircraftCode"
                    value={grantCode}
                    onChange={(e) => setGrantCode(e.target.value)}
                  >
                    {catalog.map((c) => (
                      <option key={c.aircraftCode} value={c.aircraftCode}>
                        {c.displayName} ({c.aircraftCode}) — {c.acquisitionMode}
                      </option>
                    ))}
                  </select>
                </div>

                <div className="field">
                  <label htmlFor="grant-reason-input">Lý do cấp máy bay (bắt buộc)</label>
                  <span id="grant-reason-hint" className="hint">Ghi vào Nhật ký Quản trị (Audit Log).</span>
                  <input
                    type="text"
                    id="grant-reason-input"
                    name="reason"
                    required
                    minLength={3}
                    value={grantReason}
                    aria-describedby="grant-reason-hint"
                    data-error="grant-reason-err"
                    onChange={(e) => setGrantReason(e.target.value)}
                  />
                  <div id="grant-reason-err" className="error-msg">
                    <span role="img" aria-label="Lỗi">❌</span> Nhập lý do tối thiểu 3 ký tự.
                  </div>
                </div>

                <button type="submit" className="btn btn-primary" disabled={busy}>
                  Cấp máy bay ngay
                </button>
              </fieldset>
            </form>

            {/* Revoke + Separate Refund Form */}
            <form
              action={`/api/admin/players/${detail.player.playerId}/revoke-aircraft`}
              method="POST"
              onSubmit={(e) => {
                e.preventDefault();
                revokeDialogRef.current?.showModal();
              }}
              aria-labelledby="revoke-legend"
            >
              <fieldset>
                <legend id="revoke-legend">Thu hồi Máy bay &amp; Hoàn xu Tùy chọn</legend>
                <div className="field">
                  <label htmlFor="revoke-aircraft-select">Máy bay đang sở hữu (trừ Falcon X)</label>
                  <select
                    id="revoke-aircraft-select"
                    name="aircraftCode"
                    value={revokeCode}
                    disabled={revocableOwned.length === 0}
                    onChange={(e) => {
                      const code = e.target.value;
                      setRevokeCode(code);
                      const found = catalog.find((c) => c.aircraftCode === code);
                      if (found) setRefundAmount(found.coinPrice);
                    }}
                  >
                    {revocableOwned.length === 0 ? (
                      <option value="">Chỉ còn Falcon X mặc định</option>
                    ) : (
                      revocableOwned.map((code) => (
                        <option key={code} value={code}>
                          {catalog.find((c) => c.aircraftCode === code)?.displayName ?? code} ({code})
                        </option>
                      ))
                    )}
                  </select>
                </div>

                <div className="field">
                  <label htmlFor="revoke-reason-input">Lý do thu hồi (bắt buộc)</label>
                  <input
                    type="text"
                    id="revoke-reason-input"
                    name="reason"
                    required
                    minLength={3}
                    value={revokeReason}
                    data-error="revoke-reason-err"
                    onChange={(e) => setRevokeReason(e.target.value)}
                  />
                  <div id="revoke-reason-err" className="error-msg">
                    <span role="img" aria-label="Lỗi">❌</span> Nhập lý do thu hồi tối thiểu 3 ký tự.
                  </div>
                </div>

                <div className="checkbox-row">
                  <input
                    type="checkbox"
                    id="revoke-refund-chk"
                    name="refundCoins"
                    checked={refundCoins}
                    onChange={(e) => setRefundCoins(e.target.checked)}
                  />
                  <label htmlFor="revoke-refund-chk">Hoàn xu thành một giao dịch riêng trong sổ cái (AdminRefund)</label>
                </div>

                {refundCoins && (
                  <div className="field">
                    <label htmlFor="revoke-refund-amt">Số xu hoàn lại</label>
                    <input
                      type="number"
                      id="revoke-refund-amt"
                      name="refundAmount"
                      min={1}
                      max={1000000}
                      required
                      value={refundAmount}
                      onChange={(e) => setRefundAmount(Number(e.target.value))}
                    />
                  </div>
                )}

                <div className="checkbox-row">
                  <input
                    type="checkbox"
                    id="revoke-refund-diam-chk"
                    name="refundDiamonds"
                    checked={refundDiamonds}
                    onChange={(e) => setRefundDiamonds(e.target.checked)}
                  />
                  <label htmlFor="revoke-refund-diam-chk">Hoàn 💎 Kim Cương vào sổ cái SHA-256 (AdminDiamondRefund)</label>
                </div>

                {refundDiamonds && (
                  <div className="field">
                    <label htmlFor="revoke-refund-diam-amt">Số Kim Cương hoàn lại</label>
                    <input
                      type="number"
                      id="revoke-refund-diam-amt"
                      name="refundDiamondAmount"
                      min={1}
                      max={1000000}
                      required
                      value={refundDiamondAmount}
                      onChange={(e) => setRefundDiamondAmount(Number(e.target.value))}
                    />
                  </div>
                )}

                <button type="submit" className="btn btn-danger" disabled={busy || revocableOwned.length === 0}>
                  Thu hồi máy bay...
                </button>
              </fieldset>
            </form>
          </div>

          {/* Diamond Hash-Chained Ledger */}
          <h3 style={{ color: 'var(--accent-text)', marginTop: 12 }}>
            💎 Sổ cái Giao dịch Kim Cương · Chuỗi Băm SHA-256 ({detail.diamondTransactions?.length ?? 0})
          </h3>
          <div tabIndex={0} role="region" aria-labelledby="dtx-ledger-caption" className="table-wrapper" style={{ marginBottom: 14 }}>
            <table>
              <caption id="dtx-ledger-caption">Chuỗi giao dịch Kim Cương bất biến của {detail.player.callsign}</caption>
              <thead>
                <tr>
                  <th scope="col">#Seq</th>
                  <th scope="col">Mã GD</th>
                  <th scope="col">Loại</th>
                  <th scope="col">Biến động</th>
                  <th scope="col">Số dư sau</th>
                  <th scope="col">Nội dung / Lý do</th>
                  <th scope="col">SHA-256 Hash</th>
                  <th scope="col">Thời gian</th>
                </tr>
              </thead>
              <tbody>
                {!detail.diamondTransactions?.length ? (
                  <tr>
                    <th scope="row">—</th>
                    <td>—</td>
                    <td>Chưa phát sinh</td>
                    <td>0 💎</td>
                    <td>{detail.player.diamondBalance ?? 0} 💎</td>
                    <td>—</td>
                    <td><code>GENESIS</code></td>
                    <td>—</td>
                  </tr>
                ) : (
                  detail.diamondTransactions.map((t) => (
                    <tr key={t.transactionId}>
                      <th scope="row" className="mono">#{t.sequenceNo}</th>
                      <td><code>{t.transactionId}</code></td>
                      <td>{t.transactionType}</td>
                      <td style={{ color: t.amountDelta >= 0 ? 'var(--accent-text)' : 'var(--danger)', fontWeight: 700 }}>
                        {t.amountDelta >= 0 ? `+${t.amountDelta.toLocaleString('vi-VN')}` : t.amountDelta.toLocaleString('vi-VN')} 💎
                      </td>
                      <td className="mono">{t.balanceAfter.toLocaleString('vi-VN')} 💎</td>
                      <td>{t.reason}</td>
                      <td title={`Prev: ${t.prevHash}\nEntry: ${t.entryHash}`}>
                        <code>{t.entryHash.slice(0, 12)}…</code>
                      </td>
                      <td>{new Date(t.createdAtUtc).toLocaleString('vi-VN')}</td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>

          {/* Wallet Transaction Ledger */}
          <h3>Sổ cái Giao dịch Xu ({detail.transactions.length})</h3>
          <div tabIndex={0} role="region" aria-labelledby="tx-ledger-caption" className="table-wrapper">
            <table
              style={{
                ['--label-2' as string]: '"Loại GD"',
                ['--label-3' as string]: '"Biến động"',
                ['--label-4' as string]: '"Số dư sau"',
                ['--label-5' as string]: '"Lý do"',
                ['--label-6' as string]: '"Thời gian"'
              }}
            >
              <caption id="tx-ledger-caption">Lịch sử giao dịch ví xu của {detail.player.callsign}</caption>
              <thead>
                <tr>
                  <th scope="col">Mã GD</th>
                  <th scope="col">Loại</th>
                  <th scope="col">Biến động</th>
                  <th scope="col">Số dư sau GD</th>
                  <th scope="col">Nội dung / Lý do</th>
                  <th scope="col">Thời gian</th>
                </tr>
              </thead>
              <tbody>
                {detail.transactions.length === 0 ? (
                  <tr>
                    <th scope="row">—</th>
                    <td>Chưa phát sinh</td>
                    <td>0</td>
                    <td>{detail.player.coinBalance} xu</td>
                    <td>—</td>
                    <td>—</td>
                  </tr>
                ) : (
                  detail.transactions.map((t) => (
                    <tr key={t.transactionId}>
                      <th scope="row"><code>{t.transactionId}</code></th>
                      <td>{t.transactionType}</td>
                      <td style={{ color: t.amountDelta >= 0 ? 'var(--ok)' : 'var(--danger)', fontWeight: 700 }}>
                        {t.amountDelta >= 0 ? `+${t.amountDelta}` : t.amountDelta} xu
                      </td>
                      <td>{t.balanceAfter} xu</td>
                      <td>{t.reason}</td>
                      <td>{new Date(t.createdAtUtc).toLocaleString('vi-VN')}</td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </section>
      )}

      {/* Native confirmation modal for revoking aircraft */}
      <dialog
        ref={revokeDialogRef}
        closedby="any"
        aria-labelledby="revoke-dialog-title"
        onClose={(e) => {
          const dlg = e.currentTarget;
          if (dlg.returnValue === 'confirm') {
            executeRevoke();
          }
          dlg.returnValue = '';
        }}
      >
        <h1 id="revoke-dialog-title">Xác nhận thu hồi máy bay {revokeCode}?</h1>
        <p>
          Thu hồi có hiệu lực từ lần vào trận kế tiếp. Nếu phi công đang chọn <code>{revokeCode}</code> trong Hangar, hệ thống sẽ tự động chuyển lựa chọn về <strong>Falcon X</strong>.
          {refundCoins ? ` Sẽ tạo thêm một giao dịch hoàn +${refundAmount} xu riêng biệt.` : ' Không hoàn xu.'}
        </p>
        <form method="dialog" className="btn-row" style={{ justifyContent: 'flex-end' }}>
          <button type="submit" value="cancel" className="btn" autoFocus>
            Hủy thao tác
          </button>
          <button type="submit" value="confirm" className="btn btn-danger">
            Xác nhận thu hồi
          </button>
        </form>
      </dialog>
    </div>
  );
}
