using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace PeakStickers;

/// <summary>
/// Pixel-level image processing for the sticker pipeline: downsample, sticker
/// outline, auto-crop and the dual-background alpha recovery.
/// <para>
/// Everything here is CPU bound and runs once per pose, so all methods write
/// into caller-provided buffers and use <b>O(n)</b> filters (sliding window
/// min/max instead of scanning the whole kernel per pixel).
/// </para>
/// </summary>
internal static class ImageOps
{
    /// <summary>Number of pixels with any coverage.</summary>
    internal static int CountCovered(Color32[] px)
    {
        int n = 0;
        for (int i = 0; i < px.Length; i++)
        {
            if (px[i].a > 0)
            {
                n++;
            }
        }

        return n;
    }

    /// <summary>
    /// True when the render texture gave back no alpha channel at all (the
    /// whole frame, corners included, came back opaque).
    /// </summary>
    internal static bool CornersOpaque(Color32[] px, int size)
    {
        if (px.Length < size * size)
        {
            return false;
        }

        int sum = px[0].a + px[size - 1].a + px[(size - 1) * size].a + px[(size * size) - 1].a;
        return sum > 0;
    }

    /// <summary>
    /// 64-bit fingerprint of a frame, used to detect poses that failed to
    /// apply (they render exactly like the baseline or the previous pose).
    /// Comparing fingerprints avoids keeping two full-size frames in memory.
    /// </summary>
    internal static ulong Hash(Color32[] px)
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(px.AsSpan());

        ulong h = 14695981039346656037UL;
        int i = 0;
        for (; i + 8 <= bytes.Length; i += 8)
        {
            h = (h ^ MemoryMarshal.Read<ulong>(bytes.Slice(i, 8))) * 1099511628211UL;
            h ^= h >> 29;
        }

        for (; i < bytes.Length; i++)
        {
            h = (h ^ bytes[i]) * 1099511628211UL;
        }

