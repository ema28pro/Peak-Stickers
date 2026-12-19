using System;
using System.Collections;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace PeakStickers;

/// <summary>
/// Adds a button to the customization passport that generates
/// transparent-background PNG stickers of your character in every pose.
/// </summary>
[BepInAutoPlugin]
public partial class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log { get; private set; } = null!;

    internal static Plugin? Instance { get; private set; }

    internal static ConfigEntry<string> OutputDirectoryConfig { get; private set; } = null!;
    internal static ConfigEntry<bool> OpenFolderConfig { get; private set; } = null!;
    internal static ConfigEntry<int> ResolutionConfig { get; private set; } = null!;
    internal static ConfigEntry<int> BorderWidthConfig { get; private set; } = null!;
    internal static ConfigEntry<int> RoundnessConfig { get; private set; } = null!;
    internal static ConfigEntry<bool> AutoCropConfig { get; private set; } = null!;
    internal static ConfigEntry<bool> IncludeIdlesConfig { get; private set; } = null!;
    internal static ConfigEntry<string> SampleTimesConfig { get; private set; } = null!;
    internal static ConfigEntry<string> SelectedPosesConfig { get; private set; } = null!;

    private StickerButton? stickerButton;
    private bool buttonErrorLogged;
    private bool configSavePending;

    private void Awake()
    {
        Log = Logger;
        Instance = this;

        OutputDirectoryConfig = Config.Bind(
            "1. Output",
            "OutputDirectory",
            string.Empty,
            "Folder where PNG stickers are saved. Empty = Pictures/PEAK Stickers");

        OpenFolderConfig = Config.Bind(
            "1. Output",
            "OpenFolderWhenDone",
            false,
            "Open output folder when done generating");

        ResolutionConfig = Config.Bind(
            "2. Stickers",
            "Resolution",
            1024,
            "Size of each sticker in pixels (512, 1024 or 2048)");

        BorderWidthConfig = Config.Bind(
            "2. Stickers",
            "BorderWidth",
            12,
            "White border thickness in pixels (0 = no line). Can be changed with the UI slider");

        RoundnessConfig = Config.Bind(
            "2. Stickers",
            "Roundness",
            14,
            "Sticker-style border roundness (0-64): fills small gaps and smooths silhouette details");

        AutoCropConfig = Config.Bind(
            "2. Stickers",
            "AutoCrop",
            true,
            "Crop each image to the character's bounding box and fit it to sticker size");

        SelectedPosesConfig = Config.Bind(
            "2. Stickers",
            "SelectedPoses",
            "all",
            "Poses to generate: all, emotes, idles or a pose name (e.g. A_Scout_Emote_Wave). Can be changed with the dropdown");

        IncludeIdlesConfig = Config.Bind(
            "2. Stickers",
            "IncludeIdlePoses",
            true,
            "Also include the 8 idle pose variants");

        SampleTimesConfig = Config.Bind(
            "3. Poses",
            "SampleTimes",
            PoseCatalog.DefaultSampleTimes,
            "Sample frame (0 to 1) of each pose. Example: BackFlip=0.45;PlayDead=0.95");

        Log.LogInfo($"{Name} loaded!");
    }

    private void Update()
    {
        var manager = PassportManager.instance;
        if (manager == null)
        {
            return;
        }

        // The button lives on the passport canvas, so it is created as soon as
        // the customization passport exists in the scene.
        if (stickerButton == null)
        {
            try
            {
                stickerButton = StickerButton.Create(manager);
            }
            catch (Exception e)
            {
                if (!buttonErrorLogged)
                {
                    Log.LogError($"Could not create the sticker button: {e}");
                    buttonErrorLogged = true;
                }

                return;
            }
        }

        stickerButton.SetPassportOpen(manager.isOpen);
    }

    /// <summary>
    /// Runs the generation coroutine on the plugin itself (always active),
    /// so it survives closing or hiding the passport UI mid-generation.
    /// </summary>
    internal void RunGeneration(PassportManager manager, StickerButton button)
    {
        StartCoroutine(StickerGenerator.Generate(manager, button));
    }

    internal void ScheduleLabelReset(StickerButton button)
    {
        StartCoroutine(button.ResetLabelSoon());
    }

    internal void SaveConfig()
    {
        Config.Save();
    }

    /// <summary>
    /// Saves the config after a short quiet period. Used by the UI sliders,
    /// which fire continuously while being dragged: writing the file on every
    /// tick would hammer the disk for nothing.
    /// </summary>
    internal void RequestConfigSave()
    {
        if (configSavePending)
        {
            return;
        }

        configSavePending = true;
        StartCoroutine(SaveConfigWhenIdle());
    }

    private IEnumerator SaveConfigWhenIdle()
    {
        yield return new WaitForSeconds(0.75f);
        configSavePending = false;
        Config.Save();
    }
}
