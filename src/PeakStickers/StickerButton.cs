using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PeakStickers;

/// <summary>
/// "Generate stickers" control panel injected into the customization passport:
/// rounded generate button, pose dropdown and border thickness slider.
/// It is parented to the passport's canvas with its own sorting order so it
/// always draws on top, and it is only visible while the passport is open.
/// </summary>
public class StickerButton : MonoBehaviour
{
    public const string DefaultLabel = "Generate stickers";
    public const string KeyAll = "all";
    public const string KeyEmotes = "emotes";
    public const string KeyIdles = "idles";
    public const string KeyClips = "clips";
    public const string KeyClipVersions = "clipversions";

    private const float PanelWidth = 250f;
    private const float PanelHeight = 126f;

    /// <summary>Above this many stickers the game asks before starting.</summary>
    private const int SlowThreshold = 30;

    private static readonly Color RowBaseColor = new Color(0.16f, 0.16f, 0.20f, 1f);
    private static readonly Color RowHoverColor = new Color(0.24f, 0.25f, 0.30f, 1f);
    private static readonly Color RowSelectedColor = new Color(0.30f, 0.32f, 0.38f, 1f);
    private static readonly Color RowPressedColor = new Color(0.36f, 0.38f, 0.45f, 1f);
    private static readonly Color DividerColor = new Color(0.11f, 0.11f, 0.14f, 1f);

    private PassportManager manager = null!;
    private TextMeshProUGUI label = null!;
    private TextMeshProUGUI caption = null!;
    private TextMeshProUGUI borderLabel = null!;
    private TextMeshProUGUI warningLabel = null!;
    private GameObject popup = null!;
    private GameObject warning = null!;
    private TMP_FontAsset? font;
    private List<PoseRow> rows = new List<PoseRow>();
    private readonly List<(string key, Button button)> optionButtons = new List<(string, Button)>();
    private bool popupBuilt;
    private bool generating;

    private static RuntimeAnimatorController? ControllerOf(PassportManager manager)
    {
        var dummy = manager.dummy;
        return dummy != null && dummy.anim != null ? dummy.anim.runtimeAnimatorController : null;
    }

