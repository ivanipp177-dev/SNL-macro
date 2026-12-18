using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MicroLab.App;

public enum AccessRole
{
    Admin,
    User,
    Demo,
}

internal sealed class StoredAccount
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string UserName { get; set; } = string.Empty;
    public AccessRole Role { get; set; }
    public string? PasswordSalt { get; set; }
    public string? PasswordHash { get; set; }
    public int PasswordIterations { get; set; }
    public List<string> AllowedMethodIds { get; set; } = [];
}

public sealed record AccountSummary(string Id, string UserName, AccessRole Role, IReadOnlyList<string> AllowedMethodIds);

public sealed record AuthenticatedIdentity(string Id, string UserName, AccessRole Role, IReadOnlyList<string> AllowedMethodIds)
{
    public string DisplayName => UserName;
    public bool IsAdmin => Role == AccessRole.Admin;
}

/// <summary>Local account registry. Passwords are only stored as salted PBKDF2 hashes.</summary>
public sealed class AccessControlStore
{
    private const int DefaultPasswordIterations = 310_000;
    private static readonly Guid AdminId = Guid.Parse("3342948D-D5BA-44CB-B057-4C8FCF84E051");
    private static readonly Guid DemoId = Guid.Parse("3D34518D-266E-4972-B1B1-4377A14DE0B6");
    private static readonly Regex UserNamePattern = new(
        @"^[\p{L}\p{M}'’ -]+\s+[\p{L}]\.[\p{L}]\.$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };
    private readonly object _sync = new();
    private readonly string _path;
    private List<StoredAccount> _accounts;

    public AccessControlStore(string? path = null)
    {
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SNL-macro", "access-control.json");
        _accounts = LoadAccounts();
        EnsureBuiltInAccounts();
    }

    public IReadOnlyList<AccountSummary> GetAccounts()
    {
        lock (_sync)
            return _accounts.Select(ToSummary).OrderBy(account => account.Role).ThenBy(account => account.UserName,
                StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public AuthenticatedIdentity? Authenticate(string accountId, string? password)
    {
        lock (_sync)
        {
            StoredAccount? account = _accounts.FirstOrDefault(item =>
                string.Equals(item.Id, accountId, StringComparison.OrdinalIgnoreCase));
            if (account is null) return null;
            if (account.Role == AccessRole.Demo)
            {
                if (!string.IsNullOrEmpty(password)) return null;
            }
            else if (!VerifyPassword(account, password ?? string.Empty))
            {
                return null;
            }
            return new AuthenticatedIdentity(account.Id, account.UserName, account.Role, account.AllowedMethodIds.ToArray());
        }
    }

    public AccountSummary SaveUser(string? id, string userName, string? password, IEnumerable<string> allowedMethodIds)
    {
        userName = userName.Trim();
        if (!UserNamePattern.IsMatch(userName))
            throw new InvalidOperationException("Укажите пользователя в формате «Фамилия И.О.», например «Иванов И.И.».");
        lock (_sync)
        {
            if (_accounts.Any(item => !string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.UserName, userName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Пользователь с таким именем уже существует.");

            StoredAccount? account = id is null ? null : _accounts.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            bool isNew = account is null;
            if (account is not null && account.Role != AccessRole.User)
                throw new InvalidOperationException("Встроенную учётную запись нельзя редактировать как обычного пользователя.");
            if (isNew)
            {
                if (string.IsNullOrWhiteSpace(password))
                    throw new InvalidOperationException("Для нового пользователя задайте пароль.");
                account = new StoredAccount { Id = Guid.NewGuid().ToString("N"), Role = AccessRole.User };
                _accounts.Add(account);
            }

            account!.UserName = userName;
            account.AllowedMethodIds = allowedMethodIds.Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!string.IsNullOrWhiteSpace(password))
                SetPasswordHash(account, password);
            SaveCore();
            return ToSummary(account);
        }
    }

    public void ChangePassword(string accountId, string newPassword)
    {
        if (string.IsNullOrWhiteSpace(newPassword))
            throw new InvalidOperationException("Задайте непустой пароль.");
        lock (_sync)
        {
            StoredAccount account = _accounts.FirstOrDefault(item =>
                string.Equals(item.Id, accountId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Учётная запись не найдена.");
            if (account.Role == AccessRole.Demo)
                throw new InvalidOperationException("Для Demo пароль не используется.");
            SetPasswordHash(account, newPassword);
            SaveCore();
        }
    }

    public void DeleteUser(string accountId)
    {
        lock (_sync)
        {
            StoredAccount? account = _accounts.FirstOrDefault(item =>
                string.Equals(item.Id, accountId, StringComparison.OrdinalIgnoreCase));
            if (account is null) return;
            if (account.Role != AccessRole.User)
                throw new InvalidOperationException("Встроенные учётные записи удалить нельзя.");
            _accounts.Remove(account);
            SaveCore();
        }
    }

    private void EnsureBuiltInAccounts()
    {
        lock (_sync)
        {
            bool changed = false;
            if (_accounts.All(account => account.Role != AccessRole.Admin))
            {
                var admin = new StoredAccount { Id = AdminId.ToString("N"), UserName = "Admin", Role = AccessRole.Admin };
                SetPasswordHash(admin, "Admin");
                _accounts.Add(admin);
                changed = true;
            }
            if (_accounts.All(account => account.Role != AccessRole.Demo))
            {
                _accounts.Add(new StoredAccount { Id = DemoId.ToString("N"), UserName = "Demo", Role = AccessRole.Demo });
                changed = true;
            }
            if (changed) SaveCore();
        }
    }

    private List<StoredAccount> LoadAccounts()
    {
        try
        {
            if (!File.Exists(_path)) return [];
            return JsonSerializer.Deserialize<List<StoredAccount>>(File.ReadAllText(_path), SerializerOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void SaveCore()
    {
        string directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        string tempPath = _path + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(_accounts, SerializerOptions));
        File.Move(tempPath, _path, overwrite: true);
    }

    private static AccountSummary ToSummary(StoredAccount account) =>
        new(account.Id, account.UserName, account.Role, account.AllowedMethodIds.ToArray());

    private static void SetPasswordHash(StoredAccount account, string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, DefaultPasswordIterations, HashAlgorithmName.SHA256, 32);
        account.PasswordSalt = Convert.ToBase64String(salt);
        account.PasswordHash = Convert.ToBase64String(hash);
        account.PasswordIterations = DefaultPasswordIterations;
    }

    private static bool VerifyPassword(StoredAccount account, string password)
    {
        if (string.IsNullOrEmpty(account.PasswordSalt) || string.IsNullOrEmpty(account.PasswordHash) ||
            account.PasswordIterations < 100_000) return false;
        try
        {
            byte[] salt = Convert.FromBase64String(account.PasswordSalt);
            byte[] expected = Convert.FromBase64String(account.PasswordHash);
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, account.PasswordIterations,
                HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }
}
