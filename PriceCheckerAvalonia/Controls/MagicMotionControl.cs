using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace PriceCheckerAvalonia.Controls;

// Рух у темі «Гаррі Поттер»: потяг їде віадуком, золотий м'ячик літає екраном.
// Координати — у пікселях екрана 1920x1080, як у Magic_background.png
public sealed class MagicMotionControl : Control
{
    // Віадук видно між замками
    private static readonly Rect Viaduct = new(330, 0, 1260, 1080);
    private const double TrainTop = 924;
    private const double TrainSpeed = 110;
    private const double TrainPauseSeconds = 8;
    private const double FunnelX = 553;
    private const int SmokePuffs = 10;

    private static readonly IBrush SmokeBrush = new RadialGradientBrush
    {
        GradientStops =
        {
            new GradientStop(Color.FromArgb(150, 196, 190, 214), 0),
            new GradientStop(Color.FromArgb(0, 196, 190, 214), 1)
        }
    }.ToImmutable();

    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.0 / 60) };
    private bool _isAttached;
    private Bitmap? _train;
    private Bitmap? _wings;
    private Bitmap? _ball;

    public MagicMotionControl()
    {
        IsHitTestVisible = false;
        _timer.Tick += (_, _) => InvalidateVisual();
        ResourcesChanged += (_, _) => UpdateTheme();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        UpdateTheme();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        UpdateTheme();
        base.OnDetachedFromVisualTree(e);
    }

    // В інших темах малюнків немає, і таймер не працює
    private void UpdateTheme()
    {
        _train = Find("MagicTrain");
        _wings = Find("MagicWings");
        _ball = Find("MagicBall");

        var run = _isAttached && _train != null && _wings != null && _ball != null;
        if (run == _timer.IsEnabled)
            return;

        if (run)
        {
            _clock.Restart();
            _timer.Start();
        }
        else
        {
            _clock.Stop();
            _timer.Stop();
        }

        InvalidateVisual();
    }

    private Bitmap? Find(string key) => this.TryFindResource(key, out var value) ? value as Bitmap : null;

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (!_timer.IsEnabled || _train == null || _wings == null || _ball == null)
            return;

        var time = _clock.Elapsed.TotalSeconds;
        DrawTrain(context, _train, time);
        DrawBall(context, _wings, _ball, time);
    }

    private static void DrawTrain(DrawingContext context, Bitmap train, double time)
    {
        var width = train.Size.Width;
        var travel = (Viaduct.Width + width) / TrainSpeed;
        var x = Viaduct.X - width + time % (travel + TrainPauseSeconds) * TrainSpeed;

        using var _ = context.PushClip(Viaduct);

        for (var i = 0; i < SmokePuffs; i++)
        {
            var age = (time * 0.35 + (double)i / SmokePuffs) % 1;
            var radius = 10 + age * 26;
            using var opacity = context.PushOpacity(Math.Min(1, age * 8) * (1 - age));
            context.DrawEllipse(SmokeBrush, null,
                new Point(x + FunnelX - age * 330, TrainTop + 4 - age * 62), radius * 1.4, radius);
        }

        context.DrawImage(train, new Rect(new Point(x, TrainTop), train.Size));
    }

    private static void DrawBall(DrawingContext context, Bitmap wings, Bitmap ball, double time)
    {
        // Дві повільні хвилі ведуть м'ячик екраном, швидкі додають ривків
        var x = 960 + 800 * Math.Sin(time * 0.31 + 0.6) + 60 * Math.Sin(time * 1.7);
        var y = 560 + 300 * Math.Sin(time * 0.47 + 1.2) + 25 * Math.Sin(time * 2.3);
        var tilt = 0.25 * Math.Cos(time * 0.31 + 0.6);
        var flap = 0.62 + 0.38 * Math.Sin(time * 38);
        const double scale = 0.75;

        // Центр кульки на малюнку — (120, 100), крила кріпляться на висоті 93
        var place = Matrix.CreateTranslation(-120, -100) * Matrix.CreateScale(scale, scale)
                    * Matrix.CreateRotation(tilt) * Matrix.CreateTranslation(x, y);
        var flapping = Matrix.CreateTranslation(0, -93) * Matrix.CreateScale(1, flap) * Matrix.CreateTranslation(0, 93);

        using (context.PushTransform(flapping * place))
            context.DrawImage(wings, new Rect(wings.Size));
        using (context.PushTransform(place))
            context.DrawImage(ball, new Rect(ball.Size));
    }
}
