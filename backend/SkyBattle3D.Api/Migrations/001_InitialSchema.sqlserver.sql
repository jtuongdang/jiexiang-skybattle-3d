-- SkyBattle 3D M11 Initial Schema for Azure SQL / SQL Server
-- Token {{PREFIX}} is replaced with configured table prefix (default: sb3d_)

IF OBJECT_ID(N'dbo.{{PREFIX}}players', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}players (
        PlayerId NVARCHAR(48) NOT NULL PRIMARY KEY,
        TokenHash NVARCHAR(128) NOT NULL UNIQUE,
        Callsign NVARCHAR(32) NOT NULL,
        CoinBalance INT NOT NULL CONSTRAINT CK_{{PREFIX}}players_coins CHECK (CoinBalance >= 0) DEFAULT 0,
        SelectedAircraftCode NVARCHAR(40) NOT NULL DEFAULT N'falcon_x',
        CreatedAtUtc NVARCHAR(40) NOT NULL,
        UpdatedAtUtc NVARCHAR(40) NOT NULL,
        LastSeenAtUtc NVARCHAR(40) NOT NULL
    );
    CREATE INDEX IX_{{PREFIX}}players_callsign ON dbo.{{PREFIX}}players(Callsign);
END;

IF OBJECT_ID(N'dbo.{{PREFIX}}aircraft_catalog', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}aircraft_catalog (
        AircraftCode NVARCHAR(40) NOT NULL PRIMARY KEY,
        ClassId INT NOT NULL UNIQUE,
        DisplayName NVARCHAR(80) NOT NULL,
        RoleSubtitle NVARCHAR(120) NOT NULL,
        AccentHex NVARCHAR(16) NOT NULL,
        UsesProceduralModel BIT NOT NULL DEFAULT 0,
        AssetNote NVARCHAR(300) NOT NULL DEFAULT N'',
        ModelPath NVARCHAR(200) NULL,
        HangarModelPath NVARCHAR(200) NULL,
        ModelScale REAL NOT NULL DEFAULT 1.0,
        AcquisitionMode NVARCHAR(24) NOT NULL DEFAULT N'Coins',
        CoinPrice INT NOT NULL CONSTRAINT CK_{{PREFIX}}catalog_price CHECK (CoinPrice >= 0) DEFAULT 0,
        SpeedRating INT NOT NULL DEFAULT 75,
        FirepowerRating INT NOT NULL DEFAULT 75,
        DefenseRating INT NOT NULL DEFAULT 75,
        AgilityRating INT NOT NULL DEFAULT 75,
        UpdatedAtUtc NVARCHAR(40) NOT NULL
    );
END;

IF OBJECT_ID(N'dbo.{{PREFIX}}player_aircraft_ownership', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}player_aircraft_ownership (
        PlayerId NVARCHAR(48) NOT NULL,
        AircraftCode NVARCHAR(40) NOT NULL,
        Source NVARCHAR(32) NOT NULL,
        GrantedBy NVARCHAR(64) NOT NULL,
        Reason NVARCHAR(300) NOT NULL DEFAULT N'',
        AcquiredAtUtc NVARCHAR(40) NOT NULL,
        IsRevoked BIT NOT NULL DEFAULT 0,
        RevokedAtUtc NVARCHAR(40) NULL,
        RevokedBy NVARCHAR(64) NULL,
        RevokeReason NVARCHAR(300) NULL,
        CONSTRAINT PK_{{PREFIX}}ownership PRIMARY KEY (PlayerId, AircraftCode)
    );
END;

IF OBJECT_ID(N'dbo.{{PREFIX}}coin_transactions', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}coin_transactions (
        TransactionId NVARCHAR(48) NOT NULL PRIMARY KEY,
        PlayerId NVARCHAR(48) NOT NULL,
        IdempotencyKey NVARCHAR(140) NOT NULL UNIQUE,
        TransactionType NVARCHAR(32) NOT NULL,
        AmountDelta INT NOT NULL,
        BalanceAfter INT NOT NULL,
        ReferenceType NVARCHAR(40) NOT NULL DEFAULT N'',
        ReferenceId NVARCHAR(80) NOT NULL DEFAULT N'',
        Reason NVARCHAR(300) NOT NULL DEFAULT N'',
        Actor NVARCHAR(64) NOT NULL DEFAULT N'system',
        CreatedAtUtc NVARCHAR(40) NOT NULL
    );
    CREATE INDEX IX_{{PREFIX}}tx_player ON dbo.{{PREFIX}}coin_transactions(PlayerId, CreatedAtUtc DESC);
END;

IF OBJECT_ID(N'dbo.{{PREFIX}}economy_settings', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}economy_settings (
        ConfigKey NVARCHAR(40) NOT NULL PRIMARY KEY,
        WinCoins INT NOT NULL DEFAULT 200,
        DrawCoins INT NOT NULL DEFAULT 120,
        LossCoins INT NOT NULL DEFAULT 80,
        PerKillCoins INT NOT NULL DEFAULT 25,
        MaxRewardPerMatch INT NOT NULL DEFAULT 500,
        UpdatedBy NVARCHAR(64) NOT NULL DEFAULT N'seed',
        UpdatedAtUtc NVARCHAR(40) NOT NULL
    );
