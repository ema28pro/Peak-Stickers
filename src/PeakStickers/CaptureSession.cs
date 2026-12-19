using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace PeakStickers;

/// <summary>
/// Owns everything that has to be borrowed from the game while stickers are
/// being captured: the passport dummy, its animator and camera, the layer and
/// renderer isolation, and the render targets.
/// <para>
/// The state is saved on <see cref="Begin"/> and put back by
/// <see cref="Restore"/>, which must always run (the generator calls it from
/// its finally block, even if the passport is closed mid-generation).
/// </para>
/// </summary>
internal sealed class CaptureSession : IDisposable
{
    /// <summary>
    /// Probes only need to know whether the character covers any pixel, so
    /// they render at a fraction of the final size.
    /// </summary>
    private const int ProbeSize = 256;

    // Full-body framing used by the passport itself (PassportManager.CameraOut).
    private static readonly Vector3 FullBodyLocalPos = new Vector3(0f, 1.05f, 1f);
    private const float FullBodyOrthoSize = 1.3f;

    /// <summary>
    /// Time advanced (in steps) after switching state, so transitions finish
    /// before the pose is frozen and captured.
    /// </summary>
    private const int SettleSteps = 20;

    private const float SettleStep = 0.05f;

    private readonly StickerSettings settings;
    private readonly int rtSize;

    private readonly PlayerCustomizationDummy? dummy;
    private readonly Animator? anim;
    private readonly Camera? cam;
    private readonly UniversalAdditionalCameraData? urp;

    // --- Saved state (nothing is modified before it is stored here) ----------
    private RuntimeAnimatorController? origController;
    private float origSpeed;
    private bool savedAnimEnabled;
    private bool swapped;

    private CameraClearFlags savedClear;
    private Color savedBg;
    private RenderTexture? savedTarget;
    private int savedMask;
    private float savedOrtho;
    private float savedFarClip;
    private Vector3 savedLocalPos;
    private Rect savedRect;
    private bool savedCamEnabled;
    private bool savedPost;

    private HashSet<Renderer> keep = new HashSet<Renderer>();
    private int stickerLayer;
    private readonly List<(GameObject go, int layer)> savedLayers = new List<(GameObject, int)>();
    private readonly List<(Renderer r, bool enabled)> savedDisabled = new List<(Renderer, bool)>();
    private readonly List<(SkinnedMeshRenderer smr, bool value)> savedUwo = new List<(SkinnedMeshRenderer, bool)>();

    // --- Capture targets -----------------------------------------------------
    private RenderTexture? rt;
    private Texture2D? tex;
    private Color32[] pixels = Array.Empty<Color32>();
    private Color32[]? dualBlack;
    private Color32[]? dualWhite;
    private bool dualMode;
    private bool dualDiagLogged;

    // --- Chosen capture configuration (probed until something renders) ------
    private bool useForcedFraming = true;
    private bool useLayers = true;
    private bool useRenderersOff = true;

    private readonly Color clear = new Color(0f, 0f, 0f, 0f);

    internal CaptureSession(PassportManager manager, StickerSettings settings)
    {
        this.settings = settings;
        rtSize = settings.Resolution * settings.Supersample;

        dummy = manager.dummy;
        anim = dummy != null ? dummy.anim : null;
        cam = manager.dummyCamera;
        urp = cam != null ? cam.GetComponent<UniversalAdditionalCameraData>() : null;
    }

    /// <summary>True when the dummy, its animator and the camera are all usable.</summary>
    internal bool IsValid => dummy != null && anim != null && dummy.refs != null && cam != null;

    /// <summary>False once the passport destroyed the objects we borrowed.</summary>
    internal bool IsAlive => cam != null && anim != null;

    /// <summary>True when at least one capture configuration rendered the character.</summary>
    internal bool ProbeOk { get; private set; }

