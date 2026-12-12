using System.Windows;
using System.Windows.Controls;
using KioskBrowser.Models;
using KioskBrowser.Services;

namespace KioskBrowser;

public partial class ProtectedSitesManagerWindow : Window
{
    private readonly ProtectedSitesService _service;
    private readonly List<ProtectedSite> _sites;
    private ProtectedSite? _selected;

    public ProtectedSitesManagerWindow(ProtectedSitesService service)
    {
        InitializeComponent();
        _service = service;
        _sites = service.Load();
        RefreshList();
    }

    private void RefreshList()
    {
        var query = SearchBox.Text.Trim();
        SitesList.ItemsSource = _sites.Where(s =>
            s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            s.Domain.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        SitesList.SelectedItem = _selected;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshList();

    private void SitesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SitesList.SelectedItem is not ProtectedSite site) return;
        _selected = site;
        NameBox.Text = site.Name;
        DomainBox.Text = site.Domain;
        SitePasswordBox.Clear();
        EnabledBox.IsChecked = site.Enabled;
        InfoText.Text = "اترك الرقم السري فارغاً للإبقاء على الرقم الحالي.";
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        _selected = null;
        SitesList.SelectedItem = null;
        NameBox.Clear(); DomainBox.Clear(); SitePasswordBox.Clear();
        EnabledBox.IsChecked = true;
        InfoText.Text = "أدخل اسم الموقع والنطاق والرقم السري.";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0 || !ProtectedSitesService.TryNormalizeDomain(DomainBox.Text, out var domain))
        {
            InfoText.Text = "أدخل اسماً صحيحاً ونطاقاً صالحاً.";
            return;
        }

        var duplicate = _sites.FirstOrDefault(s => s != _selected &&
            string.Equals(s.Domain, domain, StringComparison.OrdinalIgnoreCase));
        if (duplicate != null) { InfoText.Text = "هذا النطاق مسجل بالفعل."; return; }

        var password = SitePasswordBox.Password;
        if (_selected == null && password.Length == 0)
        { InfoText.Text = "يجب تعيين رقم سري للموقع الجديد."; return; }

        var site = _selected;
        if (site == null) { site = new ProtectedSite(); _sites.Add(site); }
        site.Name = name;
        site.Domain = domain;
        site.Enabled = EnabledBox.IsChecked == true;
        if (password.Length > 0) ProtectedSitesService.SetPassword(site, password);
        _service.Save(_sites);
        _selected = site;
        SitePasswordBox.Clear();
        RefreshList();
        InfoText.Text = "تم حفظ بيانات الموقع.";
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        if (Msg.Show($"حذف حماية {_selected.Domain}؟", "تأكيد", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _sites.Remove(_selected);
        _selected = null;
        _service.Save(_sites);
        New_Click(sender, e);
        RefreshList();
        InfoText.Text = "تم حذف الموقع.";
    }
}