END;

IF OBJECT_ID(N'dbo.{{PREFIX}}aircraft_stats_versions', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}aircraft_stats_versions (
        VersionNumber INT NOT NULL PRIMARY KEY,
        Status NVARCHAR(24) NOT NULL,
        IsActivePublished BIT NOT NULL DEFAULT 0,
        Title NVARCHAR(120) NOT NULL,
        Notes NVARCHAR(500) NOT NULL DEFAULT N'',
        CreatedBy NVARCHAR(64) NOT NULL,
        CreatedAtUtc NVARCHAR(40) NOT NULL,
        PublishedBy NVARCHAR(64) NULL,
        PublishedAtUtc NVARCHAR(40) NULL
    );
END;

IF OBJECT_ID(N'dbo.{{PREFIX}}aircraft_stats_items', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}aircraft_stats_items (
        VersionNumber INT NOT NULL,
        AircraftCode NVARCHAR(40) NOT NULL,
        ClassId INT NOT NULL,
        AbilityKind INT NOT NULL,
        AbilityName NVARCHAR(80) NOT NULL,
        AbilityHudShortName NVARCHAR(40) NOT NULL,
        AbilityDescription NVARCHAR(400) NOT NULL,
        AbilityDurationSeconds REAL NOT NULL,
        AbilityCooldownSeconds REAL NOT NULL,
        MaxHealth REAL NOT NULL,
        MaxShield REAL NOT NULL,
        GunDamage REAL NOT NULL,
        GunFireInterval REAL NOT NULL,
        MaxMissileCharges INT NOT NULL,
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
        CONSTRAINT PK_{{PREFIX}}stats_items PRIMARY KEY (VersionNumber, AircraftCode)
    );
END;

IF OBJECT_ID(N'dbo.{{PREFIX}}matches', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}matches (
        MatchId NVARCHAR(80) NOT NULL PRIMARY KEY,
        Mode NVARCHAR(32) NOT NULL,
        ConfigVersion INT NOT NULL,
        Outcome NVARCHAR(32) NOT NULL,
        BlueScore INT NOT NULL DEFAULT 0,
        RedScore INT NOT NULL DEFAULT 0,
        DurationSeconds INT NOT NULL DEFAULT 0,
        StartedAtUtc NVARCHAR(40) NOT NULL,
        EndedAtUtc NVARCHAR(40) NOT NULL,
        SubmittedAtUtc NVARCHAR(40) NOT NULL
    );
    CREATE INDEX IX_{{PREFIX}}matches_ended ON dbo.{{PREFIX}}matches(EndedAtUtc DESC);
END;

IF OBJECT_ID(N'dbo.{{PREFIX}}match_players', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}match_players (
        MatchId NVARCHAR(80) NOT NULL,
        PlayerId NVARCHAR(48) NOT NULL,
        Callsign NVARCHAR(32) NOT NULL,
        TeamId INT NOT NULL,
        AircraftCode NVARCHAR(40) NOT NULL,
        Kills INT NOT NULL DEFAULT 0,
        Deaths INT NOT NULL DEFAULT 0,
        Won BIT NOT NULL DEFAULT 0,
        Drew BIT NOT NULL DEFAULT 0,
        CoinsAwarded INT NOT NULL DEFAULT 0,
        RewardTransactionId NVARCHAR(48) NULL,
        CreatedAtUtc NVARCHAR(40) NOT NULL,
        CONSTRAINT PK_{{PREFIX}}match_players PRIMARY KEY (MatchId, PlayerId)
    );
    CREATE INDEX IX_{{PREFIX}}match_players_player ON dbo.{{PREFIX}}match_players(PlayerId, CreatedAtUtc DESC);
END;

IF OBJECT_ID(N'dbo.{{PREFIX}}admin_audit_logs', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}admin_audit_logs (
        AuditId NVARCHAR(48) NOT NULL PRIMARY KEY,
        AdminUsername NVARCHAR(64) NOT NULL,
        Action NVARCHAR(64) NOT NULL,
        TargetType NVARCHAR(48) NOT NULL,
        TargetId NVARCHAR(80) NOT NULL,
        Reason NVARCHAR(400) NOT NULL DEFAULT N'',
        Success BIT NOT NULL DEFAULT 1,
        ResultSummary NVARCHAR(400) NOT NULL DEFAULT N'',
        PayloadJson NVARCHAR(MAX) NOT NULL DEFAULT N'{}',
        IpAddress NVARCHAR(64) NOT NULL DEFAULT N'',
        CreatedAtUtc NVARCHAR(40) NOT NULL
    );
    CREATE INDEX IX_{{PREFIX}}audit_created ON dbo.{{PREFIX}}admin_audit_logs(CreatedAtUtc DESC);
END;