    /// <summary>
    /// True when the render texture has no usable alpha and every frame is
    /// rendered twice (black + white background) to recover coverage.
    /// </summary>
    internal bool DualMode => dualMode;

    /// <summary>
    /// The last captured frame. The array is reused between captures, so read
    /// it (hash it, downsample it) before capturing again.
    /// </summary>
    internal Color32[] Pixels => pixels;

    /// <summary>
    /// Saves the game state, isolates the character, probes the capture
    /// configurations and leaves the first frame in <see cref="Pixels"/>.
    /// </summary>
    internal void Begin()
    {
        if (dummy == null || anim == null || cam == null)
        {
            throw new InvalidOperationException("Passport preview is not available.");
        }

        SaveState();
        BuildIsolation();
        CreateTargets();

        // Accurate skinned bounds so the auto-framing fits each pose exactly.
        foreach (var r in keep)
        {
            if (r is SkinnedMeshRenderer smr)
            {
                savedUwo.Add((smr, smr.updateWhenOffscreen));
                smr.updateWhenOffscreen = true;
            }
        }

        SetupAnimator();
        SetupCamera();
        Probe();

        if (ProbeOk)
        {
            ApplyFraming(useForcedFraming);
            ApplyIsolation(useLayers, useRenderersOff);
            Capture();
            Plugin.Log.LogInfo(
                $"Capture config: forcedFrame={useForcedFraming}, layers={useLayers}, " +
                $"renderersOff={useRenderersOff}, dualMode={dualMode}, covered={ImageOps.CountCovered(pixels)}");
            if (!useLayers || !useRenderersOff)
            {
                Plugin.Log.LogWarning("Isolation unavailable — stickers may include the scene background.");
            }
        }
        else
        {
            Plugin.Log.LogError("The character never rendered in the capture camera. See probe lines above.");
        }
    }

    /// <summary>Freezes the animator on the sample frame of a pose.</summary>
    internal void ApplyPose(PoseInfo p)
    {
        if (anim == null)
        {
            return;
        }

        // PrepareFrame() disables the animator to protect the frozen pose, so
        // it has to come back before the next pose can be applied.
        anim.enabled = true;
        anim.speed = 1f;

        if (p.IsClip)
        {
            var clip = FindClip(p.ClipName!, p.ClipOccurrence);
            if (clip != null)
            {
                ApplyClip(clip, p.Time);
            }
            else
            {
                Plugin.Log.LogWarning($"Clip '{p.ClipName}' is not in the controller anymore.");
            }

            return;
        }

        if (!p.IsIdle)
        {
            anim.SetBool("Emote", true);
        }

        if (p.IsIdle && !StateMatches(anim, p.State))
        {
            // The idle variants are not playable states in every controller:
            // sample the clip that carries the same name instead.
            var clip = FindClip(p.State, 0);
            if (clip != null)
            {
                ApplyClip(clip, p.Time);
            }
            else
            {
                Plugin.Log.LogWarning($"Pose '{p.State}' is neither a playable state nor a clip.");
            }

            return;
        }

        // Let the state machine settle on this state before seeking, so the
        // capture is not taken in the middle of a transition.
        for (int i = 0; i < SettleSteps; i++)
        {
            anim.Update(SettleStep);
        }

        anim.Play(p.State, 0, p.Time);
        anim.speed = 0f;
        anim.Update(0.02f);
    }

    /// <summary>Controller the poses are taken from.</summary>
    internal RuntimeAnimatorController? Controller => anim != null ? anim.runtimeAnimatorController : null;

    /// <summary>Every clip of the controller.</summary>
    internal AnimationClip[] GetControllerClips()
    {
        var ctrl = Controller;
        return ctrl != null ? ctrl.animationClips : Array.Empty<AnimationClip>();
    }

