CREATE TABLE IF NOT EXISTS {{PREFIX}}player_devices (
    DeviceAccessId TEXT PRIMARY KEY,
    PlayerId TEXT NOT NULL REFERENCES {{PREFIX}}players(PlayerId),
    DeviceCode TEXT NOT NULL,
    ProofHash TEXT NOT NULL,
    Platform TEXT NOT NULL,
    Email TEXT NOT NULL,
    Status TEXT NOT NULL CHECK (Status IN ('Pending', 'Approved', 'Rejected', 'Revoked')),
    RequestedAtUtc TEXT NOT NULL,
    LastSeenAtUtc TEXT NOT NULL,
    ReviewedAtUtc TEXT NULL,
    ReviewedBy TEXT NULL,
    ReviewReason TEXT NULL,
    SessionHash TEXT NOT NULL UNIQUE,
    SessionExpiresAtUtc TEXT NOT NULL,
    UNIQUE (PlayerId, DeviceCode, ProofHash, Email)
);
CREATE INDEX IF NOT EXISTS IX_{{PREFIX}}device_code ON {{PREFIX}}player_devices(DeviceCode);
CREATE INDEX IF NOT EXISTS IX_{{PREFIX}}device_status ON {{PREFIX}}player_devices(Status, RequestedAtUtc);
