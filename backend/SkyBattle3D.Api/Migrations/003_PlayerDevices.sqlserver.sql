IF OBJECT_ID(N'dbo.{{PREFIX}}player_devices', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.{{PREFIX}}player_devices (
        DeviceAccessId NVARCHAR(48) NOT NULL PRIMARY KEY,
        PlayerId NVARCHAR(48) NOT NULL REFERENCES dbo.{{PREFIX}}players(PlayerId),
        DeviceCode CHAR(64) NOT NULL,
        ProofHash CHAR(64) NOT NULL,
        Platform NVARCHAR(16) NOT NULL,
        Email NVARCHAR(320) NOT NULL,
        Status VARCHAR(10) NOT NULL CHECK (Status IN ('Pending', 'Approved', 'Rejected', 'Revoked')),
        RequestedAtUtc NVARCHAR(40) NOT NULL,
        LastSeenAtUtc NVARCHAR(40) NOT NULL,
        ReviewedAtUtc NVARCHAR(40) NULL,
        ReviewedBy NVARCHAR(80) NULL,
        ReviewReason NVARCHAR(300) NULL,
        SessionHash CHAR(64) NOT NULL UNIQUE,
        SessionExpiresAtUtc NVARCHAR(40) NOT NULL,
        UNIQUE (PlayerId, DeviceCode, ProofHash, Email)
    );
    CREATE INDEX IX_{{PREFIX}}device_code ON dbo.{{PREFIX}}player_devices(DeviceCode);
    CREATE INDEX IX_{{PREFIX}}device_status ON dbo.{{PREFIX}}player_devices(Status, RequestedAtUtc);
END;
