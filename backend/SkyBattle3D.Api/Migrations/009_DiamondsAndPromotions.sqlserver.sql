ALTER TABLE dbo.{{PREFIX}}players ADD DiamondBalance INT NOT NULL CONSTRAINT CK_{{PREFIX}}players_diamonds CHECK (DiamondBalance >= 0) DEFAULT 0;

ALTER TABLE dbo.{{PREFIX}}aircraft_catalog ADD DiamondPrice INT NOT NULL CONSTRAINT CK_{{PREFIX}}catalog_diamonds CHECK (DiamondPrice >= 0) DEFAULT 0;

EXEC(N'
UPDATE dbo.{{PREFIX}}aircraft_catalog
SET AcquisitionMode = N''Diamonds'', CoinPrice = 0, DiamondPrice = 1280
WHERE AircraftCode = N''titanclaw_magma_crown'' AND AcquisitionMode = N''AdminGrantOnly'';

UPDATE dbo.{{PREFIX}}aircraft_catalog
SET AcquisitionMode = N''Diamonds'', CoinPrice = 0, DiamondPrice = 680
WHERE AircraftCode = N''kitty_neon'' AND AcquisitionMode = N''AdminGrantOnly'';
');

CREATE TABLE dbo.{{PREFIX}}diamond_transactions (
    TransactionId NVARCHAR(48) NOT NULL PRIMARY KEY,
    PlayerId NVARCHAR(48) NOT NULL,
    SequenceNo INT NOT NULL CONSTRAINT CK_{{PREFIX}}dtx_seq CHECK (SequenceNo >= 1),
    IdempotencyKey NVARCHAR(140) NOT NULL UNIQUE,
    TransactionType NVARCHAR(32) NOT NULL,
    AmountDelta INT NOT NULL CONSTRAINT CK_{{PREFIX}}dtx_delta CHECK (AmountDelta <> 0),
    BalanceAfter INT NOT NULL CONSTRAINT CK_{{PREFIX}}dtx_bal CHECK (BalanceAfter >= 0),
    ReferenceType NVARCHAR(40) NOT NULL DEFAULT N'',
    ReferenceId NVARCHAR(80) NOT NULL DEFAULT N'',
    Reason NVARCHAR(300) NOT NULL DEFAULT N'',
    Actor NVARCHAR(64) NOT NULL DEFAULT N'system',
    PrevHash NVARCHAR(64) NOT NULL,
    EntryHash NVARCHAR(64) NOT NULL,
    CreatedAtUtc NVARCHAR(40) NOT NULL,
    CONSTRAINT UQ_{{PREFIX}}dtx_player_seq UNIQUE (PlayerId, SequenceNo)
);
CREATE INDEX IX_{{PREFIX}}dtx_player_seq ON dbo.{{PREFIX}}diamond_transactions(PlayerId, SequenceNo DESC);

CREATE TABLE dbo.{{PREFIX}}monetization_promotions (
    PromoKey NVARCHAR(40) NOT NULL PRIMARY KEY,
    Revision INT NOT NULL DEFAULT 1,
    Enabled BIT NOT NULL DEFAULT 1,
    BadgeText NVARCHAR(80) NOT NULL DEFAULT N'',
    Title NVARCHAR(140) NOT NULL DEFAULT N'',
    Subtitle NVARCHAR(400) NOT NULL DEFAULT N'',
    FeaturedAircraftCode NVARCHAR(40) NOT NULL DEFAULT N'',
    BonusDiamonds INT NOT NULL CONSTRAINT CK_{{PREFIX}}promo_bonus CHECK (BonusDiamonds >= 0) DEFAULT 0,
    DiscountPercent INT NOT NULL CONSTRAINT CK_{{PREFIX}}promo_disc CHECK (DiscountPercent >= 0 AND DiscountPercent <= 95) DEFAULT 0,
    PriceLabel NVARCHAR(40) NOT NULL DEFAULT N'',
    OriginalPriceLabel NVARCHAR(40) NOT NULL DEFAULT N'',
    CtaLabel NVARCHAR(60) NOT NULL DEFAULT N'',
    ContactInstruction NVARCHAR(400) NOT NULL DEFAULT N'',
    StartsAtUtc NVARCHAR(40) NULL,
    EndsAtUtc NVARCHAR(40) NULL,
    PacksJson NVARCHAR(MAX) NOT NULL DEFAULT N'[]',
    UpdatedBy NVARCHAR(64) NOT NULL DEFAULT N'seed',
    UpdatedAtUtc NVARCHAR(40) NOT NULL
);

INSERT INTO dbo.{{PREFIX}}monetization_promotions (
    PromoKey, Revision, Enabled, BadgeText, Title, Subtitle, FeaturedAircraftCode,
    BonusDiamonds, DiscountPercent, PriceLabel, OriginalPriceLabel, CtaLabel, ContactInstruction,
    StartsAtUtc, EndsAtUtc, PacksJson, UpdatedBy, UpdatedAtUtc
) VALUES (
    N'login_popup_default',
    1,
    1,
    N'ƯU ĐÃI TÂN THỦ · X3 GIÁ TRỊ',
    N'GÓI NẠP ĐẦU SIÊU CẤP — TITANCLAW MAGMA',
    N'Nạp lần đầu mở khóa ngay quyền mua Siêu Chiến Đấu Cơ Độc Quyền + Tặng thêm 500 Kim Cương & Danh hiệu Phi Công VIP.',
    N'titanclaw_magma_crown',
    500,
    80,
    N'19.000đ',
    N'99.000đ',
    N'NẠP KIM CƯƠNG NGAY',
    N'Liên hệ Quản trị viên kèm Mã Phi Công (Player ID) trong Hồ sơ để nạp Kim Cương tức thì (tự động ghi sổ cái bảo mật).',
    NULL,
    NULL,
    N'[{"id":"pack_60","diamonds":60,"bonusDiamonds":6,"priceLabel":"19.000đ","tag":"GÓI KHỞI ĐẦU"},{"id":"pack_300","diamonds":300,"bonusDiamonds":45,"priceLabel":"79.000đ","tag":""},{"id":"pack_980","diamonds":980,"bonusDiamonds":180,"priceLabel":"249.000đ","tag":"PHỔ BIẾN NHẤT"},{"id":"pack_1980","diamonds":1980,"bonusDiamonds":420,"priceLabel":"499.000đ","tag":""},{"id":"pack_3280","diamonds":3280,"bonusDiamonds":800,"priceLabel":"799.000đ","tag":""},{"id":"pack_6480","diamonds":6480,"bonusDiamonds":1800,"priceLabel":"1.499.000đ","tag":"GIÁ TRỊ NHẤT"}]',
    N'seed',
    N'2026-12-02T00:00:00.0000000Z'
);
