namespace KioskBrowser.Models;

/// <summary>One row in the address-bar suggestion dropdown.</summary>
public sealed class Suggestion
{
    public string Glyph { get; init; } = "";
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Target { get; init; } = "";
}
