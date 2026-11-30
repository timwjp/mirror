using System;
using System.Collections;
using System.Diagnostics;
using Orbbec;
using UnityEngine;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;

/// <summary>
/// Optional single-owner Orbbec RGB-D source. It publishes software-aligned
/// depth to the same shader globals used by TcpColorReceiver.
///
/// Do not enable this component while mirrorx_skeleton_service owns the camera.
/// The current production mode keeps this disabled and uses TCP + UDP skeletons.
/// </summary>
public sealed class MirrorXOrbbecD2CSource : MonoBehaviour
{
    [Header("Mode")]
    [Tooltip("Direct mode owns the Orbbec device. Stop mirrorx_skeleton_service first.")]
    public bool directCaptureEnabled;
    public bool refuseWhenSkeletonServiceRunning = true;

    [Header("Output")]
    public RawImage targetRawImage;
    public RawImage depthPreview;

    [Header("Stable stream profile")]
    public int colorWidth = 1280;
    public int colorHeight = 720;
    public int depthWidth = 640;
    public int depthHeight = 576;
    public int fps = 30;
    public bool enableFrameSync = true;

    [Header("Runtime diagnostics (read only)")]
    public bool initialized;
    public string status = "Disabled: TCP/K4A mode";
    public int receivedFrameSets;
    public int centerDepthMm;

    private Pipeline pipeline;
    private Config config;
    private readonly object frameLock = new object();
    private byte[] pendingRgb;
    private byte[] pendingDepth;
    private int pendingColorWidth;
    private int pendingColorHeight;
    private int pendingDepthWidth;
    private int pendingDepthHeight;
    private bool frameReady;
    private Texture2D colorTexture;
    private Texture2D depthTexture;

    private IEnumerator Start()
    {
        Shader.SetGlobalFloat("_MirrorXHasSensorDepth", 0f);
        if (!directCaptureEnabled)
            yield break;

        if (refuseWhenSkeletonServiceRunning && SkeletonServiceIsRunning())
        {
            status = "Blocked: skeleton service already owns Orbbec";
            Debug.LogWarning("MirrorX direct Orbbec D2C was not started because " +
                             "mirrorx_skeleton_service is running. Stop it before enabling direct mode.");
            yield break;
        }

        // Allow Unity and the USB driver to settle after entering Play Mode.
        yield return null;
        TryStartPipeline();
    }

    private void TryStartPipeline()
    {
        try
        {
            pipeline = new Pipeline();
            config = new Config();

            VideoStreamProfile colorProfile = pipeline
                .GetStreamProfileList(SensorType.OB_SENSOR_COLOR)
                .GetVideoStreamProfile(colorWidth, colorHeight, Format.OB_FORMAT_RGB, fps);
            VideoStreamProfile depthProfile = pipeline
                .GetStreamProfileList(SensorType.OB_SENSOR_DEPTH)
                .GetVideoStreamProfile(depthWidth, depthHeight, Format.OB_FORMAT_Z16, fps);

            config.EnableStream(colorProfile);
            config.EnableStream(depthProfile);
            config.SetAlignMode(AlignMode.ALIGN_D2C_SW_MODE);
            config.SetDepthScaleRequire(false);
            if (enableFrameSync)
            {
                try { pipeline.EnableFrameSync(); }
                catch (Exception ex) { Debug.LogWarning("Orbbec frame sync unavailable: " + ex.Message); }
            }

            pipeline.Start(config, OnFrameset);
            initialized = true;
            status = "Running: Orbbec software D2C";
            Debug.Log($"MirrorX Orbbec direct D2C started: color {colorWidth}x{colorHeight}, " +
                      $"depth {depthWidth}x{depthHeight}, {fps} fps");
        }
        catch (Exception ex)
        {
            status = "Start failed: " + ex.Message;
            Debug.LogError("MirrorX Orbbec direct D2C failed: " + ex);
            DisposePipeline();
        }
    }

    private void OnFrameset(Frameset frameset)
    {
        try
        {
            using (Frame colorBase = frameset.GetFrame(FrameType.OB_FRAME_COLOR))
            using (Frame depthBase = frameset.GetFrame(FrameType.OB_FRAME_DEPTH))
            {
                if (colorBase == null || depthBase == null)
                    return;

                using (VideoFrame color = colorBase.As<VideoFrame>())
                using (VideoFrame depth = depthBase.As<VideoFrame>())
                {
                    byte[] rgb = new byte[(int)color.GetDataSize()];
                    byte[] depthMm = new byte[(int)depth.GetDataSize()];
                    color.CopyData(ref rgb);
                    depth.CopyData(ref depthMm);

                    lock (frameLock)
                    {
                        pendingRgb = rgb;
                        pendingDepth = depthMm;
                        pendingColorWidth = (int)color.GetWidth();
                        pendingColorHeight = (int)color.GetHeight();
                        pendingDepthWidth = (int)depth.GetWidth();
                        pendingDepthHeight = (int)depth.GetHeight();
                        frameReady = true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            status = "Frame error: " + ex.Message;
        }
        finally
        {
            frameset.Dispose();
        }
    }

    private void Update()
    {
        byte[] rgb = null;
        byte[] depth = null;
        int cw = 0, ch = 0, dw = 0, dh = 0;
        lock (frameLock)
        {
            if (frameReady)
            {
                rgb = pendingRgb;
                depth = pendingDepth;
                cw = pendingColorWidth;
                ch = pendingColorHeight;
                dw = pendingDepthWidth;
                dh = pendingDepthHeight;
                frameReady = false;
            }
        }

        if (rgb == null || depth == null)
            return;

        if (colorTexture == null || colorTexture.width != cw || colorTexture.height != ch)
        {
            colorTexture = new Texture2D(cw, ch, TextureFormat.RGB24, false, true)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            if (targetRawImage != null)
            {
                targetRawImage.texture = colorTexture;
                targetRawImage.uvRect = new UnityEngine.Rect(0f, 1f, 1f, -1f);
            }
        }
        colorTexture.LoadRawTextureData(rgb);
        colorTexture.Apply(false, false);

        if (depthTexture == null || depthTexture.width != dw || depthTexture.height != dh)
        {
            depthTexture = new Texture2D(dw, dh, TextureFormat.R16, false, true)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
            if (depthPreview != null)
                depthPreview.texture = depthTexture;
        }
        depthTexture.LoadRawTextureData(depth);
        depthTexture.Apply(false, false);

        int center = ((dh / 2) * dw + dw / 2) * 2;
        if (center + 1 < depth.Length)
            centerDepthMm = depth[center] | (depth[center + 1] << 8);
        receivedFrameSets++;
        Shader.SetGlobalTexture("_MirrorXSensorDepth", depthTexture);
        Shader.SetGlobalFloat("_MirrorXHasSensorDepth", 1f);
    }

    private static bool SkeletonServiceIsRunning()
    {
        try { return Process.GetProcessesByName("mirrorx_skeleton_service").Length > 0; }
        catch { return true; }
    }

    private void OnDestroy()
    {
        Shader.SetGlobalFloat("_MirrorXHasSensorDepth", 0f);
        DisposePipeline();
    }

    private void DisposePipeline()
    {
        if (pipeline != null)
        {
            try { pipeline.Stop(); } catch { }
            pipeline.Dispose();
            pipeline = null;
        }
        config?.Dispose();
        config = null;
        initialized = false;
    }
}
