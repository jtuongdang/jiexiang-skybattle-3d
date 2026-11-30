CREATE TABLE {{PREFIX}}player_access_policy (
    Id INTEGER PRIMARY KEY CHECK (Id = 1),
    DesktopAutoApproval INTEGER NOT NULL CHECK (DesktopAutoApproval IN (0, 1)),
    UpdatedAtUtc TEXT NULL,
    UpdatedBy TEXT NULL
);
INSERT INTO {{PREFIX}}player_access_policy (Id, DesktopAutoApproval) VALUES (1, 0);
