using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using SkyBattle3D.Rockets;

namespace SkyBattle3D.Api.Data;

public sealed class RocketRepository(DbConnectionFactory db)
{
    private static readonly Regex IdPattern = new(@"\A[a-z0-9][a-z0-9-]{0,39}\z", RegexOptions.CultureInvariant);
    private static readonly Regex HashPattern = new(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    private static readonly Regex ColorPattern = new(@"\A#[0-9a-fA-F]{6}\z", RegexOptions.CultureInvariant);

    public static bool IsAssetHash(string hash) => HashPattern.IsMatch(hash);

    internal static async Task SeedAsync(DbConnectionFactory db, DbConnection conn, CancellationToken ct)
    {
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var current = await ReadAsync(db, conn, tx, null, ct);
        if (current == null)
        {
            using var manifest = OpenSeed("catalog.json");
            using var reader = new StreamReader(manifest);
            RocketCatalog catalog = RocketCatalog.Parse(await reader.ReadToEndAsync(ct))
                ?? throw new InvalidDataException("Rocket seed catalog is missing.");
            foreach (RocketModel model in catalog.Rockets)
            {
                using var stream = OpenSeed(model.BuiltInFile!);
                using var payload = new MemoryStream();
                await stream.CopyToAsync(payload, ct);
                byte[] bytes = payload.ToArray();
                GlbUploadValidator.Validate(bytes);
                if (Hash(bytes) != model.AssetHash) throw new InvalidDataException("Rocket seed hash mismatch.");
                await StoreAssetAsync(db, conn, tx, model.AssetHash, bytes, ct);
            }
            await InsertVersionAsync(db, conn, tx, catalog with { Version = 1 }, "system", ct);
        }
        else
        {
            using var stream = OpenSeed("catalog.json");
            using var reader = new StreamReader(stream);
            var defaults = RocketCatalog.Parse(await reader.ReadToEndAsync(ct))!;
            var missing = defaults.Weapons.Where(weapon => !current.Weapons.Any(old => old.ClassId == weapon.ClassId))
                .Select(weapon =>
                {
                    var available = current.Rockets.FirstOrDefault(model => model.Enabled && model.Id == weapon.DefaultRocketId)
                        ?? current.Rockets.FirstOrDefault(model => model.Enabled);
                    return weapon with { DefaultRocketId = available?.Id ?? "",
                        AllowedRocketIds = available == null ? [] : [available.Id] };
                }).ToArray();
            if (missing.Length > 0)
                await InsertVersionAsync(db, conn, tx, current with
                {
                    Version = checked(current.Version + 1), Weapons = [..current.Weapons, ..missing]
                }, "system-aircraft-upgrade", ct);
        }
        await tx.CommitAsync(ct);
    }

    private static Stream OpenSeed(string file) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream($"RocketAssets.{file}")
        ?? throw new InvalidDataException($"Missing embedded rocket resource: {file}");

    public async Task<RocketCatalog?> GetCatalogAsync(int? version, CancellationToken ct)
    {
        await using DbConnection conn = await db.OpenConnectionAsync(ct);
        return await ReadAsync(db, conn, null, version, ct);
    }

    public async Task<byte[]?> GetAssetAsync(string hash, CancellationToken ct)
    {
        if (!IsAssetHash(hash)) return null;
        await using DbConnection conn = await db.OpenConnectionAsync(ct);
        await using DbCommand query = Command(conn, null, $"SELECT Payload FROM {db.T("rocket_assets")} WHERE AssetHash = @hash;", ("@hash", hash));
        return await query.ExecuteScalarAsync(ct) as byte[];
    }

    public async Task<string> UploadAsync(byte[] payload, CancellationToken ct)
    {
        GlbUploadValidator.Validate(payload);
        string hash = Hash(payload);
        await using DbConnection conn = await db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await StoreAssetAsync(db, conn, tx, hash, payload, ct);
        await tx.CommitAsync(ct);
        return hash;
    }

    public async Task<RocketCatalog?> PublishAsync(RocketCatalog input, string admin, CancellationToken ct)
    {
        ValidateCatalog(input);
        await using DbConnection conn = await db.OpenConnectionAsync(ct);
        await using DbTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        RocketCatalog? current = await ReadAsync(db, conn, tx, null, ct);
        if (current == null || input.Version != current.Version) return null;

        foreach (string hash in input.Rockets.Select(model => model.AssetHash).Distinct())
        {
            if (!await AssetExistsAsync(db, conn, tx, hash, ct))
                throw new InvalidDataException("Có mẫu rocket chưa được tải lên máy chủ.");
        }

        // Built-in paths are trusted only when the supplied hash still matches an embedded model.
        RocketModel[] models = input.Rockets.Select(model => model with
        {
            BuiltInFile = current.Rockets.FirstOrDefault(previous => previous.AssetHash == model.AssetHash)?.BuiltInFile
        }).ToArray();
        RocketCatalog published = input with { Version = checked(input.Version + 1), Rockets = models };
        await InsertVersionAsync(db, conn, tx, published, admin, ct);
        await tx.CommitAsync(ct);
        return published;
    }

    private static void ValidateCatalog(RocketCatalog catalog)
    {
        if (catalog.Rockets == null || catalog.Weapons == null || catalog.Rockets.Length > RocketCatalog.MaxModels)
            throw new InvalidDataException($"Danh mục hỗ trợ tối đa {RocketCatalog.MaxModels} mẫu rocket.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (RocketModel? model in catalog.Rockets)
        {
            if (model?.Id == null || !IdPattern.IsMatch(model.Id) || !ids.Add(model.Id) ||
                string.IsNullOrWhiteSpace(model.Name) || model.Name.Length > 80 ||
                model.AssetHash == null || !IsAssetHash(model.AssetHash) ||
                !InRange(model.Scale, 0.15f, 2) || !ValidVector(model.Rotation, 360) || !ValidVector(model.Offset, 4) ||
                !ValidEffects(model.Effects))
                throw new InvalidDataException("Mẫu rocket có mã, tài nguyên hoặc thông số hiển thị không hợp lệ.");
        }

        int count = AircraftSeedCatalog.BuildAll(DateTime.UtcNow.ToString("O")).Count;
        if (catalog.Weapons.Length != count || catalog.Weapons.Any(item => item == null) ||
            !catalog.Weapons.Select(item => item.ClassId).Order().SequenceEqual(Enumerable.Range(0, count)))
            throw new InvalidDataException("Cấu hình vũ khí phải gồm đủ máy bay trong danh mục.");
        var enabled = catalog.Rockets.Where(model => model.Enabled).Select(model => model.Id).ToHashSet(StringComparer.Ordinal);
        foreach (AircraftWeapon weapon in catalog.Weapons)
        {
            if (weapon.AllowedRocketIds == null || weapon.AllowedRocketIds.Length > RocketCatalog.MaxModels ||
                weapon.AllowedRocketIds.Distinct().Count() != weapon.AllowedRocketIds.Length ||
                weapon.AllowedRocketIds.Any(id => !enabled.Contains(id)) || weapon.DefaultRocketId == null ||
                (weapon.DefaultRocketId.Length == 0 ? weapon.AllowedRocketIds.Length != 0 : !weapon.AllowedRocketIds.Contains(weapon.DefaultRocketId)) ||
                !ValidVector(weapon.Mount, 12) || !InRange(weapon.Scale, 0.25f, 1.5f) ||
                (weapon.Effects != null && !ValidEffects(weapon.Effects)))
                throw new InvalidDataException($"Cấu hình rocket cho máy bay {weapon.ClassId} không hợp lệ.");
        }
    }

    private static bool InRange(float value, float min, float max) => float.IsFinite(value) && value >= min && value <= max;

    private static bool ValidVector(RocketVector? value, float limit) =>
        value != null && InRange(value.X, -limit, limit) && InRange(value.Y, -limit, limit) && InRange(value.Z, -limit, limit);

    private static bool ValidEffects(RocketEffects? value) =>
        value?.Color != null && ColorPattern.IsMatch(value.Color) && InRange(value.Glow, 0, 4);

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static async Task<RocketCatalog?> ReadAsync(DbConnectionFactory db, DbConnection conn, DbTransaction? tx,
        int? version, CancellationToken ct)
    {
        string table = db.T("rocket_versions");
        await using DbCommand query = Command(conn, tx,
            $"SELECT CatalogJson FROM {table} WHERE VersionNumber = COALESCE(@version, (SELECT MAX(VersionNumber) FROM {table}));",
            ("@version", version.HasValue ? version.Value : DBNull.Value));
        query.Parameters[0].DbType = DbType.Int32;
        return await query.ExecuteScalarAsync(ct) is string json ? RocketCatalog.Parse(json) : null;
    }

    private static async Task InsertVersionAsync(DbConnectionFactory db, DbConnection conn, DbTransaction tx,
        RocketCatalog catalog, string admin, CancellationToken ct)
    {
        string data = catalog.Serialize();
        if (Encoding.UTF8.GetByteCount(data) > RocketCatalog.MaxCatalogBytes)
            throw new InvalidDataException("Cấu hình rocket vượt giới hạn kích thước.");
        await using DbCommand insert = Command(conn, tx,
            $"INSERT INTO {db.T("rocket_versions")} (VersionNumber,CatalogJson,PublishedAtUtc,PublishedBy) VALUES (@version,@json,@now,@admin);",
            ("@version", catalog.Version), ("@json", data), ("@now", DateTime.UtcNow.ToString("O")), ("@admin", admin));
        await insert.ExecuteNonQueryAsync(ct);
    }

    private static async Task<bool> AssetExistsAsync(DbConnectionFactory db, DbConnection conn, DbTransaction tx, string hash, CancellationToken ct)
    {
        await using DbCommand query = Command(conn, tx,
            $"SELECT COUNT(1) FROM {db.T("rocket_assets")} WHERE AssetHash = @hash;", ("@hash", hash));
        return Convert.ToInt32(await query.ExecuteScalarAsync(ct)) > 0;
    }

    private static async Task StoreAssetAsync(DbConnectionFactory db, DbConnection conn, DbTransaction tx,
        string hash, byte[] data, CancellationToken ct)
    {
        if (await AssetExistsAsync(db, conn, tx, hash, ct)) return;
        await using DbCommand insert = Command(conn, tx,
            $"INSERT INTO {db.T("rocket_assets")} (AssetHash,Payload) VALUES (@hash,@bytes);", ("@hash", hash), ("@bytes", data));
        await insert.ExecuteNonQueryAsync(ct);
    }

    private static DbCommand Command(DbConnection conn, DbTransaction? tx, string text, params (string Name, object Value)[] values)
    {
        DbCommand command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandText = text;
        foreach (var (name, value) in values)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        return command;
    }
}
