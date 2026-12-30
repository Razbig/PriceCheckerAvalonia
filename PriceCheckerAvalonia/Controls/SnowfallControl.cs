using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PriceCheckerAvalonia.Controls;

public enum SnowflakeStyle
{
    SimpleSvg,
    Bold,
    Classic
}

public sealed class SnowfallControl : Control
{
    private const int FlakeCount = 72;
    private SnowflakeStyle _style = SnowflakeStyle.SimpleSvg;
    private bool _isSnowfallEnabled = true;
    private bool _isAttached;
    private static readonly Point[] BoldSector =
    {
        new(1, 0),
        new(0.88, 0.055),
        new(0.60, 0.055),
        new(0.82, 0.31),
        new(0.72, 0.40),
        new(0.53, 0.08),
        new(0.30, 0.17320508075688773)
    };

    private readonly List<Snowflake> _flakes = new();
    private readonly DispatcherTimer _timer = new()
    {
        Interval = TimeSpan.FromSeconds(1.0 / 60)
    };
    private readonly SolidColorBrush _simpleBrush =
        new(Color.FromRgb(56, 189, 248));
    private readonly SolidColorBrush _snowBrush =
        new(Color.FromArgb(245, 255, 255, 255));
    private readonly SolidColorBrush _outlineBrush =
        new(Color.FromArgb(230, 0, 76, 125));

    private static readonly IBrush LetterBrush = new SolidColorBrush(Color.FromRgb(243, 228, 190)).ToImmutable();
    private static readonly IBrush SealBrush = new SolidColorBrush(Color.FromRgb(150, 24, 34)).ToImmutable();
    private static readonly IPen LetterPen = new Pen(new SolidColorBrush(Color.FromRgb(176, 148, 96)), 0.07).ToImmutable();
    private static readonly Geometry LetterFlapGeometry = Geometry.Parse("M-1,-0.6 L0,0.12 L1,-0.6");
    private static readonly Geometry SparkGeometry =
        Geometry.Parse("M0,-1 L0.18,-0.18 L1,0 L0.18,0.18 L0,1 L-0.18,0.18 L-1,0 L-0.18,-0.18 Z");

    public SnowflakeStyle Style
    {
        get => _style;
        set
        {
            if (_style == value)
                return;

            _style = value;
            InvalidateVisual();
        }
    }

    public bool IsSnowfallEnabled
    {
        get => _isSnowfallEnabled;
        set
        {
            if (_isSnowfallEnabled == value)
                return;

            _isSnowfallEnabled = value;
            if (value && _isAttached)
                _timer.Start();
            else
                _timer.Stop();

            InvalidateVisual();
        }
    }

