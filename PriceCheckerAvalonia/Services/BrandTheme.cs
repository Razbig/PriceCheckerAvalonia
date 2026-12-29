using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace PriceCheckerAvalonia.Services;

// Дизайн мережі: кольори з Themes/*.axaml і логотип
public static class BrandTheme
{
    public const string SettingKey = "design";
    public const string Kopiyka = "kopiyka";
    public const string Santim = "santim";
    public const string Magic = "magic";

    private static IResourceProvider? _current;

    public static string Normalize(string? design) => design is Santim or Magic ? design : Kopiyka;

    public static void Apply(string? design)
    {
        if (Application.Current is not { } app)
            return;

        design = Normalize(design);
        var santim = design == Santim;
        var themeName = santim ? "Santim" : design == Magic ? "Magic" : "Kopiyka";
        var theme = new ResourceInclude(new Uri("avares://PriceCheckerAvalonia/App.axaml"))
        {
            Source = new Uri($"avares://PriceCheckerAvalonia/Themes/{themeName}.axaml")
        };

        // Нова тема додається до видалення старої, щоб кольори не зникали
        app.Resources.MergedDictionaries.Add(theme);
        if (_current != null)
            app.Resources.MergedDictionaries.Remove(_current);
        _current = theme;

        // Малюнок перекриває колір фону з теми
        if (design == Magic)
            app.Resources["ColorMainBg"] = new ImageBrush(LoadImage("Magic_background.png")) { Stretch = Stretch.UniformToFill };
        else
            app.Resources.Remove("ColorMainBg");

        app.Resources["HeaderLogo"] = LoadImage(santim ? "Santim_logo_white.png" : "Kopiyka_logo.png");
        app.Resources["ProductLogo"] = LoadImage(santim ? "Santim_logo.png" : "Kopiyka_logo.png");
    }

    private static Bitmap LoadImage(string name)
    {
        using var stream = AssetLoader.Open(new Uri($"avares://PriceCheckerAvalonia/Assets/{name}"));
        return new Bitmap(stream);
    }
}
