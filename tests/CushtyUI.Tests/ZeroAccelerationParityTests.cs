using CushtyUI.Imaging.Codecs;
using System.Text;
using System.Numerics;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Scene;
using CushtyUI.Zero;

namespace CushtyUI.Tests;

/// <summary>
/// Parity and toggle tests comparing CushtyUI's pure-C# hot paths against freestanding BSharp Zero
/// (<c>BSharpZeroUiKernels</c>) when the native library is present.
/// </summary>
[NotInParallel("ZeroAccelerationToggle")]
public class ZeroAccelerationParityTests
{
    private static bool EnsureZeroLoaded()
    {
        if (ZeroAcceleration.IsLoaded)
        {
            return true;
        }

        string? envPath = Environment.GetEnvironmentVariable("CUSHTY_ZERO_LIB_PATH");
        if (!string.IsNullOrWhiteSpace(envPath) && ZeroAcceleration.TryLoad(envPath))
        {
            return true;
        }

        return ZeroAcceleration.TryLoad();
    }

    [Test]
    public async Task Toggle_DisablesAndReenablesZeroDispatchCleanly()
    {
        bool loaded = EnsureZeroLoaded();
        bool prev = ZeroAcceleration.Enabled;
        try
        {
            ZeroAcceleration.Enabled = false;
            await Assert.That(ZeroAcceleration.IsActive).IsFalse();

            ZeroAcceleration.Enabled = true;
            await Assert.That(ZeroAcceleration.IsActive).IsEqualTo(loaded);
            if (loaded)
            {
                await Assert.That(ZeroAcceleration.AbiVersion).IsEqualTo(1);
            }
        }
        finally
        {
            ZeroAcceleration.Enabled = prev;
        }
    }

    [Test]
    public async Task PathRasterizer_BitExactParity_NonZeroEvenOddAndStroke()
    {
        if (!EnsureZeroLoaded())
        {
            Skip.Test("BSharpZeroUiKernels native library not present");
        }

        VectorPath[] paths =
        [
            BuildNestedPath(FillRule.NonZero, default),
            BuildNestedPath(FillRule.EvenOdd, default),
            BuildNestedPath(FillRule.NonZero, new PathStroke(2.5f, LineCap.Round, LineJoin.Round)),
        ];

        bool prev = ZeroAcceleration.Enabled;
        try
        {
            var rasterManaged = new PathRasterizer();
            var rasterZero = new PathRasterizer();

            foreach (VectorPath path in paths)
            {
                ZeroAcceleration.Enabled = false;
                bool anyManaged = rasterManaged.Rasterize(path, 2.0f, out int lm, out int tm);
                byte[] covManaged = rasterManaged.Coverage.AsSpan(0, rasterManaged.Width * rasterManaged.Height)
                    .ToArray();

                ZeroAcceleration.Enabled = true;
                bool anyZero = rasterZero.Rasterize(path, 2.0f, out int lz, out int tz);
                byte[] covZero = rasterZero.Coverage.AsSpan(0, rasterZero.Width * rasterZero.Height).ToArray();

                await Assert.That(anyZero).IsEqualTo(anyManaged);
                await Assert.That(lz).IsEqualTo(lm);
                await Assert.That(tz).IsEqualTo(tm);
                await Assert.That(rasterZero.Width).IsEqualTo(rasterManaged.Width);
                await Assert.That(rasterZero.Height).IsEqualTo(rasterManaged.Height);
                await Assert.That(covZero.SequenceEqual(covManaged)).IsTrue();
            }
        }
        finally
        {
            ZeroAcceleration.Enabled = prev;
        }
    }

    [Test]
    public async Task ImagePremultiply_BitExactParity_AcrossOddAndWideBuffers()
    {
        if (!EnsureZeroLoaded())
        {
            Skip.Test("BSharpZeroUiKernels native library not present");
        }

        var rng = new Random(1337);
        int[] pixelCounts = [1, 3, 4, 7, 15, 16, 17, 63, 64, 1025];
        bool prev = ZeroAcceleration.Enabled;
        try
        {
            foreach (int pixels in pixelCounts)
            {
                byte[] managed = new byte[pixels * 4];
                rng.NextBytes(managed);
                // Force edge-case alphas: 0, 1, 127, 128, 254, 255
                for (int i = 0; i < Math.Min(6, pixels); i++)
                {
                    managed[(i * 4) + 3] = i switch
                    {
                        0 => 0,
                        1 => 1,
                        2 => 127,
                        3 => 128,
                        4 => 254,
                        _ => 255,
                    };
                }

                byte[] zero = (byte[])managed.Clone();

                ZeroAcceleration.Enabled = false;
                ImageSource.Premultiply(managed);

                ZeroAcceleration.Enabled = true;
                ImageSource.Premultiply(zero);

                await Assert.That(zero.SequenceEqual(managed)).IsTrue();
            }
        }
        finally
        {
            ZeroAcceleration.Enabled = prev;
        }
    }

