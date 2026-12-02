IF OBJECT_ID(N'{{PREFIX}}level_progression_config', N'U') IS NULL
BEGIN
    CREATE TABLE {{PREFIX}}level_progression_config (
        ConfigKey NVARCHAR(64) NOT NULL PRIMARY KEY,
        Revision INT NOT NULL DEFAULT 1,
        MaxLevel INT NOT NULL DEFAULT 50,
        LevelsJson NVARCHAR(MAX) NOT NULL,
        UpdatedBy NVARCHAR(64) NOT NULL,
        UpdatedAtUtc NVARCHAR(40) NOT NULL
    );
END;
