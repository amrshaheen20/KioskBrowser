using System.Windows;
using System.Windows.Input;

namespace KioskBrowser;

public partial class PasswordPromptWindow : Window
{
    public string EnteredPassword => PinBox.Password;
    public string PromptText { get; set; } = "أدخل الرقم السري لإغلاق المتصفح";

    public PasswordPromptWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => PinBox.Focus();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(PinBox.Password))
        {
            ErrorText.Text = "أدخل الرقم السري.";
            PinBox.Focus();
            return;
        }

        DialogResult = true;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Confirm_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }
}
