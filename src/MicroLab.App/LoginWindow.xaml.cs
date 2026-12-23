using System.Windows;
using MicroLab.App;

namespace MicroLab.App;

public partial class LoginWindow : Window
{
    private readonly AccessControlStore _store;

    public LoginWindow(AccessControlStore store, string? defaultAccountId = null)
    {
        InitializeComponent();
        _store = store;
        var accounts = store.GetAccounts();
        AccountComboBox.ItemsSource = accounts;
        AccountComboBox.SelectedItem = accounts.FirstOrDefault(account => account.Id == defaultAccountId)
            ?? accounts.FirstOrDefault(account => account.Role == AccessRole.Demo)
            ?? accounts.FirstOrDefault(account => account.UserName == "Admin");
        Loaded += (_, _) => PasswordInput.Focus();
    }

    public AuthenticatedIdentity? Identity { get; private set; }

    private void AccountSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        bool hasAccountPassword = AccountComboBox.SelectedItem is AccountSummary { HasPassword: true };
        PasswordInput.IsEnabled = hasAccountPassword;
        if (!hasAccountPassword) PasswordInput.Clear();
        HintText.Text = AccountComboBox.SelectedItem switch
        {
            AccountSummary { Role: AccessRole.Demo } => "Демо-вход без пароля не открывает раздел «Методики».",
            AccountSummary { HasPassword: false } => "Для этой учётной записи пароль не задан; нажмите «Войти».",
            _ => "Введите пароль учётной записи.",
        };
    }

    private void PasswordChanged(object sender, RoutedEventArgs e) => LoginButton.IsEnabled = AccountComboBox.SelectedItem is not null;

    private void Login_Click(object sender, RoutedEventArgs e)
    {
        if (AccountComboBox.SelectedValue is not string accountId) return;
        Identity = _store.Authenticate(accountId, PasswordInput.Password);
        if (Identity is null)
        {
            MessageBox.Show(this, _store.LastAuthenticationFailure ?? "Неверный пользователь или пароль.",
                "Вход", MessageBoxButton.OK, MessageBoxImage.Warning);
            PasswordInput.Clear();
            PasswordInput.Focus();
            return;
        }
        if (Identity.MustChangePassword)
        {
            var change = new ChangePasswordWindow(_store, Identity.Id) { Owner = this };
            if (change.ShowDialog() != true)
            {
                Identity = null;
                return;
            }
            Identity = Identity with { MustChangePassword = false };
        }
        DialogResult = true;
    }
}