    public static StickerButton Create(PassportManager manager)
    {
        // The PassportManager component lives outside the UI hierarchy, so we
        // must look for the canvas above the objects that are actually part of
        // the visible passport UI (UI elements only render under a Canvas).
        Transform?[] searchPoints =
        {
            manager.uiObject != null ? manager.uiObject.transform : null,
            manager.nameText != null ? manager.nameText.transform : null,
            manager.buttonNext != null ? manager.buttonNext.transform : null,
            manager.transform,
        };

        Transform host = manager.transform;
        Canvas? canvas = null;
        foreach (var start in searchPoints)
        {
            if (start == null)
            {
                continue;
            }

            host = start;
            canvas = null;
            for (var t = start; t != null; t = t.parent)
            {
                var c = t.GetComponent<Canvas>();
                if (c != null)
                {
                    host = t;
                    canvas = c;
                    break;
                }
            }

            if (canvas != null)
            {
                break;
            }
        }

        var font = manager.nameText != null ? manager.nameText.font : null;

        // ---- Panel root ----------------------------------------------------
        var go = new GameObject("PeakStickersPanel", typeof(RectTransform));
        var rt = (RectTransform)go.transform;
        rt.SetParent(host, worldPositionStays: false);
        rt.anchorMin = new Vector2(1f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(1f, 1f);
        rt.anchoredPosition = new Vector2(-16f, -16f);
        rt.sizeDelta = new Vector2(PanelWidth, PanelHeight);

        var panelImg = UiFactory.NewImage(go.transform, "Background", new Color(0.07f, 0.07f, 0.09f, 0.96f));
        UiFactory.Stretch(panelImg.rectTransform);

        // Own sorting context: always above the passport art.
        var ownCanvas = go.AddComponent<Canvas>();
        ownCanvas.overrideSorting = true;
        ownCanvas.sortingOrder = 30000;
        go.AddComponent<GraphicRaycaster>();

        var comp = go.AddComponent<StickerButton>();
        comp.manager = manager;
        comp.font = font;

        // ---- Generate button (top, rounded) --------------------------------
        var genGo = new GameObject("Generate", typeof(RectTransform));
        ((RectTransform)genGo.transform).SetParent(go.transform, worldPositionStays: false);
        var genRt = (RectTransform)genGo.transform;
        genRt.anchorMin = new Vector2(0f, 1f);
        genRt.anchorMax = new Vector2(1f, 1f);
        genRt.offsetMin = new Vector2(8f, -48f);
        genRt.offsetMax = new Vector2(-8f, -8f);

        var genImg = UiFactory.NewImage(genGo.transform, "Btn", new Color(0.18f, 0.18f, 0.22f, 1f));
        UiFactory.Stretch(genImg.rectTransform);
        var genBtn = genGo.AddComponent<Button>();
        genBtn.targetGraphic = genImg;

        var btnLabel = UiFactory.NewLabel(
            genGo.transform, DefaultLabel, 17f, Color.white, TextAlignmentOptions.Center, font);
        UiFactory.Stretch(btnLabel.rectTransform);
        comp.label = btnLabel;
        genBtn.onClick.AddListener(comp.OnClick);

        // ---- Border thickness slider ---------------------------------------
        var borderCap = UiFactory.NewLabel(
            go.transform, $"Border: {Plugin.BorderWidthConfig.Value}", 13f, new Color(1f, 1f, 1f, 0.9f),
            TextAlignmentOptions.MidlineRight, font);
        var borderRt = borderCap.rectTransform;
        borderRt.anchorMin = new Vector2(0f, 1f);
        borderRt.anchorMax = new Vector2(0f, 1f);
        borderRt.pivot = new Vector2(0f, 1f);
        borderRt.anchoredPosition = new Vector2(8f, -54f);
        borderRt.sizeDelta = new Vector2(64f, 24f);
        comp.borderLabel = borderCap;

        var sliderGo = new GameObject("BorderSlider", typeof(RectTransform));
        ((RectTransform)sliderGo.transform).SetParent(go.transform, worldPositionStays: false);
        var sliderRt = (RectTransform)sliderGo.transform;
        sliderRt.anchorMin = new Vector2(0f, 1f);
        sliderRt.anchorMax = new Vector2(1f, 1f);
        sliderRt.offsetMin = new Vector2(78f, -78f);
        sliderRt.offsetMax = new Vector2(-8f, -54f);

        var slider = sliderGo.AddComponent<Slider>();

        var trackImg = UiFactory.NewImage(sliderGo.transform, "Track", new Color(0.30f, 0.30f, 0.35f, 1f));
        var trackRt = trackImg.rectTransform;
        trackRt.anchorMin = new Vector2(0f, 0.5f);
        trackRt.anchorMax = new Vector2(1f, 0.5f);
        trackRt.pivot = new Vector2(0.5f, 0.5f);
        trackRt.sizeDelta = new Vector2(-14f, 8f);

        var fillAreaGo = new GameObject("Fill Area", typeof(RectTransform));
        ((RectTransform)fillAreaGo.transform).SetParent(sliderGo.transform, worldPositionStays: false);
        var fillAreaRt = (RectTransform)fillAreaGo.transform;
        fillAreaRt.anchorMin = new Vector2(0f, 0.5f);
        fillAreaRt.anchorMax = new Vector2(1f, 0.5f);
        fillAreaRt.pivot = new Vector2(0.5f, 0.5f);
        fillAreaRt.sizeDelta = new Vector2(-14f, 8f);

        var fillImg = UiFactory.NewImage(fillAreaGo.transform, "Fill", new Color(0.45f, 0.75f, 0.90f, 1f));
        UiFactory.Stretch(fillImg.rectTransform);

        var handleAreaGo = new GameObject("Handle Slide Area", typeof(RectTransform));
        ((RectTransform)handleAreaGo.transform).SetParent(sliderGo.transform, worldPositionStays: false);
        var handleAreaRt = (RectTransform)handleAreaGo.transform;
        handleAreaRt.anchorMin = new Vector2(0f, 0.5f);
        handleAreaRt.anchorMax = new Vector2(1f, 0.5f);
        handleAreaRt.pivot = new Vector2(0.5f, 0.5f);
        handleAreaRt.sizeDelta = new Vector2(-14f, 0f);

        var handleImg = UiFactory.NewImage(handleAreaGo.transform, "Handle", Color.white);
        var handleRt = handleImg.rectTransform;
        handleRt.sizeDelta = new Vector2(14f, 14f);

        slider.fillRect = fillImg.rectTransform;
        slider.handleRect = handleRt;
        slider.targetGraphic = handleImg;
        slider.minValue = 0f;
        slider.maxValue = 40f;
        slider.wholeNumbers = true;
        slider.value = Mathf.Clamp(Plugin.BorderWidthConfig.Value, 0, 40);
        slider.onValueChanged.AddListener(v =>
        {
            Plugin.BorderWidthConfig.Value = (int)v;
            if (comp.borderLabel != null)
            {
                comp.borderLabel.text = $"Border: {(int)v}";
            }

            Plugin.Instance?.RequestConfigSave();
        });

        // ---- Pose dropdown (bottom, so the popup opens cleanly below) ------
        var ddGo = new GameObject("PoseSelect", typeof(RectTransform));
        ((RectTransform)ddGo.transform).SetParent(go.transform, worldPositionStays: false);
        var ddRt = (RectTransform)ddGo.transform;
        ddRt.anchorMin = new Vector2(0f, 1f);
        ddRt.anchorMax = new Vector2(1f, 1f);
        ddRt.offsetMin = new Vector2(8f, -116f);
        ddRt.offsetMax = new Vector2(-8f, -84f);

        var ddImg = UiFactory.NewImage(ddGo.transform, "Bg", new Color(0.13f, 0.13f, 0.16f, 1f));
        UiFactory.Stretch(ddImg.rectTransform);
        var ddBtn = ddGo.AddComponent<Button>();
        ddBtn.targetGraphic = ddImg;

        // The option list is built once, here: it needs the dummy's controller
        // to enumerate the clips.
        comp.rows = PoseCatalog.GetOptionRows(ControllerOf(manager));

        var cap = UiFactory.NewLabel(
            ddGo.transform, PoseCatalog.CaptionFor(comp.rows, Plugin.SelectedPosesConfig.Value), 13.5f, Color.white,
            TextAlignmentOptions.MidlineLeft, font);
        UiFactory.Stretch(cap.rectTransform);
        cap.rectTransform.offsetMin = new Vector2(10f, 0f);
        cap.rectTransform.offsetMax = new Vector2(-26f, 0f);
        comp.caption = cap;

        var arrowImg = UiFactory.NewImage(ddGo.transform, "Arrow", new Color(1f, 1f, 1f, 0.85f));
        arrowImg.sprite = UiFactory.TriangleSprite();
        arrowImg.type = Image.Type.Simple;
        arrowImg.raycastTarget = false;
        var arrowRt = arrowImg.rectTransform;
        arrowRt.anchorMin = new Vector2(1f, 0.5f);
        arrowRt.anchorMax = new Vector2(1f, 0.5f);
        arrowRt.pivot = new Vector2(1f, 0.5f);
        arrowRt.anchoredPosition = new Vector2(-9f, -1f);
        arrowRt.sizeDelta = new Vector2(14f, 9f);

        ddBtn.onClick.AddListener(comp.TogglePopup);

        var popupImg = UiFactory.NewImage(ddGo.transform, "Options", new Color(0.11f, 0.11f, 0.14f, 0.99f));
        popupImg.pixelsPerUnitMultiplier = 3f;
        var popupRt = popupImg.rectTransform;
        popupRt.anchorMin = new Vector2(0f, 1f);
        popupRt.anchorMax = new Vector2(1f, 1f);
        popupRt.pivot = new Vector2(0.5f, 1f);
        popupRt.anchoredPosition = new Vector2(0f, -34f);
        popupRt.sizeDelta = new Vector2(0f, 0f);
        popupImg.gameObject.SetActive(false);
        comp.popup = popupImg.gameObject;

        // ---- Slow generation warning (centered modal on screen) -----------
        var warnOverlay = new GameObject("SlowWarning", typeof(RectTransform));
        var warnOverlayRt = (RectTransform)warnOverlay.transform;
        warnOverlayRt.SetParent(host, worldPositionStays: false);
        UiFactory.Stretch(warnOverlayRt);

        var warnCanvas = warnOverlay.AddComponent<Canvas>();
        warnCanvas.overrideSorting = true;
        warnCanvas.sortingOrder = 30001;
        warnOverlay.AddComponent<GraphicRaycaster>();

        var scrim = warnOverlay.AddComponent<Image>();
        scrim.color = new Color(0f, 0f, 0f, 0.45f);

        var warnBox = new GameObject("Dialog", typeof(RectTransform));
        var warnRt = (RectTransform)warnBox.transform;
        warnRt.SetParent(warnOverlay.transform, worldPositionStays: false);
        warnRt.anchorMin = new Vector2(0.5f, 0.5f);
        warnRt.anchorMax = new Vector2(0.5f, 0.5f);
        warnRt.pivot = new Vector2(0.5f, 0.5f);
        warnRt.anchoredPosition = Vector2.zero;
        warnRt.sizeDelta = new Vector2(280f, 118f);

        var warnBg = UiFactory.NewImage(warnBox.transform, "Bg", new Color(0.08f, 0.08f, 0.11f, 0.98f));
        warnBg.pixelsPerUnitMultiplier = 3f;
        UiFactory.Stretch(warnBg.rectTransform);

        var warnLabel = UiFactory.NewLabel(
            warnBox.transform, string.Empty, 14f, Color.white, TextAlignmentOptions.Center, font);
        UiFactory.Stretch(warnLabel.rectTransform);
        warnLabel.rectTransform.offsetMin = new Vector2(14f, 50f);
        warnLabel.rectTransform.offsetMax = new Vector2(-14f, -12f);
        warnLabel.textWrappingMode = TextWrappingModes.Normal;
        comp.warningLabel = warnLabel;

        var yesGo = NewSmallButton(warnBox.transform, "Continue", font, new Vector2(-62f, 14f), new Color(0.20f, 0.42f, 0.55f, 1f));
        yesGo.onClick.AddListener(() =>
        {
            warnOverlay.SetActive(false);
            comp.StartGeneration();
        });

        var noGo = NewSmallButton(warnBox.transform, "Cancel", font, new Vector2(62f, 14f), new Color(0.28f, 0.20f, 0.22f, 1f));
        noGo.onClick.AddListener(() => warnOverlay.SetActive(false));

        warnOverlay.SetActive(false);
        comp.warning = warnOverlay;

        go.SetActive(manager.isOpen);

        Plugin.Log.LogInfo(
            $"Sticker panel created: host='{HierarchyPath(host)}', " +
            $"canvas={(canvas != null ? canvas.name : "NONE")} " +
            $"mode={(canvas != null ? canvas.renderMode.ToString() : "-")}, " +
            $"size={rt.rect.size}, open={manager.isOpen}");
        return comp;
    }

    private static Button NewSmallButton(Transform parent, string text, TMP_FontAsset? font, Vector2 position, Color color)
    {
        var go = new GameObject(text, typeof(RectTransform));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, worldPositionStays: false);
        rt.anchorMin = new Vector2(0.5f, 0f);
        rt.anchorMax = new Vector2(0.5f, 0f);
        rt.pivot = new Vector2(0.5f, 0f);
        rt.anchoredPosition = position;
        rt.sizeDelta = new Vector2(112f, 30f);

        var img = UiFactory.NewImage(go.transform, "Bg", color);
        img.pixelsPerUnitMultiplier = 5f;
        UiFactory.Stretch(img.rectTransform);

        var btn = go.AddComponent<Button>();
        btn.targetGraphic = img;

        var label = UiFactory.NewLabel(go.transform, text, 12.5f, Color.white, TextAlignmentOptions.Center, font);
        UiFactory.Stretch(label.rectTransform);
        return btn;
    }

