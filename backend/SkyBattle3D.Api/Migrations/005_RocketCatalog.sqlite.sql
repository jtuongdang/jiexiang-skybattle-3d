CREATE TABLE {{PREFIX}}rocket_assets (
    AssetHash TEXT NOT NULL PRIMARY KEY,
    Payload BLOB NOT NULL
);

CREATE TABLE {{PREFIX}}rocket_versions (
    VersionNumber INTEGER NOT NULL PRIMARY KEY,
    CatalogJson TEXT NOT NULL,
    PublishedAtUtc TEXT NOT NULL,
    PublishedBy TEXT NOT NULL
);
