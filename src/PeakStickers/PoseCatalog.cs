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
        ClipName = null;
        ClipOccurrence = 0;
    }

    private PoseInfo(string clipName, int occurrence, float time)
    {
        State = clipName;
        Time = time;
        IsIdle = false;
        IdleIndex = 0;
        ClipName = clipName;
        ClipOccurrence = occurrence;
    }

    /// <summary>A pose sampled straight from an animation clip.</summary>
    internal static PoseInfo FromClip(string clipName, int occurrence, float time)
    {
        return new PoseInfo(clipName, occurrence, time);
    }

    /// <summary>Animator state (or clip name when <see cref="IsClip"/>).</summary>
    internal string State { get; }

    internal float Time { get; }

    internal bool IsIdle { get; }

    internal int IdleIndex { get; }

    /// <summary>True when the pose is a clip sampled outside the state machine.</summary>
    internal bool IsClip => ClipName != null;

    /// <summary>Clip to sample, null for state poses.</summary>
    internal string? ClipName { get; }

    /// <summary>
    /// Which of the clips sharing <see cref="ClipName"/> to use (0 = first).
    /// The controller can hold several different animations under one name.
    /// </summary>
    internal int ClipOccurrence { get; }

    /// <summary>Config key that selects this pose.</summary>
    internal string Key => ClipName != null ? ClipKey(ClipName, ClipOccurrence) : State;

    internal static string ClipKey(string clipName, int occurrence)
    {
        return $"clip:{clipName}#{occurrence}";
    }
}

/// <summary>One line of the pose selector: a name and, on the right, its versions.</summary>
internal sealed class PoseRow
{
    internal PoseRow(string text, string? key)
    {
        Text = text;
        Key = key;
    }

    internal string Text { get; }

    /// <summary>
    /// Selection key of the row itself, or null when the row only carries
    /// version buttons.
    /// </summary>
    internal string? Key { get; set; }

    /// <summary>
    /// The different animations that share this row, as (key, buttonLabel, fullCaption) tuples.
    /// </summary>
    internal List<(string key, string label, string caption)> Versions { get; } =
        new List<(string, string, string)>();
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
            { "Idle6", 0.5f },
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
    private const int MaxVariantsPerRow = 5;