    public SnowfallControl()
    {
        IsHitTestVisible = false;
        _timer.Tick += (_, _) => UpdateSnowfall();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        if (IsSnowfallEnabled)
            _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (!IsSnowfallEnabled || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        if (this.TryFindResource("ColorSnow", out var snow) && snow is ISolidColorBrush brush)
            _simpleBrush.Color = brush.Color;

        EnsureFlakes();

        if (this.TryFindResource("SnowLetters", out var letters) && letters is true)
        {
            for (var i = 0; i < _flakes.Count; i += 2)
                DrawLetterOrSpark(context, _flakes[i], isLetter: i % 6 == 0);
            return;
        }

        foreach (var flake in _flakes)
            DrawSnowflake(context, flake);
    }

    // Тема «Гаррі Поттер»: лист із сургучною печаткою або золота іскра
    private void DrawLetterOrSpark(DrawingContext context, Snowflake flake, bool isLetter)
    {
        // Лист похитується, а не перевертається
        var angle = isLetter ? Math.Sin(flake.Rotation * 2) * 0.45 : flake.Rotation;
        var scale = flake.Radius * (isLetter ? 1.35 : 0.5);
        using var _ = context.PushTransform(
            Matrix.CreateScale(scale, scale) * Matrix.CreateRotation(angle) * Matrix.CreateTranslation(flake.X, flake.Y));

        if (!isLetter)
        {
            context.DrawGeometry(_simpleBrush, null, SparkGeometry);
            return;
        }

        context.DrawRectangle(LetterBrush, LetterPen, new Rect(-1, -0.65, 2, 1.3), 0.06, 0.06);
        context.DrawGeometry(null, LetterPen, LetterFlapGeometry);
        context.DrawEllipse(SealBrush, null, new Point(0, 0.12), 0.24, 0.24);
    }

    private void DrawSnowflake(DrawingContext context, Snowflake flake)
    {
        if (Style == SnowflakeStyle.Classic)
        {
            DrawClassicSnowflake(context, flake);
            return;
        }

        var cos = Math.Cos(flake.Rotation);
        var sin = Math.Sin(flake.Rotation);
        using (context.PushTransform(new Matrix(cos, sin, -sin, cos, flake.X, flake.Y)))
        {
            if (Style == SnowflakeStyle.Bold)
                context.DrawGeometry(_snowBrush, flake.BoldPen, flake.BoldGeometry);
            else
                context.DrawGeometry(null, flake.SimplePen, flake.SimpleGeometry);
        }
    }

    private void DrawClassicSnowflake(DrawingContext context, Snowflake flake)
    {
        var cos = Math.Cos(flake.Rotation);
        var sin = Math.Sin(flake.Rotation);
        using (context.PushTransform(new Matrix(cos, sin, -sin, cos, flake.X, flake.Y)))
        {
            context.DrawGeometry(null, flake.OutlineArmPen, flake.ArmsGeometry);
            context.DrawGeometry(null, flake.ArmPen, flake.ArmsGeometry);
            context.DrawGeometry(null, flake.OutlineBranchPen, flake.BranchesGeometry);
            context.DrawGeometry(null, flake.BranchPen, flake.BranchesGeometry);
            context.DrawEllipse(_outlineBrush, null, new Point(0, 0), flake.Radius * 0.24, flake.Radius * 0.24);
            context.DrawEllipse(_snowBrush, null, new Point(0, 0), flake.Radius * 0.13, flake.Radius * 0.13);
        }
    }

    private void EnsureFlakes()
    {
        while (_flakes.Count < FlakeCount)
        {
            var flake = new Snowflake
            {
                X = Random.Shared.NextDouble() * Bounds.Width,
                Y = Random.Shared.NextDouble() * Bounds.Height,
                Radius = 12 + Random.Shared.NextDouble() * 12,
                Speed = 24 + Random.Shared.NextDouble() * 50,
                Drift = -14 + Random.Shared.NextDouble() * 28,
                Rotation = Random.Shared.NextDouble() * Math.PI * 2,
                RotationSpeed = -0.5 + Random.Shared.NextDouble()
            };

            flake.SimplePen = new Pen(
                _simpleBrush,
                Math.Max(0.8, flake.Radius * 6.0 / 80),
                lineCap: PenLineCap.Round);
            flake.SimpleGeometry = CreateSimpleSvgSnowflakeGeometry(flake.Radius);
            flake.BoldPen = new Pen(_outlineBrush, Math.Max(0.8, flake.Radius * 0.12));
            flake.BoldGeometry = CreateBoldSnowflakeGeometry(flake.Radius);
            flake.OutlineArmPen = new Pen(_outlineBrush, Math.Max(2.8, flake.Radius * 0.44), lineCap: PenLineCap.Round);
            flake.ArmPen = new Pen(_snowBrush, Math.Max(1.2, flake.Radius * 0.2), lineCap: PenLineCap.Round);
            flake.OutlineBranchPen = new Pen(_outlineBrush, Math.Max(2, flake.Radius * 0.3), lineCap: PenLineCap.Round);
            flake.BranchPen = new Pen(_snowBrush, Math.Max(0.8, flake.Radius * 0.12), lineCap: PenLineCap.Round);
            flake.ArmsGeometry = CreateSnowflakeGeometry(flake.Radius, branches: false);
            flake.BranchesGeometry = CreateSnowflakeGeometry(flake.Radius, branches: true);
            _flakes.Add(flake);
        }
    }

    private static StreamGeometry CreateSimpleSvgSnowflakeGeometry(double radius)
    {
        var geometry = new StreamGeometry();
        using var geometryContext = geometry.Open();

        for (var arm = 0; arm < 6; arm++)
        {
            var angle = arm * Math.PI / 3;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var armEnd = RotatePoint(new Point(0, -radius), cos, sin, 1);
            var branchStart = RotatePoint(new Point(0, -radius * 45 / 80), cos, sin, 1);
            var leftBranchEnd = RotatePoint(new Point(-radius * 20 / 80, -radius * 65 / 80), cos, sin, 1);
            var rightBranchEnd = RotatePoint(new Point(radius * 20 / 80, -radius * 65 / 80), cos, sin, 1);

            geometryContext.BeginFigure(new Point(0, 0), isFilled: false);
            geometryContext.LineTo(armEnd);
            geometryContext.EndFigure(isClosed: false);

            geometryContext.BeginFigure(branchStart, isFilled: false);
            geometryContext.LineTo(leftBranchEnd);
            geometryContext.EndFigure(isClosed: false);

            geometryContext.BeginFigure(branchStart, isFilled: false);
            geometryContext.LineTo(rightBranchEnd);
            geometryContext.EndFigure(isClosed: false);
        }

        return geometry;
    }

    private static StreamGeometry CreateBoldSnowflakeGeometry(double radius)
    {
        var geometry = new StreamGeometry();
        using var geometryContext = geometry.Open();
        var points = new List<Point>(BoldSector.Length * 12);

        for (var sector = 0; sector < 6; sector++)
        {
            var angle = sector * Math.PI / 3;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);

            foreach (var point in BoldSector)
                points.Add(RotatePoint(point, cos, sin, radius));

            for (var i = BoldSector.Length - 2; i >= 0; i--)
            {
                var point = BoldSector[i];
                var reflected = new Point(
                    point.X * 0.5 + point.Y * 0.8660254037844386,
                    point.X * 0.8660254037844386 - point.Y * 0.5);
                points.Add(RotatePoint(reflected, cos, sin, radius));
            }
        }

        geometryContext.BeginFigure(points[0], isFilled: true);
        for (var i = 1; i < points.Count; i++)
            geometryContext.LineTo(points[i]);
        geometryContext.EndFigure(isClosed: true);

        return geometry;
    }

