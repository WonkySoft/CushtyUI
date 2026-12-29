namespace CushtyUI.Imaging.Codecs;

/// <summary>
/// Safe managed hook points allowing an optional native SIMD acceleration layer (such as BSharp Zero in
/// <c>CushtyUI.Core</c>) to accelerate hot codec inner loops without introducing any <c>unsafe</c> code into
/// <c>CushtyUI.Imaging.Codecs</c>.
/// </summary>
internal static class ZeroCodecHooks
{
    internal delegate bool RowFilterWithAbove(ReadOnlySpan<byte> src, ReadOnlySpan<byte> above, Span<byte> dst);
    internal delegate bool RowFilter(ReadOnlySpan<byte> src, Span<byte> dst);
    internal delegate bool YCbCrRowConverter(
        ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, Span<byte> rgba);

    internal static volatile RowFilterWithAbove? PngUnfilterUp;
    internal static volatile RowFilter? PngUnfilterSub4;
    internal static volatile RowFilterWithAbove? PngUnfilterAverage4;
    internal static volatile RowFilterWithAbove? PngUnfilterPaeth4;
    internal static volatile YCbCrRowConverter? YCbCrToRgba;
}