    // --- Callbacks -----------------------------------------------------------

    private void OnClick()
    {
        if (generating || manager == null || Plugin.Instance == null)
        {
            return;
        }

        ClosePopup();

        // Big selections take minutes: ask before starting.
        int count = PoseCatalog.BuildSelected(CaptureSession.ResolveCaptureController(manager.dummy), log: false).Count;
        if (count > SlowThreshold)
        {
            ShowWarning(count);
            return;
        }

        StartGeneration();
    }

    private void StartGeneration()
    {
        if (generating || manager == null || Plugin.Instance == null)
        {
            return;
        }

        generating = true;
        label.text = "Generating…";
        ClosePopup();

        // The coroutine runs on the plugin (always active), so closing the
        // passport mid-generation can never interrupt the restore step.
        Plugin.Instance.RunGeneration(manager, this);
    }

    private void ShowWarning(int count)
    {
        if (warning == null)
        {
            return;
        }

        warningLabel.text = $"This may take a while.\n{count} stickers will be generated.";
        warning.SetActive(true);
        warning.transform.SetAsLastSibling();
    }

    private void TogglePopup()
    {
        if (popup == null)
        {
            return;
        }

        if (!popup.activeSelf)
        {
            EnsureOptions();
            RefreshOptionColors();
            popup.SetActive(true);

            // Draw above the rest of the panel.
            if (popup.transform.parent != null)
            {
                popup.transform.parent.SetAsLastSibling();
            }

            popup.transform.SetAsLastSibling();
        }
        else
        {
            ClosePopup();
        }
    }

