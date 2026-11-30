import { useEffect, useRef, useState } from 'react';
import { apiFetch } from '../api';
import { useAdminRefresh } from '../commandData';

type Status = 'Pending' | 'Approved' | 'Rejected' | 'Revoked';
interface Entry {
  id: string;
  playerId: string;
  callsign: string;
  email: string;
  deviceCode: string;
  platform: string;
  status: Status;
  requestedAtUtc: string;
  lastSeenAtUtc: string;
  reviewedAtUtc: string | null;
  reviewedBy: string | null;
  reviewReason: string | null;
  emailCurrent: boolean;
}
const labels: Record<Status, string> = {
  Pending: 'Chờ duyệt', Approved: 'Đã duyệt', Rejected: 'Từ chối', Revoked: 'Đã thu hồi'
};
const actionLabels = { Approved: 'Duyệt', Rejected: 'Từ chối', Revoked: 'Thu hồi' } as const;
const badge: Record<Status, string> = {
  Pending: 'badge-stale', Approved: 'badge-live', Rejected: 'badge-unreachable', Revoked: 'badge-unreachable'
};
const date = (iso: string) => new Date(iso).toLocaleString('vi-VN');
type Review = { entry: Entry; status: keyof typeof actionLabels };
interface DesktopPolicy { enabled: boolean; updatedAtUtc: string | null; updatedBy: string | null }
const desktopPolicyPath = '/api/admin/device-access/desktop-policy';