    /// <summary>
    /// Looks up a clip by name. The controller can hold several different
    /// animations under the same name, so the caller can ask for the n-th one.
    /// </summary>
    internal AnimationClip? FindClip(string name, int occurrence)
    {
        int seen = 0;
        foreach (var clip in GetControllerClips())
        {
            if (clip != null && clip.name == name)
            {
                if (seen == occurrence)
                {
                    return clip;
                }

                seen++;
            }
        }

        return null;
    }

    /// <summary>
    /// Poses the dummy with a clip directly, bypassing the state machine (and
    /// therefore any parameter the controller rewrites on every evaluation).
    /// </summary>
    internal void ApplyClip(AnimationClip clip, float normalizedTime)
    {
        if (anim == null || clip == null)
        {
            return;
        }

        // Reset to the bind/default pose first, so curves the clip does not
        // animate do not leak in from the previous pose.
        anim.enabled = true;
        anim.Rebind();
        anim.Update(0f);

        // The animator must not fight the sampled pose.
        anim.enabled = false;

        float length = clip.length;
        float time = length > 0f && !float.IsInfinity(length) && !float.IsNaN(length)
            ? normalizedTime * length
            : 0f;
        clip.SampleAnimation(anim.gameObject, time);
    }

    /// <summary>
    /// Re-asserts the winning capture configuration (a tab switch may have
    /// tweened the camera meanwhile) and fits the view to this pose.
    /// </summary>
    internal void PrepareFrame()
    {
        if (cam == null)
        {
            return;
        }

        // Hard freeze: the game keeps driving the dummy (it re-applies its own
        // idle every frame), and a single frame is enough to lose the pose
        // between ApplyPose and the capture.
        if (anim != null)
        {
            anim.enabled = false;
        }

        ApplyFraming(useForcedFraming);
        ApplyIsolation(useLayers, useRenderersOff);

        // Per-pose auto-framing: fit this pose (extended arms, lying down, ...)
        // inside the view with margin for the outline.
        float edge = ((settings.Border + 8f) * 2f) / settings.Resolution;
        float margin = Mathf.Max(1.03f, 1f / Mathf.Max(0.25f, 1f - edge));
        FitCameraToBounds(cam, keep, margin);
    }

    /// <summary>Renders the current pose into <see cref="Pixels"/>.</summary>
    internal void Capture()
    {
        if (cam == null || rt == null || tex == null)
        {
            return;
        }

        CaptureInto(rt, tex, pixels, ref dualBlack, ref dualWhite);
    }

    /// <summary>
    /// Renders one frame into <paramref name="dst"/>, falling back to the
    /// dual-background capture the first time the render target turns out to
    /// have no usable alpha channel.
    /// </summary>
    private void CaptureInto(
        RenderTexture target,
        Texture2D targetTex,
        Color32[] dst,
        ref Color32[]? black,
        ref Color32[]? white)
    {
        if (cam == null)
        {
            return;
        }

        if (!dualMode)
        {
            cam.backgroundColor = clear;
            cam.targetTexture = target;
            cam.Render();
            cam.targetTexture = savedTarget;
            ReadInto(target, targetTex, dst);

            if (!ImageOps.CornersOpaque(dst, target.width))
            {
                return;
            }

            Plugin.Log.LogWarning("Render texture alpha unavailable, using dual-background capture.");
            dualMode = true;
        }

        RenderDualInto(target, targetTex, dst, ref black, ref white);
    }

