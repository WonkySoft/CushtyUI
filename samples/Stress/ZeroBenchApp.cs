using System.Diagnostics;
using System.Text;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Zero;

// Interactive GUI lab for comparing Managed C# vs BSharp Zero AVX2 kernels live in a CushtyUI window.
// Launch with: CUSHTY_ZERO_LIB_PATH=... dotnet run --project samples/Stress -c Release -- --zero-ui
public sealed partial class ZeroBenchApp : App
{
    private const int LiveSpringCount = 16_384;
    private const int VisibleBars = 32;
    private const int HistorySamples = 48;

    private readonly double[] _omega = new double[LiveSpringCount];
    private readonly double[] _zeta = new double[LiveSpringCount];
    private readonly double[] _x0 = new double[LiveSpringCount];
    private readonly double[] _v0 = new double[LiveSpringCount];
    private readonly double[] _startTime = new double[LiveSpringCount];
    private readonly double[] _outX = new double[LiveSpringCount];
    private readonly double[] _outV = new double[LiveSpringCount];
    private readonly byte[] _svgBytes = Encoding.UTF8.GetBytes(ZeroBenchmark.SampleSvg);
    private readonly double[] _frameMsHistory = new double[HistorySamples];
    private readonly bool[] _frameZeroHistory = new bool[HistorySamples];

    private int _historyCursor;
    private int _workloadIndex;
    private bool _running = true;
    private double _lastKernelMs;
    private double _emaKernelMs;
    private double _phaseStart;
    private ZeroBenchRow[] _comparison = [];

    public ZeroBenchApp()
    {
        if (!ZeroAcceleration.IsLoaded)
        {
            ZeroAcceleration.TryLoad(Environment.GetEnvironmentVariable("CUSHTY_ZERO_LIB_PATH"));
        }

        var rng = new Random(42);
        for (int i = 0; i < LiveSpringCount; i++)
        {
            _omega[i] = 6.0 + (rng.NextDouble() * 14.0);
            _zeta[i] = 0.25 + (rng.NextDouble() * 0.45);
            _x0[i] = (i % 2 == 0 ? 1.0 : -1.0) * (0.4 + (rng.NextDouble() * 0.6));
            _v0[i] = (rng.NextDouble() * 2.0) - 1.0;
            _startTime[i] = 0.0;
        }
    }