        // Final avalanche so that frames differing in a single channel bit
        // do not collide in the high bits that we actually compare.
        h ^= h >> 33;
        h *= 0xff51afd7ed558ccdUL;
        h ^= h >> 33;
        h *= 0xc4ceb9fe1a85ec53UL;
        h ^= h >> 33;
        return h;
    }

    /// <summary>Box-filters a square image down by an integer factor.</summary>
    internal static void Downsample(Color32[] src, int srcSize, int factor, Color32[] dst)
    {
        int dstSize = srcSize / factor;
        int n = factor * factor;

        for (int y = 0; y < dstSize; y++)
        {
            for (int x = 0; x < dstSize; x++)
            {
                int r = 0, g = 0, b = 0, a = 0;
                for (int j = 0; j < factor; j++)
                {
                    int row = ((y * factor) + j) * srcSize + (x * factor);
                    for (int i = 0; i < factor; i++)
                    {
                        var c = src[row + i];
                        r += c.r;
                        g += c.g;
                        b += c.b;
                        a += c.a;
                    }
                }

                dst[(y * dstSize) + x] = new Color32((byte)(r / n), (byte)(g / n), (byte)(b / n), (byte)(a / n));
            }
        }
    }

    /// <summary>
    /// Builds the classic sticker look: the silhouette is dilated by
    /// <paramref name="border"/> pixels, smoothed, and filled white behind
    /// the character (which keeps its own anti-aliased transparency).
    /// </summary>
    internal static void AddOutline(
        Color32[] src,
        int size,
        int border,
        int roundness,
        bool straightColors,
        ImageBuffers bufs,
        Color32[] dst)
    {
        byte[] mask = bufs.Mask;
        for (int i = 0; i < mask.Length; i++)
        {
            mask[i] = src[i].a > 6 ? (byte)255 : (byte)0;
        }

        // Sticker-style silhouette: a morphological closing rounds concavities
        // and fills tiny gaps (between fingers, flower leaves, ...) instead of
        // hugging every small detail.
        if (roundness > 0)
        {
            Dilate(mask, bufs.TmpA, size, roundness, horizontal: true, bufs);
            Dilate(bufs.TmpA, mask, size, roundness, horizontal: false, bufs);
            Erode(mask, bufs.TmpA, size, roundness, horizontal: true, bufs);
            Erode(bufs.TmpA, mask, size, roundness, horizontal: false, bufs);
        }

        byte[] band = bufs.Band;
        if (border > 0)
        {
            Dilate(mask, band, size, border, horizontal: true, bufs);
            Dilate(band, bufs.TmpA, size, border, horizontal: false, bufs);
            BoxBlur3(bufs.TmpA, band, bufs.TmpB, size, passes: 2);
        }
        else
        {
            Array.Clear(band, 0, band.Length);
        }

        for (int i = 0; i < src.Length; i++)
        {
            var c = src[i];
            byte outA = c.a > band[i] ? c.a : band[i];

            if (c.a > 6)
            {
                byte r = c.r, g = c.g, b = c.b;
                if (!straightColors)
                {
                    // The render is premultiplied by coverage; un-premultiply
                    // so semi-transparent edges do not get a dark fringe.
                    r = Unpremultiply(c.r, c.a);
                    g = Unpremultiply(c.g, c.a);
                    b = Unpremultiply(c.b, c.a);
                }

                dst[i] = new Color32(r, g, b, outA);
            }
            else
            {
                dst[i] = new Color32(255, 255, 255, outA);
            }
        }
    }

    /// <summary>
    /// Crops to the sticker bounding box (plus padding) and fits it back into
    /// the square canvas, so every pose fills the image without empty space.
    /// The result is always written to <paramref name="dst"/>.
    /// </summary>
    internal static void CropToFit(Color32[] src, int size, int pad, Color32[] dst)
    {
        int minX = size, minY = size, maxX = -1, maxY = -1;
        for (int y = 0; y < size; y++)
        {
            int row = y * size;
            for (int x = 0; x < size; x++)
            {
                if (src[row + x].a > 8)
                {
                    if (x < minX)
                    {
                        minX = x;
                    }

                    if (x > maxX)
                    {
                        maxX = x;
                    }

                    if (y < minY)
                    {
                        minY = y;
                    }

                    if (y > maxY)
                    {
                        maxY = y;
                    }
                }
            }
        }

        if (maxX < 0)
        {
            Array.Copy(src, dst, src.Length);
            return;
        }

        int x0 = Mathf.Max(0, minX - pad);
        int y0 = Mathf.Max(0, minY - pad);
        int x1 = Mathf.Min(size - 1, maxX + pad);
        int y1 = Mathf.Min(size - 1, maxY + pad);
        int w = x1 - x0 + 1;
        int h = y1 - y0 + 1;
        if (w >= size && h >= size)
        {
            Array.Copy(src, dst, src.Length);
            return;
        }

        float scale = Mathf.Min(size / (float)w, size / (float)h);
        int ow = Mathf.Min(size, Mathf.RoundToInt(w * scale));
        int oh = Mathf.Min(size, Mathf.RoundToInt(h * scale));
        if (ow < 1 || oh < 1)
        {
            Array.Copy(src, dst, src.Length);
            return;
        }

        int offX = (size - ow) / 2;
        int offY = (size - oh) / 2;
        Array.Clear(dst, 0, dst.Length);

        for (int y = 0; y < oh; y++)
        {
            float sy = y0 + (((y + 0.5f) / scale) - 0.5f);
            int ya = Mathf.Clamp(Mathf.FloorToInt(sy), 0, size - 1);
            int yb = Mathf.Clamp(ya + 1, 0, size - 1);
            float fy = Mathf.Clamp01(sy - ya);

            for (int x = 0; x < ow; x++)
            {
                float sx = x0 + (((x + 0.5f) / scale) - 0.5f);
                int xa = Mathf.Clamp(Mathf.FloorToInt(sx), 0, size - 1);
                int xb = Mathf.Clamp(xa + 1, 0, size - 1);
                float fx = Mathf.Clamp01(sx - xa);

                var c00 = src[(ya * size) + xa];
                var c10 = src[(ya * size) + xb];
                var c01 = src[(yb * size) + xa];
                var c11 = src[(yb * size) + xb];

                // Interpolate premultiplied color to avoid dark/white fringes
                // on semi-transparent edges, then straighten again.
                float a = Lerp4(c00.a, c10.a, c01.a, c11.a, fx, fy) / 255f;
                byte rr = 255, gg = 255, bb = 255;
                if (a > 0.002f)
                {
                    float pr = Lerp4PM(c00.r, c00.a, c10.r, c10.a, c01.r, c01.a, c11.r, c11.a, fx, fy);
                    float pg = Lerp4PM(c00.g, c00.a, c10.g, c10.a, c01.g, c01.a, c11.g, c11.a, fx, fy);
                    float pb = Lerp4PM(c00.b, c00.a, c10.b, c10.a, c01.b, c01.a, c11.b, c11.a, fx, fy);
                    rr = ClampByte(pr / a);
                    gg = ClampByte(pg / a);
                    bb = ClampByte(pb / a);
                }

                dst[((offY + y) * size) + offX + x] =
                    new Color32(rr, gg, bb, (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255));
            }
        }

        static float Lerp4(float a, float b, float c, float d, float fx, float fy)
        {
            float top = Mathf.Lerp(a, b, fx);
            float bottom = Mathf.Lerp(c, d, fx);
            return Mathf.Lerp(top, bottom, fy);
        }

        static float Lerp4PM(float ra, byte aa, float rb, byte ab, float rc, byte ac, float rd, byte ad, float fx, float fy)
        {
            float top = Mathf.Lerp((ra * aa) / 65025f, (rb * ab) / 65025f, fx);
            float bottom = Mathf.Lerp((rc * ac) / 65025f, (rd * ad) / 65025f, fx);
            return Mathf.Lerp(top, bottom, fy);
        }

        static byte ClampByte(float v)
        {
            return (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
        }
    }

    /// <summary>
    /// Recovers coverage and straight color from a black-background and a
    /// white-background render of the same frame.
    /// </summary>
    internal static void CombineDual(Color32[] black, Color32[] white, Color32[] result)
    {
        bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;

        for (int i = 0; i < black.Length; i++)
        {
            float br = ToUnit(black[i].r, linear);
            float bg = ToUnit(black[i].g, linear);
            float bb = ToUnit(black[i].b, linear);
            float wr = ToUnit(white[i].r, linear);
            float wg = ToUnit(white[i].g, linear);
            float wb = ToUnit(white[i].b, linear);

            float ar = Mathf.Clamp01(1f - (wr - br));
            float ag = Mathf.Clamp01(1f - (wg - bg));
            float ab = Mathf.Clamp01(1f - (wb - bb));
            float a = (ar + ag + ab) / 3f;

            if (a < 0.004f)
            {
                result[i] = new Color32(255, 255, 255, 0);
                continue;
            }

            byte r = FromUnit(Mathf.Clamp01(br / a), linear);
            byte g = FromUnit(Mathf.Clamp01(bg / a), linear);
            byte b = FromUnit(Mathf.Clamp01(bb / a), linear);
            result[i] = new Color32(r, g, b, (byte)Mathf.RoundToInt(a * 255f));
        }
    }

    // --- Filters -------------------------------------------------------------

    /// <summary>Separable dilation (max filter) along one axis. src != dst.</summary>
    private static void Dilate(byte[] src, byte[] dst, int size, int radius, bool horizontal, ImageBuffers bufs)
    {
        FilterLines(src, dst, size, radius, horizontal, isMax: true, bufs);
    }

    /// <summary>Separable erosion (min filter) along one axis. src != dst.</summary>
    private static void Erode(byte[] src, byte[] dst, int size, int radius, bool horizontal, ImageBuffers bufs)
    {
        FilterLines(src, dst, size, radius, horizontal, isMax: false, bufs);
    }

    private static void FilterLines(byte[] src, byte[] dst, int size, int radius, bool horizontal, bool isMax, ImageBuffers bufs)
    {
        byte[] lineIn = bufs.LineIn;
        byte[] lineOut = bufs.LineOut;
        int[] deque = bufs.Deque;

        for (int line = 0; line < size; line++)
        {
            // Copying each line in and out keeps the sliding window on
            // contiguous memory, which matters a lot for the vertical pass.
            if (horizontal)
            {
                Array.Copy(src, line * size, lineIn, 0, size);
            }
            else
            {
                int col = line;
                for (int p = 0; p < size; p++)
                {
                    lineIn[p] = src[(p * size) + col];
                }
            }

            SlidingExtremum(lineIn, lineOut, size, radius, isMax, deque);

            if (horizontal)
            {
                Array.Copy(lineOut, 0, dst, line * size, size);
            }
            else
            {
                int col = line;
                for (int p = 0; p < size; p++)
                {
                    dst[(p * size) + col] = lineOut[p];
                }
            }
        }
    }

    /// <summary>
    /// Monotonic-deque sliding window extremum: O(1) amortized per pixel,
    /// whatever the radius. The window is clamped at the borders, exactly
    /// like the naive version it replaces.
    /// </summary>
    private static void SlidingExtremum(byte[] src, byte[] dst, int size, int radius, bool isMax, int[] deque)
    {
        int head = 0, tail = 0;
        int next = 0;
        for (int p = 0; p < size; p++)
        {
            // The window [p - radius, p + radius] grows by one on the right;
            // indices below the first window are pushed by the first iterations.
            int end = p + radius;
            while (next < size && next <= end)
            {
                byte v = src[next];
                if (isMax)
                {
                    while (tail > head && src[deque[tail - 1]] <= v)
                    {
                        tail--;
                    }
                }
                else
                {
                    while (tail > head && src[deque[tail - 1]] >= v)
                    {
                        tail--;
                    }
                }

                deque[tail++] = next++;
            }

            int remove = p - radius;
            while (head < tail && deque[head] < remove)
            {
                head++;
            }

            dst[p] = src[deque[head]];
        }
    }

    /// <summary>
    /// Separable 3x3 box blur with the same clamped borders as the naive
    /// version (edges average the samples that exist, no replication).
    /// <paramref name="scratch"/> must differ from both <paramref name="src"/>
    /// and <paramref name="dst"/>.
    /// </summary>
    private static void BoxBlur3(byte[] src, byte[] dst, byte[] scratch, int size, int passes)
    {
        byte[] cur = src;
        for (int pass = 0; pass < passes; pass++)
        {
            // Horizontal.
            for (int y = 0; y < size; y++)
            {
                int row = y * size;
                for (int x = 0; x < size; x++)
                {
                    int sum = cur[row + x];
                    int n = 1;
                    if (x > 0)
                    {
                        sum += cur[row + x - 1];
                        n++;
                    }

                    if (x < size - 1)
                    {
                        sum += cur[row + x + 1];
                        n++;
                    }

                    scratch[row + x] = (byte)((sum + (n / 2)) / n);
                }
            }

            // Vertical.
            for (int y = 0; y < size; y++)
            {
                int row = y * size;
                int n = 1 + (y > 0 ? 1 : 0) + (y < size - 1 ? 1 : 0);
                for (int x = 0; x < size; x++)
                {
                    int sum = scratch[row + x];
                    if (y > 0)
                    {
                        sum += scratch[row - size + x];
                    }

                    if (y < size - 1)
                    {
                        sum += scratch[row + size + x];
                    }

                    dst[row + x] = (byte)((sum + (n / 2)) / n);
                }
            }

            cur = dst;
        }
    }

    // --- Color helpers -------------------------------------------------------

    private static byte Unpremultiply(byte v, byte a)
    {
        if (a == 0 || a == 255)
        {
            return v;
        }

        int x = (v * 255 + (a / 2)) / a;
        return (byte)(x > 255 ? 255 : x);
    }

    private static float ToUnit(byte v, bool linear)
    {
        float f = v / 255f;
        if (!linear)
        {
            return f;
        }

        // sRGB -> linear
        return f <= 0.04045f ? f / 12.92f : Mathf.Pow((f + 0.055f) / 1.055f, 2.4f);
    }

    private static byte FromUnit(float f, bool linear)
    {
        if (!linear)
        {
            return (byte)Mathf.RoundToInt(Mathf.Clamp01(f) * 255f);
        }

        // linear -> sRGB
        float s = f <= 0.0031308f ? f * 12.92f : (1.055f * Mathf.Pow(f, 1f / 2.4f)) - 0.055f;
        return (byte)Mathf.RoundToInt(Mathf.Clamp01(s) * 255f);
    }
}
