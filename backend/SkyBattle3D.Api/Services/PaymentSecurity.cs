using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SkyBattle3D.Api.Models;

namespace SkyBattle3D.Api.Services;

public sealed class PaymentSecurity
{
    private sealed record Keys(string Id, string Encryption, string Signing, string? Totp);
    private readonly string _directory;
    private readonly bool _production;
    private readonly object _gate = new();
    private Keys _keys;
    private string? _pendingTotp;
    private DateTimeOffset _pendingUntil;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public PaymentSecurity(IConfiguration configuration, IHostEnvironment environment)
    {
        _production = !environment.IsDevelopment();
        _directory = configuration["Payments:Directory"] ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "skybattle-payments");
        Directory.CreateDirectory(_directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string path = Path.Combine(_directory, "keys.json");
        if (!File.Exists(path))
        {
            var keys = new Keys(Guid.NewGuid().ToString("N"), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), null);
            using var stream = new FileStream(path, PrivateOptions());
            JsonSerializer.Serialize(stream, keys, Json);
        }
        _keys = JsonSerializer.Deserialize<Keys>(File.ReadAllText(path), Json)
            ?? throw new InvalidOperationException("Payment keys are invalid.");
        if (Convert.FromBase64String(_keys.Encryption).Length != 32 || Convert.FromBase64String(_keys.Signing).Length != 32)
            throw new InvalidOperationException("Payment keys must contain 256-bit keys.");
    }

    private static FileStreamOptions PrivateOptions()
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return options;
    }

    private static void WritePrivate<T>(string path, T value)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temporary, PrivateOptions())) JsonSerializer.Serialize(stream, value, Json);
        File.Move(temporary, path, overwrite: true);
    }

    public string KeyId => _keys.Id;
    public bool MfaEnabled { get { lock (_gate) return _keys.Totp != null; } }
    public bool MfaRequired => _production;
    public PaymentConfiguration Configuration
    {
        get
        {
            lock (_gate)
            {
                string path = Path.Combine(_directory, "recipient.json");
                return File.Exists(path)
                    ? JsonSerializer.Deserialize<PaymentConfiguration>(File.ReadAllText(path), Json)!
                    : new(false, 0, new("", "", "", ""), []);
            }
        }
    }

    public void SaveConfiguration(PaymentConfiguration next)
    {
        lock (_gate)
        {
            var old = Configuration;
            if (next.Revision != old.Revision) throw new PaymentFailure(409, "Cấu hình đã thay đổi. Hãy tải lại.");
            if (next.Enabled && _production && !MfaEnabled)
                throw new PaymentFailure(400, "Hãy bật xác thực hai bước trước khi mở nạp tiền.");
            var p = next.Payee;
            if (p == null || p.BankBin == null || p.AccountNumber == null || p.AccountName == null || p.BankName == null ||
                p.BankBin.Length != 6 || !p.BankBin.All(char.IsAsciiDigit) ||
                p.AccountNumber.Length is < 6 or > 32 || !p.AccountNumber.All(char.IsAsciiDigit) ||
                p.AccountName.Length is < 3 or > 80 || p.BankName.Length is < 2 or > 80 ||
                p.AccountName.Any(char.IsControl) || p.BankName.Any(char.IsControl))
                throw new PaymentFailure(400, "Thông tin tài khoản nhận tiền chưa hợp lệ.");
            if (next.Packs == null || next.Packs.Length is < 1 or > 20 ||
                next.Packs.Any(p => p == null || p.Id == null || p.Name == null) ||
                next.Packs.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != next.Packs.Length ||
                next.Packs.Any(p => !System.Text.RegularExpressions.Regex.IsMatch(p.Id, "^[a-zA-Z0-9_-]{1,40}$") ||
                    p.Name.Length is < 1 or > 80 || p.Name.Any(char.IsControl) ||
                    p.AmountVnd is < 1000 or > 20000000 || p.Diamonds < 1 || p.BonusDiamonds < 0 ||
                    (long)p.Diamonds + p.BonusDiamonds > 1000000))
                throw new PaymentFailure(400, "Gói nạp cần giá VNĐ và số kim cương hợp lệ.");
            WritePrivate(Path.Combine(_directory, "recipient.json"), next with { Revision = old.Revision + 1 });
        }
    }

    public string Protect(string value)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] plain = Encoding.UTF8.GetBytes(value), cipher = new byte[plain.Length], tag = new byte[16];
        using var aes = new AesGcm(Convert.FromBase64String(_keys.Encryption), 16);
        aes.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(_keys.Id));
        return Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
    }

    public string Unprotect(string value)
    {
        byte[] data = Convert.FromBase64String(value), plain = new byte[data.Length - 28];
        using var aes = new AesGcm(Convert.FromBase64String(_keys.Encryption), 16);
        aes.Decrypt(data.AsSpan(0,12), data.AsSpan(28), data.AsSpan(12,16), plain, Encoding.UTF8.GetBytes(_keys.Id));
        return Encoding.UTF8.GetString(plain);
    }

    public string Sign(string value) => Convert.ToHexStringLower(HMACSHA256.HashData(
        Convert.FromBase64String(_keys.Signing), Encoding.UTF8.GetBytes(value)));

    public void Verify(string keyId, string value, string signature)
    {
        if (keyId != _keys.Id || signature.Length != 64 ||
            !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(value)), Encoding.ASCII.GetBytes(signature)))
            throw new PaymentFailure(409, "Đơn nạp có dấu hiệu thay đổi dữ liệu. Hãy liên hệ hỗ trợ.");
    }

    public string BeginMfaEnrollment()
    {
        lock (_gate)
        {
            if (MfaEnabled) throw new PaymentFailure(409, "Xác thực hai bước đã bật.");
            _pendingTotp = Base32(RandomNumberGenerator.GetBytes(20));
            _pendingUntil = DateTimeOffset.UtcNow.AddMinutes(5);
            return _pendingTotp;
        }
    }

    public void CompleteMfaEnrollment(string code)
    {
        lock (_gate)
        {
            if (_pendingTotp == null || DateTimeOffset.UtcNow >= _pendingUntil || !CheckTotp(_pendingTotp, code))
                throw new PaymentFailure(400, "Mã xác thực không đúng hoặc yêu cầu đã hết hạn.");
            var updated = _keys with { Totp = _pendingTotp };
            WritePrivate(Path.Combine(_directory, "keys.json"), updated);
            _keys = updated;
            _pendingTotp = null;
        }
    }

    public void RequireTotp(string? code)
    {
        lock (_gate)
            if (_keys.Totp != null && !CheckTotp(_keys.Totp, code ?? ""))
                throw new PaymentFailure(403, "Mã xác thực hai bước không hợp lệ.");
    }

    private static string Base32(byte[] bytes)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var result = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (byte b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5) { bits -= 5; result.Append(alphabet[(buffer >> bits) & 31]); }
        }
        if (bits > 0) result.Append(alphabet[(buffer << (5 - bits)) & 31]);
        return result.ToString();
    }

    private static bool CheckTotp(string secret, string code)
    {
        if (code.Length != 6 || !code.All(char.IsAsciiDigit)) return false;
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (char c in secret)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8) { bits -= 8; bytes.Add((byte)(buffer >> bits)); }
        }
        long current = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        for (int skew = -1; skew <= 1; skew++)
        {
            byte[] counter = new byte[8];
            BinaryPrimitives.WriteInt64BigEndian(counter, current + skew);
            byte[] hash = HMACSHA1.HashData(bytes.ToArray(), counter);
            int offset = hash[^1] & 15;
            int number = (BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(offset, 4)) & 0x7fffffff) % 1000000;
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(code),
                Encoding.ASCII.GetBytes(number.ToString("D6", CultureInfo.InvariantCulture)))) return true;
        }
        return false;
    }
}
