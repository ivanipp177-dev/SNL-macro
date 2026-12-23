using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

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
    // UserName is retained to migrate existing access-control.json files.
    public string UserName { get; set; } = string.Empty;
    public string Login { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    // Legacy field retained for migration from the earlier surname-only account schema.
    public string LastName { get; set; } = string.Empty;
    public AccessRole Role { get; set; }
    public string? PasswordSalt { get; set; }
    public string? PasswordHash { get; set; }
    public int PasswordIterations { get; set; }
    public List<string> AllowedMethodIds { get; set; } = [];
    public bool MustChangePassword { get; set; }
    public int FailedPasswordAttempts { get; set; }
    public DateTimeOffset? LockedUntilUtc { get; set; }
}

public sealed record AccountSummary(string Id, string Login, string FullName, AccessRole Role,
    IReadOnlyList<string> AllowedMethodIds, bool HasPassword)
{
    public string UserName => Login;
    public string LastName => FullName;
    public override string ToString() => Login;
}

public sealed record AuthenticatedIdentity(string Id, string Login, string FullName, AccessRole Role,
    IReadOnlyList<string> AllowedMethodIds, bool MustChangePassword = false)
{
    public string UserName => Login;
    public string LastName => FullName;
    public string DisplayName => FullName;
    public bool IsAdmin => Role == AccessRole.Admin;
}

/// <summary>Local account registry. Passwords are only stored as salted PBKDF2 hashes.</summary>
/// <summary>Stores only the last successfully authenticated account ID; never stores credentials.</summary>
internal static class LastLoginStore
{
    private static readonly string PathName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SNL-macro", "last-login.txt");

