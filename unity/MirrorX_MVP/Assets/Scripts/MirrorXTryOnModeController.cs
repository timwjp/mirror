using System;
using UnityEngine;

/// <summary>Switches between the local 3D mirror, local AI photos, and browser-based try-on.</summary>
[DefaultExecutionOrder(-500)]
public sealed class MirrorXTryOnModeController : MonoBehaviour
{
    private static readonly Color CrewneckGreen = new Color(0.14f, 0.37f, 0.29f);

    public enum TryOnMode { Local3D, CloudAI, LocalAI }

    [Header("Cloud companion")]
    public string cloudUrl = "http://localhost:4173";
    public string wardrobeUrl = "http://localhost:4174";
    public KeyCode wardrobeKey = KeyCode.F10;
    public KeyCode toggleKey = KeyCode.F9;
    public bool showControls = true;
    public TryOnMode mode = TryOnMode.Local3D;

    private PoloSkeletonDriver3D[] garments;
    private bool[] originalActive;
    private bool cloudOpened;
    private TcpColorReceiver colorSource;
    private SkeletonUdpReceiver skeletonSource;
    private PoloSkeletonDriver3D previewGarment;
    private PoloSkeletonDriver3D polo;
    private PoloSkeletonDriver3D crewneck;
    private Texture2D poloThumbnail, crewneckThumbnail;
    private bool showGarment = true;
    private GUIStyle cardStyle;
    private MirrorXLocalAiTryOn localAi;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindObjectOfType<MirrorXTryOnModeController>() != null ||
            FindObjectOfType<PoloSkeletonDriver3D>() == null) return;
        new GameObject("MirrorX Try-On Modes").AddComponent<MirrorXTryOnModeController>();
    }

    private void Awake()
    {
        localAi = GetComponent<MirrorXLocalAiTryOn>();
        if (localAi == null) localAi = gameObject.AddComponent<MirrorXLocalAiTryOn>();
        garments = FindObjectsOfType<PoloSkeletonDriver3D>();
        originalActive = new bool[garments.Length];
        for (int i = 0; i < garments.Length; i++) originalActive[i] = garments[i].gameObject.activeSelf;
    }

    private void Start()
    {
        colorSource = FindObjectOfType<TcpColorReceiver>();
        skeletonSource = FindObjectOfType<SkeletonUdpReceiver>();
        previewGarment = Array.Find(garments, garment => garment.forceWhiteMaterial);
        polo = previewGarment;
        if (polo != null)
        {
            poloThumbnail = Resources.Load<Texture2D>("LocalWardrobe/PoloCard");
            crewneckThumbnail = Resources.Load<Texture2D>("LocalWardrobe/CrewneckCard");
            var model = Resources.Load<GameObject>("LocalWardrobe/Crewneck");
            if (model != null)
            {
                var instance = Instantiate(model);
                instance.name = "MirrorX Crewneck";
                crewneck = instance.AddComponent<PoloSkeletonDriver3D>();
                crewneck.receiver = polo.receiver;
                crewneck.cameraRect = polo.cameraRect;
                crewneck.garmentCamera = polo.garmentCamera;
                crewneck.garmentWorldZ = polo.garmentWorldZ;
                crewneck.modelFacingOffsetDegrees = polo.modelFacingOffsetDegrees;
                crewneck.forceUnoccludedCalibrationPreview = polo.forceUnoccludedCalibrationPreview;
                crewneck.enableSensorDepthOcclusion = polo.enableSensorDepthOcclusion;
                crewneck.widthFit = 1.20f;
                crewneck.shirtLengthToShoulderRatio = 1.15f;
                crewneck.enableSleeveArmAnimation = true;
                crewneck.enableForearmAnimation = true;
                crewneck.SetGarmentColor(CrewneckGreen);
                if (!crewneck.IsRigReady)
                {
                    Debug.LogWarning("MirrorX: Crewneck rig is incomplete.");
                    Destroy(instance);
                    crewneck = null;
                }
            }
        }
        ApplyMode(false);
    }

    private void Update()
    {
        if (Input.GetKeyDown(wardrobeKey)) OpenWardrobe();
        if (Input.GetKeyDown(toggleKey)) SetMode(mode == TryOnMode.Local3D ? TryOnMode.CloudAI : TryOnMode.Local3D);
    }

    public void OpenWardrobe()
    {
        if (Uri.TryCreate(wardrobeUrl, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            Application.OpenURL(wardrobeUrl);
        else Debug.LogError("MirrorX: wardrobeUrl must be an http(s) URL.");
    }

    public void SetLocalMode() { SetMode(TryOnMode.Local3D); }
    public void SetCloudMode() { SetMode(TryOnMode.CloudAI); }
    public void SetLocalAiMode() { SetMode(TryOnMode.LocalAI); }

    public void SetMode(TryOnMode next)
    {
        if (mode == next && (next != TryOnMode.CloudAI || cloudOpened)) return;
        mode = next;
        ApplyMode(true);
    }

    private void ApplyMode(bool openBrowser)
    {
        bool renderGarment = mode == TryOnMode.Local3D;
        if (mode != TryOnMode.LocalAI) localAi.LeaveMode();
        for (int i = 0; i < garments.Length; i++)
            if (garments[i] != null) garments[i].gameObject.SetActive(renderGarment && originalActive[i]);
        if (crewneck != null) crewneck.gameObject.SetActive(renderGarment);
        ApplyGarmentSelection();

        // The browser owns its own camera and remote session. Unity never stores an API key.
        if (mode == TryOnMode.CloudAI && openBrowser && !cloudOpened)
        {
            if (!Uri.TryCreate(cloudUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                Debug.LogError("MirrorX: cloudUrl must be an http(s) URL.");
                mode = TryOnMode.Local3D;
                ApplyMode(false);
                return;
            }
            Application.OpenURL(cloudUrl);
            cloudOpened = true;
        }
        if (mode != TryOnMode.CloudAI) cloudOpened = false;
    }

    private void OnGUI()
    {
        if (!showControls) return;
        TryOnMode drawnMode = mode;
        float controlWidth = Mathf.Max(1f, Mathf.Min(350f, Screen.width - 24f));
        float controlHeight = 105f;
        if (drawnMode == TryOnMode.Local3D) controlHeight = 300f;
        else if (drawnMode == TryOnMode.LocalAI) controlHeight = 225f;
        GUILayout.BeginArea(new Rect(12, 12, controlWidth, controlHeight), GUI.skin.box);
        if (drawnMode == TryOnMode.Local3D)
        {
            GUILayout.Label("MirrorX · 本地试衣");
            GUILayout.Label(LocalStatus());
            if (previewGarment != null && previewGarment.IsRigReady)
            {
                GUILayout.BeginHorizontal();
                DrawGarmentCard(polo, poloThumbnail, "短袖 Polo");
                if (crewneck != null) DrawGarmentCard(crewneck, crewneckThumbnail, "圆领长袖");
                GUILayout.EndHorizontal();
                GUILayout.Label("颜色");
                DrawColorChoices(previewGarment, previewGarment == crewneck);
                bool show = GUILayout.Toggle(showGarment, "显示虚拟服装");
                if (show != showGarment)
                {
                    showGarment = show;
                    ApplyGarmentSelection();
                }
            }
            if (GUILayout.Button("本地 AI 换衣")) SetLocalAiMode();
        }
        else if (drawnMode == TryOnMode.LocalAI)
        {
            localAi.DrawControls(colorSource);
            if (GUILayout.Button("返回 3D 试衣")) SetLocalMode();
        }
        else
        {
            GUILayout.Label("云端试衣已在浏览器打开");
            if (GUILayout.Button("返回本地试衣（F9）")) SetLocalMode();
        }
        GUILayout.BeginHorizontal();
        if (drawnMode == TryOnMode.Local3D && GUILayout.Button("云端试衣（F9）")) SetCloudMode();
        if (GUILayout.Button("AI 衣橱（F10）")) OpenWardrobe();
        GUILayout.EndHorizontal();
        GUILayout.EndArea();
        if (drawnMode == TryOnMode.LocalAI) localAi.DrawResult(controlWidth, controlHeight);
    }

    private string LocalStatus()
    {
        if (colorSource == null || skeletonSource == null) return "场景缺少彩色或骨骼接收组件。";
        if (!colorSource.HasFreshColor) return "等待相机画面 · 请检查本地采集服务";
        var pose = skeletonSource.LatestSkeleton;
        if (pose == null) return "已收到画面 · 等待骨骼数据";
        if (!pose.tracked) return "请正面站到相机前";
        if (previewGarment == null || !previewGarment.IsRigReady) return "3D 服装尚未就绪";
        return pose.proportions_locked ? "已检测到人体 · 可切换款式和颜色" : "已检测到人体 · 正在标定体型";
    }

    private void DrawGarmentCard(PoloSkeletonDriver3D garment, Texture thumbnail, string label)
    {
        if (cardStyle == null)
            cardStyle = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.LowerCenter };
        Rect card = GUILayoutUtility.GetRect(120, 106, GUILayout.ExpandWidth(true));
        bool selected = garment == previewGarment;
        if (GUI.Toggle(card, selected, label, cardStyle) && !selected)
        {
            previewGarment = garment;
            ApplyGarmentSelection();
        }
        if (thumbnail != null && Event.current.type == EventType.Repaint)
            GUI.DrawTexture(new Rect(card.x + 8, card.y + 5, card.width - 16, card.height - 26),
                thumbnail, ScaleMode.ScaleToFit);
    }

    private void ApplyGarmentSelection()
    {
        if (polo != null) polo.SetLivePreviewEnabled(showGarment && previewGarment == polo);
        if (crewneck != null) crewneck.SetLivePreviewEnabled(showGarment && previewGarment == crewneck);
    }

    private static void DrawColorChoices(PoloSkeletonDriver3D garment, bool showGreen)
    {
        GUILayout.BeginHorizontal();
        DrawColorChoice(garment, "白色", new Color(0.92f, 0.92f, 0.92f));
        DrawColorChoice(garment, "藏蓝", new Color(0.10f, 0.18f, 0.36f));
        DrawColorChoice(garment, "深红", new Color(0.52f, 0.10f, 0.14f));
        if (showGreen) DrawColorChoice(garment, "松绿", CrewneckGreen);
        GUILayout.EndHorizontal();
    }

    private static void DrawColorChoice(PoloSkeletonDriver3D garment, string label, Color color)
    {
        bool selected = garment.garmentColor == color;
        if (GUILayout.Toggle(selected, label, GUI.skin.button) && !selected)
            garment.SetGarmentColor(color);
    }

    private void OnDestroy()
    {
        if (localAi != null) localAi.LeaveMode();
        if (polo != null) polo.SetLivePreviewEnabled(true);
        if (crewneck != null) Destroy(crewneck.gameObject);
        for (int i = 0; i < garments.Length; i++)
            if (garments[i] != null) garments[i].gameObject.SetActive(originalActive[i]);
    }
}
