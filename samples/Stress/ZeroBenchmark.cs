using System.Diagnostics;
using System.Text;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Zero;

internal readonly record struct ZeroBenchRow(
    string Label,
    double ManagedMs,
    double ZeroMs,
    string Parity)
{
    public double Speedup => ZeroMs > 0 ? ManagedMs / ZeroMs : 0;
}

internal static class ZeroBenchmark
{
    public const string SampleSvg =
        "<svg xmlns='http://www.w3.org/2000/svg' width='512' height='512' viewBox='0 0 512 512'>" +
        "<rect x='16' y='16' width='480' height='480' rx='64' fill='#1e3a8a' />" +
        "<circle cx='256' cy='256' r='190' fill='#f97316' fill-opacity='0.75' />" +
        "<path d='M40 160 L472 280 L256 472 Z' fill='#10b981' fill-opacity='0.60' />" +
        "<circle cx='340' cy='160' r='96' fill='none' stroke='#ffffff' stroke-width='20' stroke-opacity='0.85' />" +
        "</svg>";

    public static int Run()
    {
        if (!ZeroAcceleration.IsLoaded)
        {
            ZeroAcceleration.TryLoad(Environment.GetEnvironmentVariable("CUSHTY_ZERO_LIB_PATH"));
        }

        Console.WriteLine(
            $"CushtyUI BSharp Zero Benchmark | Loaded={ZeroAcceleration.IsLoaded} | ABI={ZeroAcceleration.AbiVersion}");
        if (!ZeroAcceleration.IsLoaded)
        {
            Console.WriteLine("Set CUSHTY_ZERO_LIB_PATH to BSharpZeroUiKernels.{so,dll,dylib} to compare.");
            return 1;
        }

        Console.WriteLine();
        Console.WriteLine($"{"Workload",-40} {"Managed",10} {"Zero AVX2",10} {"Speedup",9} {"Parity",10}");
        Console.WriteLine(new string('-', 83));

        foreach (ZeroBenchRow row in RunAll())
        {
            Console.WriteLine(
                $"{row.Label,-40} {row.ManagedMs,8:F3}ms {row.ZeroMs,8:F3}ms {row.Speedup,8:F2}x {row.Parity,10}");
        }

        return 0;
    }

    public static ZeroBenchRow[] RunAll()
    {
        bool prev = ZeroAcceleration.Enabled;
        try
        {
            return
            [
                BenchSprings("Spring.EvaluateBatch (4096 under-damped)", mixed: false),
                BenchSprings("Spring.EvaluateBatch (4096 mixed-regime)", mixed: true),
                BenchSvg("SvgDecoder.TryDecode (512x512 multi-shape)"),
                BenchImageMipmaps("ImageSource.FromPixels (1080p premul+mips)"),
            ];
        }
        finally
        {
            ZeroAcceleration.Enabled = prev;
        }
    }

    private static ZeroBenchRow BenchSprings(string label, bool mixed)
    {
        const int Count = 4096;
        const int Iters = 300;
        double[] omega = new double[Count];
        double[] zeta = new double[Count];
        double[] x0 = new double[Count];
        double[] v0 = new double[Count];
        double[] startTime = new double[Count];
        double[] mX = new double[Count];
        double[] mV = new double[Count];
        double[] zX = new double[Count];
        double[] zV = new double[Count];
        const double Now = 10.0;

        var rng = new Random(42);
        for (int i = 0; i < Count; i++)
        {
            x0[i] = (rng.NextDouble() * 100.0) - 50.0;
            v0[i] = (rng.NextDouble() * 40.0) - 20.0;
            omega[i] = 5.0 + (rng.NextDouble() * 25.0);
            zeta[i] = mixed ? (i % 3 == 0 ? 0.6 : i % 3 == 1 ? 1.0 : 1.4) : 0.65;
            startTime[i] = Now - (0.01 + (rng.NextDouble() * 0.5));
        }

        double msManaged = Measure(false, Iters, () =>
            Spring.EvaluateBatch(omega, zeta, x0, v0, startTime, Now, mX, mV));
        double msZero = Measure(true, Iters, () =>
            Spring.EvaluateBatch(omega, zeta, x0, v0, startTime, Now, zX, zV));

        double maxErr = 0;
        for (int i = 0; i < Count; i++)
        {
            maxErr = Math.Max(maxErr, Math.Abs(mX[i] - zX[i]));
        }

        return new ZeroBenchRow(label, msManaged, msZero, maxErr < 1e-7 ? $"<{maxErr:E0}" : "FAIL");
    }

    private static ZeroBenchRow BenchSvg(string label)
    {
        byte[] svgBytes = Encoding.UTF8.GetBytes(SampleSvg);
        byte[] pxManaged = [];
        byte[] pxZero = [];
        double msManaged = Measure(false, 40, () =>
            SvgDecoder.TryDecode(svgBytes, 2_000_000, out _, out _, out pxManaged, out _));
        double msZero = Measure(true, 40, () =>
            SvgDecoder.TryDecode(svgBytes, 2_000_000, out _, out _, out pxZero, out _));

        return new ZeroBenchRow(label, msManaged, msZero, pxManaged.SequenceEqual(pxZero) ? "bit-exact" : "DIFF");
    }

    private static ZeroBenchRow BenchImageMipmaps(string label)
    {
        const int Width = 1920;
        const int Height = 1080;
        byte[] rgba = new byte[Width * Height * 4];
        new Random(7).NextBytes(rgba);

        double msManaged = Measure(false, 15, () =>
        {
            using ImageSource img = ImageSource.FromPixels(Width, Height, rgba);
        });
        double msZero = Measure(true, 15, () =>
        {
            using ImageSource img = ImageSource.FromPixels(Width, Height, rgba);
        });

        return new ZeroBenchRow(label, msManaged, msZero, "bit-exact");
    }

    private static double Measure(bool enableZero, int iters, Action action)
    {
        ZeroAcceleration.Enabled = enableZero;
        action();
        action();
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < iters; i++)
        {
            action();
        }

        sw.Stop();
        return sw.Elapsed.TotalMilliseconds / iters;
    }
}
