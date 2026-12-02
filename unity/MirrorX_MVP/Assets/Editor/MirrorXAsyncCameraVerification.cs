using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>Local, opt-in live test of the paired FBX compositor.</summary>
public static class MirrorXAsyncCameraVerification
{
    private const string Session = "MirrorX.AsyncCameraVerification";
    private const int GarmentLayer = 31;
    private const float StaleSeconds = 0.28f;
    private static TcpColorReceiver color;
    private static SkeletonUdpReceiver skeleton;
    private static Camera garmentCamera;
    private static PoloSkeletonDriver3D polo;
    private static Shader coverageShader;
    private static Material compositor;
    private static MirrorXFrameDumper frameDumper;
    private static RenderTexture garmentColor, garmentCoverage, output;
    private static Texture2D source, body, removal, protectedMask;
    private static Task<Response> pending;
    private static TcpClient connection;
    private static long sentCapture, previousKey;
    private static long firstSequence;
    private static float lastGood = -10f, reportAt, retryAt, lastRenderAt;
    private static int submitted, rendered, waiting, keyChanges;
    private static readonly List<float> latencies = new List<float>();

    public static void Run()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/MirrorXMain.unity");
        SessionState.SetBool(Session, true);
        Attach();
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    private static void Attach()
    {
        if (!SessionState.GetBool(Session, false)) return;
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
        EditorApplication.playModeStateChanged -= PlayChanged;
        EditorApplication.playModeStateChanged += PlayChanged;
    }