    protected override void Render()
    {
        Theme theme = Colors;
        bool zeroActive = ZeroAcceleration.IsActive;
        ColorF green = new(0.10f, 0.72f, 0.42f, 1f);
        ColorF amber = new(0.88f, 0.56f, 0.12f, 1f);

        if (_running)
        {
            StepLiveWorkload();
        }

        using (Column().Grow().Pad(20).Gap(14))
        {
            // Header + status + live controls
            using (Row().Gap(10))
            {
                using (Column().Grow().Gap(2))
                {
                    Text("BSharp Zero AVX2 Live Perf Lab");
                    string status = ZeroAcceleration.IsLoaded
                        ? $"Native library loaded (ABI v{ZeroAcceleration.AbiVersion}) — "
                          + (zeroActive ? "Zero AVX2 ACTIVE" : "Managed C# baseline")
                        : "Native library not loaded — set CUSHTY_ZERO_LIB_PATH to BSharpZeroUiKernels.{so,dll,dylib}";
                    Text(status).TextColor(ZeroAcceleration.IsLoaded ? (zeroActive ? green : amber) : theme.MutedText);
                }

                Button(
                    zeroActive ? "Zero AVX2: ON" : "Zero AVX2: OFF",
                    ToggleZeroCommand,
                    zeroActive ? ButtonKind.Primary : ButtonKind.Standard);
                Button(
                    _running ? "Pause Live" : "Resume Live",
                    ToggleRunCommand,
                    ButtonKind.Standard);
                Button("Run Side-by-Side", RunComparisonCommand, ButtonKind.Primary);
            }

            // Live workload picker + live frame-time readout
            using (Row().Gap(8))
            {
                Button(
                    "Springs (16k)",
                    SelectSpringsCommand,
                    _workloadIndex == 0 ? ButtonKind.Primary : ButtonKind.Standard);
                Button(
                    "SVG Decode (512x512)",
                    SelectSvgCommand,
                    _workloadIndex == 1 ? ButtonKind.Primary : ButtonKind.Standard);
                Button(
                    "Springs + SVG",
                    SelectCombinedCommand,
                    _workloadIndex == 2 ? ButtonKind.Primary : ButtonKind.Standard);
                Button("Re-Excite Springs", ExciteSpringsCommand, ButtonKind.Standard);
            }

            // Live telemetry card: animated spring bars + rolling frame-time sparkline
            using (Column().FillWidth().Pad(14).Gap(10).Fill(theme.Surface).Radius(10).Border(1, theme.Border))
            {
                using (Row().Gap(16))
                {
                    double fps = _emaKernelMs > 0.001 ? 1000.0 / _emaKernelMs : 0;
                    Text($"Live Kernel Time: {_lastKernelMs:F3} ms  (EMA {_emaKernelMs:F3} ms | {fps:F0} ops/s)")
                        .Grow();
                    Text(zeroActive ? "Green = Zero AVX2" : "Amber = Managed C#")
                        .TextColor(zeroActive ? green : amber);
                }

                // Rolling frame-time history bars (green when Zero ON, amber when Managed OFF)
                double maxHist = 0.05;
                for (int i = 0; i < HistorySamples; i++)
                {
                    if (_frameMsHistory[i] > maxHist)
                    {
                        maxHist = _frameMsHistory[i];
                    }
                }

                using (Row().Height(72).FillWidth().Gap(3))
                {
                    for (int i = 0; i < HistorySamples; i++)
                    {
                        int idx = (_historyCursor + i) % HistorySamples;
                        float h = (float)Math.Clamp((_frameMsHistory[idx] / maxHist) * 68.0, 2.0, 68.0);
                        ColorF barColor = _frameZeroHistory[idx] ? green : amber;
                        using (Column(id: i).Grow().Height(72))
                        {
                            Box().Height(72 - h);
                            Box().Height(h).FillWidth().Fill(barColor).Radius(2);
                        }
                    }
                }

                // Live animated spring bars driven directly by Spring.EvaluateBatch output
                using (Row().Height(54).FillWidth().Gap(4))
                {
                    for (int i = 0; i < VisibleBars; i++)
                    {
                        double norm = Math.Clamp(0.5 + (_outX[i * 17] * 0.45), 0.08, 1.0);
                        float h = (float)(norm * 50.0);
                        using (Column(id: 1000 + i).Grow().Height(54))
                        {
                            Box().Height(54 - h);
                            Box().Height(h).FillWidth().Fill(theme.Accent).Radius(3);
                        }
                    }
                }
            }

            // Side-by-side comparison bars card
            using (Column().Grow().FillWidth().Pad(14).Gap(10).Fill(theme.Surface).Radius(10).Border(1, theme.Border))
            {
                Text("Side-by-Side Comparison (Click 'Run Side-by-Side' to measure Managed vs Zero AVX2)");
                if (_comparison.Length == 0)
                {
                    Text("Toggle 'Zero AVX2: ON/OFF' above to watch the live green/amber frame-time graph jump, "
                        + "or click 'Run Side-by-Side' for exact speedup bars.")
                        .TextColor(theme.MutedText);
                }
                else
                {
                    for (int i = 0; i < _comparison.Length; i++)
                    {
                        ZeroBenchRow row = _comparison[i];
                        double scale = Math.Max(row.ManagedMs, Math.Max(row.ZeroMs, 0.001));
                        float managedW = (float)Math.Clamp((row.ManagedMs / scale) * 320.0, 6.0, 320.0);
                        float zeroW = (float)Math.Clamp((row.ZeroMs / scale) * 320.0, 6.0, 320.0);

                        using (Column(id: 2000 + i).FillWidth().Gap(4).PadY(4))
                        {
                            using (Row().Gap(12))
                            {
                                Text(row.Label).Grow();
                                Text($"{row.Speedup:F2}x faster  |  {row.Parity}").TextColor(green);
                            }

                            using (Row().Gap(8))
                            {
                                Text("Managed").Width(70).TextColor(theme.MutedText);
                                Box().Width(managedW).Height(12).Fill(amber).Radius(3);
                                Text($"{row.ManagedMs:F3} ms").TextColor(theme.MutedText);
                            }

                            using (Row().Gap(8))
                            {
                                Text("Zero AVX2").Width(70).TextColor(green);
                                Box().Width(zeroW).Height(12).Fill(green).Radius(3);
                                Text($"{row.ZeroMs:F3} ms").TextColor(green);
                            }
                        }
                    }
                }
            }
        }

        if (_running)
        {
            RenderNextFrame();
        }
    }

    private void StepLiveWorkload()
    {
        double now = Now;
        if (_phaseStart <= 0 || now - _phaseStart > 2.4)
        {
            ResetSprings(now);
        }

        var sw = Stopwatch.StartNew();
        if (_workloadIndex == 0 || _workloadIndex == 2)
        {
            Spring.EvaluateBatch(_omega, _zeta, _x0, _v0, _startTime, now, _outX, _outV);
        }

        if (_workloadIndex == 1 || _workloadIndex == 2)
        {
            SvgDecoder.TryDecode(_svgBytes, 2_000_000, out _, out _, out _, out _);
        }

        sw.Stop();
        _lastKernelMs = sw.Elapsed.TotalMilliseconds;
        _emaKernelMs = _emaKernelMs <= 0 ? _lastKernelMs : (_emaKernelMs * 0.85) + (_lastKernelMs * 0.15);
        _frameMsHistory[_historyCursor] = _lastKernelMs;
        _frameZeroHistory[_historyCursor] = ZeroAcceleration.IsActive;
        _historyCursor = (_historyCursor + 1) % HistorySamples;
    }

    private void ResetSprings(double now)
    {
        _phaseStart = now;
        for (int i = 0; i < LiveSpringCount; i++)
        {
            _startTime[i] = now;
            _x0[i] = -_x0[i];
        }
    }

    [Command]
    private void ToggleZero() => ZeroAcceleration.Enabled = !ZeroAcceleration.Enabled;

    [Command]
    private void ToggleRun() => _running = !_running;

    [Command]
    private void SelectSprings() => _workloadIndex = 0;

    [Command]
    private void SelectSvg() => _workloadIndex = 1;

    [Command]
    private void SelectCombined() => _workloadIndex = 2;

    [Command]
    private void ExciteSprings() => ResetSprings(Now);

    [Command]
    private void RunComparison()
    {
        if (ZeroAcceleration.IsLoaded)
        {
            _comparison = ZeroBenchmark.RunAll();
        }
    }
}
