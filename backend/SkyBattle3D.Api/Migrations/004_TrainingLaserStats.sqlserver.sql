ALTER TABLE dbo.{{PREFIX}}aircraft_stats_items ADD
    LaserChargeSeconds REAL NOT NULL DEFAULT (0.6) WITH VALUES,
    LaserMaxDurationSeconds REAL NOT NULL DEFAULT (3.0) WITH VALUES,
    LaserDamagePerSecond REAL NOT NULL DEFAULT (250.0) WITH VALUES,
    LaserMaxRangeMeters REAL NOT NULL DEFAULT (1000.0) WITH VALUES;