    /// <summary>Puts every borrowed object back the way it was found.</summary>
    internal void Restore()
    {
        var active = RenderTexture.active;
        if (active != null && active == rt)
        {
            RenderTexture.active = null;
        }

        if (cam != null)
        {
            cam.targetTexture = savedTarget;
            cam.clearFlags = savedClear;
            cam.backgroundColor = savedBg;
            cam.cullingMask = savedMask;
            cam.orthographicSize = savedOrtho;
            cam.farClipPlane = savedFarClip;
            cam.rect = savedRect;
            cam.transform.localPosition = savedLocalPos;
            cam.enabled = savedCamEnabled;
            if (urp != null)
            {
                urp.renderPostProcessing = savedPost;
            }
        }

        foreach (var (go, layer) in savedLayers)
        {
            if (go != null)
            {
                go.layer = layer;
            }
        }

        foreach (var (r, enabled) in savedDisabled)
        {
            if (r != null)
            {
                r.enabled = enabled;
            }
        }

        foreach (var (smr, uwo) in savedUwo)
        {
            if (smr != null)
            {
                smr.updateWhenOffscreen = uwo;
            }
        }

        if (anim != null)
        {
            if (swapped)
            {
                anim.runtimeAnimatorController = origController;
            }

            anim.Rebind();
            anim.SetFloat("Idle", 3f);
            anim.speed = origSpeed;
            anim.enabled = savedAnimEnabled;
            anim.Update(0.02f);
        }
    }

    public void Dispose()
    {
        if (rt != null)
        {
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            rt = null;
        }

        if (tex != null)
        {
            UnityEngine.Object.DestroyImmediate(tex);
            tex = null;
        }

        pixels = Array.Empty<Color32>();
        dualBlack = null;
        dualWhite = null;
    }

    // --- Setup ---------------------------------------------------------------

    private void SaveState()
    {
        origController = anim!.runtimeAnimatorController;
        origSpeed = anim.speed;
        savedAnimEnabled = anim.enabled;

        savedClear = cam!.clearFlags;
        savedBg = cam.backgroundColor;
        savedTarget = cam.targetTexture;
        savedMask = cam.cullingMask;
        savedOrtho = cam.orthographicSize;
        savedFarClip = cam.farClipPlane;
        savedLocalPos = cam.transform.localPosition;
        savedRect = cam.rect;
        savedCamEnabled = cam.enabled;
        savedPost = urp != null && urp.renderPostProcessing;
    }

    private void BuildIsolation()
    {
        var root = dummy!.transform;
        keep = BuildKeepSet(dummy.refs!);
        stickerLayer = FindUnusedLayer();

        // Isolate the character: the dummy subtree PLUS any character renderer
        // that lives outside it. Only objects moved to the sticker layer are
        // visible to the capture camera (which culls everything else), so the
        // model renders no matter where in the scene it is assembled.
        var layered = new HashSet<GameObject>();
        void AddLayerObject(GameObject? go)
        {
            if (go != null && layered.Add(go))
            {
                savedLayers.Add((go, go.layer));
            }
        }

        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            AddLayerObject(t.gameObject);
        }

