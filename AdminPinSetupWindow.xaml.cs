using System.Windows;
using KioskBrowser.Services;

namespace KioskBrowser;

/// <summary>Asks for a new admin PIN twice. Used for first-run setup and for changing the PIN.</summary>
public partial class AdminPinSetupWindow : Window
{
    public string NewPin => PinBox.Password;

    public AdminPinSetupWindow(string header, string cancelText = "إلغاء")
    {
        InitializeComponent();
        HeaderText.Text = header;
        CancelButton.Content = cancelText;
        Loaded += (_, _) => PinBox.Focus();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (!AdminPinService.IsValidFormat(PinBox.Password))
        {
            ErrorText.Text = "الرقم يجب أن يتكون من 4 إلى 12 رقماً (أرقام فقط).";
            PinBox.Focus();
            return;
        }

        if (PinBox.Password != ConfirmBox.Password)
        {
            ErrorText.Text = "الرقمان غير متطابقين.";
            ConfirmBox.Clear();
            ConfirmBox.Focus();
            return;
        }

        DialogResult = true;
    }
}
