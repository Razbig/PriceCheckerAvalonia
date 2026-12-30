using System;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace PriceCheckerAvalonia.Controls;

// Рух у темі «Новий рік»: сани летять небом, вогники гірлянд блимають.
// Сани — окремий елемент, тож перемальовується лише місце біля них, а не весь екран
public sealed class NewYearMotionControl : Canvas
{
    private const double SleighWidth = 430;
    private const double SleighTop = 212;
    private const double SleighSpeed = 170;
    private const double SleighPauseSeconds = 10;

    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _sleighTimer = new() { Interval = TimeSpan.FromSeconds(1.0 / 30) };
    private readonly DispatcherTimer _lightsTimer = new() { Interval = TimeSpan.FromSeconds(0.6) };
    private readonly TranslateTransform _sleighOffset = new();
    private readonly Image _sleigh;
    private readonly GarlandLights _lights = new() { Width = 1920, Height = 1080 };
    private bool _isAttached;

    public NewYearMotionControl()
    {
        IsHitTestVisible = false;
        IsVisible = false;
        ClipToBounds = true;
        _sleigh = new Image { Width = SleighWidth, RenderTransform = _sleighOffset };
        Children.Add(_lights);
        Children.Add(_sleigh);
        _sleighTimer.Tick += (_, _) => MoveSleigh();
        _lightsTimer.Tick += (_, _) => _lights.NextStep();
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

    // В інших темах саней немає, і таймери не працюють
    private void UpdateTheme()
    {
        var sleigh = this.TryFindResource("NewYearSleigh", out var value) ? value as Bitmap : null;
        var run = _isAttached && sleigh != null;
        _sleigh.Source = sleigh;
        if (run == _sleighTimer.IsEnabled)
            return;

        IsVisible = run;
        if (run)
        {
            _clock.Restart();
            MoveSleigh();
            _sleighTimer.Start();
            _lightsTimer.Start();
        }
        else
        {
            _clock.Stop();
            _sleighTimer.Stop();
            _lightsTimer.Stop();
        }
    }

    private void MoveSleigh()
    {
        var time = _clock.Elapsed.TotalSeconds;
        var travel = (1920 + SleighWidth) / SleighSpeed;
        var x = time % (travel + SleighPauseSeconds) * SleighSpeed - SleighWidth;
        _sleighOffset.X = Math.Min(x, 1920);
        _sleighOffset.Y = SleighTop + 9 * Math.Sin(time * 1.6);
    }

    private sealed class GarlandLights : Control
    {
        private static readonly Color[] Colors =
        {
            Color.FromRgb(255, 70, 70), Color.FromRgb(255, 205, 70), Color.FromRgb(80, 220, 130),
            Color.FromRgb(90, 180, 255), Color.FromRgb(255, 130, 210)
        };

        private static readonly IBrush[] BulbBrushes =
            Colors.Select(color => (IBrush)new SolidColorBrush(color).ToImmutable()).ToArray();

        private static readonly IBrush[] GlowBrushes = Colors.Select(color => (IBrush)new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(170, color.R, color.G, color.B), 0),
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1)
            }
        }.ToImmutable()).ToArray();

        // Лампочки на NewYear_background.png (1920x1080): X, Y, колір
        private static readonly (int X, int Y, int Color)[] Bulbs =
        {
            (148, 430, 0), (180, 442, 1), (211, 434, 2), (129, 527, 1), (163, 540, 2), (196, 541, 3),
            (230, 531, 4), (108, 633, 2), (144, 647, 3), (180, 652, 4), (215, 649, 0), (251, 638, 1),
            (95, 753, 3), (129, 765, 4), (163, 771, 0), (196, 772, 1), (230, 768, 2), (264, 758, 3),
            (84, 898, 4), (113, 907, 0), (151, 915, 1), (180, 917, 2), (208, 916, 3), (246, 911, 4),
            (275, 903, 0), (24, 193, 0), (72, 203, 1), (120, 207, 2), (168, 203, 3), (216, 193, 4),
            (264, 193, 0), (311, 203, 1), (360, 207, 2), (408, 203, 3), (456, 193, 4), (504, 193, 0),
            (551, 203, 1), (600, 207, 2), (648, 203, 3), (696, 193, 4), (744, 193, 0), (791, 203, 1),
            (840, 207, 2), (888, 203, 3), (936, 193, 4), (984, 193, 0), (1032, 203, 1), (1080, 207, 2),
            (1128, 203, 3), (1176, 193, 4), (1224, 193, 0), (1271, 203, 1), (1320, 207, 2), (1368, 203, 3),
            (1416, 193, 4), (1464, 193, 0), (1511, 203, 1), (1560, 207, 2), (1608, 203, 3), (1656, 193, 4),
            (1704, 193, 0), (1751, 203, 1), (1800, 207, 2), (1848, 203, 3), (1896, 193, 4),
        };

        private int _step;

        public void NextStep()
        {
            _step++;
            InvalidateVisual();
        }

        // Щокроку горять дві третини лампочок
        public override void Render(DrawingContext context)
        {
            for (var i = 0; i < Bulbs.Length; i++)
            {
                if ((i + _step) % 3 == 0)
                    continue;

                var (x, y, color) = Bulbs[i];
                var center = new Point(x, y);
                context.DrawEllipse(GlowBrushes[color], null, center, 22, 22);
                context.DrawEllipse(BulbBrushes[color], null, center, 5, 7);
            }
        }
    }
}
