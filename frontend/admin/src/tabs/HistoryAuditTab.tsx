import { useEffect, useRef, useState } from 'react';
import { apiFetch, AuditLogItem, LeaderboardEntry, MatchHistoryItem } from '../api';
import { attachSortableTable } from '../a11yForms';
import { useAdminRefresh } from '../commandData';

export function HistoryAuditTab({ active = true }: { active?: boolean }) {
  const [section, setSection] = useState<'leaderboard' | 'matches' | 'audit'>('leaderboard');
  const [auditFilter, setAuditFilter] = useState('');
  const [leaderboard, setLeaderboard] = useState<LeaderboardEntry[]>([]);
  const [formula, setFormula] = useState<string>('');
  const [matches, setMatches] = useState<MatchHistoryItem[]>([]);
  const [audits, setAudits] = useState<AuditLogItem[]>([]);

  const lbTableRef = useRef<HTMLTableElement | null>(null);
  const lbStatusRef = useRef<HTMLDivElement | null>(null);

  const loadData = async () => {
    const [lbRes, mRes, aRes] = await Promise.all([
      apiFetch<{ rankingFormula: string; items: LeaderboardEntry[] }>('/api/leaderboard?limit=50'),
      apiFetch<{ items: MatchHistoryItem[] }>('/api/matches?limit=20'),
      apiFetch<{ items: AuditLogItem[] }>('/api/admin/audit-logs?limit=80')
    ]);
    setLeaderboard(lbRes.items);
    setFormula(lbRes.rankingFormula);
    setMatches(mRes.items);
    setAudits(aRes.items);
  };

  useEffect(() => {
    loadData().catch(() => {});
  }, []);

  useEffect(() => attachSortableTable(lbTableRef.current, lbStatusRef.current), [leaderboard.length]);
  const refreshData = () => loadData().catch(() => {});
  useAdminRefresh(refreshData, active);

  const filteredAudits = auditFilter.trim()
    ? audits.filter(a => `${a.action} ${a.targetType} ${a.targetId} ${a.adminUsername} ${a.reason ?? ''} ${a.resultSummary}`.toLowerCase().includes(auditFilter.trim().toLowerCase()))
    : audits;

  return (
    <div className="panel-inner">
      <div className="subtab-bar" role="group" aria-label="Chế độ xem Xếp hạng & Audit">
        <button type="button" className={`btn${section === 'leaderboard' ? ' btn-primary' : ''}`} onClick={() => setSection('leaderboard')}>
          Xếp hạng Phi công ({leaderboard.length})
        </button>
        <button type="button" className={`btn${section === 'matches' ? ' btn-primary' : ''}`} onClick={() => setSection('matches')}>
          Lịch sử Trận đấu ({matches.length})
        </button>
        <button type="button" className={`btn${section === 'audit' ? ' btn-primary' : ''}`} onClick={() => setSection('audit')}>
          Audit Log ({audits.length})
        </button>
        <button type="button" className="btn" style={{ marginLeft: 'auto' }} onClick={refreshData}>Làm mới dữ liệu</button>
      </div>

      {/* 1. Sortable Leaderboard */}
      <section className="card" aria-labelledby="lb-heading" hidden={section !== 'leaderboard'}>
        <div className="btn-row" style={{ justifyContent: 'space-between' }}>
          <h2 id="lb-heading" style={{ margin: 0 }}>Bảng Xếp hạng Phi công (Server-Verified)</h2>
          <button type="button" className="btn" onClick={refreshData}>Làm mới dữ liệu</button>
        </div>
        <p className="hint">Tiêu chí xếp hạng: <code>{formula}</code></p>

        <div ref={lbStatusRef} role="status" className="visually-hidden" />
        <div tabIndex={0} role="region" aria-labelledby="lb-caption" className="table-wrapper">
          <table
            id="leaderboard-table"
            ref={lbTableRef}
            style={{
              ['--label-2' as string]: '"Hạng"',
              ['--label-3' as string]: '"Điểm XH"',
              ['--label-4' as string]: '"Thắng / Trận"',
              ['--label-5' as string]: '"Hạ gục / K-D"',
              ['--label-6' as string]: '"Tổng xu nhận"'
            }}
          >
            <caption id="lb-caption">Bảng xếp hạng từ kết quả trận đấu chính thức ({leaderboard.length} phi công)</caption>
            <thead>
              <tr>
                <th scope="col" data-type="text">
                  <button type="button" commandfor="leaderboard-table" command="--sort">
                    Phi công <span className="sort-icon" aria-hidden="true" />
                  </button>
                </th>
                <th scope="col" data-type="number" aria-sort="ascending">
                  <button type="button" commandfor="leaderboard-table" command="--sort">
                    Hạng <span className="sort-icon" aria-hidden="true" />
                  </button>
                </th>
                <th scope="col" data-type="number">
                  <button type="button" commandfor="leaderboard-table" command="--sort">
                    Điểm XH <span className="sort-icon" aria-hidden="true" />
                  </button>
                </th>
                <th scope="col" data-type="number">
                  <button type="button" commandfor="leaderboard-table" command="--sort">
                    Thắng / Trận <span className="sort-icon" aria-hidden="true" />
                  </button>
                </th>
                <th scope="col" data-type="number">
                  <button type="button" commandfor="leaderboard-table" command="--sort">
                    Hạ gục (K/D) <span className="sort-icon" aria-hidden="true" />
                  </button>
                </th>
                <th scope="col" data-type="number">
                  <button type="button" commandfor="leaderboard-table" command="--sort">
                    Tổng Xu Thưởng <span className="sort-icon" aria-hidden="true" />
                  </button>
                </th>
              </tr>
            </thead>
            <tbody>
              {leaderboard.map((e) => (
                <tr key={e.playerId}>
                  <th scope="row">{e.callsign} (<code>{e.playerId}</code>)</th>
                  <td data-value={e.rank}>#{e.rank}</td>
                  <td data-value={e.ratingPoints}><strong>{e.ratingPoints}</strong> đ</td>
                  <td data-value={e.wins}>
                    {e.wins}W - {e.draws}D - {e.losses}L ({e.winRatePct}%)
                  </td>
                  <td data-value={e.totalKills}>
                    {e.totalKills} hạ / {e.totalDeaths} bại (K/D {e.kdRatio})
                  </td>
                  <td data-value={e.totalCoinsEarned}>{e.totalCoinsEarned} xu</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>

      {/* 2. Match History */}
      <section className="card" aria-labelledby="matches-heading" hidden={section !== 'matches'}>
        <h2 id="matches-heading">Lịch sử Trận đấu Gần nhất ({matches.length})</h2>
        <div tabIndex={0} role="region" aria-labelledby="matches-caption" className="table-wrapper">
          <table
            style={{
              ['--label-2' as string]: '"Phiên bản Config"',
              ['--label-3' as string]: '"Kết quả & Tỷ số"',
              ['--label-4' as string]: '"Chi tiết phi công"',
              ['--label-5' as string]: '"Thời điểm kết thúc"'
            }}
          >
            <caption id="matches-caption">Các trận đấu do Dedicated Server gửi về</caption>
            <thead>
              <tr>
                <th scope="col">Mã Trận (MatchId)</th>
                <th scope="col">Config</th>
                <th scope="col">Kết quả (Xanh : Đỏ)</th>
                <th scope="col">Phi công tham gia &amp; Xu thưởng</th>
                <th scope="col">Kết thúc lúc</th>
              </tr>
            </thead>
            <tbody>
              {matches.length === 0 ? (
                <tr>
                  <th scope="row">Chưa có trận đấu</th>
                  <td>—</td>
                  <td>—</td>
                  <td>—</td>
                  <td>—</td>
                </tr>
              ) : (
                matches.map((m) => (
                  <tr key={m.matchId}>
                    <th scope="row"><code>{m.matchId}</code></th>
                    <td>v{m.configVersion}</td>
                    <td>
                      {m.outcome} ({m.blueScore} : {m.redScore})
                    </td>
                    <td>
                      {m.players
                        .map((p) => `${p.callsign} [${p.aircraftCode}, ${p.kills}/${p.deaths}, +${p.coinsAwarded} xu]`)
                        .join(' · ')}
                    </td>
                    <td>{new Date(m.endedAtUtc).toLocaleString('vi-VN')}</td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </section>

      {/* 3. Admin Audit Log */}
      <section className="card" aria-labelledby="audit-heading" hidden={section !== 'audit'}>
        <div className="btn-row" style={{ justifyContent: 'space-between', marginBottom: 8 }}>
          <h2 id="audit-heading" style={{ margin: 0 }}>Nhật ký Thao tác Quản trị — Audit Log ({filteredAudits.length})</h2>
          <input
            type="search"
            placeholder="Lọc theo hành động, đối tượng, lý do…"
            value={auditFilter}
            onChange={e => setAuditFilter(e.target.value)}
            style={{ minWidth: 240 }}
          />
        </div>
        <div tabIndex={0} role="region" aria-labelledby="audit-caption" className="table-wrapper">
          <table
            style={{
              ['--label-2' as string]: '"Quản trị viên"',
              ['--label-3' as string]: '"Đối tượng"',
              ['--label-4' as string]: '"Lý do"',
              ['--label-5' as string]: '"Kết quả"',
              ['--label-6' as string]: '"Thời điểm"'
            }}
          >
            <caption id="audit-caption">Ghi nhận ai thực hiện thao tác gì, lúc nào và kết quả ra sao</caption>
            <thead>
              <tr>
                <th scope="col">Thao tác</th>
                <th scope="col">Admin</th>
                <th scope="col">Đối tượng</th>
                <th scope="col">Lý do</th>
                <th scope="col">Kết quả</th>
                <th scope="col">Thời gian</th>
              </tr>
            </thead>
            <tbody>
              {filteredAudits.map((a) => (
                <tr key={a.auditId}>
                  <th scope="row">{a.action}</th>
                  <td>{a.adminUsername}</td>
                  <td>{a.targetType}:{a.targetId}</td>
                  <td>{a.reason || '—'}</td>
                  <td style={{ color: a.success ? 'var(--ok)' : 'var(--danger)' }}>
                    {a.success ? '✓ ' : '✕ '}
                    {a.resultSummary}
                  </td>
                  <td>{new Date(a.createdAtUtc).toLocaleString('vi-VN')}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>
    </div>
  );
}
