import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { apiFetch, LevelProgressionConfig, LevelTier } from '../api';

const PAGE_SIZE = 20;

interface LevelRowProps {
  row: LevelTier;
  xpDelta: number;
  onChange: (level: number, field: keyof LevelTier, value: number | string) => void;
}

const LevelRow = React.memo(function LevelRow({ row, xpDelta, onChange }: LevelRowProps) {
  return (
    <tr>
      <th scope="row" className="mono">
        <span className="badge badge-info">Lv.{row.level}</span>
      </th>
      <td>
        <input
          type="number"
          min={0}
          max={100000000}
          disabled={row.level === 1}
          aria-label={`XP cấp ${row.level}`}
          value={row.xpRequired}
          onChange={(e) => onChange(row.level, 'xpRequired', Math.max(0, Math.floor(Number(e.target.value) || 0)))}
          style={{ width: '108px' }}
        />
      </td>
      <td className="mono" style={{ opacity: 0.78, whiteSpace: 'nowrap' }}>
        {row.level === 1 ? '—' : `+${xpDelta.toLocaleString('vi-VN')}`}
      </td>
      <td>
        <input
          type="number"
          min={0}
          max={500}
          step={0.1}
          aria-label={`HP bonus cấp ${row.level}`}
          value={row.hpBonusPct}
          onChange={(e) => onChange(row.level, 'hpBonusPct', Math.max(0, Number(e.target.value) || 0))}
          style={{ width: '74px' }}
        />
      </td>
      <td>
        <input
          type="number"
          min={0}
          max={500}
          step={0.1}
          aria-label={`Giáp bonus cấp ${row.level}`}
          value={row.shieldBonusPct}
          onChange={(e) => onChange(row.level, 'shieldBonusPct', Math.max(0, Number(e.target.value) || 0))}
          style={{ width: '74px' }}
        />
      </td>
      <td>
        <input
          type="number"
          min={0}
          max={500}
          step={0.1}
          aria-label={`Sát thương bonus cấp ${row.level}`}
          value={row.damageBonusPct}
          onChange={(e) => onChange(row.level, 'damageBonusPct', Math.max(0, Number(e.target.value) || 0))}
          style={{ width: '74px' }}
        />
      </td>
      <td>
        <input
          type="number"
          min={0}
          max={100}
          step={0.1}
          aria-label={`Tốc độ bonus cấp ${row.level}`}
          value={row.speedBonusPct}
          onChange={(e) => onChange(row.level, 'speedBonusPct', Math.max(0, Number(e.target.value) || 0))}
          style={{ width: '74px' }}
        />
      </td>
      <td>
        <input
          type="number"
          min={0}
          max={10000000}
          aria-label={`Xu thưởng cấp ${row.level}`}
          value={row.coinReward}
          onChange={(e) => onChange(row.level, 'coinReward', Math.max(0, Math.floor(Number(e.target.value) || 0)))}
          style={{ width: '88px' }}
        />
      </td>
      <td>
        <input
          type="number"
          min={0}
          max={100000}
          aria-label={`Kim Cương thưởng cấp ${row.level}`}
          value={row.diamondReward}
          onChange={(e) => onChange(row.level, 'diamondReward', Math.max(0, Math.floor(Number(e.target.value) || 0)))}
          style={{ width: '74px' }}
        />
      </td>
      <td>
        <input
          type="text"
          maxLength={40}
          aria-label={`Danh hiệu cấp ${row.level}`}
          value={row.title}
          onChange={(e) => onChange(row.level, 'title', e.target.value)}
          style={{ width: '132px' }}
        />
      </td>
    </tr>
  );
});

function defaultTitleFor(level: number): string {
  if (level <= 4) return 'Tân Binh';
  if (level <= 9) return 'Phi Công';
  if (level <= 19) return 'Tinh Nhuệ';
  if (level <= 29) return 'Chiến Binh';
  if (level <= 39) return 'Át Chủ Bài';
  if (level <= 49) return 'Chỉ Huy';
  return 'Huyền Thoại';
}

