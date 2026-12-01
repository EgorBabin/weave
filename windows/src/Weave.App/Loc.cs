using System.Globalization;
using System.Resources;
using System.Windows.Markup;

namespace Weave.App;

/// <summary>Localized strings (Resources/Strings*.resx). Russian or English, following the Windows UI language.</summary>
public static class Loc
{
    private static readonly ResourceManager Rm = new("Weave.App.Resources.Strings", typeof(Loc).Assembly);

    public static string Get(string key) => Rm.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);
}

/// <summary>XAML: <c>Text="{app:Loc Key}"</c>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension() { }
    public LocExtension(string key) => Key = key;

    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.Get(Key);
}
