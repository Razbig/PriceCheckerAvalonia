using System;
using System.Collections.Generic;
using System.Linq;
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
    public const string NewYear = "newyear";

    private static readonly Dictionary<string, (string Key, string File)[]> Images = new()
    {
        [Magic] = new[]
        {
            ("HeaderDecor", "Magic_header.png"),
            ("MainPageDecor", "Magic_main.png"),
            ("MagicTrain", "Magic_train.png"),
            ("MagicWings", "Magic_wings.png"),
            ("MagicBall", "Magic_ball.png")
        },
        [NewYear] = new[]
        {
            ("HeaderDecor", "NewYear_header.png"),
            ("MainPageDecor", "NewYear_main.png"),
            ("NewYearSleigh", "NewYear_sleigh.png")
        }
    };

    private static IResourceProvider? _current;

    public static string Normalize(string? design) => design is Santim or Magic or NewYear ? design : Kopiyka;

    public static void Apply(string? design)
    {
        if (Application.Current is not { } app)
            return;

        design = Normalize(design);
        var santim = design == Santim;
        var themeName = design switch
        {
            Santim => "Santim",
            Magic => "Magic",
            NewYear => "NewYear",
            _ => "Kopiyka"
        };
        var theme = new ResourceInclude(new Uri("avares://PriceCheckerAvalonia/App.axaml"))
        {
            Source = new Uri($"avares://PriceCheckerAvalonia/Themes/{themeName}.axaml")
        };

        // Нова тема додається до видалення старої, щоб кольори не зникали
        app.Resources.MergedDictionaries.Add(theme);
        if (_current != null)
            app.Resources.MergedDictionaries.Remove(_current);
        _current = theme;

        // Малюнки є лише в «Гаррі Поттера» й «Нового року»; фон перекриває колір із теми
        var images = Images.GetValueOrDefault(design);
        foreach (var key in Images.Values.SelectMany(list => list).Select(image => image.Key).Distinct())
        {
            var file = images?.FirstOrDefault(image => image.Key == key).File;
            if (file != null)
                app.Resources[key] = LoadImage(file);
            else
                app.Resources.Remove(key);
        }

        if (images != null)
            app.Resources["ColorMainBg"] = new ImageBrush(LoadImage($"{themeName}_background.png")) { Stretch = Stretch.UniformToFill };
        else
            app.Resources.Remove("ColorMainBg");

        app.Resources["HeaderLogo"] = LoadImage(santim ? "Santim_logo_white.png" : "Kopiyka_logo.png");
        app.Resources["ProductLogo"] = LoadImage(santim ? "Santim_logo.png" : "Kopiyka_logo.png");
        BackgroundMusic.SetDesign(design);
    }

    private static Bitmap LoadImage(string name)
    {
        using var stream = AssetLoader.Open(new Uri($"avares://PriceCheckerAvalonia/Assets/{name}"));
        return new Bitmap(stream);
    }
}
