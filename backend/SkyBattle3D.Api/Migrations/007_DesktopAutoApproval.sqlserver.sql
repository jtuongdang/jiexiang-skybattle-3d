CREATE TABLE dbo.{{PREFIX}}player_access_policy (
    Id INT NOT NULL PRIMARY KEY CHECK (Id = 1),
    DesktopAutoApproval BIT NOT NULL,
    UpdatedAtUtc NVARCHAR(40) NULL,
    UpdatedBy NVARCHAR(100) NULL
);
INSERT INTO dbo.{{PREFIX}}player_access_policy (Id, DesktopAutoApproval) VALUES (1, 0);
