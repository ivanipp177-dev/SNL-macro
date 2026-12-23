using MicroLab.App;

namespace MicroLab.Tests;

public sealed class AccessControlSecurityTests
{
    [Fact]
    public void BuiltInAdminRequiresPasswordChangeAfterDefaultCredentialsAuthenticate()
    {
        string path = NewStoragePath();
        try
        {
            var store = new AccessControlStore(path);
            AccountSummary admin = store.GetAccounts().Single(account => account.Role == AccessRole.Admin);

            AuthenticatedIdentity identity = Assert.IsType<AuthenticatedIdentity>(store.Authenticate(admin.Id, "Admin"));

            Assert.True(identity.MustChangePassword);
            store.ChangePassword(admin.Id, "secure-test-password");
            AuthenticatedIdentity changed = Assert.IsType<AuthenticatedIdentity>(
                store.Authenticate(admin.Id, "secure-test-password"));
            Assert.False(changed.MustChangePassword);
        }
        finally { DeleteStorage(path); }
    }

    [Fact]
    public void FiveFailuresPersistAndLockAccountForFifteenMinutes()
    {
        string path = NewStoragePath();
        try
        {
            var store = new AccessControlStore(path);
            AccountSummary admin = store.GetAccounts().Single(account => account.Role == AccessRole.Admin);
            for (int i = 0; i < 4; i++) Assert.Null(store.Authenticate(admin.Id, "wrong"));

            // A new store instance proves the attempt counter is persisted with the account store.
            var reopened = new AccessControlStore(path);
            Assert.Null(reopened.Authenticate(admin.Id, "wrong"));
            Assert.Null(reopened.Authenticate(admin.Id, "Admin"));
            Assert.Contains("заблокирован", reopened.LastAuthenticationFailure ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
        finally { DeleteStorage(path); }
    }

    [Fact]
    public void MalformedAccountStoreIsBackedUpWithoutOverwritingPriorBackups()
    {
        string path = NewStoragePath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{ definitely not valid json");
            var store = new AccessControlStore(path);
            Assert.Contains(store.GetAccounts(), account => account.Role == AccessRole.Admin);

            string[] backups = Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".corrupt-*.bak");
            Assert.Single(backups);
            Assert.Equal("{ definitely not valid json", File.ReadAllText(backups[0]));

            // Simulate a second damaged version and ensure the first backup remains intact.
            File.WriteAllText(path, "[broken again]");
            _ = new AccessControlStore(path);
            backups = Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".corrupt-*.bak");
            Assert.Equal(2, backups.Length);
            Assert.Contains(backups, backup => File.ReadAllText(backup) == "{ definitely not valid json");
            Assert.Contains(backups, backup => File.ReadAllText(backup) == "[broken again]");
        }
        finally { DeleteStorage(path); }
    }

    private static string NewStoragePath() => Path.Combine(Path.GetTempPath(), "nview-access-tests", Guid.NewGuid().ToString("N"), "access-control.json");

    private static void DeleteStorage(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (directory is not null && Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
