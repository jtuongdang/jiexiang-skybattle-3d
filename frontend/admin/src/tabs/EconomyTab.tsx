import { AircraftIdentity } from '../AircraftIdentity';
import { useEffect, useState } from 'react';
import {
  AircraftCatalogRow,
  apiFetch,
  DiamondPack,
  EconomySettings,
  MonetizationPromotion
} from '../api';
import { useAdminRefresh } from '../commandData';
import { LevelProgressionPanel } from './LevelProgressionPanel';

export function EconomyTab({ active = true }: { active?: boolean }) {
  const [subtab, setSubtab] = useState<'catalog' | 'promotions' | 'rewards' | 'levels'>('catalog');
  const [catalog, setCatalog] = useState<AircraftCatalogRow[]>([]);
  const [rewards, setRewards] = useState<EconomySettings | null>(null);
  const [selectedCode, setSelectedCode] = useState<string>('titanclaw_magma_crown');
  const [acqMode, setAcqMode] = useState<'Free' | 'Coins' | 'Diamonds' | 'AdminGrantOnly'>('Diamonds');
  const [coinPrice, setCoinPrice] = useState<number>(300);
  const [diamondPrice, setDiamondPrice] = useState<number>(1280);
  const [speedRating, setSpeedRating] = useState<number>(80);
  const [firepowerRating, setFirepowerRating] = useState<number>(80);
  const [defenseRating, setDefenseRating] = useState<number>(80);
  const [agilityRating, setAgilityRating] = useState<number>(80);
  const [pricingReason, setPricingReason] = useState<string>('Điều chỉnh giá Xu / Kim Cương & chỉ số Hangar');

  const [winCoins, setWinCoins] = useState<number>(200);
  const [drawCoins, setDrawCoins] = useState<number>(120);
  const [lossCoins, setLossCoins] = useState<number>(80);
  const [perKillCoins, setPerKillCoins] = useState<number>(25);
  const [maxReward, setMaxReward] = useState<number>(500);
  const [rewardReason, setRewardReason] = useState<string>('Cập nhật cấu hình thưởng trận Domination');

  const [promo, setPromo] = useState<MonetizationPromotion | null>(null);

  const [busy, setBusy] = useState(false);
  const [banner, setBanner] = useState<{ ok: boolean; text: string } | null>(null);

  const loadAll = async () => {
    const [res, promoRes] = await Promise.all([
      apiFetch<{ catalog: AircraftCatalogRow[]; rewards: EconomySettings }>('/api/admin/economy'),
      apiFetch<MonetizationPromotion>('/api/admin/monetization')
    ]);
    setCatalog(res.catalog);
    setRewards(res.rewards);
    setWinCoins(res.rewards.winCoins);
    setDrawCoins(res.rewards.drawCoins);
    setLossCoins(res.rewards.lossCoins);
    setPerKillCoins(res.rewards.perKillCoins);
    setMaxReward(res.rewards.maxRewardPerMatch);
    setPromo(promoRes);

    const picked = res.catalog.find((c) => c.aircraftCode === selectedCode) ?? res.catalog[0];
    if (picked) applyAircraftToForm(picked);
  };

  const applyAircraftToForm = (item: AircraftCatalogRow) => {
    setSelectedCode(item.aircraftCode);
    setAcqMode(item.acquisitionMode);
    setCoinPrice(item.coinPrice || 300);
    setDiamondPrice(item.diamondPrice || 680);
    setSpeedRating(item.speedRating);
    setFirepowerRating(item.firepowerRating);
    setDefenseRating(item.defenseRating);
    setAgilityRating(item.agilityRating);
  };

  useEffect(() => {
    loadAll().catch((err) => setBanner({ ok: false, text: (err as Error).message }));
  }, []);

  const saveAircraftPricing = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setBanner(null);
    try {
      const res = await apiFetch<{ ok: boolean; message: string }>(`/api/admin/aircraft/${selectedCode}/pricing`, {
        method: 'PUT',
        body: JSON.stringify({
          acquisitionMode: acqMode,
          coinPrice: acqMode === 'Coins' ? coinPrice : 0,
          diamondPrice: acqMode === 'Diamonds' ? diamondPrice : 0,
          speedRating,
          firepowerRating,
          defenseRating,
          agilityRating,
          reason: pricingReason
        })
      });
      setBanner({ ok: true, text: res.message });
      await loadAll();
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const savePromotion = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!promo) return;
    setBusy(true);
    setBanner(null);
    try {
      const saved = await apiFetch<MonetizationPromotion>('/api/admin/monetization', {
        method: 'PUT',
        body: JSON.stringify(promo)
      });
      setPromo(saved);
      setBanner({ ok: true, text: `Đã lưu Popup Khuyến mãi & Gói Nạp Kim Cương (Revision #${saved.revision}).` });
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const saveRewardRules = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setBanner(null);
    try {
      const res = await apiFetch<{ ok: boolean; message: string }>('/api/admin/economy/rewards', {
        method: 'PUT',
        body: JSON.stringify({
          winCoins,
          drawCoins,
          lossCoins,
          perKillCoins,
          maxRewardPerMatch: maxReward,
          reason: rewardReason
        })
      });
      setBanner({ ok: true, text: res.message });
      await loadAll();
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const updatePack = (index: number, patch: Partial<DiamondPack>) => {
    if (!promo) return;
    const nextPacks = promo.packs.map((p, i) => (i === index ? { ...p, ...patch } : p));
    setPromo({ ...promo, packs: nextPacks });
  };

  const isFalcon = selectedCode === 'falcon_x';
  const diamondExclusiveCount = catalog.filter((c) => c.acquisitionMode === 'Diamonds').length;
  useAdminRefresh(() => loadAll().catch(() => {}), active);

  return (
    <div className="panel-inner">
      <div className="subtab-bar" role="group" aria-label="Phân hệ Kinh tế & Thương mại hóa">
        <button
          type="button"
          className={`btn${subtab === 'catalog' ? ' btn-primary' : ''}`}
          onClick={() => setSubtab('catalog')}
        >
          Cửa hàng &amp; Paywall Kim Cương ({diamondExclusiveCount} Độc quyền 💎)
        </button>
        <button
          type="button"
          className={`btn${subtab === 'promotions' ? ' btn-primary' : ''}`}
          onClick={() => setSubtab('promotions')}
        >
          Popup Khuyến mãi Mở Game &amp; Gói Nạp {promo?.enabled ? '· ĐANG BẬT' : '· TẮT'}
        </button>
        <button
          type="button"
          className={`btn${subtab === 'rewards' ? ' btn-primary' : ''}`}
          onClick={() => setSubtab('rewards')}
        >
          Thưởng Xu Trận Đấu
        </button>
        <button
          type="button"
          className={`btn${subtab === 'levels' ? ' btn-primary' : ''}`}
          onClick={() => setSubtab('levels')}
        >
          Cấp độ, XP &amp; Chỉ số
        </button>
      </div>

      {banner && (
        <div role="status" className={`alert-banner ${banner.ok ? 'alert-ok' : 'alert-err'}`}>
          {banner.text}
        </div>
      )}

      {/* 1. Aircraft Currency & Diamond Paywall Matrix */}
      <section className="card" aria-labelledby="catalog-pricing-heading" hidden={subtab !== 'catalog'}>
        <h2 id="catalog-pricing-heading">Ma trận Giá Xu &amp; Paywall Độc Quyền Kim Cương · {catalog.length} máy bay</h2>
        <p className="hint">
          Máy bay đặt chế độ <strong>Độc quyền Kim Cương (Diamonds)</strong> bị khóa hoàn toàn trên endpoint mua bằng Xu — người chơi bắt buộc dùng 💎 Kim Cương để sở hữu.
        </p>

        <div tabIndex={0} role="region" aria-labelledby="catalog-table-caption" className="table-wrapper" style={{ marginBlockEnd: '1.25rem' }}>
          <table>
            <caption id="catalog-table-caption">Cấu hình thương mại · {catalog.length} máy bay</caption>
            <thead>
              <tr>
                <th scope="col">Máy bay</th>
                <th scope="col">Mã CSDL</th>
                <th scope="col">Chính sách Paywall</th>
                <th scope="col">Giá niêm yết</th>
                <th scope="col">Thanh Hangar (TĐ/HL/GK/CĐ)</th>
                <th scope="col">Chỉnh sửa</th>
              </tr>
            </thead>
            <tbody>
              {catalog.map((item) => (
                <tr key={item.aircraftCode}>
                  <th scope="row">{item.displayName}</th>
                  <td><code>{item.aircraftCode}</code></td>
                  <td>
                    <span className={`badge ${
                      item.acquisitionMode === 'Diamonds'
                        ? 'badge-info'
                        : item.acquisitionMode === 'Coins'
                          ? 'badge-stale'
                          : item.acquisitionMode === 'Free'
                            ? 'badge-live'
                            : 'badge-unreachable'
                    }`}>
                      {item.acquisitionMode === 'Diamonds'
                        ? '💎 Độc quyền Kim Cương'
                        : item.acquisitionMode === 'Coins'
                          ? '🪙 Mở bằng Xu'
                          : item.acquisitionMode === 'Free'
                            ? 'Miễn phí'
                            : 'Cấp riêng'}
                    </span>
                  </td>
                  <td className="mono">
                    {item.acquisitionMode === 'Diamonds'
                      ? `💎 ${item.diamondPrice.toLocaleString('vi-VN')} KC`
                      : item.acquisitionMode === 'Coins'
                        ? `🪙 ${item.coinPrice.toLocaleString('vi-VN')} xu`
                        : item.acquisitionMode === 'Free'
                          ? '0'
                          : '—'}
                  </td>
                  <td>
                    {item.speedRating} / {item.firepowerRating} / {item.defenseRating} / {item.agilityRating}
                  </td>
                  <td>
                    <button
                      type="button"
                      className={`btn ${selectedCode === item.aircraftCode ? 'btn-primary' : ''}`}
                      onClick={() => applyAircraftToForm(item)}
                    >
                      {selectedCode === item.aircraftCode ? 'Đang chọn' : 'Chọn chỉnh'}
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>

        <AircraftIdentity
          code={selectedCode}
          name={catalog.find((entry) => entry.aircraftCode === selectedCode)?.displayName}
        />
        <form
          action={`/api/admin/aircraft/${selectedCode}/pricing`}
          method="POST"
          onSubmit={saveAircraftPricing}
          aria-labelledby="edit-aircraft-legend"
        >
          <fieldset>
            <legend id="edit-aircraft-legend">
              Chỉnh cấu hình thương mại cho: {catalog.find((c) => c.aircraftCode === selectedCode)?.displayName ?? selectedCode} ({selectedCode})
            </legend>

            <fieldset>
              <legend>Chính sách tiền tệ &amp; Paywall</legend>
              <div className="btn-row">
                <div className="checkbox-row">
                  <input
                    type="radio"
                    id="acq-free"
                    name="acquisitionMode"
                    value="Free"
                    checked={acqMode === 'Free'}
                    onChange={() => setAcqMode('Free')}
                  />
                  <label htmlFor="acq-free">Miễn phí (Free)</label>
                </div>
                <div className="checkbox-row">
                  <input
                    type="radio"
                    id="acq-coins"
                    name="acquisitionMode"
                    value="Coins"
                    disabled={isFalcon}
                    checked={acqMode === 'Coins'}
                    onChange={() => setAcqMode('Coins')}
                  />
                  <label htmlFor="acq-coins">🪙 Mua bằng Xu (Coins)</label>
                </div>
                <div className="checkbox-row">
                  <input
                    type="radio"
                    id="acq-diamonds"
                    name="acquisitionMode"
                    value="Diamonds"
                    disabled={isFalcon}
                    checked={acqMode === 'Diamonds'}
                    onChange={() => setAcqMode('Diamonds')}
                  />
                  <label htmlFor="acq-diamonds" style={{ color: 'var(--accent-text)', fontWeight: 700 }}>
                    💎 Độc quyền Kim Cương (Bắt buộc nạp — khóa mua Xu)
                  </label>
                </div>
                <div className="checkbox-row">
                  <input
                    type="radio"
                    id="acq-admin"
                    name="acquisitionMode"
                    value="AdminGrantOnly"
                    disabled={isFalcon}
                    checked={acqMode === 'AdminGrantOnly'}
                    onChange={() => setAcqMode('AdminGrantOnly')}
                  />
                  <label htmlFor="acq-admin">Cấp riêng (tắt bán)</label>
                </div>
              </div>
              {isFalcon && <span className="hint">Falcon X là máy bay khởi đầu mặc định nên luôn giữ ở chế độ Miễn phí.</span>}
            </fieldset>

            <div className="field-grid">
              <div className="field">
                <label htmlFor="coin-price-input">Giá mở khóa bằng Xu (🪙)</label>
                <span id="price-hint" className="hint">Chỉ áp dụng khi chọn Mua bằng Xu</span>
                <input
                  type="number"
                  id="coin-price-input"
                  name="coinPrice"
                  min={0}
                  max={1000000}
                  required
                  disabled={acqMode !== 'Coins' || isFalcon}
                  value={acqMode === 'Coins' ? coinPrice : 0}
                  aria-describedby="price-hint"
                  onChange={(e) => setCoinPrice(Number(e.target.value))}
                />
              </div>

              <div className="field">
                <label htmlFor="diamond-price-input">Giá Độc quyền Kim Cương (💎)</label>
                <span id="dprice-hint" className="hint">1..1.000.000 Kim Cương</span>
                <input
                  type="number"
                  id="diamond-price-input"
                  name="diamondPrice"
                  min={acqMode === 'Diamonds' ? 1 : 0}
                  max={1000000}
                  required
                  disabled={acqMode !== 'Diamonds' || isFalcon}
                  value={acqMode === 'Diamonds' ? diamondPrice : 0}
                  aria-describedby="dprice-hint"
                  onChange={(e) => setDiamondPrice(Number(e.target.value))}
                />
              </div>

              <div className="field">
                <label htmlFor="rating-speed">Thanh Tốc độ Hangar (0–100)</label>
                <input type="number" id="rating-speed" min={0} max={100} required value={speedRating} onChange={(e) => setSpeedRating(Number(e.target.value))} />
              </div>

              <div className="field">
                <label htmlFor="rating-fire">Thanh Hỏa lực Hangar (0–100)</label>
                <input type="number" id="rating-fire" min={0} max={100} required value={firepowerRating} onChange={(e) => setFirepowerRating(Number(e.target.value))} />
              </div>

              <div className="field">
                <label htmlFor="rating-def">Thanh Giáp/Khiên Hangar (0–100)</label>
                <input type="number" id="rating-def" min={0} max={100} required value={defenseRating} onChange={(e) => setDefenseRating(Number(e.target.value))} />
              </div>

              <div className="field">
                <label htmlFor="rating-agi">Thanh Cơ động Hangar (0–100)</label>
                <input type="number" id="rating-agi" min={0} max={100} required value={agilityRating} onChange={(e) => setAgilityRating(Number(e.target.value))} />
              </div>

              <div className="field">
                <label htmlFor="pricing-reason">Ghi chú Audit Log</label>
                <input type="text" id="pricing-reason" required value={pricingReason} onChange={(e) => setPricingReason(e.target.value)} />
              </div>
            </div>

            <button type="submit" className="btn btn-primary" disabled={busy}>
              Lưu cấu hình thương mại ({selectedCode})
            </button>
          </fieldset>
        </form>
      </section>

      {/* 2. Login Popup Promotion & Diamond Top-Up Packs */}
      <section className="card" aria-labelledby="promo-heading" hidden={subtab !== 'promotions'}>
        <h2 id="promo-heading">Popup Khuyến mãi Mở Game &amp; Bảng Gói Nạp Kim Cương</h2>
        <p className="hint">
          Hiển thị tự động ngay khi người chơi mở sảnh chính (Lobby) nếu đang bật và nằm trong khung giờ hiệu lực. Hỗ trợ kiểm soát xung đột phiên bản (Revision #{promo?.revision ?? 1}).
        </p>

        {promo && (
          <form onSubmit={savePromotion}>
            <fieldset>
              <legend>Cấu hình Popup Ưu đãi Nạp đầu / Sự kiện</legend>
              <div className="checkbox-row" style={{ marginBottom: 10 }}>
                <input
                  type="checkbox"
                  id="promo-enabled"
                  checked={promo.enabled}
                  onChange={(e) => setPromo({ ...promo, enabled: e.target.checked })}
                />
                <label htmlFor="promo-enabled">
                  <strong>Bật hiển thị Popup Khuyến mãi ngay khi người chơi mở Sảnh chính</strong>
                </label>
              </div>

              <div className="field-grid">
                <div className="field">
                  <label htmlFor="promo-badge">Nhãn huy hiệu góc trên (Badge)</label>
                  <input
                    id="promo-badge"
                    type="text"
                    maxLength={80}
                    value={promo.badgeText}
                    onChange={(e) => setPromo({ ...promo, badgeText: e.target.value })}
                  />
                </div>
                <div className="field">
                  <label htmlFor="promo-title">Tiêu đề chính (Title)</label>
                  <input
                    id="promo-title"
                    type="text"
                    required
                    maxLength={140}
                    value={promo.title}
                    onChange={(e) => setPromo({ ...promo, title: e.target.value })}
                  />
                </div>
                <div className="field">
                  <label htmlFor="promo-featured">Máy bay tiêu điểm hiển thị trên Popup</label>
                  <select
                    id="promo-featured"
                    value={promo.featuredAircraftCode}
                    onChange={(e) => setPromo({ ...promo, featuredAircraftCode: e.target.value })}
                  >
                    <option value="">(Không chọn máy bay cụ thể)</option>
                    {catalog.map((c) => (
                      <option key={c.aircraftCode} value={c.aircraftCode}>
                        {c.displayName} ({c.aircraftCode})
                      </option>
                    ))}
                  </select>
                </div>
                <div className="field">
                  <label htmlFor="promo-bonus">Kim Cương tặng kèm (+💎)</label>
                  <input
                    id="promo-bonus"
                    type="number"
                    min={0}
                    max={100000}
                    required
                    value={promo.bonusDiamonds}
                    onChange={(e) => setPromo({ ...promo, bonusDiamonds: Number(e.target.value) })}
                  />
                </div>
                <div className="field">
                  <label htmlFor="promo-discount">Mức giảm giá hiển thị (%)</label>
                  <input
                    id="promo-discount"
                    type="number"
                    min={0}
                    max={95}
                    required
                    value={promo.discountPercent}
                    onChange={(e) => setPromo({ ...promo, discountPercent: Number(e.target.value) })}
                  />
                </div>
                <div className="field">
                  <label htmlFor="promo-price">Giá ưu đãi hiển thị</label>
                  <input
                    id="promo-price"
                    type="text"
                    maxLength={40}
                    value={promo.priceLabel}
                    onChange={(e) => setPromo({ ...promo, priceLabel: e.target.value })}
                  />
                </div>
                <div className="field">
                  <label htmlFor="promo-orig-price">Giá gốc gạch ngang</label>
                  <input
                    id="promo-orig-price"
                    type="text"
                    maxLength={40}
                    value={promo.originalPriceLabel}
                    onChange={(e) => setPromo({ ...promo, originalPriceLabel: e.target.value })}
                  />
                </div>
                <div className="field">
                  <label htmlFor="promo-cta">Chữ trên nút hành động (CTA)</label>
                  <input
                    id="promo-cta"
                    type="text"
                    maxLength={60}
                    value={promo.ctaLabel}
                    onChange={(e) => setPromo({ ...promo, ctaLabel: e.target.value })}
                  />
                </div>
              </div>

              <div className="field">
                <label htmlFor="promo-subtitle">Mô tả quyền lợi gói ưu đãi</label>
                <textarea
                  id="promo-subtitle"
                  rows={2}
                  maxLength={400}
                  value={promo.subtitle}
                  onChange={(e) => setPromo({ ...promo, subtitle: e.target.value })}
                />
              </div>

              <div className="field">
                <label htmlFor="promo-contact">Hướng dẫn nạp Kim Cương hiển thị cho người chơi</label>
                <textarea
                  id="promo-contact"
                  rows={2}
                  maxLength={400}
                  value={promo.contactInstruction}
                  onChange={(e) => setPromo({ ...promo, contactInstruction: e.target.value })}
                />
              </div>
            </fieldset>

            <fieldset>
              <legend>Cấu hình 6 Mốc Gói Nạp Kim Cương (Price Anchoring)</legend>
              <div className="table-wrapper" style={{ marginBottom: 12 }}>
                <table>
                  <thead>
                    <tr>
                      <th scope="col">Mã gói</th>
                      <th scope="col">Kim Cương gốc (💎)</th>
                      <th scope="col">Thưởng thêm (+💎)</th>
                      <th scope="col">Giá hiển thị</th>
                      <th scope="col">Nhãn nổi bật (Tag)</th>
                    </tr>
                  </thead>
                  <tbody>
                    {promo.packs.map((pack, idx) => (
                      <tr key={pack.id}>
                        <td><code>{pack.id}</code></td>
                        <td>
                          <input
                            type="number"
                            min={1}
                            max={1000000}
                            value={pack.diamonds}
                            onChange={(e) => updatePack(idx, { diamonds: Number(e.target.value) })}
                          />
                        </td>
                        <td>
                          <input
                            type="number"
                            min={0}
                            max={1000000}
                            value={pack.bonusDiamonds}
                            onChange={(e) => updatePack(idx, { bonusDiamonds: Number(e.target.value) })}
                          />
                        </td>
                        <td>
                          <input
                            type="text"
                            maxLength={32}
                            value={pack.priceLabel}
                            onChange={(e) => updatePack(idx, { priceLabel: e.target.value })}
                          />
                        </td>
                        <td>
                          <input
                            type="text"
                            maxLength={32}
                            placeholder="VD: PHỔ BIẾN NHẤT"
                            value={pack.tag}
                            onChange={(e) => updatePack(idx, { tag: e.target.value })}
                          />
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </fieldset>

            <button type="submit" className="btn btn-primary" disabled={busy}>
              Lưu cấu hình Khuyến mãi &amp; Gói Nạp
            </button>
          </form>
        )}
      </section>

      {/* 3. Match Coin Rewards Configuration */}
      <section className="card" aria-labelledby="reward-rules-heading" hidden={subtab !== 'rewards'}>
        <h2 id="reward-rules-heading">Cấu hình Mức thưởng Xu Trận Domination</h2>
        <p className="hint">
          Cập nhật lần cuối bởi <strong>{rewards?.updatedBy ?? '...'}</strong>. Mỗi phi công chỉ nhận thưởng tối đa 1 lần trên cùng một <code>MatchId</code>.
        </p>

        <form action="/api/admin/economy/rewards" method="POST" onSubmit={saveRewardRules} aria-labelledby="reward-rules-heading">
          <div className="field-grid">
            <div className="field">
              <label htmlFor="rw-win">Xu Thắng trận (WinCoins)</label>
              <input type="number" id="rw-win" name="winCoins" min={0} max={100000} required value={winCoins} onChange={(e) => setWinCoins(Number(e.target.value))} />
            </div>
            <div className="field">
              <label htmlFor="rw-draw">Xu Hòa trận (DrawCoins)</label>
              <input type="number" id="rw-draw" name="drawCoins" min={0} max={100000} required value={drawCoins} onChange={(e) => setDrawCoins(Number(e.target.value))} />
            </div>
            <div className="field">
              <label htmlFor="rw-loss">Xu Hoàn thành trận thua (LossCoins)</label>
              <input type="number" id="rw-loss" name="lossCoins" min={0} max={100000} required value={lossCoins} onChange={(e) => setLossCoins(Number(e.target.value))} />
            </div>
            <div className="field">
              <label htmlFor="rw-kill">Xu thưởng mỗi Hạ gục (PerKillCoins)</label>
              <input type="number" id="rw-kill" name="perKillCoins" min={0} max={10000} required value={perKillCoins} onChange={(e) => setPerKillCoins(Number(e.target.value))} />
            </div>
            <div className="field">
              <label htmlFor="rw-max">Trần thưởng tối đa / trận (MaxReward)</label>
              <input type="number" id="rw-max" name="maxRewardPerMatch" min={0} max={500000} required value={maxReward} onChange={(e) => setMaxReward(Number(e.target.value))} />
            </div>
            <div className="field">
              <label htmlFor="rw-reason">Lý do thay đổi</label>
              <input type="text" id="rw-reason" name="reason" required value={rewardReason} onChange={(e) => setRewardReason(e.target.value)} />
            </div>
          </div>
          <button type="submit" className="btn btn-primary" disabled={busy}>
            Lưu cấu hình thưởng Xu
          </button>
        </form>
      </section>

      {subtab === 'levels' && <LevelProgressionPanel />}
    </div>
  );
}
