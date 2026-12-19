using UnityEngine;

namespace PeakStickers;

/// <summary>
/// Reusable working memory for the per-pose image pipeline.
/// <para>
/// Every array here is allocated once per generation instead of once per
/// pose, so the GC never runs in the middle of a capture loop. The scratch
/// buffers are also what makes the O(n) filters possible: they are passed
/// around instead of allocating a fresh <c>byte[]</c> per pass.
/// </para>
/// </summary>
internal sealed class ImageBuffers
{
    internal ImageBuffers(int size)
    {
        Size = size;
        int n = size * size;

        // Downsample output. Once AddOutline has consumed it the buffer is
        // dead, so CropToFit reuses it as its destination (see StickerGenerator).
        Small = new Color32[n];

        // AddOutline output (the sticker before cropping).
        Sticker = new Color32[n];

        // Downsampled copy of the "character as it stands right now" frame,
        // kept for the fallback sticker.
        Baseline = new Color32[n];

        Mask = new byte[n];
        Band = new byte[n];
        TmpA = new byte[n];
        TmpB = new byte[n];

        // Scratch for the separable line filters.
        LineIn = new byte[size];
        LineOut = new byte[size];
        Deque = new int[size];
    }

    /// <summary>Sticker resolution (width == height).</summary>
    internal int Size { get; }

    internal Color32[] Small { get; }

    internal Color32[] Sticker { get; }

    internal Color32[] Baseline { get; }

    internal byte[] Mask { get; }

    internal byte[] Band { get; }

    internal byte[] TmpA { get; }

    internal byte[] TmpB { get; }

    internal byte[] LineIn { get; }

    internal byte[] LineOut { get; }

    internal int[] Deque { get; }
}
