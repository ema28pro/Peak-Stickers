using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace PeakStickers;

/// <summary>Immutable snapshot of everything the pipeline needs from the config.</summary>
internal readonly struct StickerSettings
{
    private const int MinResolution = 256;
    private const int MaxResolution = 2048;

    private StickerSettings(int resolution, int supersample, int border, int roundness, bool autoCrop, int cropPad)
    {
        Resolution = resolution;
        Supersample = supersample;
        Border = border;
        Roundness = roundness;
        AutoCrop = autoCrop;
        CropPad = cropPad;
    }

    /// <summary>Final sticker size in pixels.</summary>
    internal int Resolution { get; }

    /// <summary>Render scale factor (2 = rendered at twice the size, then box filtered).</summary>
    internal int Supersample { get; }

    internal int Border { get; }

    internal int Roundness { get; }

    internal bool AutoCrop { get; }

    internal int CropPad { get; }

    internal int SourceSize => Resolution * Supersample;

    internal static StickerSettings FromConfig()
    {
        int requested = Plugin.ResolutionConfig.Value;
        int resolution = Mathf.Clamp(requested, MinResolution, MaxResolution);
        if (resolution != requested)
        {
            Plugin.Log.LogWarning(
                $"Resolution {requested} is out of range ({MinResolution}-{MaxResolution}); using {resolution}.");
        }

        // Supersampling only pays off while the capture stays affordable: a
        // 4096x4096 render target plus its readback would cost hundreds of MB
        // and stall the game for seconds per pose.
        int supersample = resolution <= 1024 ? 2 : 1;

        return new StickerSettings(
            resolution,
            supersample,
            Mathf.Clamp(Plugin.BorderWidthConfig.Value, 0, 64),
            Mathf.Clamp(Plugin.RoundnessConfig.Value, 0, 64),
            Plugin.AutoCropConfig.Value,
            Mathf.Max(8, resolution / 64));
    }
}

