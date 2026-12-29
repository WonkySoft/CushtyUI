using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CushtyUI.Imaging.Codecs;
using CushtyUI.Scene;

namespace CushtyUI.Zero;

/// <summary>
/// Runtime control for optional BSharp Zero native kernel acceleration (<c>BSharpZeroUiKernels</c>).
/// Controlled via <c>CUSHTY_ZERO_ACCEL</c> (<c>0</c>/<c>false</c>/<c>off</c> to disable) and optional
/// <c>CUSHTY_ZERO_LIB_PATH</c>. When unavailable or disabled, CushtyUI runs its pure-C# paths with zero overhead.
/// </summary>
public static class ZeroAcceleration
{
    private static volatile bool s_enabled;

    static ZeroAcceleration()
    {
        s_enabled = ParseEnvEnabled();
        if (s_enabled)
        {
            ZeroUiKernelsBridge.TryLoad(Environment.GetEnvironmentVariable("CUSHTY_ZERO_LIB_PATH"));
        }

        ZeroUiKernelsBridge.SyncCodecHooks();
    }

    /// <summary>True when the native BSharp Zero UI kernels library is loaded and ABI-verified.</summary>
    public static bool IsLoaded => ZeroUiKernelsBridge.IsLoaded;

    /// <summary>
    /// Enables or disables BSharp Zero kernel dispatch at runtime. Defaults to true unless
    /// <c>CUSHTY_ZERO_ACCEL</c> is set to <c>0</c>, <c>false</c>, or <c>off</c>.
    /// </summary>
    public static bool Enabled
    {
        get => s_enabled;
        set
        {
            s_enabled = value;
            if (value && !ZeroUiKernelsBridge.IsLoaded)
            {
                ZeroUiKernelsBridge.TryLoad(Environment.GetEnvironmentVariable("CUSHTY_ZERO_LIB_PATH"));
            }

            ZeroUiKernelsBridge.SyncCodecHooks();
        }
    }

    /// <summary>True when BSharp Zero acceleration is both enabled and loaded.</summary>
    public static bool IsActive => s_enabled && ZeroUiKernelsBridge.IsLoaded;

    /// <summary>Reported ABI version of the loaded native library, or 0 if not loaded.</summary>
    public static int AbiVersion => ZeroUiKernelsBridge.AbiVersion;

    /// <summary>Attempts to load <c>BSharpZeroUiKernels</c> from an explicit or default path.</summary>
    public static bool TryLoad(string? explicitPath = null)
    {
        bool ok = ZeroUiKernelsBridge.TryLoad(explicitPath);
        ZeroUiKernelsBridge.SyncCodecHooks();
        return ok;
    }

