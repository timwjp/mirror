using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

public static class MirrorXLiveRemovalVerification
{
    private const string SessionKey = "MirrorX.LiveRemoval.Directory";
    private static TcpColorReceiver color;
    private static SkeletonUdpReceiver skeleton;
    private static bool prepared;
    private static double nextPoll;
    private static long verifiedCaptureId;
    private static int verifiedCaptureCount;

    public static void Run()
    {
        string root = Path.GetFullPath("Logs/LiveRemovalVerification");
        string directory = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
        Directory.CreateDirectory(directory);
        EditorSceneManager.OpenScene("Assets/Scenes/MirrorXMain.unity");
        SessionState.SetString(SessionKey, directory);
        Debug.Log("MIRRORX_LIVE_REMOVAL_DIRECTORY " + directory);
        Attach();
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    private static void Attach()
    {
        if (SessionState.GetString(SessionKey, "").Length == 0)
            return;
        EditorApplication.update -= Poll;
        EditorApplication.update += Poll;
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
    }

    private static void OnPlayModeChanged(PlayModeStateChange change)
    {
        if (change != PlayModeStateChange.EnteredEditMode)
            return;
        SessionState.EraseString(SessionKey);
        EditorApplication.update -= Poll;
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
    }

    private static void Poll()
    {
        double now = EditorApplication.timeSinceStartup;
        if (!EditorApplication.isPlaying || now < nextPoll)
            return;
        nextPoll = now + 0.1;
        if (color == null) color = Object.FindObjectOfType<TcpColorReceiver>();
        if (skeleton == null) skeleton = Object.FindObjectOfType<SkeletonUdpReceiver>();
        if (color == null || skeleton == null || !color.HasFreshColor)
            return;

        if (!prepared)
        {
            var modes = Object.FindObjectOfType<MirrorXTryOnModeController>();
            if (modes != null) modes.showControls = false;
            foreach (var garment in Object.FindObjectsOfType<PoloSkeletonDriver3D>())
                garment.SetLivePreviewEnabled(false);
            prepared = true;
            Debug.Log($"MIRRORX_LIVE_REMOVAL_RGB_READY {color.ColorTexture.width}x{color.ColorTexture.height}");
        }

        long captureId = color.ColorCaptureId;
        if (verifiedCaptureCount < 10 && captureId != verifiedCaptureId && captureId > 0 &&
            skeleton.TryGetCapture(captureId, out _))
        {
            verifiedCaptureId = captureId;
            verifiedCaptureCount++;
            if (verifiedCaptureCount == 10)
                Debug.Log("MIRRORX_LIVE_PAIRED_CAPTURES 10");
        }

        string directory = SessionState.GetString(SessionKey, "");
        CaptureRequested(directory, "base");
        CaptureRequested(directory, "outer");
        string request = Path.Combine(directory, "review.request");
        if (!File.Exists(request))
            return;
        File.Delete(request);
        try
        {
            CompositeResult(directory);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(directory, "review.error.txt"), error.Message);
            Debug.LogException(error);
        }
    }

    private static void CaptureRequested(string directory, string stage)
    {
        string request = Path.Combine(directory, stage + ".request");
        if (!File.Exists(request))
            return;
        SkeletonData pose = skeleton.LatestSkeleton;
        if (pose == null || !pose.tracked || skeleton.LastPacketAgeSeconds > 0.15f)
            return;
        File.WriteAllBytes(Path.Combine(directory, stage + ".png"), color.ColorTexture.EncodeToPNG());
        File.WriteAllText(Path.Combine(directory, stage + ".json"), JsonUtility.ToJson(pose));
        File.Delete(request);
        Debug.Log("MIRRORX_LIVE_REMOVAL_CAPTURED " + stage);
    }

    private static void CompositeResult(string directory)
    {
        Texture2D source = Load("outer");
        Texture2D body = Load("body-proxy");
        Texture2D oldMask = Load("old-mask");
        Texture2D protectedMask = Load("protected-mask");
        var emptyMask = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
        emptyMask.SetPixels32(new Color32[source.width * source.height]);
        emptyMask.Apply();
        var material = new Material(Shader.Find("Hidden/MirrorX/FBX Replacement"));
        var output = new RenderTexture(source.width, source.height, 0, RenderTextureFormat.ARGB32);
        var result = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
        RenderTexture previous = RenderTexture.active;
        try
        {
            MirrorXFbxReplacement.Composite(material, source, body, oldMask, body, emptyMask, protectedMask, output);
            RenderTexture.active = output;
            result.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
            result.Apply();
            File.WriteAllBytes(Path.Combine(directory, "removed.png"), result.EncodeToPNG());
            Debug.Log("MIRRORX_LIVE_REMOVAL_RESULT_READY");
        }
        finally
        {
            RenderTexture.active = previous;
            foreach (var resource in new Object[] { source, body, oldMask, protectedMask, emptyMask, material, output, result })
                Object.Destroy(resource);
        }

        Texture2D Load(string name)
        {
            var image = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            if (image.LoadImage(File.ReadAllBytes(Path.Combine(directory, name + ".png"))))
                return image;
            Object.Destroy(image);
            throw new IOException("Could not open " + name + ".png");
        }
    }
}