    private void ClosePopup()
    {
        if (popup != null && popup.activeSelf)
        {
            popup.SetActive(false);
        }
    }

    private void SelectOption(string key, string text)
    {
        Plugin.SelectedPosesConfig.Value = key;
        if (caption != null)
        {
            caption.text = text;
        }

        Plugin.Instance?.SaveConfig();
        RefreshOptionColors();
        ClosePopup();
    }

    private static ColorBlock SegmentColors(bool selected)
    {
        Color normal = selected ? RowSelectedColor : RowBaseColor;
        var cb = ColorBlock.defaultColorBlock;
        cb.normalColor = normal;
        cb.highlightedColor = selected ? RowPressedColor : RowHoverColor;
        cb.pressedColor = RowPressedColor;
        cb.selectedColor = normal;
        cb.disabledColor = RowBaseColor;
        cb.colorMultiplier = 1f;
        cb.fadeDuration = 0.06f;
        return cb;
    }

    private void RefreshOptionColors()
    {
        string selection = Plugin.SelectedPosesConfig.Value ?? string.Empty;
        foreach (var (key, btn) in optionButtons)
        {
            if (btn == null)
            {
                continue;
            }

            bool selected = string.Equals(key, selection, StringComparison.OrdinalIgnoreCase);
            btn.colors = SegmentColors(selected);
        }
    }

