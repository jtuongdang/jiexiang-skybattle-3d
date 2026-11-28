-- SkyBattle 3D M11 Initial Schema for SQLite (Local Isolated Dev & E2E Testing)
-- Token {{PREFIX}} is replaced with configured table prefix (default: sb3d_)

CREATE TABLE IF NOT EXISTS {{PREFIX}}players (
    PlayerId TEXT NOT NULL PRIMARY KEY,
    TokenHash TEXT NOT NULL UNIQUE,
    Callsign TEXT NOT NULL,
    CoinBalance INTEGER NOT NULL CHECK (CoinBalance >= 0) DEFAULT 0,
    SelectedAircraftCode TEXT NOT NULL DEFAULT 'falcon_x',
    CreatedAtUtc TEXT NOT NULL,
    UpdatedAtUtc TEXT NOT NULL,
    LastSeenAtUtc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS IX_{{PREFIX}}players_callsign ON {{PREFIX}}players(Callsign);

CREATE TABLE IF NOT EXISTS {{PREFIX}}aircraft_catalog (
    AircraftCode TEXT NOT NULL PRIMARY KEY,
    ClassId INTEGER NOT NULL UNIQUE,
    DisplayName TEXT NOT NULL,
    RoleSubtitle TEXT NOT NULL,
    AccentHex TEXT NOT NULL,
    UsesProceduralModel INTEGER NOT NULL DEFAULT 0,
    AssetNote TEXT NOT NULL DEFAULT '',
    ModelPath TEXT NULL,
    HangarModelPath TEXT NULL,
    ModelScale REAL NOT NULL DEFAULT 1.0,
    AcquisitionMode TEXT NOT NULL DEFAULT 'Coins',
    CoinPrice INTEGER NOT NULL CHECK (CoinPrice >= 0) DEFAULT 0,
    SpeedRating INTEGER NOT NULL DEFAULT 75,
    FirepowerRating INTEGER NOT NULL DEFAULT 75,
    DefenseRating INTEGER NOT NULL DEFAULT 75,
    AgilityRating INTEGER NOT NULL DEFAULT 75,
    UpdatedAtUtc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS {{PREFIX}}player_aircraft_ownership (
    PlayerId TEXT NOT NULL,
    AircraftCode TEXT NOT NULL,
    Source TEXT NOT NULL,
    GrantedBy TEXT NOT NULL,
    Reason TEXT NOT NULL DEFAULT '',
    AcquiredAtUtc TEXT NOT NULL,
    IsRevoked INTEGER NOT NULL DEFAULT 0,
    RevokedAtUtc TEXT NULL,
    RevokedBy TEXT NULL,
    RevokeReason TEXT NULL,
    PRIMARY KEY (PlayerId, AircraftCode)
);

CREATE TABLE IF NOT EXISTS {{PREFIX}}coin_transactions (
    TransactionId TEXT NOT NULL PRIMARY KEY,
    PlayerId TEXT NOT NULL,
    IdempotencyKey TEXT NOT NULL UNIQUE,
    TransactionType TEXT NOT NULL,
    AmountDelta INTEGER NOT NULL,
    BalanceAfter INTEGER NOT NULL,
    ReferenceType TEXT NOT NULL DEFAULT '',
    ReferenceId TEXT NOT NULL DEFAULT '',
    Reason TEXT NOT NULL DEFAULT '',
    Actor TEXT NOT NULL DEFAULT 'system',
    CreatedAtUtc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS IX_{{PREFIX}}tx_player ON {{PREFIX}}coin_transactions(PlayerId, CreatedAtUtc DESC);

CREATE TABLE IF NOT EXISTS {{PREFIX}}economy_settings (
    ConfigKey TEXT NOT NULL PRIMARY KEY,
    WinCoins INTEGER NOT NULL DEFAULT 200,
    DrawCoins INTEGER NOT NULL DEFAULT 120,
    LossCoins INTEGER NOT NULL DEFAULT 80,
    PerKillCoins INTEGER NOT NULL DEFAULT 25,
    MaxRewardPerMatch INTEGER NOT NULL DEFAULT 500,
    UpdatedBy TEXT NOT NULL DEFAULT 'seed',
    UpdatedAtUtc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS {{PREFIX}}aircraft_stats_versions (
    VersionNumber INTEGER NOT NULL PRIMARY KEY,
    Status TEXT NOT NULL,
    IsActivePublished INTEGER NOT NULL DEFAULT 0,
    Title TEXT NOT NULL,
    Notes TEXT NOT NULL DEFAULT '',
    CreatedBy TEXT NOT NULL,
    CreatedAtUtc TEXT NOT NULL,
    PublishedBy TEXT NULL,
    PublishedAtUtc TEXT NULL
);

CREATE TABLE IF NOT EXISTS {{PREFIX}}aircraft_stats_items (
    VersionNumber INTEGER NOT NULL,
    AircraftCode TEXT NOT NULL,
    ClassId INTEGER NOT NULL,
    AbilityKind INTEGER NOT NULL,
    AbilityName TEXT NOT NULL,
    AbilityHudShortName TEXT NOT NULL,
    AbilityDescription TEXT NOT NULL,
    AbilityDurationSeconds REAL NOT NULL,
    AbilityCooldownSeconds REAL NOT NULL,
    MaxHealth REAL NOT NULL,
    MaxShield REAL NOT NULL,
    GunDamage REAL NOT NULL,
    GunFireInterval REAL NOT NULL,
    MaxMissileCharges INTEGER NOT NULL,
    MissileLockAcquireSeconds REAL NOT NULL,
    MinSpeed REAL NOT NULL,
    MaxThrottleSpeed REAL NOT NULL,
    BoostMaxSpeed REAL NOT NULL,
    Acceleration REAL NOT NULL,
    Deceleration REAL NOT NULL,
    BoostAcceleration REAL NOT NULL,
    PitchSpeedDeg REAL NOT NULL,
    YawSpeedDeg REAL NOT NULL,
    RollSpeedDeg REAL NOT NULL,
    AngularResponsiveness REAL NOT NULL,
    RollResponsiveness REAL NOT NULL,
    MouseTurnBankAngleDeg REAL NOT NULL,
    PRIMARY KEY (VersionNumber, AircraftCode)
);

CREATE TABLE IF NOT EXISTS {{PREFIX}}matches (
    MatchId TEXT NOT NULL PRIMARY KEY,
    Mode TEXT NOT NULL,
    ConfigVersion INTEGER NOT NULL,
    Outcome TEXT NOT NULL,
    BlueScore INTEGER NOT NULL DEFAULT 0,
    RedScore INTEGER NOT NULL DEFAULT 0,
    DurationSeconds INTEGER NOT NULL DEFAULT 0,
    StartedAtUtc TEXT NOT NULL,
    EndedAtUtc TEXT NOT NULL,
    SubmittedAtUtc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS IX_{{PREFIX}}matches_ended ON {{PREFIX}}matches(EndedAtUtc DESC);

CREATE TABLE IF NOT EXISTS {{PREFIX}}match_players (
    MatchId TEXT NOT NULL,
    PlayerId TEXT NOT NULL,
    Callsign TEXT NOT NULL,
    TeamId INTEGER NOT NULL,
    AircraftCode TEXT NOT NULL,
    Kills INTEGER NOT NULL DEFAULT 0,
    Deaths INTEGER NOT NULL DEFAULT 0,
    Won INTEGER NOT NULL DEFAULT 0,
    Drew INTEGER NOT NULL DEFAULT 0,
    CoinsAwarded INTEGER NOT NULL DEFAULT 0,
    RewardTransactionId TEXT NULL,
    CreatedAtUtc TEXT NOT NULL,
    PRIMARY KEY (MatchId, PlayerId)
);
CREATE INDEX IF NOT EXISTS IX_{{PREFIX}}match_players_player ON {{PREFIX}}match_players(PlayerId, CreatedAtUtc DESC);

CREATE TABLE IF NOT EXISTS {{PREFIX}}admin_audit_logs (
    AuditId TEXT NOT NULL PRIMARY KEY,
    AdminUsername TEXT NOT NULL,
    Action TEXT NOT NULL,
    TargetType TEXT NOT NULL,
    TargetId TEXT NOT NULL,
    Reason TEXT NOT NULL DEFAULT '',
    Success INTEGER NOT NULL DEFAULT 1,
    ResultSummary TEXT NOT NULL DEFAULT '',
    PayloadJson TEXT NOT NULL DEFAULT '{}',
    IpAddress TEXT NOT NULL DEFAULT '',
    CreatedAtUtc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS IX_{{PREFIX}}audit_created ON {{PREFIX}}admin_audit_logs(CreatedAtUtc DESC);