    private static void PlayChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.ExitingPlayMode)
        {
            connection?.Close();
            frameDumper?.Dispose();
            frameDumper = null;
            foreach (var resource in new Object[] { garmentColor, garmentCoverage, output, source, body,
                         removal, protectedMask, compositor })
                if (resource != null) Object.Destroy(resource);
        }
        if (state != PlayModeStateChange.EnteredEditMode) return;
        SessionState.SetBool(Session, false);
        EditorApplication.update -= Tick;
        EditorApplication.playModeStateChanged -= PlayChanged;
    }

    private static void Tick()
    {
        if (!EditorApplication.isPlaying || EditorApplication.isPaused) return;
        if (color == null) color = Object.FindObjectOfType<TcpColorReceiver>();
        if (skeleton == null) skeleton = Object.FindObjectOfType<SkeletonUdpReceiver>();
        if (color == null || skeleton == null || color.targetRawImage == null || color.ColorTexture == null)
            return;

        float now = Time.realtimeSinceStartup;
        try
        {
            if (garmentCamera == null) Initialize(now);
            frameDumper?.Update(now);
            if (pending != null && pending.IsCompleted)
            {
                var completed = pending;
                pending = null;
                if (completed.IsFaulted)
                    throw completed.Exception.GetBaseException();
                Response response = completed.Result;
                if (response.Body == null || now - response.SubmittedAt > StaleSeconds)
                    waiting++;
                else
                    Present(response, now);
            }
            if (now - lastGood > StaleSeconds)
                color.targetRawImage.texture = color.ColorTexture;

            long id = color.ColorCaptureId;
            if (frameDumper != null && color.HasFreshColor && color.targetRawImage.texture == color.ColorTexture)
                frameDumper.CaptureRaw(now, id, color.ColorTexture);
            if (pending == null && now >= retryAt && color.HasFreshColor && id > 0 && id != sentCapture &&
                skeleton.TryGetCapture(id, out SkeletonData pose) && pose.tracked)
            {
                if (color.ColorTexture.width != source.width || color.ColorTexture.height != source.height)
                    throw new InvalidOperationException("Camera resolution changed during the fixed-size live test.");
                sentCapture = id;
                submitted++;
                byte[] pixels = color.ColorTexture.GetRawTextureData<byte>().ToArray();
                byte[] json = Encoding.UTF8.GetBytes(JsonUtility.ToJson(pose));
                pending = Task.Run(() => Exchange(pose, pixels, json, now));
            }
            if (now - reportAt >= 2f) Report(now);
        }
        catch (Exception error)
        {
            lastGood = -10f;
            retryAt = now + 1f;
            color.targetRawImage.texture = color.ColorTexture;
            Debug.LogWarning("MIRRORX_ASYNC_WAIT " + error.Message);
        }
    }

    private static void Initialize(float now)
    {
        var main = Camera.main;
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/Polo/polo_rigged.fbx");
        coverageShader = Shader.Find("Hidden/MirrorX/FBX Coverage");
        var shader = Shader.Find("Hidden/MirrorX/FBX Replacement");
        if (main == null || prefab == null || coverageShader == null || shader == null)
            throw new InvalidOperationException("Missing camera, Polo FBX or compositor shader.");

        var mode = Object.FindObjectOfType<MirrorXTryOnModeController>();
        if (mode != null) mode.showControls = false;
        foreach (var live in Object.FindObjectsOfType<PoloSkeletonDriver3D>())
            live.SetLivePreviewEnabled(false);

        int width = color.ColorTexture.width;
        int height = color.ColorTexture.height;
        garmentColor = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
        garmentCoverage = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
        output = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
        garmentCamera = new GameObject("MirrorX FBX sensor camera").AddComponent<Camera>();
        garmentCamera.CopyFrom(main);
        garmentCamera.transform.SetPositionAndRotation(main.transform.position, main.transform.rotation);
        garmentCamera.enabled = false;
        garmentCamera.allowHDR = false;
        garmentCamera.allowMSAA = false;
        garmentCamera.clearFlags = CameraClearFlags.SolidColor;
        garmentCamera.backgroundColor = Color.clear;
        garmentCamera.cullingMask = 1 << GarmentLayer;
        garmentCamera.targetTexture = garmentColor;
        main.cullingMask &= ~(1 << GarmentLayer);

        var model = Object.Instantiate(prefab);
        foreach (Transform part in model.GetComponentsInChildren<Transform>(true))
            part.gameObject.layer = GarmentLayer;
        polo = model.AddComponent<PoloSkeletonDriver3D>();
        polo.garmentCamera = garmentCamera;
        polo.cameraRect = new GameObject("MirrorX sensor frame", typeof(RectTransform)).GetComponent<RectTransform>();
        polo.widthFit = 1.08f;
        polo.shirtLengthToShoulderRatio = 1.23f;
        polo.fitLengthToHips = true;
        polo.verticalOffsetRatio = 0.12f;
        polo.useOpaqueCaptureMaterial = true;
        polo.garmentEmission = 0.12f;
        polo.SetGarmentColor(new Color(0.80f, 0.82f, 0.84f));
        polo.SetLivePreviewEnabled(false);
        if (!polo.IsRigReady) throw new InvalidOperationException("The Polo rig is incomplete.");

        source = Texture(TextureFormat.RGBA32, false);
        body = Texture(TextureFormat.RGB24, false);
        removal = Texture(TextureFormat.R8, true);
        protectedMask = Texture(TextureFormat.R8, true);
        compositor = new Material(shader);
        string takeDirectory = Environment.GetEnvironmentVariable("MIRRORX_REFINEMENT_TAKE");
        if (!string.IsNullOrWhiteSpace(takeDirectory))
            frameDumper = new MirrorXFrameDumper(takeDirectory, width, height);
        reportAt = now;
        firstSequence = color.ColorSequence;
        Debug.Log("MIRRORX_ASYNC_CAMERA_READY " + width + "x" + height);

        Texture2D Texture(TextureFormat format, bool linear) =>
            new Texture2D(width, height, format, false, linear) { filterMode = FilterMode.Point };
    }

    private static void Present(Response frame, float now)
    {
        Upload(source, frame.Color);
        Upload(body, frame.Body);
        Upload(removal, frame.Removal);
        Upload(protectedMask, frame.Protected);
        polo.ApplyVerificationPose(frame.Pose, Mathf.Clamp(now - lastRenderAt, 1f / 120f, 0.1f));
        lastRenderAt = now;
        garmentCamera.targetTexture = garmentColor;
        garmentCamera.Render();
        garmentCamera.targetTexture = garmentCoverage;
        garmentCamera.RenderWithShader(coverageShader, "");
        MirrorXFbxReplacement.Composite(compositor, source, body, removal, garmentColor, garmentCoverage,
            protectedMask, output);
        color.targetRawImage.texture = output;
        frameDumper?.CaptureComposite(now, frame.Pose.capture_id, frame.Key, output, garmentCoverage, frame.Protected);
        lastGood = now;
        rendered++;
        latencies.Add((now - frame.SubmittedAt) * 1000f);
        if (frame.Key != previousKey)
        {
            previousKey = frame.Key;
            keyChanges++;
        }
    }

    private static void Upload(Texture2D target, byte[] data)
    {
        target.LoadRawTextureData(data);
        target.Apply(false, false);
    }

    private static Response Exchange(SkeletonData pose, byte[] rgb, byte[] json, float submittedAt)
    {
        try
        {
            if (connection == null)
            {
                connection = new TcpClient { NoDelay = true, ReceiveTimeout = 2200, SendTimeout = 2200 };
                connection.Connect("127.0.0.1", 8766);
            }
            var stream = connection.GetStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(pose.capture_id);
                writer.Write(pose.color_width);
                writer.Write(pose.color_height);
                writer.Write(json.Length);
                writer.Write(json);
                writer.Write(rgb);
            }
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            long id = reader.ReadInt64();
            long key = reader.ReadInt64();
            byte status = reader.ReadByte();
            if (id != pose.capture_id || status > 1 || (status == 1 && (key <= 0 || key > id)))
                throw new IOException("Sidecar returned an invalid capture or keyframe ID.");
            var result = new Response { Pose = pose, Color = rgb, SubmittedAt = submittedAt, Key = key };
            if (status == 0) return result;
            int pixels = pose.color_width * pose.color_height;
            result.Body = Read(pixels * 3);
            result.Removal = Read(pixels);
            result.Protected = Read(pixels);
            return result;

            byte[] Read(int length)
            {
                byte[] bytes = reader.ReadBytes(length);
                if (bytes.Length != length) throw new IOException("Sidecar response was incomplete.");
                return bytes;
            }
        }
        catch
        {
            connection?.Close();
            connection = null;
            throw;
        }
    }

    private static void Report(float now)
    {
        float seconds = now - reportAt;
        latencies.Sort();
        float p95 = latencies.Count == 0 ? 0 : latencies[Mathf.CeilToInt(latencies.Count * 0.95f) - 1];
        Debug.Log(FormattableString.Invariant(
            $"MIRRORX_ASYNC_WINDOW wall={seconds:F2} rgb={color.ColorSequence - firstSequence} submitted={submitted} composed={rendered} waiting={waiting} keys={keyChanges} stageP95Ms={p95:F1}"));
        reportAt = now;
        firstSequence = color.ColorSequence;
        submitted = rendered = waiting = keyChanges = 0;
        latencies.Clear();
    }

    private sealed class Response
    {
        public SkeletonData Pose;
        public byte[] Color, Body, Removal, Protected;
        public float SubmittedAt;
        public long Key;
    }
}
