using System.Windows;

namespace KioskBrowser;

public partial class WifiPasswordWindow : Window
{
    /// <summary>null = open network.</summary>
    public string? Password { get; private set; }

    public WifiPasswordWindow(string ssid)
    {
        InitializeComponent();
        HeaderText.Text = "الاتصال بالشبكة: " + ssid;
        Loaded += (_, _) => PasswordBoxControl.Focus();
    }

    private void OpenBox_Changed(object sender, RoutedEventArgs e) =>
        PasswordBoxControl.IsEnabled = OpenBox.IsChecked != true;

    private void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (OpenBox.IsChecked == true)
        {
            Password = null;
            DialogResult = true;
            return;
        }

        if (PasswordBoxControl.Password.Length < 8)
        {
            ErrorText.Text = "كلمة مرور الشبكة 8 أحرف على الأقل.";
            PasswordBoxControl.Focus();
            return;
        }

        Password = PasswordBoxControl.Password;
        DialogResult = true;
    }
}