export function DeviceAccessPanel({ active }: { active: boolean }) {
  const [entries, setEntries] = useState<Entry[]>([]);
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState('');
  const [status, setStatus] = useState<Status | ''>('');
  const [page, setPage] = useState(1);
  const [hasMore, setHasMore] = useState(false);
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [review, setReview] = useState<Review | null>(null);
  const [reason, setReason] = useState('');
  const [notice, setNotice] = useState('');
  const [policy, setPolicy] = useState<DesktopPolicy | null>(null);
  const [savingPolicy, setSavingPolicy] = useState(false);
  const sequence = useRef(0);
  const policySequence = useRef(0);
  const dialog = useRef<HTMLDialogElement>(null);

  const load = async (signal?: AbortSignal) => {
    const current = ++sequence.current;
    setLoading(true);
    try {
      const parameters = new URLSearchParams({ q: query, page: String(page) });
      if (status) parameters.set('status', status);
      const data = await apiFetch<{ items: Entry[]; hasMore: boolean }>(`/api/admin/device-access?${parameters}`, { signal });
      if (current === sequence.current) {
        setEntries(data.items);
        setHasMore(data.hasMore);
      }
    } catch { /* The shared API banner displays the request error. */ }
    finally { if (current === sequence.current && !signal?.aborted) setLoading(false); }
  };

  useEffect(() => {
    if (!active) return;
    const request = new AbortController();
    void load(request.signal);
    return () => request.abort();
  }, [active, query, status, page]);
  const loadPolicy = async (signal?: AbortSignal) => {
    const request = ++policySequence.current;
    try {
      const next = await apiFetch<DesktopPolicy>(desktopPolicyPath, { signal });
      if (request === policySequence.current) setPolicy(next);
    } catch { /* The shared API banner displays the request error. */ }
  };

  useEffect(() => {
    if (!active) return;
    const request = new AbortController();
    void loadPolicy(request.signal);
    return () => request.abort();
  }, [active]);
  useAdminRefresh(async () => { await Promise.all([load(), loadPolicy()]); }, active);

  const changePolicy = async (enabled: boolean) => {
    setSavingPolicy(true);
    setNotice('');
    try {
      const next = await apiFetch<DesktopPolicy>(desktopPolicyPath, {
        method: 'PUT', body: JSON.stringify({ enabled })
      });
      ++policySequence.current;
      setPolicy(next);
      setNotice(enabled ? 'Đã bật duyệt tự động cho desktop.' : 'Đã tắt duyệt tự động cho desktop.');
    } catch { /* The shared API banner displays the request error. */ }
    finally { setSavingPolicy(false); }
  };

  useEffect(() => {
    if (review && !dialog.current?.open) dialog.current?.showModal();
  }, [review]);

  const applyReview = async (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!review || busy || !reason.trim()) return;
    setBusy(true);
    setNotice('');
    try {
      await apiFetch(`/api/admin/device-access/${encodeURIComponent(review.entry.id)}`, {
        method: 'PUT',
        body: JSON.stringify({ status: review.status, expectedStatus: review.entry.status, reason })
      });
      setNotice('Đã cập nhật quyền thiết bị.');
      dialog.current?.close();
      await load();
    } catch { /* The shared API banner displays the request error. */ }
    finally { setBusy(false); }
  };

  const openReview = (entry: Entry, decision: Review['status']) => {
    setReason('');
    setReview({ entry, status: decision });
  };

  return <section className="card" aria-labelledby="device-access-heading">
    <h2 id="device-access-heading">Duyệt thiết bị chơi game</h2>
    <div className="field">
      <label className="checkbox-row">
        <input type="checkbox" checked={policy?.enabled ?? false} disabled={policy === null || savingPolicy}
          onChange={event => void changePolicy(event.currentTarget.checked)} />
        Duyệt tự động desktop
      </label>
      <p className="hint">Áp dụng khi đăng nhập Google bằng email đã xác minh trên Windows, macOS hoặc Linux. Thiết bị từng gắn với tài khoản khác và tài khoản có thiết bị desktop bị từ chối hoặc thu hồi sẽ chờ admin duyệt.</p>
      {policy?.updatedAtUtc && <p className="hint">
        Cập nhật bởi {policy.updatedBy} · <time dateTime={policy.updatedAtUtc}>{date(policy.updatedAtUtc)}</time>
      </p>}
    </div>
    <p className="hint">Mỗi dòng là quyền của một email trên một máy. Lọc theo mã thiết bị để xem các email dùng chung máy.</p>
    <form className="btn-row" role="search" onSubmit={event => {
      event.preventDefault();
      const next = search.trim();
      if (next === query && page === 1) void load();
      setQuery(next);
      setPage(1);
    }}>
      <label htmlFor="access-search">Email, mã thiết bị hoặc mã yêu cầu</label>
      <input id="access-search" type="search" value={search} maxLength={320} onChange={event => setSearch(event.target.value)} />
      <button className="btn btn-primary" type="submit">Tìm</button>
      <label htmlFor="access-status">Trạng thái</label>
      <select id="access-status" value={status} onChange={event => { setStatus(event.target.value as Status | ''); setPage(1); }}>
        <option value="">Tất cả</option>
        {Object.entries(labels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select>
      <button className="btn" type="button" onClick={() => void load()} disabled={loading}>Làm mới</button>
    </form>
    {notice && <p role="status" className="alert-banner alert-ok">{notice}</p>}
    <div className="table-wrapper" role="region" aria-label="Danh sách quyền theo thiết bị" tabIndex={0} aria-busy={loading}>
      <table>
        <thead><tr><th>Email tài khoản</th><th>Thiết bị</th><th>Trạng thái</th><th>Yêu cầu / gần nhất</th><th>Đã xử lý</th><th>Thao tác</th></tr></thead>
        <tbody>
          {entries.length === 0 && <tr><td colSpan={6}>{loading ? 'Đang tải…' : 'Chưa có yêu cầu phù hợp.'}</td></tr>}
          {entries.map(entry => <tr key={entry.id}>
            <th scope="row">{entry.email}<br /><span className="hint">{entry.callsign || 'Chưa đặt tên'} · {entry.playerId}</span></th>
            <td><code title={entry.deviceCode}>{entry.deviceCode.slice(0, 12)}</code> · {entry.platform}<br />
              <code className="hint" title={entry.id}>{entry.id.slice(0, 14)}</code>{' '}
              <button className="btn" type="button" onClick={() => {
                setSearch(entry.deviceCode);
                setQuery(entry.deviceCode);
                setStatus('');
                setPage(1);
              }}>Xem email cùng máy</button>
            </td>
            <td><span className={`badge ${badge[entry.status]}`}>{labels[entry.status]}</span>
              {!entry.emailCurrent && <div className="hint">Email cũ</div>}</td>
            <td><time dateTime={entry.requestedAtUtc}>{date(entry.requestedAtUtc)}</time><br />
              <time className="hint" dateTime={entry.lastSeenAtUtc}>{date(entry.lastSeenAtUtc)}</time></td>
            <td>{entry.reviewedBy === 'DesktopAutoApproval' ? 'Tự động · Google' : entry.reviewedBy || '—'}
              {entry.reviewedAtUtc && <> · <time dateTime={entry.reviewedAtUtc}>{date(entry.reviewedAtUtc)}</time></>}
              {entry.reviewReason && <div className="hint" title={entry.reviewReason}>{entry.reviewReason.slice(0, 42)}</div>}</td>
            <td><div className="btn-row">
              {entry.status !== 'Approved' && entry.emailCurrent && <button className="btn btn-primary" onClick={() => openReview(entry, 'Approved')}>Duyệt</button>}
              {entry.status === 'Pending' && <button className="btn" onClick={() => openReview(entry, 'Rejected')}>Từ chối</button>}
              {entry.status === 'Approved' && <button className="btn btn-outline-danger" onClick={() => openReview(entry, 'Revoked')}>Thu hồi</button>}
            </div></td>
          </tr>)}
        </tbody>
      </table>
    </div>
    {(page > 1 || hasMore) && <div className="btn-row">
      <button type="button" className="btn" disabled={page === 1 || loading} onClick={() => setPage(page - 1)}>Trang trước</button>
      <span>Trang {page}</span>
      <button type="button" className="btn" disabled={!hasMore || loading} onClick={() => setPage(page + 1)}>Trang sau</button>
    </div>}
    <dialog ref={dialog} onClose={() => setReview(null)} aria-labelledby="review-device-heading">
      {review && <form className="panel-inner" onSubmit={applyReview}>
        <h2 id="review-device-heading">{actionLabels[review.status]} quyền chơi</h2>
        <p>{review.entry.email} · <code>{review.entry.deviceCode.slice(0, 12)}</code> · <code>{review.entry.id.slice(0, 14)}</code></p>
        <label className="field">Lý do
          <input value={reason} maxLength={300} required autoFocus onChange={event => setReason(event.target.value)} />
        </label>
        <div className="btn-row">
          <button type="button" className="btn" onClick={() => dialog.current?.close()} disabled={busy}>Quay lại</button>
          <button type="submit" className={`btn ${review.status === 'Revoked' ? 'btn-danger' : 'btn-primary'}`} disabled={busy || !reason.trim()}>Xác nhận</button>
        </div>
      </form>}
    </dialog>
  </section>;
}
