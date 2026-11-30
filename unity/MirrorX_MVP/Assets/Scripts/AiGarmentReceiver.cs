using System;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Optional bridge for RTV/TCE-style external inference. The server sends a
/// 20-byte little-endian header followed by RGBA bytes:
/// magic "AIV1", width, height, byteLength, confidence(float).
/// Existing Sprite Skin renderers remain active until several confident AI
/// frames arrive and are restored immediately on timeout/disconnect.
/// </summary>
public sealed class AiGarmentReceiver : MonoBehaviour
{
    private const uint Magic = 0x31564941; // "AIV1"

    public string host = "127.0.0.1";
    public int port = 6002;
    public RawImage aiOverlay;
    public Behaviour[] realtimeFallbacks;
    [Range(0f, 1f)] public float minimumConfidence = 0.72f;
    [Min(1)] public int confidentFramesToActivate = 4;
    [Min(0.05f)] public float staleAfterSeconds = 0.35f;
    [Range(0.01f, 1f)] public float alphaSmoothing = 0.3f;

    public bool AiActive { get; private set; }
    public float LatestConfidence { get; private set; }

    private readonly object frameLock = new object();
    private TcpClient client;
    private NetworkStream stream;
    private Thread receiveThread;
    private volatile bool running;
    private byte[] latestRgba;
    private int latestWidth;
    private int latestHeight;
    private float latestConfidence;
    private bool frameReady;
    private float lastFrameTime = -999f;
    private int confidenceStreak;
    private float smoothAlpha;
    private Texture2D texture;

    private void Start()
    {
        running = true;
        receiveThread = new Thread(ReceiveLoop) { IsBackground = true };
        receiveThread.Start();
        SetFallbacks(true);
        SetOverlayAlpha(0f);
    }

    private void ReceiveLoop()
    {
        while (running)
        {
            try
            {
                client = new TcpClient { NoDelay = true };
                client.Connect(host, port);
                stream = client.GetStream();
                while (running && client.Connected)
                {
                    byte[] header = ReadExact(stream, 20);
                    if (header == null)
                        break;
                    uint magic = BitConverter.ToUInt32(header, 0);
                    int width = BitConverter.ToInt32(header, 4);
                    int height = BitConverter.ToInt32(header, 8);
                    int byteLength = BitConverter.ToInt32(header, 12);
                    float confidence = BitConverter.ToSingle(header, 16);
                    if (magic != Magic || width <= 0 || height <= 0 ||
                        byteLength != width * height * 4 || byteLength > 128 * 1024 * 1024)
                        break;
                    byte[] rgba = ReadExact(stream, byteLength);
                    if (rgba == null)
                        break;
                    lock (frameLock)
                    {
                        latestRgba = rgba;
                        latestWidth = width;
                        latestHeight = height;
                        latestConfidence = Mathf.Clamp01(confidence);
                        frameReady = true;
                    }
                }
            }
            catch (Exception)
            {
                // Disconnection is expected while Unity recompiles or the
                // optional inference process is not running.
            }
            finally
            {
                try { stream?.Close(); } catch { }
                try { client?.Close(); } catch { }
            }
            if (running)
                Thread.Sleep(750);
        }
    }

    private void Update()
    {
        byte[] rgba = null;
        int width = 0;
        int height = 0;
        float confidence = 0f;
        lock (frameLock)
        {
            if (frameReady)
            {
                rgba = latestRgba;
                width = latestWidth;
                height = latestHeight;
                confidence = latestConfidence;
                frameReady = false;
            }
        }

        if (rgba != null)
        {
            if (texture == null || texture.width != width || texture.height != height)
            {
                texture = new Texture2D(width, height, TextureFormat.RGBA32, false, true)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                if (aiOverlay != null)
                    aiOverlay.texture = texture;
            }
            texture.LoadRawTextureData(rgba);
            texture.Apply(false, false);
            LatestConfidence = confidence;
            lastFrameTime = Time.unscaledTime;
            confidenceStreak = confidence >= minimumConfidence ? confidenceStreak + 1 : 0;
        }

        bool shouldUseAi = confidenceStreak >= confidentFramesToActivate &&
                           Time.unscaledTime - lastFrameTime <= staleAfterSeconds;
        float targetAlpha = shouldUseAi ? 1f : 0f;
        float blend = 1f - Mathf.Exp(-Mathf.Max(0.01f, alphaSmoothing) * Time.unscaledDeltaTime * 60f);
        smoothAlpha = Mathf.Lerp(smoothAlpha, targetAlpha, blend);
        SetOverlayAlpha(smoothAlpha);

        bool activeNow = shouldUseAi && smoothAlpha > 0.95f;
        if (activeNow != AiActive)
        {
            AiActive = activeNow;
            SetFallbacks(!AiActive);
        }
        if (!shouldUseAi && smoothAlpha < 0.05f)
        {
            AiActive = false;
            SetFallbacks(true);
        }
    }

    private static byte[] ReadExact(NetworkStream networkStream, int length)
    {
        byte[] buffer = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int read = networkStream.Read(buffer, offset, length - offset);
            if (read <= 0)
                return null;
            offset += read;
        }
        return buffer;
    }

    private void SetFallbacks(bool enabled)
    {
        if (realtimeFallbacks == null)
            return;
        foreach (Behaviour fallback in realtimeFallbacks)
            if (fallback != null)
                fallback.enabled = enabled;
    }

    private void SetOverlayAlpha(float alpha)
    {
        if (aiOverlay == null)
            return;
        Color color = aiOverlay.color;
        color.a = alpha;
        aiOverlay.color = color;
        aiOverlay.enabled = alpha > 0.001f;
    }

    private void OnDestroy()
    {
        running = false;
        try { stream?.Close(); } catch { }
        try { client?.Close(); } catch { }
        if (receiveThread != null && receiveThread.IsAlive)
            receiveThread.Join(500);
        SetFallbacks(true);
    }
}