export function LevelProgressionPanel() {
  const [config, setConfig] = useState<LevelProgressionConfig | null>(null);
  const [maxLevel, setMaxLevel] = useState<number>(50);
  const [levels, setLevels] = useState<LevelTier[]>([]);
  const [page, setPage] = useState<number>(0);

  // Quick curve generator controls
  const [xpBase, setXpBase] = useState<number>(40);
  const [hpStep, setHpStep] = useState<number>(0.6);
  const [shieldStep, setShieldStep] = useState<number>(0.6);
  const [dmgStep, setDmgStep] = useState<number>(0.5);
  const [spdStep, setSpdStep] = useState<number>(0.2);
  const [reason, setReason] = useState<string>('Điều chỉnh giới hạn cấp độ, mốc XP và thông số thưởng');

  const [loading, setLoading] = useState<boolean>(true);
  const [saving, setSaving] = useState<boolean>(false);
  const [banner, setBanner] = useState<{ ok: boolean; text: string } | null>(null);

  const loadConfig = useCallback(async () => {
    setLoading(true);
    try {
      const res = await apiFetch<LevelProgressionConfig>('/api/admin/progression/levels');
      setConfig(res);
      setMaxLevel(res.maxLevel);
      setLevels(res.levels);
      setPage(0);
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    loadConfig();
  }, [loadConfig]);

  const handleMaxLevelChange = (rawNext: number) => {
    const next = Math.max(1, Math.min(200, Math.floor(rawNext || 1)));
    setMaxLevel(next);
    setLevels((prev) => {
      if (next === prev.length) return prev;
      if (next < prev.length) return prev.slice(0, next);

      const extended = prev.slice();
      for (let lv = prev.length + 1; lv <= next; lv++) {
        const last = extended[extended.length - 1];
        const n = lv - 1;
        const suggestedXp = Math.max((last?.xpRequired ?? 0) + 100, xpBase * n * n);
        extended.push({
          level: lv,
          xpRequired: suggestedXp,
          hpBonusPct: Number((n * hpStep).toFixed(1)),
          shieldBonusPct: Number((n * shieldStep).toFixed(1)),
          damageBonusPct: Number((n * dmgStep).toFixed(1)),
          speedBonusPct: Number((n * spdStep).toFixed(1)),
          coinReward: lv * 50,
          diamondReward: lv >= 5 && lv % 5 === 0 ? Math.floor(lv / 5) * 10 : 0,
          title: defaultTitleFor(lv)
        });
      }
      return extended;
    });
    const maxPage = Math.max(0, Math.ceil(next / PAGE_SIZE) - 1);
    setPage((p) => Math.min(p, maxPage));
  };

  const applyCurveFormula = () => {
    const generated: LevelTier[] = [];
    for (let lv = 1; lv <= maxLevel; lv++) {
      const n = lv - 1;
      const existing = levels[lv - 1];
      generated.push({
        level: lv,
        xpRequired: lv === 1 ? 0 : Math.max(1, Math.round(xpBase * n * n)),
        hpBonusPct: Number((n * hpStep).toFixed(1)),
        shieldBonusPct: Number((n * shieldStep).toFixed(1)),
        damageBonusPct: Number((n * dmgStep).toFixed(1)),
        speedBonusPct: Number((n * spdStep).toFixed(1)),
        coinReward: existing?.coinReward ?? (lv === 1 ? 0 : lv * 50),
        diamondReward: existing?.diamondReward ?? (lv >= 5 && lv % 5 === 0 ? Math.floor(lv / 5) * 10 : 0),
        title: existing?.title || defaultTitleFor(lv)
      });
    }
    setLevels(generated);
    setBanner({ ok: true, text: `Đã áp dụng công thức nhanh cho ${maxLevel} cấp độ (chưa lưu vào máy chủ).` });
  };

  const handleRowChange = useCallback((level: number, field: keyof LevelTier, value: number | string) => {
    setLevels((prev) => {
      const idx = level - 1;
      if (idx < 0 || idx >= prev.length) return prev;
      const next = prev.slice();
      next[idx] = { ...next[idx], [field]: value };
      return next;
    });
  }, []);

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    setSaving(true);
    setBanner(null);
    try {
      const res = await apiFetch<{ ok: boolean; message: string; config: LevelProgressionConfig }>(
        '/api/admin/progression/levels',
        {
          method: 'PUT',
          body: JSON.stringify({
            maxLevel,
            levels,
            reason
          })
        }
      );
      setConfig(res.config);
      setMaxLevel(res.config.maxLevel);
      setLevels(res.config.levels);
      setBanner({ ok: true, text: res.message });
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setSaving(false);
    }
  };

  const totalPages = Math.max(1, Math.ceil(levels.length / PAGE_SIZE));
  const pageStart = page * PAGE_SIZE;
  const visibleRows = useMemo(
    () => levels.slice(pageStart, pageStart + PAGE_SIZE),
    [levels, pageStart]
  );
  const topTier = levels[levels.length - 1];

  return (
    <section className="card" aria-labelledby="level-progression-heading">
      <div style={{ display: 'flex', flexWrap: 'wrap', justifyContent: 'space-between', alignItems: 'center', gap: '0.75rem', marginBlockEnd: '0.75rem' }}>
        <div>
          <h2 id="level-progression-heading" style={{ margin: 0 }}>
            Hệ thống Cấp độ, Mốc XP &amp; Chỉ số Sở hữu · Max Lv.{maxLevel}
          </h2>
          <p className="hint" style={{ marginBlockStart: '0.25rem' }}>
            {config
              ? `Phiên bản Rev #${config.revision} · Cập nhật bởi ${config.updatedBy} (${new Date(config.updatedAtUtc).toLocaleString('vi-VN')})`
              : 'Đang tải cấu hình cấp độ...'}
          </p>
        </div>
        {topTier && (
          <div style={{ display: 'flex', gap: '0.5rem', flexWrap: 'wrap' }}>
            <span className="badge badge-live">Max Lv.{topTier.level}</span>
            <span className="badge badge-info">XP Đỉnh: {topTier.xpRequired.toLocaleString('vi-VN')}</span>
            <span className="badge badge-stale">
              +{topTier.hpBonusPct}% HP · +{topTier.shieldBonusPct}% Giáp · +{topTier.damageBonusPct}% DMG · +{topTier.speedBonusPct}% TĐ
            </span>
          </div>
        )}
      </div>

      {banner && (
        <div role="status" className={`alert-banner ${banner.ok ? 'alert-ok' : 'alert-err'}`}>
          {banner.text}
        </div>
      )}

      {loading ? (
        <p className="hint">Đang tải bảng cấp độ từ máy chủ...</p>
      ) : (
        <form onSubmit={handleSave}>
          {/* Quick generator & Max Level controls */}
          <div className="form-grid" style={{ marginBlockEnd: '1rem' }}>
            <div className="field">
              <label htmlFor="lv-max">Cấp độ tối đa (Max Level: 1–200)</label>
              <input
                id="lv-max"
                type="number"
                min={1}
                max={200}
                value={maxLevel}
                onChange={(e) => handleMaxLevelChange(Number(e.target.value))}
              />
            </div>
            <div className="field">
              <label htmlFor="lv-xpbase">Hệ số đường cong XP (Base × (Lv−1)²)</label>
              <input
                id="lv-xpbase"
                type="number"
                min={5}
                max={10000}
                value={xpBase}
                onChange={(e) => setXpBase(Math.max(5, Number(e.target.value) || 40))}
              />
            </div>
            <div className="field">
              <label htmlFor="lv-hpstep">Tăng +HP% / cấp</label>
              <input id="lv-hpstep" type="number" min={0} max={20} step={0.1} value={hpStep} onChange={(e) => setHpStep(Number(e.target.value) || 0)} />
            </div>
            <div className="field">
              <label htmlFor="lv-shstep">Tăng +Giáp% / cấp</label>
              <input id="lv-shstep" type="number" min={0} max={20} step={0.1} value={shieldStep} onChange={(e) => setShieldStep(Number(e.target.value) || 0)} />
            </div>
            <div className="field">
              <label htmlFor="lv-dmgstep">Tăng +Sát thương% / cấp</label>
              <input id="lv-dmgstep" type="number" min={0} max={20} step={0.1} value={dmgStep} onChange={(e) => setDmgStep(Number(e.target.value) || 0)} />
            </div>
            <div className="field">
              <label htmlFor="lv-spdstep">Tăng +Tốc độ% / cấp</label>
              <input id="lv-spdstep" type="number" min={0} max={5} step={0.1} value={spdStep} onChange={(e) => setSpdStep(Number(e.target.value) || 0)} />
            </div>
          </div>

          <div style={{ display: 'flex', flexWrap: 'wrap', gap: '0.5rem', alignItems: 'center', justifyContent: 'space-between', marginBlockEnd: '0.85rem' }}>
            <div style={{ display: 'flex', gap: '0.5rem', flexWrap: 'wrap' }}>
              <button type="button" className="btn" onClick={applyCurveFormula}>
                Áp dụng công thức nhanh cho {maxLevel} cấp
              </button>
              <button type="button" className="btn" onClick={loadConfig} disabled={saving}>
                Tải lại từ máy chủ
              </button>
            </div>
            <div style={{ display: 'flex', gap: '0.4rem', alignItems: 'center' }}>
              <button type="button" className="btn" disabled={page <= 0} onClick={() => setPage((p) => Math.max(0, p - 1))}>
                ‹ Trước
              </button>
              <span className="mono" style={{ fontSize: '0.85rem' }}>
                Cấp {pageStart + 1}–{Math.min(levels.length, pageStart + PAGE_SIZE)} / {levels.length} (Trang {page + 1}/{totalPages})
              </span>
              <button type="button" className="btn" disabled={page >= totalPages - 1} onClick={() => setPage((p) => Math.min(totalPages - 1, p + 1))}>
                Sau ›
              </button>
            </div>
          </div>

          {/* Paginated, bounded table — never breaks admin layout */}
          <div tabIndex={0} role="region" aria-label="Bảng cấu hình cấp độ và thông số" className="table-wrapper" style={{ maxHeight: '460px', overflowY: 'auto', marginBlockEnd: '1rem' }}>
            <table>
              <thead>
                <tr>
                  <th scope="col">Cấp</th>
                  <th scope="col">Tổng XP cần</th>
                  <th scope="col">XP lên cấp</th>
                  <th scope="col">+HP %</th>
                  <th scope="col">+Giáp %</th>
                  <th scope="col">+DMG %</th>
                  <th scope="col">+Tốc độ %</th>
                  <th scope="col">Thưởng Xu</th>
                  <th scope="col">Thưởng 💎</th>
                  <th scope="col">Danh hiệu</th>
                </tr>
              </thead>
              <tbody>
                {visibleRows.map((row) => {
                  const prevXp = row.level > 1 ? (levels[row.level - 2]?.xpRequired ?? 0) : 0;
                  return (
                    <LevelRow
                      key={row.level}
                      row={row}
                      xpDelta={Math.max(0, row.xpRequired - prevXp)}
                      onChange={handleRowChange}
                    />
                  );
                })}
              </tbody>
            </table>
          </div>

          <div className="form-grid" style={{ alignItems: 'end' }}>
            <div className="field">
              <label htmlFor="lv-reason">Lý do cập nhật (ghi vào Audit Log)</label>
              <input
                id="lv-reason"
                type="text"
                required
                value={reason}
                onChange={(e) => setReason(e.target.value)}
              />
            </div>
            <div className="field">
              <button type="submit" className="btn btn-primary" disabled={saving}>
                {saving ? 'Đang lưu cấu hình...' : `Lưu cấu hình Cấp độ (Max Lv.${maxLevel})`}
              </button>
            </div>
          </div>
        </form>
      )}
    </section>
  );
}
