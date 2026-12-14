using Microsoft.Win32;

namespace InvoiceSearch.Services;

/// <summary>
/// Reads the Outlook profiles of the current Windows user from the registry.
/// </summary>
public static class OutlookProfiles
{
    // Outlook 2016, 2019, 2021 and Microsoft 365 all use 16.0; 15.0 is Outlook 2013.
    private static readonly string[] s_versions = ["16.0", "15.0"];

    /// <summary>
    /// Returns the profile names, the default profile first.
    /// </summary>
    public static IReadOnlyList<string> GetProfileNames()
    {
        var defaultProfile = GetDefaultProfileName();
        var names = new List<string>();

        foreach (var version in s_versions)
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Office\{version}\Outlook\Profiles");
            if (key is not null)
                names.AddRange(key.GetSubKeyNames());
        }

        return
        [
            .. names.Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => string.Equals(n, defaultProfile, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(n => n, StringComparer.CurrentCultureIgnoreCase)
        ];
    }

    public static string? GetDefaultProfileName()
    {
        foreach (var version in s_versions)
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Office\{version}\Outlook");
            if (key?.GetValue("DefaultProfile") is string name && !string.IsNullOrWhiteSpace(name))
                return name;
        }

        return null;
    }
}
