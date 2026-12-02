using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;

namespace SkyBattle3D.Api.Data;

public enum DatabaseProviderKind
{
    SqlServer = 0,
    Sqlite = 1
}

public sealed class DatabaseOptions
{
    public DatabaseProviderKind Provider { get; init; } = DatabaseProviderKind.SqlServer;
    public string ConnectionString { get; init; } = string.Empty;
    public string TablePrefix { get; init; } = "sb3d_";
    public string ContentRootPath { get; init; } = string.Empty;

    public static DatabaseOptions FromConfiguration(IConfiguration config, string contentRootPath)
    {
        string rawProvider = Environment.GetEnvironmentVariable("SKYBATTLE_DB_PROVIDER")
            ?? config["Database:Provider"]
            ?? string.Empty;

        string rawPrefix = Environment.GetEnvironmentVariable("SKYBATTLE_TABLE_PREFIX")
            ?? config["Database:TablePrefix"]
            ?? "sb3d_";
        if (!Regex.IsMatch(rawPrefix, "^[a-zA-Z0-9_]{1,24}$"))
        {
            throw new InvalidOperationException("Invalid SKYBATTLE_TABLE_PREFIX. Use alphanumeric/underscore only.");
        }

        bool useSqlite = rawProvider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase);
        if (useSqlite)
        {
            string sqlitePath = Environment.GetEnvironmentVariable("SKYBATTLE_SQLITE_PATH")
                ?? config["Database:SqlitePath"]
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state", "skybattle", "skybattle-dev.db");

            string? dir = Path.GetDirectoryName(sqlitePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = sqlitePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Shared
            };

            return new DatabaseOptions
            {
                Provider = DatabaseProviderKind.Sqlite,
                ConnectionString = builder.ToString(),
                TablePrefix = rawPrefix,
                ContentRootPath = contentRootPath
            };
        }

        string sqlConn = config.GetConnectionString("GameDb") ?? string.Empty;
        return new DatabaseOptions
        {
            Provider = DatabaseProviderKind.SqlServer,
            ConnectionString = sqlConn,
            TablePrefix = rawPrefix,
            ContentRootPath = contentRootPath
        };
    }
}

public sealed class DbConnectionFactory
{
    public DatabaseOptions Options { get; }

    public DbConnectionFactory(DatabaseOptions options)
    {
        Options = options;
    }

    public string T(string baseName) => Options.Provider == DatabaseProviderKind.SqlServer
        ? $"dbo.{Options.TablePrefix}{baseName}"
        : $"{Options.TablePrefix}{baseName}";

    public async Task<DbConnection> OpenConnectionAsync(CancellationToken ct = default)
    {
        if (Options.Provider == DatabaseProviderKind.Sqlite)
        {
            var conn = new SqliteConnection(Options.ConnectionString);
            await conn.OpenAsync(ct);
            await using var pragma = conn.CreateCommand();
            pragma.CommandText = "PRAGMA busy_timeout = 5000; PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON;";
            await pragma.ExecuteNonQueryAsync(ct);
            return conn;
        }

        if (string.IsNullOrWhiteSpace(Options.ConnectionString))
        {
            throw new InvalidOperationException("ConnectionStrings:GameDb is empty. Set ConnectionStrings__GameDb or SKYBATTLE_DB_PROVIDER=Sqlite.");
        }

        // Transient wake-up retry for Azure SQL Serverless Free Offer
        int attempt = 0;
        while (true)
        {
            attempt++;
            var conn = new SqlConnection(Options.ConnectionString);
            try
            {
                await conn.OpenAsync(ct);
                return conn;
            }
            catch (SqlException ex) when (attempt < 3 && (ex.Number is -2 or 258 or 40613 or 40197 or 40501))
            {
                await conn.DisposeAsync();
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
            }
            catch
            {
                await conn.DisposeAsync();
                throw;
            }
        }
    }
}