    private static bool ParseEnvEnabled()
    {
        string? raw = Environment.GetEnvironmentVariable("CUSHTY_ZERO_ACCEL");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        return !raw.Equals("0", StringComparison.OrdinalIgnoreCase)
            && !raw.Equals("false", StringComparison.OrdinalIgnoreCase)
            && !raw.Equals("off", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Zero-allocation unmanaged function pointer bridge to freestanding <c>BSharpZeroUiKernels</c>.
/// </summary>
internal static class ZeroUiKernelsBridge
{
    private const int ExpectedAbiVersion = 1;
    private static readonly Lock LoadGate = new();
    private static volatile bool s_loaded;
    private static volatile bool s_quadLayoutValid;
    private static int s_abiVersion;
    private static nint s_handle;

    // SAFETY: Function pointers are populated once under LoadGate after verifying ABI version == 1.
    private static unsafe delegate* unmanaged[Cdecl]<
        double*, double*, double*, double*, double*, double, int, double*, double*, int> s_springBatch;
    private static unsafe delegate* unmanaged[Cdecl]<
        float*, int, float, float, int, int, float*, int> s_pathDrawLines;
    private static unsafe delegate* unmanaged[Cdecl]<
        float*, int, int, int, int, byte*, int> s_pathSumCoverage;
    private static unsafe delegate* unmanaged[Cdecl]<byte*, byte*, byte*, int, void> s_pngUp;
    private static unsafe delegate* unmanaged[Cdecl]<byte*, byte*, int, void> s_pngSub4;
    private static unsafe delegate* unmanaged[Cdecl]<byte*, byte*, byte*, int, void> s_pngAvg4;
    private static unsafe delegate* unmanaged[Cdecl]<byte*, byte*, byte*, int, void> s_pngPaeth4;
    private static unsafe delegate* unmanaged[Cdecl]<byte*, byte*, int, void> s_rgbaPremultiply;
    private static unsafe delegate* unmanaged[Cdecl]<byte*, int, float, float, byte*, int> s_quadCull;
    private static unsafe delegate* unmanaged[Cdecl]<
        byte*, int, byte*, int, int, int, byte, byte, byte, float, void> s_svgCompositeFlat;
    private static unsafe delegate* unmanaged[Cdecl]<byte*, byte*, byte*, int, int, void> s_halveRowRgba;
    private static unsafe delegate* unmanaged[Cdecl]<byte*, byte*, byte*, byte*, int, void> s_ycbcrToRgba;

    internal static void SyncCodecHooks()
    {
        if (IsActive)
        {
            ZeroCodecHooks.PngUnfilterUp = TryPngUnfilterUp;
            ZeroCodecHooks.PngUnfilterSub4 = TryPngUnfilterSub4;
            ZeroCodecHooks.PngUnfilterAverage4 = TryPngUnfilterAvg4;
            ZeroCodecHooks.PngUnfilterPaeth4 = TryPngUnfilterPaeth4;
            unsafe
            {
                ZeroCodecHooks.YCbCrToRgba = s_ycbcrToRgba != null ? TryYCbCrToRgba : null;
            }
        }
        else
        {
            ZeroCodecHooks.PngUnfilterUp = null;
            ZeroCodecHooks.PngUnfilterSub4 = null;
            ZeroCodecHooks.PngUnfilterAverage4 = null;
            ZeroCodecHooks.PngUnfilterPaeth4 = null;
            ZeroCodecHooks.YCbCrToRgba = null;
        }
    }

    public static bool IsLoaded => s_loaded;
    public static int AbiVersion => s_abiVersion;
    public static bool IsActive => ZeroAcceleration.IsActive;

    public static bool TryLoad(string? explicitPath)
    {
        if (s_loaded)
        {
            return true;
        }

        lock (LoadGate)
        {
            if (s_loaded)
            {
                return true;
            }

            nint handle = LoadNativeHandle(explicitPath);
            if (handle == 0)
            {
                return false;
            }

            if (!BindExports(handle))
            {
                NativeLibrary.Free(handle);
                return false;
            }

            s_handle = handle;
            s_quadLayoutValid = VerifyQuadLayout();
            s_loaded = true;
            return true;
        }
    }

    private static nint LoadNativeHandle(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && NativeLibrary.TryLoad(explicitPath, out nint direct))
        {
            return direct;
        }

        string fileName = OperatingSystem.IsWindows()
            ? "BSharpZeroUiKernels.dll"
            : OperatingSystem.IsMacOS()
                ? "BSharpZeroUiKernels.dylib"
                : "BSharpZeroUiKernels.so";

        string baseCandidate = Path.Combine(AppContext.BaseDirectory, fileName);
        if (File.Exists(baseCandidate) && NativeLibrary.TryLoad(baseCandidate, out nint local))
        {
            return local;
        }

        if (NativeLibrary.TryLoad("BSharpZeroUiKernels", typeof(ZeroUiKernelsBridge).Assembly, null, out nint resolved))
        {
            return resolved;
        }

        return 0;
    }

    private static bool BindExports(nint handle)
    {
        if (!NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_abi_version", out nint pAbi)
            || !NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_spring_eval_batch", out nint pSpringBatch)
            || !NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_path_draw_lines", out nint pPathDraw)
            || !NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_path_sum_coverage", out nint pPathSum)
            || !NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_png_unfilter_up", out nint pPngUp)
            || !NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_png_unfilter_sub4", out nint pPngSub4)
            || !NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_png_unfilter_avg4", out nint pPngAvg4)
            || !NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_png_unfilter_paeth4", out nint pPngPaeth4)
            || !NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_rgba_premultiply", out nint pPremul)
            || !NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_quad_cull", out nint pQuadCull))
        {
            return false;
        }

        // SAFETY: All symbols verified present in handle; ABI version checked before publishing function pointers.
        unsafe
        {
            var abiFn = (delegate* unmanaged[Cdecl]<int>)pAbi;
            int version = abiFn();
            if (version != ExpectedAbiVersion)
            {
                return false;
            }

            s_abiVersion = version;
            s_springBatch = (delegate* unmanaged[Cdecl]<
                double*, double*, double*, double*, double*, double, int, double*, double*, int>)pSpringBatch;
            s_pathDrawLines = (delegate* unmanaged[Cdecl]<
                float*, int, float, float, int, int, float*, int>)pPathDraw;
            s_pathSumCoverage = (delegate* unmanaged[Cdecl]<
                float*, int, int, int, int, byte*, int>)pPathSum;
            s_pngUp = (delegate* unmanaged[Cdecl]<byte*, byte*, byte*, int, void>)pPngUp;
            s_pngSub4 = (delegate* unmanaged[Cdecl]<byte*, byte*, int, void>)pPngSub4;
            s_pngAvg4 = (delegate* unmanaged[Cdecl]<byte*, byte*, byte*, int, void>)pPngAvg4;
            s_pngPaeth4 = (delegate* unmanaged[Cdecl]<byte*, byte*, byte*, int, void>)pPngPaeth4;
            s_rgbaPremultiply = (delegate* unmanaged[Cdecl]<byte*, byte*, int, void>)pPremul;
            s_quadCull = (delegate* unmanaged[Cdecl]<byte*, int, float, float, byte*, int>)pQuadCull;

            // Optional extended AVX2 kernels (safe to omit if loading an older ABI v1 binary).
            if (NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_svg_composite_flat", out nint pSvgComp))
            {
                s_svgCompositeFlat = (delegate* unmanaged[Cdecl]<
                    byte*, int, byte*, int, int, int, byte, byte, byte, float, void>)pSvgComp;
            }

            if (NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_halve_row_rgba", out nint pHalveRow))
            {
                s_halveRowRgba = (delegate* unmanaged[Cdecl]<byte*, byte*, byte*, int, int, void>)pHalveRow;
            }

            if (NativeLibrary.TryGetExport(handle, "bsharp_zero_ui_ycbcr_to_rgba", out nint pYcbcr))
            {
                s_ycbcrToRgba = (delegate* unmanaged[Cdecl]<byte*, byte*, byte*, byte*, int, void>)pYcbcr;
            }

            return true;
        }
    }

    private static bool VerifyQuadLayout()
    {
        if (Unsafe.SizeOf<QuadPrimitive>() != 128)
        {
            return false;
        }

        QuadPrimitive q = default;
        ref byte origin = ref Unsafe.As<QuadPrimitive, byte>(ref q);
        nint offBounds = Unsafe.ByteOffset(ref origin, ref Unsafe.As<Vector4, byte>(ref q.Bounds));
        nint offOpacity = Unsafe.ByteOffset(ref origin, ref Unsafe.As<float, byte>(ref q.Opacity));
        nint offKind = Unsafe.ByteOffset(ref origin, ref Unsafe.As<float, byte>(ref q.Kind));
        nint offTransform = Unsafe.ByteOffset(ref origin, ref Unsafe.As<float, byte>(ref q.Transform));
        return offBounds == 0 && offOpacity == 84 && offKind == 88 && offTransform == 96;
    }

    public static bool TrySpringEvaluateBatch(
        ReadOnlySpan<double> omega,
        ReadOnlySpan<double> zeta,
        ReadOnlySpan<double> x0,
        ReadOnlySpan<double> v0,
        ReadOnlySpan<double> startTime,
        double now,
        Span<double> outX,
        Span<double> outVelocity)
    {
        if (!IsActive)
        {
            return false;
        }

        int count = omega.Length;
        if (count == 0)
        {
            return true;
        }

        if (zeta.Length < count || x0.Length < count || v0.Length < count
            || startTime.Length < count || outX.Length < count || outVelocity.Length < count)
        {
            return false;
        }

        // SAFETY: Spans are pinned for the duration of the native call and lengths >= count are verified above.
        unsafe
        {
            fixed (double* pW = omega, pZ = zeta, pX0 = x0, pV0 = v0, pStart = startTime)
            fixed (double* pOutX = outX, pOutV = outVelocity)
            {
                return s_springBatch(pW, pZ, pX0, pV0, pStart, now, count, pOutX, pOutV) == count;
            }
        }
    }

    public static bool TryPathDrawAndSum(
        Vector2[] lines,
        int lineCount,
        float shiftX,
        float shiftY,
        int width,
        int height,
        int stride,
        float[] acc,
        bool evenOdd,
        byte[] coverage,
        out bool any)
    {
        any = false;
        if (!IsActive || lineCount <= 0 || width <= 0 || height <= 0 || stride < width + 2)
        {
            return false;
        }

        long accNeeded = ((long)stride * height) + 2;
        long covNeeded = (long)width * height;
        if (lines.Length < lineCount * 2 || acc.Length < accNeeded || coverage.Length < covNeeded)
        {
            return false;
        }

        // SAFETY: Vector2 is two sequential floats (x, y); arrays are pinned and bounds verified above.
        unsafe
        {
            fixed (Vector2* pLines = lines)
            fixed (float* pAcc = acc)
            fixed (byte* pCov = coverage)
            {
                int drawn = s_pathDrawLines((float*)pLines, lineCount, shiftX, shiftY, height, stride, pAcc);
                if (drawn != lineCount)
                {
                    return false;
                }

                any = s_pathSumCoverage(pAcc, width, height, stride, evenOdd ? 1 : 0, pCov) != 0;
                return true;
            }
        }
    }

    public static bool TryRgbaPremultiply(Span<byte> pixels)
    {
        if (!IsActive || pixels.Length < 4)
        {
            return false;
        }

        int pixelCount = pixels.Length / 4;
        // SAFETY: Pinned span has at least 4 * pixelCount bytes; kernel supports in-place src == dst.
        unsafe
        {
            fixed (byte* p = pixels)
            {
                s_rgbaPremultiply(p, p, pixelCount);
            }
        }

        return true;
    }

    public static bool TryQuadCullCompact(
        Span<QuadPrimitive> quads,
        float viewportWidth,
        float viewportHeight,
        out int keptCount)
    {
        keptCount = quads.Length;
        if (!IsActive || !s_quadLayoutValid || quads.IsEmpty || viewportWidth <= 0f || viewportHeight <= 0f)
        {
            return false;
        }

        // SAFETY: QuadPrimitive layout verified 128 bytes with exact field offsets; kernel supports in-place.
        unsafe
        {
            fixed (QuadPrimitive* p = quads)
            {
                keptCount = s_quadCull((byte*)p, quads.Length, viewportWidth, viewportHeight, (byte*)p);
            }
        }

        return true;
    }

    public static bool TryPngUnfilterUp(ReadOnlySpan<byte> src, ReadOnlySpan<byte> above, Span<byte> dst)
    {
        if (!IsActive || src.Length == 0 || above.Length < src.Length || dst.Length < src.Length)
        {
            return false;
        }

        // SAFETY: Pinned spans verified >= src.Length bytes.
        unsafe
        {
            fixed (byte* pSrc = src, pAbove = above, pDst = dst)
            {
                s_pngUp(pSrc, pAbove, pDst, src.Length);
            }
        }

        return true;
    }

    public static bool TryPngUnfilterSub4(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        if (!IsActive || src.Length == 0 || dst.Length < src.Length)
        {
            return false;
        }

        // SAFETY: Pinned spans verified >= src.Length bytes.
        unsafe
        {
            fixed (byte* pSrc = src, pDst = dst)
            {
                s_pngSub4(pSrc, pDst, src.Length);
            }
        }

        return true;
    }

    public static bool TryPngUnfilterAvg4(ReadOnlySpan<byte> src, ReadOnlySpan<byte> above, Span<byte> dst)
    {
        if (!IsActive || src.Length == 0 || above.Length < src.Length || dst.Length < src.Length)
        {
            return false;
        }

        // SAFETY: Pinned spans verified >= src.Length bytes.
        unsafe
        {
            fixed (byte* pSrc = src, pAbove = above, pDst = dst)
            {
                s_pngAvg4(pSrc, pAbove, pDst, src.Length);
            }
        }

        return true;
    }

    public static bool TryPngUnfilterPaeth4(ReadOnlySpan<byte> src, ReadOnlySpan<byte> above, Span<byte> dst)
    {
        if (!IsActive || src.Length == 0 || above.Length < src.Length || dst.Length < src.Length)
        {
            return false;
        }

        // SAFETY: Pinned spans verified >= src.Length bytes.
        unsafe
        {
            fixed (byte* pSrc = src, pAbove = above, pDst = dst)
            {
                s_pngPaeth4(pSrc, pAbove, pDst, src.Length);
            }
        }

        return true;
    }

    public static bool TrySvgCompositeFlat(
        ReadOnlySpan<byte> coverage,
        int covStride,
        Span<byte> dstRgba,
        int dstStrideBytes,
        int width,
        int height,
        byte red,
        byte green,
        byte blue,
        float flatAlpha)
    {
        if (!IsActive || width <= 0 || height <= 0 || covStride < width || dstStrideBytes < width * 4)
        {
            return false;
        }

        long requiredCov = ((long)(height - 1) * covStride) + width;
        long requiredDst = ((long)(height - 1) * dstStrideBytes) + ((long)width * 4);
        if (coverage.Length < requiredCov || dstRgba.Length < requiredDst)
        {
            return false;
        }

        // SAFETY: Spans are pinned and verified to cover all [0..height) rows and [0..width) pixels.
        unsafe
        {
            if (s_svgCompositeFlat == null)
            {
                return false;
            }

            fixed (byte* pCov = coverage, pDst = dstRgba)
            {
                s_svgCompositeFlat(pCov, covStride, pDst, dstStrideBytes, width, height, red, green, blue, flatAlpha);
            }
        }

        return true;
    }

    public static bool TryHalveRowRgba(
        ReadOnlySpan<byte> top,
        ReadOnlySpan<byte> bottom,
        Span<byte> dst,
        bool opaque)
    {
        if (!IsActive || top.Length < 4 || (top.Length & 3) != 0 || bottom.Length < top.Length)
        {
            return false;
        }

        int dstRequired = (((top.Length / 4) + 1) / 2) * 4;
        if (dst.Length < dstRequired)
        {
            return false;
        }

        // SAFETY: Spans are pinned and verified for top/bottom length >= srcBytes and dst >= dstRequired.
        unsafe
        {
            if (s_halveRowRgba == null)
            {
                return false;
            }

            fixed (byte* pTop = top, pBot = bottom, pDst = dst)
            {
                s_halveRowRgba(pTop, pBot, pDst, top.Length, opaque ? 1 : 0);
            }
        }

        return true;
    }

    public static bool TryYCbCrToRgba(
        ReadOnlySpan<byte> yPlane,
        ReadOnlySpan<byte> cbPlane,
        ReadOnlySpan<byte> crPlane,
        Span<byte> dstRgba)
    {
        int count = yPlane.Length;
        if (!IsActive || count <= 0 || cbPlane.Length < count || crPlane.Length < count || dstRgba.Length < count * 4)
        {
            return false;
        }

        // SAFETY: Spans are pinned and verified >= count (planes) and >= count * 4 (RGBA).
        unsafe
        {
            if (s_ycbcrToRgba == null)
            {
                return false;
            }

            fixed (byte* pY = yPlane, pCb = cbPlane, pCr = crPlane, pDst = dstRgba)
            {
                s_ycbcrToRgba(pY, pCb, pCr, pDst, count);
            }
        }

        return true;
    }
}
