CREATE TABLE {{PREFIX}}client_versions (
 PlayerId TEXT NOT NULL REFERENCES {{PREFIX}}players(PlayerId) ON DELETE CASCADE,
 DeviceCode TEXT NOT NULL, Platform TEXT NOT NULL, Version TEXT NOT NULL,
 PreviousVersion TEXT NULL, UpdateState TEXT NOT NULL, TargetVersion TEXT NULL,
 ProgressPercent INTEGER NOT NULL, ErrorCode TEXT NULL,
 FirstSeenAtUtc TEXT NOT NULL, LastSeenAtUtc TEXT NOT NULL,
 PRIMARY KEY(PlayerId,DeviceCode)
);
CREATE INDEX IX_{{PREFIX}}client_version_seen ON {{PREFIX}}client_versions(LastSeenAtUtc,PlayerId,DeviceCode);
CREATE INDEX IX_{{PREFIX}}client_version_release ON {{PREFIX}}client_versions(Version,LastSeenAtUtc);