public static class DatabaseMigrator
{
    public static async Task InitializeAndSeedAsync(DbConnectionFactory db, ILogger logger, CancellationToken ct = default)
    {
        await using DbConnection conn = await db.OpenConnectionAsync(ct);

        string migrationsTable = db.T("schema_migrations");
        await using (DbCommand createMig = conn.CreateCommand())
        {
            createMig.CommandText = db.Options.Provider == DatabaseProviderKind.SqlServer
                ? $"IF OBJECT_ID(N'{migrationsTable}', N'U') IS NULL CREATE TABLE {migrationsTable} (MigrationId NVARCHAR(120) NOT NULL PRIMARY KEY, AppliedAtUtc NVARCHAR(40) NOT NULL);"
                : $"CREATE TABLE IF NOT EXISTS {migrationsTable} (MigrationId TEXT NOT NULL PRIMARY KEY, AppliedAtUtc TEXT NOT NULL);";
            await createMig.ExecuteNonQueryAsync(ct);
        }

        foreach (string migrationId in new[] { "001_InitialSchema", "002_GooglePlayers", "003_PlayerDevices", "004_TrainingLaserStats", "005_RocketCatalog", "006_HeavyAircraft", "007_DesktopAutoApproval", "008_WarshipBalance", "009_DiamondsAndPromotions", "010_PaymentOrders", "011_LevelProgression", "012_GameNotices", "013_ClientVersions" })
            await ApplyMigrationAsync(db, conn, migrationsTable, migrationId, logger, ct);

        await SeedDefaultsAsync(db, conn, logger, ct);
        await RocketRepository.SeedAsync(db, conn, ct);
    }