    // --- Dropdown content ----------------------------------------------------

    private void EnsureOptions()
    {
        if (popupBuilt)
        {
            return;
        }

        popupBuilt = true;

        var rows = this.rows;

        const float itemHeight = 26f;
        const float spacing = 2f;
        const float padding = 3f;
        float contentHeight = (rows.Count * (itemHeight + spacing)) + (padding * 2f);
        const float maxHeight = 260f;

        ((RectTransform)popup.transform).sizeDelta = new Vector2(0f, Mathf.Min(contentHeight, maxHeight));

        // Viewport + content with a vertical list.
        var scroll = popup.AddComponent<ScrollRect>();

        var viewportGo = new GameObject("Viewport", typeof(RectTransform));
        var viewportRt = (RectTransform)viewportGo.transform;
        viewportRt.SetParent(popup.transform, worldPositionStays: false);
        UiFactory.Stretch(viewportRt);
        viewportRt.offsetMin = new Vector2(0f, 5f);
        viewportRt.offsetMax = new Vector2(0f, -5f);
        viewportGo.AddComponent<RectMask2D>();

        var contentGo = new GameObject("Content", typeof(RectTransform));
        ((RectTransform)contentGo.transform).SetParent(viewportGo.transform, worldPositionStays: false);
        var contentRt = (RectTransform)contentGo.transform;
        contentRt.anchorMin = new Vector2(0f, 1f);
        contentRt.anchorMax = new Vector2(1f, 1f);
        contentRt.pivot = new Vector2(0.5f, 1f);
        contentRt.anchoredPosition = Vector2.zero;
        contentRt.sizeDelta = new Vector2(0f, contentHeight);

        var layout = contentGo.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset((int)padding, (int)padding, (int)padding, (int)padding);
        layout.spacing = spacing;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        var fitter = contentGo.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;

        scroll.viewport = (RectTransform)viewportGo.transform;
        scroll.content = contentRt;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 26f;

        // Version segments live inside the right side of the rounded rectangle,
        // separated by vertical dividers matching the dropdown background.
        const float segmentWidth = 24f;
        string selection = Plugin.SelectedPosesConfig.Value ?? string.Empty;

        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];

