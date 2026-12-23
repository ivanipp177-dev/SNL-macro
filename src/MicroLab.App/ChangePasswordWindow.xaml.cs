using System.Windows;

namespace MicroLab.App;

public partial class ChangePasswordWindow : Window
{
    private readonly AccessControlStore _store;
    private readonly string _accountId;

    public ChangePasswordWindow(AccessControlStore store, string accountId)
    {
        InitializeComponent();
        _store = store;
        _accountId = accountId;
        Loaded += (_, _) => NewPassword.Focus();
    }

    private void Change_Click(object sender, RoutedEventArgs e)
    {
        if (NewPassword.Password.Length < 8)
        {
            ErrorText.Text = "Пароль должен содержать не менее 8 символов.";
            return;
        }
        if (!string.Equals(NewPassword.Password, ConfirmPassword.Password, StringComparison.Ordinal))
        {
            ErrorText.Text = "Пароли не совпадают.";
            return;
        }
        try
        {
            _store.ChangePassword(_accountId, NewPassword.Password);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
        }
    }
}