    private static async Task ApplyMigrationAsync(
        DbConnectionFactory db, DbConnection conn, string migrationsTable,
        string migrationId, ILogger logger, CancellationToken ct)
    {
        string suffix = db.Options.Provider == DatabaseProviderKind.SqlServer ? "sqlserver" : "sqlite";
        string scriptFile = $"{migrationId}.{suffix}.sql";
        string migrationPath = Path.Combine(db.Options.ContentRootPath, "Migrations", scriptFile);
        if (!File.Exists(migrationPath))
        {
            migrationPath = Path.Combine(AppContext.BaseDirectory, "Migrations", scriptFile);
        }

        bool alreadyApplied;
        await using (DbCommand checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = $"SELECT COUNT(1) FROM {migrationsTable} WHERE MigrationId = @id;";
            AddParam(checkCmd, "@id", migrationId);
            alreadyApplied = Convert.ToInt32(await checkCmd.ExecuteScalarAsync(ct)) > 0;
        }

        if (!alreadyApplied)
        {
            string rawSql = await File.ReadAllTextAsync(migrationPath, ct);
            string sql = rawSql.Replace("{{PREFIX}}", db.Options.TablePrefix, StringComparison.Ordinal);

            await using DbTransaction tx = await conn.BeginTransactionAsync(ct);
            await using (DbCommand runSql = conn.CreateCommand())
            {
                runSql.Transaction = tx;
                runSql.CommandText = sql;
                await runSql.ExecuteNonQueryAsync(ct);
            }

            await using (DbCommand recCmd = conn.CreateCommand())
            {
                recCmd.Transaction = tx;
                recCmd.CommandText = $"INSERT INTO {migrationsTable} (MigrationId, AppliedAtUtc) VALUES (@id, @now);";
                AddParam(recCmd, "@id", migrationId);
                AddParam(recCmd, "@now", DateTime.UtcNow.ToString("O"));
                await recCmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
            logger.LogInformation("Applied database migration {MigrationId} ({Provider}, prefix={Prefix}).",
                migrationId, db.Options.Provider, db.Options.TablePrefix);
        }
    }

    private static async Task SeedDefaultsAsync(DbConnectionFactory db, DbConnection conn, ILogger logger, CancellationToken ct)
    {
        string nowUtc = DateTime.UtcNow.ToString("O");
        var seeds = AircraftSeedCatalog.BuildAll(nowUtc);

        await using DbTransaction tx = await conn.BeginTransactionAsync(ct);

        // 1. Seed aircraft catalog entries if missing
        foreach (var seed in seeds)
        {
            var c = seed.Catalog;
            await using DbCommand existsCmd = conn.CreateCommand();
            existsCmd.Transaction = tx;
            existsCmd.CommandText = $"SELECT COUNT(1) FROM {db.T("aircraft_catalog")} WHERE AircraftCode = @code;";
            AddParam(existsCmd, "@code", c.AircraftCode);
            if (Convert.ToInt32(await existsCmd.ExecuteScalarAsync(ct)) == 0)
            {
                await using DbCommand ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = $@"
                    INSERT INTO {db.T("aircraft_catalog")} (
                        AircraftCode, ClassId, DisplayName, RoleSubtitle, AccentHex,
                        UsesProceduralModel, AssetNote, ModelPath, HangarModelPath, ModelScale,
                        AcquisitionMode, CoinPrice, DiamondPrice, SpeedRating, FirepowerRating, DefenseRating, AgilityRating, UpdatedAtUtc
                    ) VALUES (
                        @code, @classId, @name, @role, @accent,
                        @proc, @note, @model, @hangarModel, @scale,
                        @acq, @price, @dprice, @spd, @fp, @def, @agi, @now
                    );";
                AddParam(ins, "@code", c.AircraftCode);
                AddParam(ins, "@classId", c.ClassId);
                AddParam(ins, "@name", c.DisplayName);
                AddParam(ins, "@role", c.RoleSubtitle);
                AddParam(ins, "@accent", c.AccentHex);
                AddParam(ins, "@proc", c.UsesProceduralModel ? 1 : 0);
                AddParam(ins, "@note", c.AssetNote);
                AddParam(ins, "@model", (object?)c.ModelPath ?? DBNull.Value);
                AddParam(ins, "@hangarModel", (object?)c.HangarModelPath ?? DBNull.Value);
                AddParam(ins, "@scale", c.ModelScale);
                AddParam(ins, "@acq", c.AcquisitionMode);
                AddParam(ins, "@price", c.CoinPrice);
                AddParam(ins, "@dprice", c.DiamondPrice);
                AddParam(ins, "@spd", c.SpeedRating);
                AddParam(ins, "@fp", c.FirepowerRating);
                AddParam(ins, "@def", c.DefenseRating);
                AddParam(ins, "@agi", c.AgilityRating);
                AddParam(ins, "@now", nowUtc);
                await ins.ExecuteNonQueryAsync(ct);
            }
        }

        // 2. Seed Version 1 Published simulation stats if no stats versions exist yet
        await using (DbCommand verCountCmd = conn.CreateCommand())
        {
            verCountCmd.Transaction = tx;
            verCountCmd.CommandText = $"SELECT COUNT(1) FROM {db.T("aircraft_stats_versions")};";
            if (Convert.ToInt32(await verCountCmd.ExecuteScalarAsync(ct)) == 0)
            {
                await using (DbCommand insVer = conn.CreateCommand())
                {
                    insVer.Transaction = tx;
                    insVer.CommandText = $@"
                        INSERT INTO {db.T("aircraft_stats_versions")} (
                            VersionNumber, Status, IsActivePublished, Title, Notes, CreatedBy, CreatedAtUtc, PublishedBy, PublishedAtUtc
                        ) VALUES (
                            1, 'Published', 1, 'Mặc định gốc (AircraftCatalog v1)',
                            'Khởi tạo từ scripts/flight/AircraftCatalog.cs cho toàn bộ danh mục máy bay.',
                            'system-seed', @now, 'system-seed', @now
                        );";
                    AddParam(insVer, "@now", nowUtc);
                    await insVer.ExecuteNonQueryAsync(ct);
                }

                foreach (var seed in seeds)
                {
                    await InsertStatsItemAsync(db, conn, tx, 1, seed.Stats, ct);
                }
                logger.LogInformation("Seeded default Aircraft Stats Version 1 (Published) for {Count} aircraft.", seeds.Count);
            }
        }

        // Add newly shipped aircraft to the active catalog and working drafts.
        await using (DbCommand current = conn.CreateCommand())
        {
            current.Transaction = tx;
            current.CommandText = $"SELECT VersionNumber FROM {db.T("aircraft_stats_versions")} WHERE IsActivePublished = 1 OR Status = 'Draft';";
            var versions = new List<int>();
            await using (DbDataReader reader = await current.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct)) versions.Add(reader.GetInt32(0));
            foreach (int version in versions)
            {
                foreach (var seed in seeds)
                {
                    await using DbCommand existing = conn.CreateCommand();
                    existing.Transaction = tx;
                    existing.CommandText = $"SELECT COUNT(1) FROM {db.T("aircraft_stats_items")} WHERE VersionNumber = @version AND AircraftCode = @code;";
                    AddParam(existing, "@version", version);
                    AddParam(existing, "@code", seed.Stats.AircraftCode);
                    if (Convert.ToInt32(await existing.ExecuteScalarAsync(ct)) == 0)
                        await InsertStatsItemAsync(db, conn, tx, version, seed.Stats, ct);
                }
            }
        }

        // 3. Seed default Domination reward configuration if missing
        await using (DbCommand ecoCount = conn.CreateCommand())
        {
            ecoCount.Transaction = tx;
            ecoCount.CommandText = $"SELECT COUNT(1) FROM {db.T("economy_settings")} WHERE ConfigKey = 'domination_default';";
            if (Convert.ToInt32(await ecoCount.ExecuteScalarAsync(ct)) == 0)
            {
                await using DbCommand insEco = conn.CreateCommand();
                insEco.Transaction = tx;
                insEco.CommandText = $@"
                    INSERT INTO {db.T("economy_settings")} (
                        ConfigKey, WinCoins, DrawCoins, LossCoins, PerKillCoins, MaxRewardPerMatch, UpdatedBy, UpdatedAtUtc
                    ) VALUES (
                        'domination_default', 200, 120, 80, 25, 500, 'system-seed', @now
                    );";
                AddParam(insEco, "@now", nowUtc);
                await insEco.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
    }

    public static async Task InsertStatsItemAsync(
        DbConnectionFactory db,
        DbConnection conn,
        DbTransaction tx,
        int versionNumber,
        Models.AircraftSimulationStatsDto s,
        CancellationToken ct)
    {
        await using DbCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $@"
            INSERT INTO {db.T("aircraft_stats_items")} (
                VersionNumber, AircraftCode, ClassId,
                AbilityKind, AbilityName, AbilityHudShortName, AbilityDescription,
                AbilityDurationSeconds, AbilityCooldownSeconds,
                MaxHealth, MaxShield, GunDamage, GunFireInterval, MaxMissileCharges, MissileLockAcquireSeconds,
                MinSpeed, MaxThrottleSpeed, BoostMaxSpeed, Acceleration, Deceleration, BoostAcceleration,
                PitchSpeedDeg, YawSpeedDeg, RollSpeedDeg, AngularResponsiveness, RollResponsiveness, MouseTurnBankAngleDeg,
                LaserChargeSeconds, LaserMaxDurationSeconds, LaserDamagePerSecond, LaserMaxRangeMeters, HeavyAircraftJson
            ) VALUES (
                @ver, @code, @classId,
                @abKind, @abName, @abShort, @abDesc,
                @abDur, @abCd,
                @hp, @sh, @gunDmg, @gunInt, @misMax, @misLock,
                @minSpd, @maxSpd, @bstSpd, @acc, @dec, @bstAcc,
                @pitch, @yaw, @roll, @angResp, @rollResp, @bankDeg,
                @laserCharge, @laserDuration, @laserDamage, @laserRange, @heavy
            );";
        AddParam(cmd, "@ver", versionNumber);
        AddParam(cmd, "@code", s.AircraftCode);
        AddParam(cmd, "@classId", s.ClassId);
        AddParam(cmd, "@abKind", s.AbilityKind);
        AddParam(cmd, "@abName", s.AbilityName);
        AddParam(cmd, "@abShort", s.AbilityHudShortName);
        AddParam(cmd, "@abDesc", s.AbilityDescription);
        AddParam(cmd, "@abDur", s.AbilityDurationSeconds);
        AddParam(cmd, "@abCd", s.AbilityCooldownSeconds);
        AddParam(cmd, "@hp", s.MaxHealth);
        AddParam(cmd, "@sh", s.MaxShield);
        AddParam(cmd, "@gunDmg", s.GunDamage);
        AddParam(cmd, "@gunInt", s.GunFireInterval);
        AddParam(cmd, "@misMax", s.MaxMissileCharges);
        AddParam(cmd, "@misLock", s.MissileLockAcquireSeconds);
        AddParam(cmd, "@minSpd", s.MinSpeed);
        AddParam(cmd, "@maxSpd", s.MaxThrottleSpeed);
        AddParam(cmd, "@bstSpd", s.BoostMaxSpeed);
        AddParam(cmd, "@acc", s.Acceleration);
        AddParam(cmd, "@dec", s.Deceleration);
        AddParam(cmd, "@bstAcc", s.BoostAcceleration);
        AddParam(cmd, "@pitch", s.PitchSpeedDeg);
        AddParam(cmd, "@yaw", s.YawSpeedDeg);
        AddParam(cmd, "@roll", s.RollSpeedDeg);
        AddParam(cmd, "@angResp", s.AngularResponsiveness);
        AddParam(cmd, "@rollResp", s.RollResponsiveness);
        AddParam(cmd, "@bankDeg", s.MouseTurnBankAngleDeg);
        var laser = s.Laser ?? new Models.AircraftLaserStatsDto();
        AddParam(cmd, "@laserCharge", laser.ChargeSeconds);
        AddParam(cmd, "@laserDuration", laser.MaxDurationSeconds);
        AddParam(cmd, "@laserDamage", laser.DamagePerSecond);
        AddParam(cmd, "@laserRange", laser.MaxRangeMeters);
        var heavy = s.Heavy ?? SkyBattle3D.Combat.HeavyAircraftTuning.DefaultFor(s.ClassId);
        AddParam(cmd, "@heavy", heavy == null ? DBNull.Value : System.Text.Json.JsonSerializer.Serialize(heavy, SkyBattle3D.Combat.HeavyAircraftTuning.JsonOptions));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static void AddParam(DbCommand cmd, string name, object value)
    {
        DbParameter p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }
}
