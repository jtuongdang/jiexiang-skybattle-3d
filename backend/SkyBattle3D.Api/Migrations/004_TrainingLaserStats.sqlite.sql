ALTER TABLE {{PREFIX}}aircraft_stats_items ADD COLUMN LaserChargeSeconds REAL NOT NULL DEFAULT 0.6;
ALTER TABLE {{PREFIX}}aircraft_stats_items ADD COLUMN LaserMaxDurationSeconds REAL NOT NULL DEFAULT 3.0;
ALTER TABLE {{PREFIX}}aircraft_stats_items ADD COLUMN LaserDamagePerSecond REAL NOT NULL DEFAULT 250.0;
ALTER TABLE {{PREFIX}}aircraft_stats_items ADD COLUMN LaserMaxRangeMeters REAL NOT NULL DEFAULT 1000.0;
