IF OBJECT_ID(N'dbo.{{PREFIX}}player_google', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}player_google (
        PlayerId NVARCHAR(48) NOT NULL PRIMARY KEY REFERENCES dbo.{{PREFIX}}players(PlayerId),
        GoogleSubject NVARCHAR(255) COLLATE Latin1_General_100_BIN2 NOT NULL UNIQUE,
        Email NVARCHAR(320) NOT NULL,
        EmailVerified BIT NOT NULL,
        GoogleName NVARCHAR(256) NOT NULL,
        LastSignInAtUtc NVARCHAR(40) NOT NULL,
        SessionExpiresAtUtc NVARCHAR(40) NOT NULL,
        LastCallsignAtUtc NVARCHAR(40) NULL
    );
    CREATE INDEX IX_{{PREFIX}}player_google_email ON dbo.{{PREFIX}}player_google(Email);
END;
IF OBJECT_ID(N'dbo.{{PREFIX}}player_callsign_changes', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}player_callsign_changes (
        ChangeId NVARCHAR(64) NOT NULL PRIMARY KEY,
        PlayerId NVARCHAR(48) NOT NULL REFERENCES dbo.{{PREFIX}}players(PlayerId),
        PreviousCallsign NVARCHAR(32) NULL,
        Callsign NVARCHAR(32) NOT NULL,
        ChangedAtUtc NVARCHAR(40) NOT NULL
    );
    CREATE INDEX IX_{{PREFIX}}callsign_player_time ON dbo.{{PREFIX}}player_callsign_changes(PlayerId, ChangedAtUtc);
END;
