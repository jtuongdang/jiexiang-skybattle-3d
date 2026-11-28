CREATE TABLE dbo.{{PREFIX}}rocket_assets (
    AssetHash CHAR(64) NOT NULL PRIMARY KEY,
    Payload VARBINARY(MAX) NOT NULL
);

CREATE TABLE dbo.{{PREFIX}}rocket_versions (
    VersionNumber INT NOT NULL PRIMARY KEY,
    CatalogJson NVARCHAR(MAX) NOT NULL,
    PublishedAtUtc NVARCHAR(40) NOT NULL,
    PublishedBy NVARCHAR(128) NOT NULL
);