    [Test]
    public async Task SpringEvaluateBatch_MatchesManagedAcrossAllRegimes()
    {
        if (!EnsureZeroLoaded())
        {
            Skip.Test("BSharpZeroUiKernels native library not present");
        }

        const int Count = 64;
        double[] omega = new double[Count];
        double[] zeta = new double[Count];
        double[] x0 = new double[Count];
        double[] v0 = new double[Count];
        double[] startTime = new double[Count];

        for (int i = 0; i < Count; i++)
        {
            omega[i] = 6.0 + (i * 0.5);
            zeta[i] = (i % 4) switch
            {
                0 => 0.45,
                1 => 1.0,
                2 => 1.65,
                _ => 0.9999999,
            };
            x0[i] = (i - 32) * 3.25;
            v0[i] = ((i % 7) - 3) * 12.5;
            startTime[i] = i == 0 ? 10.0 : (i * 0.01);
        }

        double[] mX = new double[Count], mV = new double[Count];
        double[] zX = new double[Count], zV = new double[Count];

        bool prev = ZeroAcceleration.Enabled;
        try
        {
            ZeroAcceleration.Enabled = false;
            Spring.EvaluateBatch(omega, zeta, x0, v0, startTime, 1.25, mX, mV);

            ZeroAcceleration.Enabled = true;
            Spring.EvaluateBatch(omega, zeta, x0, v0, startTime, 1.25, zX, zV);

            for (int i = 0; i < Count; i++)
            {
                await Assert.That(Math.Abs(zX[i] - mX[i])).IsLessThan(1e-7);
                await Assert.That(Math.Abs(zV[i] - mV[i])).IsLessThan(1e-6);
            }
        }
        finally
        {
            ZeroAcceleration.Enabled = prev;
        }
    }

    [Test]
    public async Task SceneCullOffscreen_ExactParity_DropsInvisibleOffscreenAndNaN()
    {
        if (!EnsureZeroLoaded())
        {
            Skip.Test("BSharpZeroUiKernels native library not present");
        }

        static CushtyUI.Scene.Scene BuildTestScene()
        {
            var scene = new CushtyUI.Scene.Scene();
            Add(scene, new Vector4(10, 10, 100, 50), 1f, QuadPrimitive.KindRect, 0f);      // keep
            Add(scene, new Vector4(10, 10, 100, 50), 0f, QuadPrimitive.KindRect, 0f);      // drop: opacity 0
            Add(scene, new Vector4(10, 10, 100, 50), float.NaN, QuadPrimitive.KindRect, 0f); // drop: NaN
            Add(scene, new Vector4(-200, 10, 100, 50), 1f, QuadPrimitive.KindRect, 0f);    // drop: off-left
            Add(scene, new Vector4(-200, 10, 100, 50), 1f, QuadPrimitive.KindRect, 1f);    // keep: transformed
            Add(scene, new Vector4(5000, 10, 100, 50), 1f, QuadPrimitive.KindLayer, 0f);   // keep: layer
            Add(scene, new Vector4(10, 10, 0, 50), 1f, QuadPrimitive.KindRect, 0f);        // drop: zero width
            return scene;
        }

        static void Add(CushtyUI.Scene.Scene s, Vector4 bounds, float opacity, float kind, float transform)
        {
            ref QuadPrimitive q = ref s.AddQuad();
            q.Bounds = bounds;
            q.Opacity = opacity;
            q.Kind = kind;
            q.Transform = transform;
        }

        bool prev = ZeroAcceleration.Enabled;
        try
        {
            CushtyUI.Scene.Scene managedScene = BuildTestScene();
            ZeroAcceleration.Enabled = false;
            int droppedManaged = managedScene.CullOffscreen(1920f, 1080f);

            CushtyUI.Scene.Scene zeroScene = BuildTestScene();
            ZeroAcceleration.Enabled = true;
            int droppedZero = zeroScene.CullOffscreen(1920f, 1080f);

            await Assert.That(droppedManaged).IsEqualTo(4);
            await Assert.That(droppedZero).IsEqualTo(droppedManaged);
            await Assert.That(zeroScene.QuadCount).IsEqualTo(3);
            await Assert.That(zeroScene.Quads[0].Bounds.X).IsEqualTo(managedScene.Quads[0].Bounds.X);
            await Assert.That(zeroScene.Quads[1].Transform).IsEqualTo(1f);
            await Assert.That(zeroScene.Quads[2].Kind).IsEqualTo(QuadPrimitive.KindLayer);
        }
        finally
        {
            ZeroAcceleration.Enabled = prev;
        }
    }


