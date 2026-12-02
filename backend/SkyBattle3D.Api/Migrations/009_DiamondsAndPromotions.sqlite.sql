ALTER TABLE {{PREFIX}}players ADD COLUMN DiamondBalance INTEGER NOT NULL CHECK (DiamondBalance >= 0) DEFAULT 0;

ALTER TABLE {{PREFIX}}aircraft_catalog ADD COLUMN DiamondPrice INTEGER NOT NULL CHECK (DiamondPrice >= 0) DEFAULT 0;

UPDATE {{PREFIX}}aircraft_catalog
SET AcquisitionMode = 'Diamonds', CoinPrice = 0, DiamondPrice = 1280
WHERE AircraftCode = 'titanclaw_magma_crown' AND AcquisitionMode = 'AdminGrantOnly';

UPDATE {{PREFIX}}aircraft_catalog
SET AcquisitionMode = 'Diamonds', CoinPrice = 0, DiamondPrice = 680
WHERE AircraftCode = 'kitty_neon' AND AcquisitionMode = 'AdminGrantOnly';

CREATE TABLE {{PREFIX}}diamond_transactions (
    TransactionId TEXT NOT NULL PRIMARY KEY,
    PlayerId TEXT NOT NULL,
    SequenceNo INTEGER NOT NULL CHECK (SequenceNo >= 1),
    IdempotencyKey TEXT NOT NULL UNIQUE,
    TransactionType TEXT NOT NULL,
    AmountDelta INTEGER NOT NULL CHECK (AmountDelta <> 0),
    BalanceAfter INTEGER NOT NULL CHECK (BalanceAfter >= 0),
    ReferenceType TEXT NOT NULL DEFAULT '',
    ReferenceId TEXT NOT NULL DEFAULT '',
    Reason TEXT NOT NULL DEFAULT '',
    Actor TEXT NOT NULL DEFAULT 'system',
    PrevHash TEXT NOT NULL,
    EntryHash TEXT NOT NULL,
    CreatedAtUtc TEXT NOT NULL,
    UNIQUE (PlayerId, SequenceNo)
);
CREATE INDEX IX_{{PREFIX}}dtx_player_seq ON {{PREFIX}}diamond_transactions(PlayerId, SequenceNo DESC);

CREATE TABLE {{PREFIX}}monetization_promotions (
    PromoKey TEXT NOT NULL PRIMARY KEY,
    Revision INTEGER NOT NULL DEFAULT 1,
    Enabled INTEGER NOT NULL CHECK (Enabled IN (0, 1)) DEFAULT 1,
    BadgeText TEXT NOT NULL DEFAULT '',
    Title TEXT NOT NULL DEFAULT '',
    Subtitle TEXT NOT NULL DEFAULT '',
    FeaturedAircraftCode TEXT NOT NULL DEFAULT '',
    BonusDiamonds INTEGER NOT NULL CHECK (BonusDiamonds >= 0) DEFAULT 0,
    DiscountPercent INTEGER NOT NULL CHECK (DiscountPercent >= 0 AND DiscountPercent <= 95) DEFAULT 0,
    PriceLabel TEXT NOT NULL DEFAULT '',
    OriginalPriceLabel TEXT NOT NULL DEFAULT '',
    CtaLabel TEXT NOT NULL DEFAULT '',
    ContactInstruction TEXT NOT NULL DEFAULT '',
    StartsAtUtc TEXT NULL,
    EndsAtUtc TEXT NULL,
    PacksJson TEXT NOT NULL DEFAULT '[]',
    UpdatedBy TEXT NOT NULL DEFAULT 'seed',
    UpdatedAtUtc TEXT NOT NULL
);

INSERT INTO {{PREFIX}}monetization_promotions (
    PromoKey, Revision, Enabled, BadgeText, Title, Subtitle, FeaturedAircraftCode,
    BonusDiamonds, DiscountPercent, PriceLabel, OriginalPriceLabel, CtaLabel, ContactInstruction,
    StartsAtUtc, EndsAtUtc, PacksJson, UpdatedBy, UpdatedAtUtc
) VALUES (
    'login_popup_default',
    1,
    1,
    'ƯU ĐÃI TÂN THỦ · X3 GIÁ TRỊ',
    'GÓI NẠP ĐẦU SIÊU CẤP — TITANCLAW MAGMA',
    'Nạp lần đầu mở khóa ngay quyền mua Siêu Chiến Đấu Cơ Độc Quyền + Tặng thêm 500 Kim Cương & Danh hiệu Phi Công VIP.',
    'titanclaw_magma_crown',
    500,
    80,
    '19.000đ',
    '99.000đ',
    'NẠP KIM CƯƠNG NGAY',
    'Liên hệ Quản trị viên kèm Mã Phi Công (Player ID) trong Hồ sơ để nạp Kim Cương tức thì (tự động ghi sổ cái bảo mật).',
    NULL,
    NULL,
    '[{"id":"pack_60","diamonds":60,"bonusDiamonds":6,"priceLabel":"19.000đ","tag":"GÓI KHỞI ĐẦU"},{"id":"pack_300","diamonds":300,"bonusDiamonds":45,"priceLabel":"79.000đ","tag":""},{"id":"pack_980","diamonds":980,"bonusDiamonds":180,"priceLabel":"249.000đ","tag":"PHỔ BIẾN NHẤT"},{"id":"pack_1980","diamonds":1980,"bonusDiamonds":420,"priceLabel":"499.000đ","tag":""},{"id":"pack_3280","diamonds":3280,"bonusDiamonds":800,"priceLabel":"799.000đ","tag":""},{"id":"pack_6480","diamonds":6480,"bonusDiamonds":1800,"priceLabel":"1.499.000đ","tag":"GIÁ TRỊ NHẤT"}]',
    'seed',
    '2026-12-02T00:00:00.0000000Z'
);