        foreach (var r in keep)
        {
            AddLayerObject(r.gameObject);
        }

        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            if (!keep.Contains(r))
            {
                savedDisabled.Add((r, r.enabled));
            }
        }
    }

    private void CreateTargets()
    {
        rt = new RenderTexture(rtSize, rtSize, 24, RenderTextureFormat.ARGB32);
        rt.Create();
        tex = new Texture2D(rtSize, rtSize, TextureFormat.RGBA32, false);
        pixels = new Color32[rtSize * rtSize];
    }

    /// <summary>
    /// Resolves the controller that capture will use: the live character's
    /// controller when available, otherwise the dummy's. Mirrors
    /// <see cref="SetupAnimator"/>, so the slow-generation threshold and the
    /// actual jobs are computed against the same controller.
    /// </summary>
    internal static RuntimeAnimatorController? ResolveCaptureController(PlayerCustomizationDummy? dummy)
    {
        var origController = dummy != null && dummy.anim != null ? dummy.anim.runtimeAnimatorController : null;

        var ch = Character.localCharacter;
        if (ch != null && ch.refs != null)
        {
            if (ch.refs.animator != null)
            {
                return ch.refs.animator.runtimeAnimatorController;
            }

            if (ch.refs.animations != null)
            {
                return ch.refs.animations.defaultController;
            }
        }

        return origController;
    }

    private void SetupAnimator()
    {
        // --- Give the dummy the real character controller so every pose state exists
        var charController = ResolveCaptureController(dummy);

        if (charController != null && charController != origController)
        {
            anim!.runtimeAnimatorController = charController;
            swapped = true;
        }

        anim!.enabled = true;
        anim.Rebind();
        anim.SetFloat("Idle", 3f);
        anim.speed = 1f;
        anim.Update(0.02f);

        Plugin.Log.LogInfo(
            $"Animator setup: enabled={anim.enabled} (was {savedAnimEnabled}), " +
            $"active={anim.gameObject.activeInHierarchy}, swapped={swapped}, " +
            $"dummyCtrl='{(origController != null ? origController.name : "null")}', " +
            $"useCtrl='{(anim.runtimeAnimatorController != null ? anim.runtimeAnimatorController.name : "null")}', " +
            $"stickerLayer={stickerLayer}, keep={keep.Count}, disabledNonChar={savedDisabled.Count}");
    }

    private void SetupCamera()
    {
        // Transparent background, full body framing. Culling/layers/renderers
        // are applied per probe below.
        cam!.enabled = true;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = clear;
        cam.rect = new Rect(0f, 0f, 1f, 1f);
        cam.orthographicSize = FullBodyOrthoSize;
        cam.transform.localPosition = FullBodyLocalPos;
        if (urp != null)
        {
            urp.renderPostProcessing = false;
        }

        int visibleChars = 0;
        foreach (var r in keep)
        {
            if (r != null && r.gameObject.activeInHierarchy && r.enabled && !r.forceRenderingOff)
            {
                visibleChars++;
            }
        }

        Plugin.Log.LogDebug(
            $"Capture env: camGOActive={cam.gameObject.activeInHierarchy}, camWorld={cam.transform.position}, " +
            $"charWorld={dummy!.transform.position}, visibleCharRenderers={visibleChars}/{keep.Count}, " +
            $"savedOrtho={savedOrtho}, savedPos={savedLocalPos}");
    }

    private void ApplyFraming(bool forced)
    {
        if (cam == null)
        {
            return;
        }

        cam.orthographicSize = forced ? FullBodyOrthoSize : savedOrtho;
        cam.transform.localPosition = forced ? FullBodyLocalPos : savedLocalPos;
    }

    private void ApplyIsolation(bool layers, bool renderersOff)
    {
        if (cam == null)
        {
            return;
        }

        cam.cullingMask = layers ? 1 << stickerLayer : savedMask;
        foreach (var (go, layer) in savedLayers)
        {
            if (go != null)
            {
                go.layer = layers ? stickerLayer : layer;
            }
        }

        foreach (var (r, enabled) in savedDisabled)
        {
            if (r != null)
            {
                r.enabled = renderersOff ? false : enabled;
            }
        }
    }

    // --- Probing -------------------------------------------------------------

    private void Probe()
    {
        var probeRt = new RenderTexture(ProbeSize, ProbeSize, 24, RenderTextureFormat.ARGB32);
        probeRt.Create();
        var probeTex = new Texture2D(ProbeSize, ProbeSize, TextureFormat.RGBA32, false);
        var probePx = new Color32[ProbeSize * ProbeSize];
        Color32[]? probeBlack = null;
        Color32[]? probeWhite = null;

        try
        {
            var probes = new List<(string label, bool forced, bool layers, bool rOff, bool ok)>();

            void ProbeOnce(string label, bool forced, bool layers, bool renderersOff)
            {
                ApplyFraming(forced);
                ApplyIsolation(layers, renderersOff);
                CaptureInto(probeRt, probeTex, probePx, ref probeBlack, ref probeWhite);

                int covered = ImageOps.CountCovered(probePx);
                probes.Add((label, forced, layers, renderersOff, covered > 0));
                Plugin.Log.LogDebug($"Probe '{label}': covered={covered}/{probePx.Length}px, {FrustumInfo()}");
            }

            // The static capture first: the character exactly as it stands
            // right now, nothing isolated. This is also the fallback sticker.
            ProbeOnce("static(raw+savedFrame)", forced: false, layers: false, renderersOff: false);
            ProbeOnce("isolated+forcedFrame", forced: true, layers: true, renderersOff: true);
            ProbeOnce("layersOnly+forcedFrame", forced: true, layers: true, renderersOff: false);
            ProbeOnce("raw+forcedFrame", forced: true, layers: false, renderersOff: false);
            ProbeOnce("isolated+savedFrame", forced: false, layers: true, renderersOff: true);

            // Pick the first working configuration, best output first.
            var preference = new[]
            {
                (forced: true, layers: true, rOff: true),
                (forced: true, layers: true, rOff: false),
                (forced: false, layers: true, rOff: true),
                (forced: true, layers: false, rOff: false),
                (forced: false, layers: false, rOff: false),
            };

            foreach (var cand in preference)
            {
                foreach (var p in probes)
                {
                    if (p.ok && p.forced == cand.forced && p.layers == cand.layers && p.rOff == cand.rOff)
                    {
                        ProbeOk = true;
                        useForcedFraming = cand.forced;
                        useLayers = cand.layers;
                        useRenderersOff = cand.rOff;
                        break;
                    }
                }

                if (ProbeOk)
                {
                    break;
                }
            }
        }
        finally
        {
            probeRt.Release();
            UnityEngine.Object.DestroyImmediate(probeRt);
            UnityEngine.Object.DestroyImmediate(probeTex);
        }
    }

    private string FrustumInfo()
    {
        var mr = dummy != null && dummy.refs != null ? dummy.refs.mainRenderer : null;
        if (mr == null || cam == null)
        {
            return "no mainRenderer";
        }

        var c = cam.WorldToViewportPoint(mr.bounds.center);
        return $"mainRig vp=({c.x:F2},{c.y:F2},z={c.z:F1}), boundsSize={mr.bounds.size:F1}";
    }

    // --- Rendering -----------------------------------------------------------

    private static void ReadInto(RenderTexture source, Texture2D target, Color32[] dst)
    {
        var prev = RenderTexture.active;
        RenderTexture.active = source;
        target.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
        RenderTexture.active = prev;

        // GetPixelData hands back a view over the CPU texture, so the frame
        // lands in our reusable buffer without allocating a new array per pose.
        try
        {
            target.GetPixelData<Color32>(0).CopyTo(dst);
        }
        catch (Exception e)
        {
            Plugin.Log.LogDebug($"GetPixelData unavailable ({e.Message}); falling back to GetPixels32.");
            Array.Copy(target.GetPixels32(), dst, dst.Length);
        }
    }

    private void RenderDualInto(
        RenderTexture target,
        Texture2D targetTex,
        Color32[] dst,
        ref Color32[]? black,
        ref Color32[]? white)
    {
        if (cam == null)
        {
            return;
        }

        // Only the rare alpha-less path needs the extra full-size buffers.
        black ??= new Color32[dst.Length];
        white ??= new Color32[dst.Length];

        cam.targetTexture = target;

        cam.backgroundColor = Color.black;
        cam.Render();
        ReadInto(target, targetTex, black);

        cam.backgroundColor = Color.white;
        cam.Render();
        ReadInto(target, targetTex, white);

        cam.targetTexture = savedTarget;
        cam.backgroundColor = clear;

        if (!dualDiagLogged)
        {
            dualDiagLogged = true;
            bool identical = ImageOps.Hash(black) == ImageOps.Hash(white);
            Plugin.Log.LogInfo(
                $"Dual capture diag: blackCovered={ImageOps.CountCovered(black)}/{black.Length}px, " +
                $"whiteCovered={ImageOps.CountCovered(white)}/{white.Length}px, identical={identical}");
            if (identical)
            {
                Plugin.Log.LogError("Black and white renders are identical — RT readback or clear color is not working.");
            }
        }

        ImageOps.CombineDual(black, white, dst);
    }

    private static bool StateMatches(Animator anim, string stateName)
    {
        var info = anim.GetCurrentAnimatorStateInfo(0);
        return info.IsName(stateName) || info.IsName("Base Layer." + stateName);
    }

    // --- Which renderers belong to the character -----------------------------

    private static HashSet<Renderer> BuildKeepSet(CustomizationRefs refs)
    {
        // Never cached: the passport dummy can be recreated between scenes.
        var keep = new HashSet<Renderer>();

        void AddRenderers(object? value)
        {
            switch (value)
            {
                case Renderer r when r != null:
                    keep.Add(r);
                    break;
                case GameObject go when go != null:
                    foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                    {
                        keep.Add(r);
                    }

                    break;
                case Array arr:
                    foreach (var item in arr)
                    {
                        AddRenderers(item);
                    }

                    break;
            }
        }

        if (refs.AllRenderers != null)
        {
            foreach (var r in refs.AllRenderers)
            {
                if (r != null)
                {
                    keep.Add(r);
                }
            }
        }

        foreach (var field in typeof(CustomizationRefs).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            // Shadow-catcher duplicates would draw a black blob on transparency.
            if (field.Name.Contains("Shadow", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            AddRenderers(field.GetValue(refs));
        }

        return keep;
    }

    private static int FindUnusedLayer()
    {
        for (int i = 31; i >= 0; i--)
        {
            if (string.IsNullOrEmpty(LayerMask.LayerToName(i)))
            {
                return i;
            }
        }

        return 31;
    }

    /// <summary>
    /// Fits the camera view to the live bounds of the visible character
    /// renderers, so every pose (extended arms, lying down, ...) fits inside
    /// the frame with margin for the outline.
    /// </summary>
    private static bool FitCameraToBounds(Camera cam, HashSet<Renderer> keep, float margin)
    {
        bool found = false;
        var b = default(Bounds);
        foreach (var r in keep)
        {
            if (r == null || !r.gameObject.activeInHierarchy || !r.enabled || r.forceRenderingOff)
            {
                continue;
            }

            if (!found)
            {
                b = r.bounds;
                found = true;
            }
            else
            {
                b.Encapsulate(r.bounds);
            }
        }

        if (!found || b.size.sqrMagnitude < 1e-6f)
        {
            return false;
        }

        var t = cam.transform;
        Vector3 right = t.right;
        Vector3 up = t.up;
        Vector3 forward = t.forward;

        float maxOffX = 0f, maxOffY = 0f, maxOffZ = 0f;
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3(
                (i & 1) == 0 ? b.min.x : b.max.x,
                (i & 2) == 0 ? b.min.y : b.max.y,
                (i & 4) == 0 ? b.min.z : b.max.z);
            var d = corner - b.center;
            maxOffX = Mathf.Max(maxOffX, Mathf.Abs(Vector3.Dot(d, right)));
            maxOffY = Mathf.Max(maxOffY, Mathf.Abs(Vector3.Dot(d, up)));
            maxOffZ = Mathf.Max(maxOffZ, Mathf.Abs(Vector3.Dot(d, forward)));
        }

        cam.orthographicSize = Mathf.Max(0.4f, Mathf.Max(maxOffX, maxOffY) * margin);

        // Move the camera along its view line so the bounds center sits in the
        // middle of the frame, and back it up enough that forward-leaning poses
        // can never intersect the near clip plane (orthographic scale is
        // unaffected by distance).
        var toCenter = b.center - t.position;
        float minDepth = maxOffZ + cam.nearClipPlane + 1.5f;
        float depth = Mathf.Max(Vector3.Dot(toCenter, forward), minDepth);
        t.position = b.center - (forward * depth);

        float neededFar = depth + maxOffZ + 2f;
        if (cam.farClipPlane < neededFar)
        {
            cam.farClipPlane = neededFar;
        }

        return true;
    }
}
