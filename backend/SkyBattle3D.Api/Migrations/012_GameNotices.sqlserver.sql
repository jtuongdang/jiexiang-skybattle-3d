CREATE TABLE dbo.{{PREFIX}}game_notices (
 ConfigKey NVARCHAR(40) NOT NULL PRIMARY KEY, Revision INT NOT NULL,
 NoticesJson NVARCHAR(MAX) NOT NULL, ReleaseJson NVARCHAR(MAX) NOT NULL,
 UpdatedBy NVARCHAR(160) NOT NULL, UpdatedAtUtc NVARCHAR(40) NOT NULL
);
INSERT INTO dbo.{{PREFIX}}game_notices VALUES ('main',0,N'[]',
 N'{"enabled":false,"latestVersion":"","minimumOnlineVersion":"","downloadUrl":"https://github.com/jtuongdang/jiexiang-skybattle-3d/releases","notes":""}',
 N'system',N'2026-12-02T00:00:00.0000000+00:00');