            var itemImg = UiFactory.NewImage(contentRt, $"Option{i}", Color.white);
            itemImg.pixelsPerUnitMultiplier = 5f;
            var itemGo = itemImg.gameObject;
            var le = itemGo.AddComponent<LayoutElement>();
            le.preferredHeight = itemHeight;
            le.flexibleWidth = 1f;

            int versions = row.Versions.Count;

            if (versions == 0)
            {
                if (row.Key != null)
                {
                    var itemBtn = itemGo.AddComponent<Button>();
                    itemBtn.targetGraphic = itemImg;
                    bool selected = string.Equals(row.Key, selection, StringComparison.OrdinalIgnoreCase);
                    itemBtn.colors = SegmentColors(selected);
                    string capturedKey = row.Key;
                    itemBtn.onClick.AddListener(() => SelectOption(capturedKey, PoseCatalog.CaptionFor(rows, capturedKey)));
                    optionButtons.Add((capturedKey, itemBtn));
                }
                else
                {
                    itemImg.color = RowBaseColor;
                }

                var itemLabel = UiFactory.NewLabel(
                    itemGo.transform, row.Text, 13f, Color.white, TextAlignmentOptions.MidlineLeft, font);
                UiFactory.Stretch(itemLabel.rectTransform);
                itemLabel.rectTransform.offsetMin = new Vector2(10f, 0f);
                itemLabel.rectTransform.offsetMax = new Vector2(-10f, 0f);
                itemLabel.textWrappingMode = TextWrappingModes.NoWrap;
                itemLabel.overflowMode = TextOverflowModes.Ellipsis;
                continue;
            }

            // Segmented rounded pill: the pill image masks all sub-parts so
            // left and right segments follow the rounded corners seamlessly.
            itemImg.color = RowBaseColor;
            var mask = itemGo.AddComponent<Mask>();
            mask.showMaskGraphic = true;

            float segWidth = Mathf.Min(segmentWidth, 112f / versions);
            float versionsWidth = segWidth * versions;

            // Left segment: pose name (clickable when the row has a base clip).
            var nameAreaGo = new GameObject("NameArea", typeof(RectTransform));
            var nameAreaRt = (RectTransform)nameAreaGo.transform;
            nameAreaRt.SetParent(itemGo.transform, worldPositionStays: false);
            UiFactory.Stretch(nameAreaRt);
            nameAreaRt.offsetMax = new Vector2(-versionsWidth, 0f);

            if (row.Key != null)
            {
                var nameImg = nameAreaGo.AddComponent<Image>();
                nameImg.sprite = null;
                nameImg.color = Color.white;

                var nameBtn = nameAreaGo.AddComponent<Button>();
                nameBtn.targetGraphic = nameImg;
                bool selected = string.Equals(row.Key, selection, StringComparison.OrdinalIgnoreCase);
                nameBtn.colors = SegmentColors(selected);
                string capturedKey = row.Key;
                nameBtn.onClick.AddListener(() => SelectOption(capturedKey, PoseCatalog.CaptionFor(rows, capturedKey)));
                optionButtons.Add((capturedKey, nameBtn));
            }

            var segmentedLabel = UiFactory.NewLabel(
                nameAreaGo.transform, row.Text, 13f, Color.white, TextAlignmentOptions.MidlineLeft, font);
            UiFactory.Stretch(segmentedLabel.rectTransform);
            segmentedLabel.rectTransform.offsetMin = new Vector2(10f, 0f);
            segmentedLabel.rectTransform.offsetMax = new Vector2(-6f, 0f);
            segmentedLabel.textWrappingMode = TextWrappingModes.NoWrap;
            segmentedLabel.overflowMode = TextOverflowModes.Ellipsis;

            // Right segments: version buttons flush with top, bottom and right.
            var holder = new GameObject("Versions", typeof(RectTransform));
            var holderRt = (RectTransform)holder.transform;
            holderRt.SetParent(itemGo.transform, worldPositionStays: false);
            holderRt.anchorMin = new Vector2(1f, 0f);
            holderRt.anchorMax = new Vector2(1f, 1f);
            holderRt.pivot = new Vector2(1f, 0.5f);
            holderRt.anchoredPosition = Vector2.zero;
            holderRt.sizeDelta = new Vector2(versionsWidth, 0f);

