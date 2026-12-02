CREATE TABLE dbo.{{PREFIX}}client_versions (
 PlayerId NVARCHAR(160) NOT NULL REFERENCES dbo.{{PREFIX}}players(PlayerId) ON DELETE CASCADE,
 DeviceCode NVARCHAR(64) NOT NULL, Platform NVARCHAR(20) NOT NULL, Version NVARCHAR(100) NOT NULL,
 PreviousVersion NVARCHAR(100) NULL, UpdateState NVARCHAR(20) NOT NULL, TargetVersion NVARCHAR(100) NULL,
 ProgressPercent INT NOT NULL, ErrorCode NVARCHAR(40) NULL,
 FirstSeenAtUtc NVARCHAR(40) NOT NULL, LastSeenAtUtc NVARCHAR(40) NOT NULL,
 PRIMARY KEY(PlayerId,DeviceCode)
);
CREATE INDEX IX_{{PREFIX}}client_version_seen ON dbo.{{PREFIX}}client_versions(LastSeenAtUtc,PlayerId,DeviceCode);
CREATE INDEX IX_{{PREFIX}}client_version_release ON dbo.{{PREFIX}}client_versions(Version,LastSeenAtUtc);