    private static Point RotatePoint(Point point, double cos, double sin, double radius)
        => new((point.X * cos - point.Y * sin) * radius,
            (point.X * sin + point.Y * cos) * radius);

    private static StreamGeometry CreateSnowflakeGeometry(double radius, bool branches)
    {
        var geometry = new StreamGeometry();
        using var geometryContext = geometry.Open();
        var branchLength = radius * 0.34;

        for (var arm = 0; arm < 6; arm++)
        {
            var angle = arm * Math.PI / 3;
            var directionX = Math.Cos(angle);
            var directionY = Math.Sin(angle);

            if (!branches)
            {
                geometryContext.BeginFigure(new Point(0, 0), isFilled: false);
                geometryContext.LineTo(new Point(directionX * radius, directionY * radius));
                geometryContext.EndFigure(isClosed: false);
                continue;
            }

            var branchPoint = new Point(
                directionX * radius * 0.58,
                directionY * radius * 0.58);

            for (var side = -1; side <= 1; side += 2)
            {
                var branchAngle = angle + side * Math.PI / 4;
                var branchEnd = new Point(
                    branchPoint.X + Math.Cos(branchAngle) * branchLength,
                    branchPoint.Y + Math.Sin(branchAngle) * branchLength);

                geometryContext.BeginFigure(branchPoint, isFilled: false);
                geometryContext.LineTo(branchEnd);
                geometryContext.EndFigure(isClosed: false);
            }
        }

        return geometry;
    }

    private void UpdateSnowfall()
    {
        if (!IsSnowfallEnabled)
            return;

        EnsureFlakes();

        var elapsed = _timer.Interval.TotalSeconds;

        foreach (var flake in _flakes)
        {
            flake.Y += flake.Speed * elapsed;
            flake.X += flake.Drift * elapsed;
            flake.Rotation += flake.RotationSpeed * elapsed;

            if (flake.Y > Bounds.Height + flake.Radius)
            {
                flake.Y = -flake.Radius;
                flake.X = Random.Shared.NextDouble() * Bounds.Width;
            }

            if (flake.X < -flake.Radius)
                flake.X = Bounds.Width + flake.Radius;
            else if (flake.X > Bounds.Width + flake.Radius)
                flake.X = -flake.Radius;
        }

        InvalidateVisual();
    }

    private sealed class Snowflake
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Radius { get; set; }
        public double Speed { get; set; }
        public double Drift { get; set; }
        public double Rotation { get; set; }
        public double RotationSpeed { get; set; }
        public Pen SimplePen { get; set; } = null!;
        public StreamGeometry SimpleGeometry { get; set; } = null!;
        public Pen BoldPen { get; set; } = null!;
        public StreamGeometry BoldGeometry { get; set; } = null!;
        public Pen OutlineArmPen { get; set; } = null!;
        public Pen ArmPen { get; set; } = null!;
        public Pen OutlineBranchPen { get; set; } = null!;
        public Pen BranchPen { get; set; } = null!;
        public StreamGeometry ArmsGeometry { get; set; } = null!;
        public StreamGeometry BranchesGeometry { get; set; } = null!;
    }
}
