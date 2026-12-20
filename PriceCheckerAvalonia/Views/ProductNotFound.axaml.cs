using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System;

namespace PriceCheckerAvalonia.Views;

public partial class ProductNotFound : UserControl
{
    public ProductNotFound()
    {
        InitializeComponent();
    }

    public ProductNotFound(
        string title = "����� �� ��������",
        string message = "��������� �� ��� ��� ��������� �� �����������") : this()
    {
        ErrorTitle.Text = title;
        ErrorMessage.Text = message;
    }

    public ProductNotFound(string title, string message, bool isAssistantError) : this(title, message)
    {
        if (isAssistantError)
        {
            var assistantImage = new Uri("avares://PriceCheckerAvalonia/Assets/Assistant.png");
            ErrorImage.Source = new Bitmap(AssetLoader.Open(assistantImage));
        }
    }

    private void CloseAssistant_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow mainWindow)
        {
            mainWindow.CloseErrorPopup();
        }
    }

}
