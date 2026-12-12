using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KioskBrowser;

/// <summary>Themed replacement for MessageBox (same buttons, same results).</summary>
public partial class ModernMessageWindow : Window
{
    public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;

    public ModernMessageWindow(string text, string title, MessageBoxButton buttons, MessageBoxImage icon, MessageBoxResult defaultResult)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = text;

        var (glyph, brushKey, fixedColor) = icon switch
        {
            MessageBoxImage.Warning => ("", (string?)null, "#F9AB00"),
            MessageBoxImage.Error => ("", null, "#D93025"),
            MessageBoxImage.Question => ("", "Accent", null),
            MessageBoxImage.Information => ("", "Accent", null),
            _ => ("", "Accent", null)
        };

        IconText.Text = glyph;
        IconText.Visibility = glyph.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (fixedColor != null)
            IconText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fixedColor));
        else if (brushKey != null)
            IconText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        if (glyph.Length == 0) TitleText.Margin = new Thickness(0);

        switch (buttons)
        {
            case MessageBoxButton.OK:
                AddButton("موافق", MessageBoxResult.OK, true, true);
                break;
            case MessageBoxButton.OKCancel:
                AddButton("موافق", MessageBoxResult.OK, defaultResult != MessageBoxResult.Cancel, defaultResult != MessageBoxResult.Cancel);
                AddButton("إلغاء", MessageBoxResult.Cancel, defaultResult == MessageBoxResult.Cancel, defaultResult == MessageBoxResult.Cancel, true);
                break;
            case MessageBoxButton.YesNo:
                AddButton("نعم", MessageBoxResult.Yes, defaultResult != MessageBoxResult.No, defaultResult != MessageBoxResult.No);
                AddButton("لا", MessageBoxResult.No, defaultResult == MessageBoxResult.No, defaultResult == MessageBoxResult.No);
                break;
            case MessageBoxButton.YesNoCancel:
                AddButton("نعم", MessageBoxResult.Yes, defaultResult is MessageBoxResult.Yes or MessageBoxResult.None, defaultResult is MessageBoxResult.Yes or MessageBoxResult.None);
                AddButton("لا", MessageBoxResult.No, defaultResult == MessageBoxResult.No, defaultResult == MessageBoxResult.No);
                AddButton("إلغاء", MessageBoxResult.Cancel, defaultResult == MessageBoxResult.Cancel, defaultResult == MessageBoxResult.Cancel, true);
                break;
        }

        Loaded += (_, _) =>
        {
            foreach (Button b in ButtonsPanel.Children)
                if (b.IsDefault) { b.Focus(); break; }
        };
    }

    private void AddButton(string label, MessageBoxResult result, bool primary, bool isDefault, bool isCancel = false)
    {
        var button = new Button
        {
            Content = label,
            Style = (Style)FindResource(primary ? "PrimaryButton" : "ModernButton"),
            IsDefault = isDefault,
            IsCancel = isCancel
        };
        button.Click += (_, _) =>
        {
            Result = result;
            DialogResult = true;
        };
        ButtonsPanel.Children.Add(button);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }
}
