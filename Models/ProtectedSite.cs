namespace KioskBrowser.Models;

public sealed class ProtectedSite
{
    public string Name { get; set; } = "";
    public string Domain { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Salt { get; set; } = "";
    public string PasswordHash { get; set; } = "";
}
