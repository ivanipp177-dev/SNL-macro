using System.Collections.ObjectModel;
using System.Windows;
using MicroLab.Methods.Abstractions;

namespace MicroLab.App;

public partial class UserEditorWindow : Window
{
    private readonly AccessControlStore _store;
    private readonly AccountSummary? _account;

    public UserEditorWindow(AccessControlStore store, IReadOnlyList<IMicroscopeMethod> methods, AccountSummary? account)
    {
        InitializeComponent();
        _store = store;
        _account = account;
        DataContext = this;
        MethodPermissions = new ObservableCollection<MethodPermissionItem>(
            methods.Select(method => new MethodPermissionItem(method.Id, method.Name)));
        InitializeEditor();
    }

    public ObservableCollection<MethodPermissionItem> MethodPermissions { get; }
    public AccountSummary? SavedAccount { get; private set; }
    public AccountSummary? SelectedEnvironmentAccount { get; private set; }

    private void InitializeEditor()
    {
        if (_account is null)
        {
            Title = "Добавить пользователя";
            TitleText.Text = "Новый пользователь";
            PasswordHint.Text = "Пароль необязателен. Если он задан, будет запрашиваться при входе.";
            IdentityHint.Text = "Логин должен быть уникальным. ФИО используется в отчётах.";
            RemovePasswordCheck.Visibility = Visibility.Collapsed;
            return;
        }

        Title = "Редактировать пользователя";
        LoginBox.Text = _account.Login;
        FullNameBox.Text = _account.FullName;
        bool isUser = _account.Role == AccessRole.User;
        bool isAdmin = _account.Role == AccessRole.Admin;
        LoginBox.IsEnabled = isUser;
        FullNameBox.IsEnabled = isUser;
        PasswordBox.IsEnabled = isUser || isAdmin;
        MethodList.IsEnabled = isUser;
        SaveButton.IsEnabled = isUser || isAdmin;
        RemovePasswordCheck.Visibility = isUser && _account.HasPassword ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in MethodPermissions)
            item.IsAllowed = isUser && _account.AllowedMethodIds.Contains(item.Id, StringComparer.OrdinalIgnoreCase);

        TitleText.Text = _account.Role switch
        {
            AccessRole.Admin => "Учётная запись Admin",
            AccessRole.Demo => "Учётная запись Demo",
            _ => "Пользователь",
        };
        PasswordHint.Text = _account.Role switch
        {
            AccessRole.Admin => "У Admin пароль обязателен. Введите новый, чтобы изменить; пустое поле оставит его без изменений.",
            AccessRole.Demo => "Для Demo пароль не используется.",
            _ => _account.HasPassword
                ? "Оставьте поле пустым, чтобы сохранить текущий пароль; отметьте флажок, чтобы убрать его."
                : "Пароль не задан: пользователь входит без запроса пароля. При желании задайте пароль здесь.",
        };
        IdentityHint.Text = _account.Role switch
        {
            AccessRole.Admin => "Логин и ФИО Admin фиксированы и совпадают. Запись Admin нельзя удалить.",
            AccessRole.Demo => "Demo работает без пароля и не имеет доступа к методикам.",
            _ => "Отметьте методики, которые будут доступны этому пользователю.",
        };
        if (_account.Role is AccessRole.User or AccessRole.Demo)
            EnvironmentButton.Visibility = Visibility.Visible;
        if (_account.Role == AccessRole.Demo)
            SaveButton.Visibility = Visibility.Collapsed;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_account is null || _account.Role == AccessRole.User)
            {
                SavedAccount = _store.SaveUser(_account?.Id, LoginBox.Text, FullNameBox.Text, PasswordBox.Password,
                    MethodPermissions.Where(item => item.IsAllowed).Select(item => item.Id),
                    RemovePasswordCheck.IsChecked == true);
            }
            else if (_account.Role == AccessRole.Admin)
            {
                if (!string.IsNullOrWhiteSpace(PasswordBox.Password))
                    _store.ChangePassword(_account.Id, PasswordBox.Password);
                SavedAccount = _account;
            }
            else
            {
                return;
            }
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Права доступа", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Environment_Click(object sender, RoutedEventArgs e)
    {
        if (_account is not { Role: AccessRole.User or AccessRole.Demo }) return;
        SelectedEnvironmentAccount = _account;
        DialogResult = true;
    }
}
