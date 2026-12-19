using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace PeakStickers;

/// <summary>A single pose to capture: animator state, sample time and origin.</summary>
internal readonly struct PoseInfo
{
    internal PoseInfo(string state, float time, bool isIdle, int idleIndex)
    {
        State = state;
        Time = time;
        IsIdle = isIdle;
        IdleIndex = idleIndex;
    }

    internal string State { get; }

    internal float Time { get; }

    internal bool IsIdle { get; }

    internal int IdleIndex { get; }
}

/// <summary>
/// Builds the list of poses to capture: the static emote list, the emotes
/// registered in the emote wheel (which may come from other mods) and the
/// idle variants.
/// </summary>
internal static class PoseCatalog
{
    /// <summary>
    /// Sample time (0..1 of the animation) for each pose. Emotes that end in a
    /// held pose (collapse, sit, play dead) sample near the end; acrobatic ones
    /// (backflip) sample in the middle of the move.
    /// <para>
    /// This is the single source of truth: it is used as the fallback for any
    /// pose the user did not override, and
    /// <see cref="DefaultSampleTimes"/> is serialized from it for the config
    /// file.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, float> DefaultTimes =
        new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
        {
            { "Wave", 0.4f },
            { "Clap", 0.4f },
            { "ThumbsUp", 0.5f },
            { "Flex", 0.45f },
            { "Salute", 0.5f },
            { "Shrug", 0.5f },
            { "Think", 0.5f },
            { "CrossedArms", 0.5f },
            { "ImHere", 0.5f },
            { "Nono", 0.5f },
            { "Panic", 0.5f },
            { "Fist", 0.5f },
            { "PunchFist", 0.5f },
            { "Dance1", 0.5f },
            { "Dance2", 0.8f },
            { "Cinema", 0.5f },
            { "Crashout", 0.75f },
            { "Defeat", 0.95f },
            { "Despair", 0.9f },
            { "Sit", 0.92f },
            { "PlayDead", 0.95f },
            { "BackFlip", 0.45f },
            { "Idle1", 0.3f },
            { "Idle2", 0.3f },
            { "Idle3", 0.3f },
            { "Idle4", 0.3f },
            { "Idle5", 0.3f },
            { "Idle6", 0.3f },
            { "Idle7", 0.3f },
            { "Idle8", 0.3f },
        };

    /// <summary>
    /// Default value of the SampleTimes config entry, in the "Name=0.4;..."
    /// format the user edits. Built from <see cref="DefaultTimes"/> so the
    /// config file and the code can never drift apart.
    /// </summary>
    internal static string DefaultSampleTimes { get; } = Serialize(DefaultTimes);

    /// <summary>Every emote state present in this build of the game.</summary>
    private static readonly string[] EmoteStates =
    {
        "A_Scout_Emote_Wave",
        "A_Scout_Emote_Clap",
        "A_Scout_Emote_ThumbsUp",
        "A_Scout_Emote_Flex",
        "A_Scout_Emote_Salute",
        "A_Scout_Emote_Shrug",
        "A_Scout_Emote_Think",
        "A_Scout_Emote_CrossedArms",
        "A_Scout_Emote_ImHere",
        "A_Scout_Emote_Nono",
        "A_Scout_Emote_Panic",
        "A_Scout_Emote_Fist",
        "A_Scout_Emote_PunchFist",
        "A_Scout_Emote_Dance1",
        "A_Scout_Emote_Dance2",
        "A_Scout_Emote_Cinema",
        "A_Scout_Emote_Crashout",
        "A_Scout_Emote_Defeat",
        "A_Scout_Emote_Despair",
        "A_Scout_Emote_Sit",
        "A_Scout_Emote_PlayDead",
        "A_Scout_Emote_BackFlip",
    };

    private const int IdleCount = 8;
    private const float DefaultSampleTime = 0.5f;

    /// <summary>
    /// Raw (state, isIdle) list. Cached because discovering the emote wheel
    /// states means scanning every loaded object, which is far too expensive
    /// to repeat for every dropdown refresh. Only cached once a wheel was
    /// actually found, so a call made before the wheel exists does not
    /// freeze an incomplete list.
    /// </summary>
    private static List<(string state, bool isIdle)>? cachedStates;

    /// <summary>All poses (state name + whether it is an idle variant), in
    /// generation order. Used by the pose dropdown in the UI.</summary>
    internal static List<(string state, bool isIdle)> GetPoseStates()
    {
        var all = AllStates();
        var list = new List<(string, bool)>(all.Count);
        foreach (var (state, isIdle) in all)
        {
            if (!isIdle || Plugin.IncludeIdlesConfig.Value)
            {
                list.Add((state, isIdle));
            }
        }

        return list;
    }

