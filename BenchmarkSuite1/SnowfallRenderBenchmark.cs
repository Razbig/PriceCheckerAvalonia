using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using BenchmarkDotNet.Attributes;
using PriceCheckerAvalonia;
using PriceCheckerAvalonia.Controls;
using Microsoft.VSDiagnostics;

[CPUUsageDiagnoser]
public class SnowfallRenderBenchmark
{
    private const int Width = 800;
    private const int Height = 600;
    private SnowfallControl _control = null !;
    private RenderTargetBitmap _target = null !;
    [GlobalSetup]
    public void Setup()
    {
        AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
        _control = new SnowfallControl();
        _control.Measure(new Size(Width, Height));
        _control.Arrange(new Rect(0, 0, Width, Height));
        _target = new RenderTargetBitmap(new PixelSize(Width, Height));
    }

    [Benchmark]
    public void RenderSnowfallFrame()
    {
        _target.Render(_control);
    }
}
