import { AircraftIdentity } from '../AircraftIdentity';
import { useEffect, useState } from 'react';
import { AircraftCatalogRow, apiFetch, EconomySettings } from '../api';
import { useAdminRefresh } from '../commandData';

export function EconomyTab({ active = true }: { active?: boolean }) {
  const [catalog, setCatalog] = useState<AircraftCatalogRow[]>([]);
  const [rewards, setRewards] = useState<EconomySettings | null>(null);
  const [selectedCode, setSelectedCode] = useState<string>('viper_r');
  const [acqMode, setAcqMode] = useState<'Free' | 'Coins' | 'AdminGrantOnly'>('Coins');
  const [coinPrice, setCoinPrice] = useState<number>(300);
  const [speedRating, setSpeedRating] = useState<number>(80);
  const [firepowerRating, setFirepowerRating] = useState<number>(80);
  const [defenseRating, setDefenseRating] = useState<number>(80);
  const [agilityRating, setAgilityRating] = useState<number>(80);
  const [pricingReason, setPricingReason] = useState<string>('Điều chỉnh giá & chỉ số hiển thị Hangar');

  const [winCoins, setWinCoins] = useState<number>(200);
  const [drawCoins, setDrawCoins] = useState<number>(120);
  const [lossCoins, setLossCoins] = useState<number>(80);
  const [perKillCoins, setPerKillCoins] = useState<number>(25);
  const [maxReward, setMaxReward] = useState<number>(500);
  const [rewardReason, setRewardReason] = useState<string>('Cập nhật cấu hình thưởng trận Domination');

  const [busy, setBusy] = useState(false);
  const [banner, setBanner] = useState<{ ok: boolean; text: string } | null>(null);

  const loadEconomy = async () => {
    const res = await apiFetch<{ catalog: AircraftCatalogRow[]; rewards: EconomySettings }>('/api/admin/economy');
    setCatalog(res.catalog);
    setRewards(res.rewards);
    setWinCoins(res.rewards.winCoins);
    setDrawCoins(res.rewards.drawCoins);
    setLossCoins(res.rewards.lossCoins);
    setPerKillCoins(res.rewards.perKillCoins);
    setMaxReward(res.rewards.maxRewardPerMatch);

    const picked = res.catalog.find((c) => c.aircraftCode === selectedCode) ?? res.catalog[0];
    if (picked) applyAircraftToForm(picked);
  };

  const applyAircraftToForm = (item: AircraftCatalogRow) => {
    setSelectedCode(item.aircraftCode);
    setAcqMode(item.acquisitionMode);
    setCoinPrice(item.coinPrice);
    setSpeedRating(item.speedRating);
    setFirepowerRating(item.firepowerRating);
    setDefenseRating(item.defenseRating);
    setAgilityRating(item.agilityRating);
  };

  useEffect(() => {
    loadEconomy().catch((err) => setBanner({ ok: false, text: (err as Error).message }));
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
          speedRating,
          firepowerRating,
          defenseRating,
          agilityRating,
          reason: pricingReason
        })
      });
      setBanner({ ok: true, text: res.message });
      await loadEconomy();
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
      await loadEconomy();
    } catch (err) {
      setBanner({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  const isFalcon = selectedCode === 'falcon_x';
  useAdminRefresh(() => loadEconomy().catch(() => {}), active);

  return (
    <div className="panel-inner">
      {banner?.ok && (
        <div role="status" className={`alert-banner ${banner.ok ? 'alert-ok' : 'alert-err'}`}>
          {banner.text}
        </div>
      )}

      <section className="card" aria-labelledby="catalog-pricing-heading">
        <h2 id="catalog-pricing-heading">Cửa hàng trong game · {catalog.length} máy bay</h2>
        <p className="hint">
          Đặt giá xu hoặc cách nhận từng máy bay. Chọn Cấp riêng để dừng bán và giữ quyền sở hữu của người đã mua. Để cấp, thu hồi hoặc hoàn xu cho một phi công, dùng tab Tài khoản &amp; Kho.
        </p>

        <div tabIndex={0} role="region" aria-labelledby="catalog-table-caption" className="table-wrapper" style={{ marginBlockEnd: '1.25rem' }}>
          <table
            style={{
              ['--label-2' as string]: '"Mã định danh"',
              ['--label-3' as string]: '"Cách nhận"',
              ['--label-4' as string]: '"Giá xu"',
              ['--label-5' as string]: '"Chỉ số Hangar"',
              ['--label-6' as string]: '"Thao tác"'
            }}
          >
            <caption id="catalog-table-caption">Cấu hình thương mại · {catalog.length} máy bay</caption>
            <thead>
              <tr>
                <th scope="col">Máy bay</th>
                <th scope="col">Mã CSDL</th>
                <th scope="col">Trạng thái cửa hàng</th>
                <th scope="col">Giá</th>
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
                    <span className={`badge ${item.acquisitionMode === 'Coins' ? 'badge-stale' : item.acquisitionMode === 'Free' ? 'badge-live' : 'badge-info'}`}>
                      {item.acquisitionMode === 'Coins' ? 'Đang bán' : item.acquisitionMode === 'Free' ? 'Miễn phí' : 'Cấp riêng'}
                    </span>
                  </td>
                  <td className="mono">{item.acquisitionMode === 'AdminGrantOnly' ? '—' : `${item.coinPrice.toLocaleString('vi-VN')} xu`}</td>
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

        {/* Editor Form for Selected Aircraft */}
        <AircraftIdentity code={selectedCode}
          name={catalog.find((entry) => entry.aircraftCode === selectedCode)?.displayName} />
        <form
          action={`/api/admin/aircraft/${selectedCode}/pricing`}
          method="POST"
          onSubmit={saveAircraftPricing}
          aria-labelledby="edit-aircraft-legend"
        >
          <fieldset>
            <legend id="edit-aircraft-legend">
              Chỉnh cấu hình Hangar cho: {catalog.find((c) => c.aircraftCode === selectedCode)?.displayName ?? selectedCode} ({selectedCode})
            </legend>

            {/* 3 mutually exclusive choices -> visible radio group per form guidelines */}
            <fieldset>
              <legend>Chính sách cửa hàng</legend>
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
                  <label htmlFor="acq-coins">Mở khóa bằng Xu (Coins)</label>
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
              {isFalcon && <span className="hint">Falcon X là máy bay khởi đầu mặc định nên luôn giữ ở chế độ Miễn phí (0 xu).</span>}
            </fieldset>

            <div className="field-grid">
              <div className="field">
                <label htmlFor="coin-price-input">Giá mở khóa (Xu)</label>
                <span id="price-hint" className="hint">0..1.000.000 xu</span>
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
                  data-error="price-err"
                  onChange={(e) => setCoinPrice(Number(e.target.value))}
                />
                <div id="price-err" className="error-msg">
                  <span role="img" aria-label="Lỗi">❌</span> Giá xu phải từ 0 đến 1.000.000.
                </div>
              </div>

              <div className="field">
                <label htmlFor="rating-speed">Thanh Tốc độ Hangar (0–100)</label>
                <input
                  type="number"
                  id="rating-speed"
                  name="speedRating"
                  min={0}
                  max={100}
                  required
                  value={speedRating}
                  onChange={(e) => setSpeedRating(Number(e.target.value))}
                />
              </div>

              <div className="field">
                <label htmlFor="rating-fire">Thanh Hỏa lực Hangar (0–100)</label>
                <input
                  type="number"
                  id="rating-fire"
                  name="firepowerRating"
                  min={0}
                  max={100}
                  required
                  value={firepowerRating}
                  onChange={(e) => setFirepowerRating(Number(e.target.value))}
                />
              </div>

              <div className="field">
                <label htmlFor="rating-def">Thanh Giáp/Khiên Hangar (0–100)</label>
                <input
                  type="number"
                  id="rating-def"
                  name="defenseRating"
                  min={0}
                  max={100}
                  required
                  value={defenseRating}
                  onChange={(e) => setDefenseRating(Number(e.target.value))}
                />
              </div>

              <div className="field">
                <label htmlFor="rating-agi">Thanh Cơ động Hangar (0–100)</label>
                <input
                  type="number"
                  id="rating-agi"
                  name="agilityRating"
                  min={0}
                  max={100}
                  required
                  value={agilityRating}
                  onChange={(e) => setAgilityRating(Number(e.target.value))}
                />
              </div>

              <div className="field">
                <label htmlFor="pricing-reason">Ghi chú Audit Log</label>
                <input
                  type="text"
                  id="pricing-reason"
                  name="reason"
                  required
                  value={pricingReason}
                  onChange={(e) => setPricingReason(e.target.value)}
                />
              </div>
            </div>

            <button type="submit" className="btn btn-primary" disabled={busy}>
              Lưu giá &amp; chỉ số Hangar ({selectedCode})
            </button>
          </fieldset>
        </form>
      </section>

      {/* 2. Match Coin Rewards Configuration */}
      <section className="card" aria-labelledby="reward-rules-heading">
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
            Lưu công thức thưởng xu
          </button>
        </form>
      </section>
    </div>
  );
}