    /// <summary>Poses to capture, already filtered by the saved selection.</summary>
    internal static List<PoseInfo> BuildSelected()
    {
        var times = ParseSampleTimes(Plugin.SampleTimesConfig.Value);
        var list = new List<PoseInfo>();
        foreach (var (state, isIdle) in GetPoseStates())
        {
            int idleIndex = isIdle ? IdleIndexOf(state) : 0;
            list.Add(new PoseInfo(state, SampleTime(times, state), isIdle, idleIndex));
        }

        return FilterBySelection(list);
    }

    internal static string StateSuffix(string state)
    {
        int idx = state.LastIndexOf('_');
        return idx >= 0 ? state.Substring(idx + 1) : state;
    }

    private static List<(string state, bool isIdle)> AllStates()
    {
        if (cachedStates != null)
        {
            return cachedStates;
        }

        var list = new List<(string, bool)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var s in EmoteStates)
        {
            if (seen.Add(s))
            {
                list.Add((s, false));
            }
        }

        // Emotes added by the game (or mods) that are missing from the static list.
        var wheelStates = WheelEmoteStates(out bool wheelFound);
        foreach (var s in wheelStates)
        {
            if (seen.Add(s))
            {
                list.Add((s, false));
            }
        }

        for (int i = 1; i <= IdleCount; i++)
        {
            string state = $"A_Scout_Idle{i}";
            if (seen.Add(state))
            {
                list.Add((state, true));
            }
        }

        if (wheelFound)
        {
            cachedStates = list;
        }

        return list;
    }

    private static List<string> WheelEmoteStates(out bool wheelFound)
    {
        var result = new List<string>();
        wheelFound = false;

        // FindObjectsOfTypeAll allocates and walks every loaded object, so it
        // is only ever called while the cache is cold.
        foreach (var wheel in Resources.FindObjectsOfTypeAll<EmoteWheel>())
        {
            if (wheel == null || !wheel.gameObject.scene.IsValid() || wheel.data == null)
            {
                continue;
            }

            wheelFound = true;
            foreach (var data in wheel.data)
            {
                if (data != null && !string.IsNullOrEmpty(data.anim))
                {
                    result.Add(data.anim);
                }
            }

            break;
        }

        return result;
    }

    private static int IdleIndexOf(string state)
    {
        string suffix = StateSuffix(state);
        return int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) ? index : 0;
    }

    private static Dictionary<string, float> ParseSampleTimes(string raw)
    {
        var dict = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(raw))
        {
            return dict;
        }

        foreach (var part in raw.Split(';'))
        {
            int idx = part.IndexOf('=');
            if (idx <= 0)
            {
                continue;
            }

            string key = part.Substring(0, idx).Trim();
            if (float.TryParse(part.Substring(idx + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float t))
            {
                dict[key] = t;
            }
        }

        return dict;
    }

    private static float SampleTime(Dictionary<string, float> times, string state)
    {
        string suffix = StateSuffix(state);

        // User overrides first (by suffix, then by full state name), then the
        // shipped defaults, and only then the generic midpoint.
        if (times.TryGetValue(suffix, out float t) ||
            times.TryGetValue(state, out t) ||
            DefaultTimes.TryGetValue(suffix, out t) ||
            DefaultTimes.TryGetValue(state, out t))
        {
            return t;
        }

        return DefaultSampleTime;
    }

    /// <summary>
    /// Formats a time table the way the SampleTimes config entry stores it.
    /// The fixed "0.####" format keeps the generated default stable across
    /// runtimes (ToString() on a float is not guaranteed to be identical).
    /// </summary>
    private static string Serialize(Dictionary<string, float> times)
    {
        var sb = new StringBuilder();
        foreach (var kv in times)
        {
            if (sb.Length > 0)
            {
                sb.Append(';');
            }

            sb.Append(kv.Key).Append('=').Append(kv.Value.ToString("0.####", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Restricts the pose list to the selection saved in the config
    /// (all / emotes / idles / a single pose state).
    /// </summary>
    private static List<PoseInfo> FilterBySelection(List<PoseInfo> poses)
    {
        string sel = Plugin.SelectedPosesConfig.Value;
        if (string.IsNullOrWhiteSpace(sel) || sel == StickerButton.KeyAll)
        {
            return poses;
        }

        List<PoseInfo> result;
        if (sel == StickerButton.KeyEmotes)
        {
            result = poses.FindAll(p => !p.IsIdle);
        }
        else if (sel == StickerButton.KeyIdles)
        {
            result = poses.FindAll(p => p.IsIdle);
        }
        else
        {
            result = poses.FindAll(p => string.Equals(p.State, sel, StringComparison.OrdinalIgnoreCase));
        }

        if (result.Count == 0)
        {
            Plugin.Log.LogWarning($"Selection '{sel}' matched no poses — generating all.");
            return poses;
        }

        Plugin.Log.LogInfo($"Pose selection '{sel}': generating {result.Count} pose(s).");
        return result;
    }
}