    [Test]
    public async Task SvgDecoder_FlatComposite_BitExactParity()
    {
        if (!EnsureZeroLoaded())
        {
            Skip.Test("BSharpZeroUiKernels native library not present");
        }

        const string Svg =
            "<svg xmlns='http://www.w3.org/2000/svg' width='128' height='128' viewBox='0 0 128 128'>" +
            "<rect x='8' y='8' width='112' height='112' rx='18' fill='#2d6cdf' />" +
            "<circle cx='64' cy='64' r='44' fill='#ff6b35' fill-opacity='0.65' />" +
            "<path d='M-10 40 L140 90 L70 140 Z' fill='#18c964' fill-opacity='0.48' />" +
            "<circle cx='92' cy='38' r='22' fill='none' stroke='#ffffff' stroke-width='6' stroke-opacity='0.85' />" +
            "</svg>";
        byte[] svgBytes = Encoding.UTF8.GetBytes(Svg);

        bool prev = ZeroAcceleration.Enabled;
        try
        {
            ZeroAcceleration.Enabled = false;
            bool okManaged = SvgDecoder.TryDecode(svgBytes, 1_000_000, out int wM, out int hM, out byte[] pxM, out _);

            ZeroAcceleration.Enabled = true;
            bool okZero = SvgDecoder.TryDecode(svgBytes, 1_000_000, out int wZ, out int hZ, out byte[] pxZ, out _);

            await Assert.That(okManaged).IsTrue();
            await Assert.That(okZero).IsTrue();
            await Assert.That(wZ).IsEqualTo(wM);
            await Assert.That(hZ).IsEqualTo(hM);
            await Assert.That(pxZ.SequenceEqual(pxM)).IsTrue();
        }
        finally
        {
            ZeroAcceleration.Enabled = prev;
        }
    }

    [Test]
    public async Task ImageSource_HalveRow_BitExactParity()
    {
        if (!EnsureZeroLoaded())
        {
            Skip.Test("BSharpZeroUiKernels native library not present");
        }

        var rng = new Random(1337);
        bool prev = ZeroAcceleration.Enabled;
        try
        {
            foreach (int srcPixels in new[] { 32, 65, 137 })
            {
                int srcBytes = srcPixels * 4;
                int dstBytes = ((srcPixels + 1) / 2) * 4;
                byte[] top = new byte[srcBytes];
                byte[] bottom = new byte[srcBytes];
                rng.NextBytes(top);
                rng.NextBytes(bottom);

                foreach (bool opaque in new[] { false, true })
                {
                    byte[] managed = new byte[dstBytes];
                    byte[] zero = new byte[dstBytes];

                    ZeroAcceleration.Enabled = false;
                    ImageSource.HalveRow(top, bottom, managed, opaque);

                    ZeroAcceleration.Enabled = true;
                    ImageSource.HalveRow(top, bottom, zero, opaque);

                    await Assert.That(zero.SequenceEqual(managed)).IsTrue();
                }
            }
        }
        finally
        {
            ZeroAcceleration.Enabled = prev;
        }
    }