            var versionsLayout = holder.AddComponent<HorizontalLayoutGroup>();
            versionsLayout.spacing = 0f;
            versionsLayout.childAlignment = TextAnchor.MiddleRight;
            versionsLayout.childControlWidth = false;
            versionsLayout.childControlHeight = true;
            versionsLayout.childForceExpandWidth = false;
            versionsLayout.childForceExpandHeight = true;

            for (int v = 0; v < versions; v++)
            {
                var (versionKey, versionLabel, _) = row.Versions[v];

                var vImg = UiFactory.NewImage(holder.transform, "V" + versionLabel, Color.white);
                vImg.sprite = null;
                vImg.type = Image.Type.Simple;
                vImg.rectTransform.sizeDelta = new Vector2(segWidth, itemHeight);

                var vLe = vImg.gameObject.AddComponent<LayoutElement>();
                vLe.preferredWidth = segWidth;
                vLe.flexibleHeight = 1f;

                var vBtn = vImg.gameObject.AddComponent<Button>();
                vBtn.targetGraphic = vImg;
                bool selected = string.Equals(versionKey, selection, StringComparison.OrdinalIgnoreCase);
                vBtn.colors = SegmentColors(selected);

                // Vertical divider matching the dropdown background color.
                var divImg = UiFactory.NewImage(vImg.transform, "Divider", DividerColor);
                divImg.sprite = null;
                divImg.type = Image.Type.Simple;
                divImg.raycastTarget = false;
                var divRt = divImg.rectTransform;
                divRt.anchorMin = new Vector2(0f, 0f);
                divRt.anchorMax = new Vector2(0f, 1f);
                divRt.pivot = new Vector2(0f, 0.5f);
                divRt.anchoredPosition = Vector2.zero;
                divRt.sizeDelta = new Vector2(2f, 0f);

                var vText = UiFactory.NewLabel(
                    vImg.transform, versionLabel, 11.5f, Color.white, TextAlignmentOptions.Center, font);
                UiFactory.Stretch(vText.rectTransform);
                vText.rectTransform.offsetMin = new Vector2(2f, 0f);

                string capturedKey = versionKey;
                vBtn.onClick.AddListener(() => SelectOption(capturedKey, PoseCatalog.CaptionFor(rows, capturedKey)));
                optionButtons.Add((capturedKey, vBtn));
            }
        }
    }

    // --- Visibility / status -------------------------------------------------

    /// <summary>Shows the panel only while the passport is open.</summary>
    public void SetPassportOpen(bool open)
    {
        if (gameObject.activeSelf != open)
        {
            gameObject.SetActive(open);
            if (!open)
            {
                ClosePopup();
                if (warning != null)
                {
                    warning.SetActive(false);
                }
            }
            else
            {
                // Position log: for a Screen Space overlay canvas this is in
                // screen pixels, so an off-screen value is easy to spot.
                Plugin.Log.LogDebug($"Sticker panel shown at {((RectTransform)transform).position}");
            }
        }
    }

    public void SetStatus(string text)
    {
        if (label != null)
        {
            label.text = text;
        }
    }

    /// <summary>
    /// Called by the generator (from its finally block) on every exit path,
    /// so the button can never get stuck in the "generating" state.
    /// </summary>
    public void FinishGeneration()
    {
        generating = false;
        if (Plugin.Instance != null)
        {
            Plugin.Instance.ScheduleLabelReset(this);
        }
        else
        {
            ResetLabel();
        }
    }

    public IEnumerator ResetLabelSoon()
    {
        yield return new WaitForSeconds(4f);
        ResetLabel();
    }

    public void ResetLabel()
    {
        if (label != null)
        {
            label.text = DefaultLabel;
        }
    }

    private void OnDestroy()
    {
        if (warning != null)
        {
            Destroy(warning);
        }
    }

    private static string HierarchyPath(Transform t)
    {
        string path = t.name;
        var cur = t.parent;
        while (cur != null)
        {
            path = cur.name + "/" + path;
            cur = cur.parent;
        }

        return path;
    }
}