    /// <summary>
    /// Trailing underscore tokens treated as directional/speed variants of a
    /// base clip name. The button label is simply their first letter.
    /// </summary>
    private static readonly HashSet<string> VariantTokens =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "L", "LFT", "LEFT",
            "R", "RGT", "RIGHT",
            "F", "FWD", "FRONT",
            "B", "BCK", "BACK",
            "U", "UP",
            "D", "DWN", "DOWN",
            "FAST", "SLOW",
        };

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

    /// <summary>
    /// Every animation of the controller, one entry per clip instance.
    /// <para>
    /// The controller references the same clip several times, and it also
    /// holds different animations under one name. Only repeated references to
    /// the very same clip are collapsed; everything else is offered as a
    /// version of its name, so any of them can be picked.
    /// </para>
    /// </summary>
    internal static List<(string key, string name, int occurrence)> GetClipEntries(
        RuntimeAnimatorController? controller)
    {
        var entries = new List<(string, string, int)>();
        if (controller == null)
        {
            return entries;
        }

        var seen = new HashSet<AnimationClip>();
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var clip in controller.animationClips)
        {
            if (clip == null || string.IsNullOrEmpty(clip.name))
            {
                continue;
            }

            // Position among every clip with this name: that is what the key
            // has to resolve to, repeated references included.
            occurrences.TryGetValue(clip.name, out int occurrence);
            occurrences[clip.name] = occurrence + 1;

            if (!seen.Add(clip))
            {
                continue;
            }

            entries.Add((PoseInfo.ClipKey(clip.name, occurrence), clip.name, occurrence));
        }

        return entries;
    }

    /// <summary>Clip name as shown in the selector: no prefix, no underscores.</summary>
    private static string DisplayName(string name)
    {
        const string prefix = "A_Scout_";
        string s = name.StartsWith(prefix, StringComparison.Ordinal) ? name.Substring(prefix.Length) : name;
        return s.Replace('_', ' ');
    }

    /// <summary>Everything the pose dropdown offers, in display order.</summary>
    internal static List<PoseRow> GetOptionRows(RuntimeAnimatorController? controller)
    {
        var states = GetPoseStates();
        int emotes = 0, idles = 0;
        foreach (var (_, isIdle) in states)
        {
            if (isIdle)
            {
                idles++;
            }
            else
            {
                emotes++;
            }
        }

        var rows = new List<PoseRow>
        {
            new PoseRow($"Todas ({states.Count})", StickerButton.KeyAll),
            new PoseRow($"Solo emotes ({emotes})", StickerButton.KeyEmotes),
            new PoseRow($"Solo idles ({idles})", StickerButton.KeyIdles),
        };

        var clips = GetClipEntries(controller);
        var stateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var idleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (state, isIdle) in states)
        {
            stateNames.Add(state);
            if (isIdle)
            {
                idleNames.Add(state);
            }
        }

        if (clips.Count > 0)
        {
            int baseCount = states.Count + CountExtraBaseGroups(clips, stateNames);
            int fullCount = states.Count + CountWithVersions(clips, stateNames, idleNames);
            rows.Add(new PoseRow($"Todos los clips ({baseCount})", StickerButton.KeyClips));
            rows.Add(new PoseRow($"Todo con versiones ({fullCount})", StickerButton.KeyClipVersions));
        }

        var firstClipByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, name, _) in clips)
        {
            if (!firstClipByName.ContainsKey(name))
            {
                firstClipByName[name] = key;
            }
        }

        var stateRows = new List<PoseRow>(states.Count);
        foreach (var (state, isIdle) in states)
        {
            var row = new PoseRow(StateSuffix(state), state);
            if (isIdle && firstClipByName.TryGetValue(state, out string? clipKey))
            {
                row.Versions.Add((clipKey, "V", $"{row.Text} (V)"));
            }

            stateRows.Add(row);
        }

        stateRows.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Text, b.Text));
        rows.AddRange(stateRows);

        if (clips.Count > 0)
        {
            var clipRows = new List<PoseRow>();
            AddClipRows(clipRows, clips, stateNames);
            clipRows.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Text, b.Text));
            rows.AddRange(clipRows);
        }

        return rows;
    }

    /// <summary>
    /// Groups clips by base name (stripping directional/speed suffixes like
    /// _L, _R, _FWD, _UP) up to <see cref="MaxVariantsPerRow"/> buttons per
    /// row. When a base clip exists, clicking the row selects it and only the
    /// variant buttons appear on the right. Single clips already listed as
    /// emote/idle states are skipped to avoid duplicates.
    /// </summary>
    private static void AddClipRows(
        List<PoseRow> rows,
        List<(string key, string name, int occurrence)> clips,
        HashSet<string> existingStateNames)
    {
        var groupOrder = new List<string>();
        var groups = new Dictionary<string, List<(string key, string name, string label)>>(StringComparer.Ordinal);

        foreach (var (key, name, _) in clips)
        {
            if (existingStateNames.Contains(name))
            {
                continue;
            }

            var (baseName, label) = SplitVariant(name);
            if (!groups.TryGetValue(baseName, out var list))
            {
                list = new List<(string, string, string)>();
                groups[baseName] = list;
                groupOrder.Add(baseName);
            }

            list.Add((key, name, label));
        }

        foreach (var baseName in groupOrder)
        {
            var items = groups[baseName];

            // Single clip: skip if already listed above as an emote/idle state,
            // otherwise keep its full name as a plain row.
            if (items.Count == 1)
            {
                if (!existingStateNames.Contains(items[0].name))
                {
                    rows.Add(new PoseRow(DisplayName(items[0].name), items[0].key));
                }

                continue;
            }

            // Separate base clips (no suffix) from suffixed variants.
            var baseItems = new List<(string key, string name, string label)>();
            var variantItems = new List<(string key, string name, string label)>();
            foreach (var item in items)
            {
                if (item.label.Length == 0)
                {
                    baseItems.Add(item);
                }
                else
                {
                    variantItems.Add(item);
                }
            }

            // Option A: if there is a single base clip + variants, the row text
            // selects the base clip and only the variants become buttons.
            bool rowSelectsBase = baseItems.Count == 1 && variantItems.Count > 0;
            int buttonCount = rowSelectsBase ? variantItems.Count : items.Count;

            if (buttonCount <= MaxVariantsPerRow)
            {
                if (rowSelectsBase)
                {
                    var row = new PoseRow(DisplayName(baseName), baseItems[0].key);
                    AppendVariantButtons(row, variantItems, useLettersOnly: false);
                    rows.Add(row);
                }
                else
                {
                    var row = new PoseRow(DisplayName(baseName), null);
                    bool lettersOnly = variantItems.Count == 0;
                    AppendVariantButtons(row, items, useLettersOnly: lettersOnly);
                    rows.Add(row);
                }

                continue;
            }

            // Too many variants for one row: fall back to grouping by exact
            // clip name (still capped at MaxVariantsPerRow buttons per row).
            AddExactNameRows(rows, items);
        }
    }

    private static void AddExactNameRows(
        List<PoseRow> rows,
        List<(string key, string name, string label)> items)
    {
        var nameOrder = new List<string>();
        var byName = new Dictionary<string, List<(string key, string name, string label)>>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (!byName.TryGetValue(item.name, out var list))
            {
                list = new List<(string, string, string)>();
                byName[item.name] = list;
                nameOrder.Add(item.name);
            }

            list.Add(item);
        }

        foreach (var name in nameOrder)
        {
            var list = byName[name];
            if (list.Count == 1)
            {
                rows.Add(new PoseRow(DisplayName(name), list[0].key));
                continue;
            }

            for (int offset = 0; offset < list.Count; offset += MaxVariantsPerRow)
            {
                int count = Math.Min(MaxVariantsPerRow, list.Count - offset);
                var row = new PoseRow(DisplayName(name), null);
                for (int i = 0; i < count; i++)
                {
                    string lbl = VersionLabel(offset + i);
                    row.Versions.Add((list[offset + i].key, lbl, $"{DisplayName(name)} ({lbl})"));
                }

                rows.Add(row);
            }
        }
    }

    private static void AppendVariantButtons(
        PoseRow row,
        List<(string key, string name, string label)> items,
        bool useLettersOnly)
    {
        if (useLettersOnly)
        {
            for (int i = 0; i < items.Count; i++)
            {
                string lbl = VersionLabel(i);
                row.Versions.Add((items[i].key, lbl, $"{DisplayName(items[i].name)} ({lbl})"));
            }

            return;
        }

        // Count occurrences of each label and full name so duplicates stay distinguishable.
        var totals = new Dictionary<string, int>(StringComparer.Ordinal);
        var nameTotals = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            string lbl = item.label.Length > 0 ? item.label : "A";
            totals.TryGetValue(lbl, out int c);
            totals[lbl] = c + 1;

            nameTotals.TryGetValue(item.name, out int nc);
            nameTotals[item.name] = nc + 1;
        }

        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            string lbl = item.label.Length > 0 ? item.label : "A";
            string finalLabel;
            if (totals[lbl] > 1)
            {
                seen.TryGetValue(lbl, out int n);
                n++;
                seen[lbl] = n;
                finalLabel = $"{lbl}{n}";
            }
            else
            {
                finalLabel = lbl;
            }

            string fullName = DisplayName(item.name);
            string caption = nameTotals[item.name] > 1 ? $"{fullName} ({finalLabel})" : fullName;
            row.Versions.Add((item.key, finalLabel, caption));
        }
    }

    private static (string baseName, string label) SplitVariant(string name)
    {
        int idx = name.LastIndexOf('_');
        if (idx <= 0)
        {
            return (name, string.Empty);
        }

        string head = name.Substring(0, idx);
        string tail = name.Substring(idx + 1);
        if (VariantTokens.Contains(tail))
        {
            return (head, char.ToUpperInvariant(tail[0]).ToString());
        }

        return (name, string.Empty);
    }

    /// <summary>How many distinct extra base poses exist outside the emote/idle states.</summary>
    private static int CountExtraBaseGroups(
        List<(string key, string name, int occurrence)> clips,
        HashSet<string> stateNames)
    {
        var bases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, name, _) in clips)
        {
            if (stateNames.Contains(name))
            {
                continue;
            }

            bases.Add(SplitVariant(name).baseName);
        }

        return bases.Count;
    }

    /// <summary>Extra clips + idle [V] clip variants (excluding duplicate emote clips).</summary>
    private static int CountWithVersions(
        List<(string key, string name, int occurrence)> clips,
        HashSet<string> stateNames,
        HashSet<string> idleNames)
    {
        int count = 0;
        foreach (var (_, name, _) in clips)
        {
            if (!stateNames.Contains(name) || idleNames.Contains(name))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>A, B, C ... Z, AA, AB, ...</summary>
    private static string VersionLabel(int index)
    {
        var sb = new StringBuilder();
        int n = index;
        do
        {
            sb.Insert(0, (char)('A' + (n % 26)));
            n = (n / 26) - 1;
        }
        while (n >= 0);

        return sb.ToString();
    }

    /// <summary>Label for a selection key, falling back to "all".</summary>
    internal static string CaptionFor(List<PoseRow> rows, string key)
    {
        foreach (var row in rows)
        {
            if (row.Key != null && string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return row.Text;
            }

            foreach (var (versionKey, _, versionCaption) in row.Versions)
            {
                if (string.Equals(versionKey, key, StringComparison.Ordinal))
                {
                    return versionCaption;
                }
            }
        }

        foreach (var row in rows)
        {
            if (row.Key == StickerButton.KeyAll)
            {
                return row.Text;
            }
        }

        return "Todas";
    }

    /// <summary>Poses to capture, already filtered by the saved selection.</summary>
    internal static List<PoseInfo> BuildSelected(RuntimeAnimatorController? controller, bool log = true)
    {
        var times = ParseSampleTimes(Plugin.SampleTimesConfig.Value);
        string sel = Plugin.SelectedPosesConfig.Value ?? string.Empty;
        bool all = string.IsNullOrWhiteSpace(sel) || sel == StickerButton.KeyAll;
        bool emotes = sel == StickerButton.KeyEmotes;
        bool idles = sel == StickerButton.KeyIdles;
        bool allClips = sel == StickerButton.KeyClips;
        bool allVersions = sel == StickerButton.KeyClipVersions;
        bool singleClip = sel.StartsWith("clip:", StringComparison.Ordinal);

        var list = new List<PoseInfo>();

        var states = GetPoseStates();
        var stateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var idleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (state, isIdle) in states)
        {
            stateNames.Add(state);
            if (isIdle)
            {
                idleNames.Add(state);
            }
        }

        // State poses: emotes and idle variants, played through the animator.
        // Also included at the start of "all clips" and "all versions" so all
        // 22 emotes + 8 animator idles are always present.
        if (!singleClip)
        {
            foreach (var (state, isIdle) in states)
            {
                if (emotes && isIdle)
                {
                    continue;
                }

                if (idles && !isIdle)
                {
                    continue;
                }

                if (!all && !emotes && !idles && !allClips && !allVersions
                    && !string.Equals(state, sel, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int idleIndex = isIdle ? IdleIndexOf(state) : 0;
                list.Add(new PoseInfo(state, SampleTime(times, state), isIdle, idleIndex));
            }
        }

        // Clip poses: sampled directly, bypassing the state machine.
        if (allClips || allVersions || singleClip)
        {
            var clipEntries = GetClipEntries(controller);
            if (allClips)
            {
                // One sticker per extra base pose (skipping emote/idle states
                // already added above, and preferring the unsuffixed base clip).
                var order = new List<string>();
                var chosen = new Dictionary<string, (string name, int occurrence, bool isBase)>(StringComparer.Ordinal);
                foreach (var (_, name, occurrence) in clipEntries)
                {
                    if (stateNames.Contains(name))
                    {
                        continue;
                    }

                    var (baseName, label) = SplitVariant(name);
                    bool isBase = label.Length == 0;
                    if (!chosen.TryGetValue(baseName, out var existing))
                    {
                        order.Add(baseName);
                        chosen[baseName] = (name, occurrence, isBase);
                    }
                    else if (!existing.isBase && isBase)
                    {
                        chosen[baseName] = (name, occurrence, true);
                    }
                }

                foreach (var baseName in order)
                {
                    var (name, occurrence, _) = chosen[baseName];
                    list.Add(PoseInfo.FromClip(name, occurrence, SampleTime(times, name)));
                }
            }
            else if (allVersions)
            {
                // All extra clips with every variant, plus the [V] clip
                // versions of Idle1..Idle8 (skipping duplicate emote clips).
                foreach (var (_, name, occurrence) in clipEntries)
                {
                    if (stateNames.Contains(name) && !idleNames.Contains(name))
                    {
                        continue;
                    }

                    list.Add(PoseInfo.FromClip(name, occurrence, SampleTime(times, name)));
                }
            }
            else
            {
                foreach (var (key, name, occurrence) in clipEntries)
                {
                    if (key == sel)
                    {
                        list.Add(PoseInfo.FromClip(name, occurrence, SampleTime(times, name)));
                    }
                }
            }
        }

        if (list.Count == 0)
        {
            Plugin.Log.LogWarning($"Selection '{sel}' matched no poses — generating all.");
            foreach (var (state, isIdle) in GetPoseStates())
            {
                int idleIndex = isIdle ? IdleIndexOf(state) : 0;
                list.Add(new PoseInfo(state, SampleTime(times, state), isIdle, idleIndex));
            }
        }

        if (log)
        {
            Plugin.Log.LogInfo($"Pose selection '{sel}': generating {list.Count} pose(s).");
        }

        return list;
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
}
