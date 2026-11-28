CREATE TABLE IF NOT EXISTS {{PREFIX}}player_google (
    PlayerId TEXT PRIMARY KEY REFERENCES {{PREFIX}}players(PlayerId),
    GoogleSubject TEXT NOT NULL UNIQUE,
    Email TEXT NOT NULL,
    EmailVerified INTEGER NOT NULL,
    GoogleName TEXT NOT NULL,
    LastSignInAtUtc TEXT NOT NULL,
    SessionExpiresAtUtc TEXT NOT NULL,
    LastCallsignAtUtc TEXT NULL
);
CREATE INDEX IF NOT EXISTS IX_{{PREFIX}}player_google_email ON {{PREFIX}}player_google(Email);
CREATE TABLE IF NOT EXISTS {{PREFIX}}player_callsign_changes (
    ChangeId TEXT PRIMARY KEY,
    PlayerId TEXT NOT NULL REFERENCES {{PREFIX}}players(PlayerId),
    PreviousCallsign TEXT NULL,
    Callsign TEXT NOT NULL,
    ChangedAtUtc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS IX_{{PREFIX}}callsign_player_time ON {{PREFIX}}player_callsign_changes(PlayerId, ChangedAtUtc);