    [Test]
    public async Task PngCodecHooks_ToggleAndAllFilters_BitExactParity()
    {
        if (!EnsureZeroLoaded())
        {
            Skip.Test("BSharpZeroUiKernels native library not present");
        }

        bool prev = ZeroAcceleration.Enabled;
        try
        {
            ZeroAcceleration.Enabled = false;
            await Assert.That(ZeroCodecHooks.PngUnfilterUp).IsNull();
            await Assert.That(ZeroCodecHooks.YCbCrToRgba).IsNull();

            ZeroAcceleration.Enabled = true;
            await Assert.That(ZeroCodecHooks.PngUnfilterUp).IsNotNull();
            await Assert.That(ZeroCodecHooks.PngUnfilterSub4).IsNotNull();
            await Assert.That(ZeroCodecHooks.PngUnfilterAverage4).IsNotNull();
            await Assert.That(ZeroCodecHooks.PngUnfilterPaeth4).IsNotNull();
            await Assert.That(ZeroCodecHooks.YCbCrToRgba).IsNotNull();

            var rng = new Random(404);
            int len = 133 * 4;
            byte[] src = new byte[len];
            byte[] above = new byte[len];
            rng.NextBytes(src);
            rng.NextBytes(above);

            byte[] dstZero = new byte[len];
            byte[] dstRef = new byte[len];
            for (int i = 0; i < len; i++)
            {
                dstRef[i] = (byte)(src[i] + above[i]);
            }

            await Assert.That(ZeroCodecHooks.PngUnfilterUp!(src, above, dstZero)).IsTrue();
            await Assert.That(dstZero.SequenceEqual(dstRef)).IsTrue();

            for (int i = 0; i < len; i++)
            {
                dstRef[i] = i < 4 ? src[i] : (byte)(src[i] + dstRef[i - 4]);
            }

            await Assert.That(ZeroCodecHooks.PngUnfilterSub4!(src, dstZero)).IsTrue();
            await Assert.That(dstZero.SequenceEqual(dstRef)).IsTrue();

            for (int i = 0; i < len; i++)
            {
                int left = i < 4 ? 0 : dstRef[i - 4];
                dstRef[i] = (byte)(src[i] + ((left + above[i]) >> 1));
            }

            await Assert.That(ZeroCodecHooks.PngUnfilterAverage4!(src, above, dstZero)).IsTrue();
            await Assert.That(dstZero.SequenceEqual(dstRef)).IsTrue();

            for (int i = 0; i < len; i++)
            {
                int a = i < 4 ? 0 : dstRef[i - 4];
                int b = above[i];
                int c = i < 4 ? 0 : above[i - 4];
                int p = a + b - c;
                int pa = Math.Abs(p - a);
                int pb = Math.Abs(p - b);
                int pc = Math.Abs(p - c);
                int pr = (pa <= pb && pa <= pc) ? a : (pb <= pc ? b : c);
                dstRef[i] = (byte)(src[i] + pr);
            }

            await Assert.That(ZeroCodecHooks.PngUnfilterPaeth4!(src, above, dstZero)).IsTrue();
            await Assert.That(dstZero.SequenceEqual(dstRef)).IsTrue();
        }
        finally
        {
            ZeroAcceleration.Enabled = prev;
        }
    }

    [Test]
    public async Task JpegYCbCrHook_BitExactParity()
    {
        if (!EnsureZeroLoaded())
        {
            Skip.Test("BSharpZeroUiKernels native library not present");
        }

        bool prev = ZeroAcceleration.Enabled;
        try
        {
            ZeroAcceleration.Enabled = true;
            var rng = new Random(505);
            const int Count = 137;
            byte[] y = new byte[Count];
            byte[] cb = new byte[Count];
            byte[] cr = new byte[Count];
            rng.NextBytes(y);
            rng.NextBytes(cb);
            rng.NextBytes(cr);
            byte[] expected = new byte[Count * 4];
            byte[] actual = new byte[Count * 4];

            const int RedFromCr = 5743 << 8;
            const int GreenFromCr = 2925 << 8;
            const int GreenFromCb = 1410 << 8;
            const int BlueFromCb = 7258 << 8;
            for (int i = 0; i < Count; i++)
            {
                int yy = (y[i] << 20) + (1 << 19);
                int crr = cr[i] - 128;
                int cbb = cb[i] - 128;
                expected[i * 4] = (byte)Math.Clamp((yy + (crr * RedFromCr)) >> 20, 0, 255);
                int g = (yy + (crr * -GreenFromCr) + (int)((uint)(cbb * -GreenFromCb) & 0xFFFF0000u)) >> 20;
                expected[(i * 4) + 1] = (byte)Math.Clamp(g, 0, 255);
                expected[(i * 4) + 2] = (byte)Math.Clamp((yy + (cbb * BlueFromCb)) >> 20, 0, 255);
                expected[(i * 4) + 3] = 255;
            }

            await Assert.That(ZeroCodecHooks.YCbCrToRgba!(y, cb, cr, actual)).IsTrue();
            await Assert.That(actual.SequenceEqual(expected)).IsTrue();
        }
        finally
        {
            ZeroAcceleration.Enabled = prev;
        }
    }

    private static VectorPath BuildNestedPath(FillRule fill, PathStroke stroke)
    {
        PathVerb[] verbs =
        [
            PathVerb.Move, PathVerb.Line, PathVerb.Line, PathVerb.Line, PathVerb.Close,
            PathVerb.Move, PathVerb.Cubic, PathVerb.Line, PathVerb.Close,
        ];
        Vector2[] points =
        [
            new(2f, 2f), new(30f, 2f), new(30f, 30f), new(2f, 30f),
            new(8f, 8f), new(24f, 4f), new(26f, 24f), new(18f, 24f), new(8f, 22f),
        ];
        return new VectorPath(verbs, points, new RectF(0, 0, 32, 32), fill, stroke);
    }
}
