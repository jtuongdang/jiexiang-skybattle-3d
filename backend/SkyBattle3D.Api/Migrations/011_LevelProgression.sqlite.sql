CREATE TABLE IF NOT EXISTS {{PREFIX}}level_progression_config (
    ConfigKey TEXT NOT NULL PRIMARY KEY,
    Revision INTEGER NOT NULL DEFAULT 1,
    MaxLevel INTEGER NOT NULL DEFAULT 50,
    LevelsJson TEXT NOT NULL,
    UpdatedBy TEXT NOT NULL,
    UpdatedAtUtc TEXT NOT NULL
);