/// <summary>
/// Renders the customization passport dummy with every pose and saves each
/// one as a transparent PNG sticker with a white border around the character.
/// </summary>
internal static class StickerGenerator
{
    private static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
        }

        return sb.ToString();
    }

    internal static IEnumerator Generate(PassportManager manager, StickerButton button)
    {
        var settings = StickerSettings.FromConfig();
        var session = new CaptureSession(manager, settings);
        if (!session.IsValid)
        {
            Plugin.Log.LogError("Passport preview not found; cannot generate stickers.");
            button.SetStatus("Error: vista previa no encontrada");
            button.FinishGeneration();
            yield break;
        }

        if (!TryCreateOutputDirectory(out string dir))
        {
            button.SetStatus("Error: no se pudo crear la carpeta");
            button.FinishGeneration();
            yield break;
        }

        var buffers = new ImageBuffers(settings.Resolution);
        var outTex = new Texture2D(settings.Resolution, settings.Resolution, TextureFormat.RGBA32, false);
        int savedCount = 0;

        try
        {
            session.Begin();

            // The frame captured before any pose was applied doubles as the
            // "did the pose actually play?" reference and as the fallback
            // sticker. Only its fingerprint and a downsampled copy are kept.
            ulong baselineHash = 0;
            bool hasBaseline = session.ProbeOk;
            bool baselineUsable = false;
            if (hasBaseline)
            {
                var first = session.Pixels;
                baselineHash = ImageOps.Hash(first);
                baselineUsable = ImageOps.CountCovered(first) > 0;
                ImageOps.Downsample(first, settings.SourceSize, settings.Supersample, buffers.Baseline);
            }

            // Resolved here, once the controller the dummy ends up using is
            // known (Begin may swap it for the character's).
            var jobs = BuildJobs(session);

            ulong lastGoodHash = 0;
            bool hasLastGood = false;

            for (int i = 0; i < jobs.Count; i++)
            {
                if (!session.IsAlive)
                {
                    break;
                }

                var job = jobs[i];
                button.SetStatus($"Generando {i + 1}/{jobs.Count}");

                job.apply();
                yield return null;

                if (!session.IsAlive)
                {
                    break;
                }

                session.PrepareFrame();
                session.Capture();

                var px = session.Pixels;
                ulong hash = ImageOps.Hash(px);

                // A pose that failed to play renders exactly like the default
                // pose (baseline) or like the previously captured one.
                if ((hasBaseline && hash == baselineHash) || (hasLastGood && hash == lastGoodHash))
                {
                    Plugin.Log.LogDebug($"Pose '{job.name}' rendered like a previous pose, skipped.");
                    continue;
                }

                // Each stage below is a full pass over the image; yielding in
                // between keeps the game responsive while a pose is processed.
                yield return null;
                ImageOps.Downsample(px, settings.SourceSize, settings.Supersample, buffers.Small);

                yield return null;
                ImageOps.AddOutline(
                    buffers.Small,
                    settings.Resolution,
                    settings.Border,
                    settings.Roundness,
                    session.DualMode,
                    buffers,
                    buffers.Sticker);

                Color32[] sticker = buffers.Sticker;
                if (settings.AutoCrop)
                {
                    yield return null;

                    // The downsampled copy is dead by now, so the crop writes
                    // back into it instead of allocating another canvas.
                    ImageOps.CropToFit(buffers.Sticker, settings.Resolution, settings.CropPad, buffers.Small);
                    sticker = buffers.Small;
                }

                outTex.SetPixels32(sticker);
                byte[] png = outTex.EncodeToPNG();

                lastGoodHash = hash;
                hasLastGood = true;
                savedCount++;
                File.WriteAllBytes(Path.Combine(dir, $"{savedCount:00}_{Sanitize(job.name)}.png"), png);
            }

            // Guarantee at least one output image: if no pose produced a new
            // frame, save the character exactly as it stands right now.
            if (savedCount == 0 && baselineUsable)
            {
                ImageOps.AddOutline(
                    buffers.Baseline,
                    settings.Resolution,
                    settings.Border,
                    settings.Roundness,
                    session.DualMode,
                    buffers,
                    buffers.Sticker);

                Color32[] fallback = buffers.Sticker;
                if (settings.AutoCrop)
                {
                    ImageOps.CropToFit(buffers.Sticker, settings.Resolution, settings.CropPad, buffers.Small);
                    fallback = buffers.Small;
                }

                outTex.SetPixels32(fallback);
                File.WriteAllBytes(Path.Combine(dir, "00_estatico.png"), outTex.EncodeToPNG());
                savedCount = 1;
                Plugin.Log.LogWarning("No pose produced a new image; saved the static character pose as 00_estatico.png.");
            }

            if (savedCount > 0)
            {
                button.SetStatus($"¡Listo! {savedCount} stickers");
                Plugin.Log.LogInfo($"Saved {savedCount} stickers to: {dir}");
                OpenOutputFolder(dir);
            }
            else
            {
                button.SetStatus("No se generó ningún sticker (revisa el log)");
                Plugin.Log.LogError("No stickers were generated. Check the log above.");
            }
        }
        finally
        {
            session.Restore();
            session.Dispose();
            UnityEngine.Object.DestroyImmediate(outTex);
            button.FinishGeneration();
        }
    }

    /// <summary>
    /// Turns the saved selection into capture jobs: name for the file, plus the
    /// call that poses the dummy.
    /// </summary>
    private static List<(string name, Action apply)> BuildJobs(CaptureSession session)
    {
        var jobs = new List<(string, Action)>();
        foreach (var p in PoseCatalog.BuildSelected(session.Controller))
        {
            string raw = p.IsClip ? p.ClipName ?? string.Empty : p.State;
            string name = PoseCatalog.StateSuffix(raw);
            jobs.Add((name, () => session.ApplyPose(p)));
        }

        return jobs;
    }

    private static bool TryCreateOutputDirectory(out string dir)
    {
        string baseDir = (Plugin.OutputDirectoryConfig.Value ?? string.Empty).Trim();
        if (baseDir.Length == 0)
        {
            baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "PEAK Stickers");
        }

        dir = Path.Combine(baseDir, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
        try
        {
            Directory.CreateDirectory(dir);
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Could not create output directory '{dir}': {e}");
            return false;
        }
    }

    private static void OpenOutputFolder(string dir)
    {
        if (!Plugin.OpenFolderConfig.Value)
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Could not open output folder: {e.Message}");
        }
    }
}
