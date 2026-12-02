CREATE TABLE {{PREFIX}}game_notices (
 ConfigKey TEXT NOT NULL PRIMARY KEY, Revision INTEGER NOT NULL,
 NoticesJson TEXT NOT NULL, ReleaseJson TEXT NOT NULL,
 UpdatedBy TEXT NOT NULL, UpdatedAtUtc TEXT NOT NULL
);
INSERT INTO {{PREFIX}}game_notices VALUES ('main',0,'[]',
 '{"enabled":false,"latestVersion":"","minimumOnlineVersion":"","downloadUrl":"https://github.com/jtuongdang/jiexiang-skybattle-3d/releases","notes":""}',
 'system','2026-12-02T00:00:00.0000000+00:00');