    public static string? Load()
    {
        try
        {
            string? value = File.Exists(PathName) ? File.ReadAllText(PathName).Trim() : null;
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static void Save(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            File.WriteAllText(PathName, accountId);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed record ReportHeaderSettings(string Organization, string Laboratory, string Contacts)
{
    public static ReportHeaderSettings Empty { get; } = new(string.Empty, string.Empty, string.Empty);
}

public sealed class AccessControlStore
{
    private const int DefaultPasswordIterations = 310_000;
    private static readonly Guid AdminId = Guid.Parse("3342948D-D5BA-44CB-B057-4C8FCF84E051");
    private static readonly Guid DemoId = Guid.Parse("3D34518D-266E-4972-B1B1-4377A14DE0B6");
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };
    private readonly object _sync = new();
    private readonly string _path;
    private readonly string _reportHeaderPath;
    private List<StoredAccount> _accounts;

    public AccessControlStore(string? path = null)
    {
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SNL-macro", "access-control.json");
        _reportHeaderPath = Path.Combine(Path.GetDirectoryName(_path)!, "report-header.json");
        _accounts = LoadAccounts();
        EnsureBuiltInAccounts();
    }

    public IReadOnlyList<AccountSummary> GetAccounts()
    {
        lock (_sync)
            return _accounts.Select(ToSummary).OrderBy(account => account.Role).ThenBy(account => account.UserName,
                StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public ReportHeaderSettings GetReportHeader()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(_reportHeaderPath)) return ReportHeaderSettings.Empty;
                return JsonSerializer.Deserialize<ReportHeaderSettings>(File.ReadAllText(_reportHeaderPath), SerializerOptions)
                    ?? ReportHeaderSettings.Empty;
            }
            catch { return ReportHeaderSettings.Empty; }
        }
    }

    public void SaveReportHeader(ReportHeaderSettings header)
    {
        ArgumentNullException.ThrowIfNull(header);
        lock (_sync)
        {
            string directory = Path.GetDirectoryName(_reportHeaderPath)!;
            Directory.CreateDirectory(directory);
            string temporaryPath = _reportHeaderPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                string json = JsonSerializer.Serialize(new ReportHeaderSettings(
                    header.Organization.Trim(), header.Laboratory.Trim(), header.Contacts.Trim()), SerializerOptions);
                File.WriteAllText(temporaryPath, json);
                File.Move(temporaryPath, _reportHeaderPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }
    }

    public string? LastAuthenticationFailure { get; private set; }

    public AuthenticatedIdentity? Authenticate(string accountId, string? password)
    {
        lock (_sync)
        {
            LastAuthenticationFailure = null;
            StoredAccount? account = _accounts.FirstOrDefault(item =>
                string.Equals(item.Id, accountId, StringComparison.OrdinalIgnoreCase));
            if (account is null) return null;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (account.LockedUntilUtc is { } lockedUntil && lockedUntil > now)
            {
                LastAuthenticationFailure = $"Вход временно заблокирован до {lockedUntil.ToLocalTime():HH:mm:ss}.";
                return null;
            }
            if (account.LockedUntilUtc is not null)
            {
                account.LockedUntilUtc = null;
                account.FailedPasswordAttempts = 0;
            }

            string suppliedPassword = password ?? string.Empty;
            bool authenticated = account.Role == AccessRole.Demo
                ? string.IsNullOrEmpty(suppliedPassword)
                : HasPassword(account)
                    ? VerifyPassword(account, suppliedPassword)
                    : string.IsNullOrEmpty(suppliedPassword);
            if (!authenticated)
            {
                account.FailedPasswordAttempts++;
                if (account.FailedPasswordAttempts >= 5)
                {
                    account.FailedPasswordAttempts = 0;
                    account.LockedUntilUtc = now.AddMinutes(15);
                    LastAuthenticationFailure = "Слишком много неверных попыток. Вход заблокирован на 15 минут.";
                }
                else
                {
                    LastAuthenticationFailure = $"Неверный пользователь или пароль. Осталось попыток: {5 - account.FailedPasswordAttempts}.";
                }
                SaveCore();
                return null;
            }

            bool changed = account.FailedPasswordAttempts != 0 || account.LockedUntilUtc is not null;
            account.FailedPasswordAttempts = 0;
            account.LockedUntilUtc = null;
            if (changed) SaveCore();
            return new AuthenticatedIdentity(account.Id, account.Login, account.FullName, account.Role,
                account.AllowedMethodIds.ToArray(), account.MustChangePassword);
        }
    }

    public AccountSummary SaveUser(string? id, string login, string fullName, string? password,
        IEnumerable<string> allowedMethodIds, bool removePassword = false)
    {
        login = login.Trim();
        fullName = fullName.Trim();
        if (string.IsNullOrWhiteSpace(login))
            throw new InvalidOperationException("Укажите логин для входа в рабочее пространство.");
        if (string.IsNullOrWhiteSpace(fullName))
            throw new InvalidOperationException("Укажите ФИО пользователя для отчётов.");
        lock (_sync)
        {
            if (_accounts.Any(item => !string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.Login, login, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Пользователь с таким логином уже существует.");

            StoredAccount? account = id is null ? null : _accounts.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (account is not null && account.Role != AccessRole.User)
                throw new InvalidOperationException("Встроенную учётную запись нельзя редактировать как обычного пользователя.");
            if (account is null)
            {
                account = new StoredAccount { Id = Guid.NewGuid().ToString("N"), Role = AccessRole.User };
                _accounts.Add(account);
            }

            account.Login = login;
            account.UserName = login;
            account.FullName = fullName;
            account.LastName = fullName;
            account.AllowedMethodIds = allowedMethodIds.Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!string.IsNullOrWhiteSpace(password))
                SetPasswordHash(account, password);
            else if (removePassword)
                ClearPassword(account);
            SaveCore();
            return ToSummary(account);
        }
    }

    public void ChangePassword(string accountId, string newPassword)
    {
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8)
            throw new InvalidOperationException("Новый пароль должен содержать не менее 8 символов.");
        lock (_sync)
        {
            StoredAccount account = _accounts.FirstOrDefault(item =>
                string.Equals(item.Id, accountId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Учётная запись не найдена.");
            if (account.Role == AccessRole.Demo)
                throw new InvalidOperationException("Для Demo пароль не используется.");
            SetPasswordHash(account, newPassword);
            account.MustChangePassword = false;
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
            foreach (StoredAccount account in _accounts)
            {
                if (string.IsNullOrWhiteSpace(account.Login))
                {
                    account.Login = account.Role switch
                    {
                        AccessRole.Admin => "Admin",
                        AccessRole.Demo => "Demo",
                        _ => account.UserName.Trim(),
                    };
                    changed = true;
                }
                if (string.IsNullOrWhiteSpace(account.FullName))
                {
                    account.FullName = account.Role switch
                    {
                        AccessRole.Admin or AccessRole.Demo => account.Login,
                        _ => !string.IsNullOrWhiteSpace(account.LastName)
                            ? account.LastName
                            : account.UserName.Trim(),
                    };
                    changed = true;
                }
                account.LastName = account.FullName;
                if (!string.Equals(account.UserName, account.Login, StringComparison.Ordinal))
                {
                    account.UserName = account.Login;
                    changed = true;
                }
            }
            if (_accounts.All(account => account.Role != AccessRole.Admin))
            {
                var admin = new StoredAccount { Id = AdminId.ToString("N"), UserName = "Admin", Login = "Admin", FullName = "Admin", LastName = "Admin", Role = AccessRole.Admin };
                SetPasswordHash(admin, "Admin");
                admin.MustChangePassword = true;
                _accounts.Add(admin);
                changed = true;
            }
            if (_accounts.All(account => account.Role != AccessRole.Demo))
            {
                _accounts.Add(new StoredAccount { Id = DemoId.ToString("N"), UserName = "Demo", Login = "Demo", FullName = "Demo", LastName = "Demo", Role = AccessRole.Demo });
                changed = true;
            }
            foreach (StoredAccount demo in _accounts.Where(account => account.Role == AccessRole.Demo))
            {
                if (demo.Login != "Demo" || demo.FullName != "Demo") changed = true;
                demo.Login = "Demo";
                demo.UserName = "Demo";
                demo.FullName = "Demo";
                demo.LastName = "Demo";
                if (HasPassword(demo)) changed = true;
                ClearPassword(demo);
            }
            foreach (StoredAccount admin in _accounts.Where(account => account.Role == AccessRole.Admin))
            {
                if (admin.Login != "Admin" || admin.FullName != "Admin") changed = true;
                admin.Login = "Admin";
                admin.UserName = "Admin";
                admin.FullName = "Admin";
                admin.LastName = "Admin";
                if (!HasPassword(admin))
                {
                    SetPasswordHash(admin, "Admin");
                    admin.MustChangePassword = true;
                    changed = true;
                }
                else if (!admin.MustChangePassword && VerifyPassword(admin, "Admin"))
                {
                    admin.MustChangePassword = true;
                    changed = true;
                }
            }
            if (changed) SaveCore();
        }
    }

    private List<StoredAccount> LoadAccounts()
    {
        try
        {
            if (!File.Exists(_path)) return [];
            List<StoredAccount>? accounts = JsonSerializer.Deserialize<List<StoredAccount>>(File.ReadAllText(_path), SerializerOptions);
            if (accounts is null || accounts.Any(account => account is null))
                throw new JsonException("Account store contains a null or invalid account entry.");
            return accounts;
        }
        catch (JsonException)
        {
            if (File.Exists(_path)) CorruptStorageBackup.Preserve(_path);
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
        new(account.Id, account.Login, account.FullName, account.Role, account.AllowedMethodIds.ToArray(), HasPassword(account));

    private static bool HasPassword(StoredAccount account) =>
        !string.IsNullOrWhiteSpace(account.PasswordSalt) && !string.IsNullOrWhiteSpace(account.PasswordHash)
        && account.PasswordIterations >= 100_000;

    private static void ClearPassword(StoredAccount account)
    {
        account.PasswordSalt = null;
        account.PasswordHash = null;
        account.PasswordIterations = 0;
    }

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
