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
