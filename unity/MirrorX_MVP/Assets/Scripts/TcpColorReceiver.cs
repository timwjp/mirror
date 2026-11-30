using System;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;
using UnityEngine.UI;

public class TcpColorReceiver : MonoBehaviour
{
    public const uint ColorMagic = 0x3158524D;
    public const uint DepthMagic = 0x3258524D;

    public string host = "127.0.0.1";
    public int port = 6001;
    public RawImage targetRawImage;
    [Tooltip("Optional preview of the aligned 16-bit sensor depth texture.")]
    public RawImage depthPreview;

    public Texture2D ColorTexture => tex;
    public Texture2D AlignedDepthTexture => depthTex;
    public bool HasAlignedDepth { get; private set; }
    public long ColorSequence { get; private set; }
    public float ColorUpdatedAt { get; private set; } = -1000f;
    public bool HasFreshColor => tex != null && Time.realtimeSinceStartup - ColorUpdatedAt <= 0.2f;
    public float DepthUpdatedAt { get; private set; } = -1000f;
    [Header("Runtime diagnostics (read only)")]
    public int receivedDepthFrames;
    public int centerDepthMm;

    private TcpClient client;
    private NetworkStream stream;
    private Thread recvThread;
    private bool running = false;

    private readonly object frameLock = new object();

    // C++ 发来的原始 BGRA 数据
    private byte[] latestBgraFrame;
    private int latestWidth;
    private int latestHeight;
    private bool frameReady = false;
    private byte[] latestDepthFrame;
    private int latestDepthWidth;
    private int latestDepthHeight;
    private bool depthReady;

    private Texture2D tex;
    private Texture2D depthTex;
    private byte[] rgbaBuffer;

    /// <summary>
    /// Samples the most recent CPU color frame without a GPU readback. Input
    /// coordinates use the sensor convention (origin at the top-left).
    /// Intended for low-frequency lighting estimation and diagnostics.
    /// </summary>
    public bool TrySampleAverageColor(Vector2 colorPixel, int radius, out Color average)
    {
        average = Color.white;
        if (rgbaBuffer == null || latestWidth <= 0 || latestHeight <= 0)
            return false;

        int cx = Mathf.RoundToInt(colorPixel.x);
        int cy = Mathf.RoundToInt(colorPixel.y);
        radius = Mathf.Clamp(radius, 1, 64);
        int step = Mathf.Max(1, radius / 5);
        float r = 0f, g = 0f, b = 0f;
        int count = 0;

        for (int sy = cy - radius; sy <= cy + radius; sy += step)
        {
            if (sy < 0 || sy >= latestHeight)
                continue;
            int textureY = latestHeight - 1 - sy;
            for (int sx = cx - radius; sx <= cx + radius; sx += step)
            {
                if (sx < 0 || sx >= latestWidth)
                    continue;
                int index = (textureY * latestWidth + sx) * 4;
                if (index + 2 >= rgbaBuffer.Length)
                    continue;
                r += rgbaBuffer[index] / 255f;
                g += rgbaBuffer[index + 1] / 255f;
                b += rgbaBuffer[index + 2] / 255f;
                count++;
            }
        }

        if (count == 0)
            return false;
        average = new Color(r / count, g / count, b / count, 1f);
        return true;
    }

    void Start()
    {
        if (targetRawImage == null)
        {
            targetRawImage = GetComponent<RawImage>();
        }

        running = true;
        recvThread = new Thread(ReceiveLoop);
        recvThread.IsBackground = true;
        recvThread.Start();

        Debug.Log("TcpColorReceiver started.");
    }

    void ReceiveLoop()
    {
        while (running)
        {
            try
            {
                client = new TcpClient();
                client.NoDelay = true;
                client.Connect(host, port);
                stream = client.GetStream();

                Debug.Log("TCP color connected to " + host + ":" + port);

                while (running && client.Connected)
                {
                    byte[] header = ReadExact(stream, 16);
                    if (header == null)
                    {
                        break;
                    }

                    uint magic = BitConverter.ToUInt32(header, 0);
                    int width = BitConverter.ToInt32(header, 4);
                    int height = BitConverter.ToInt32(header, 8);
                    int length = BitConverter.ToInt32(header, 12);

                    if (magic != ColorMagic && magic != DepthMagic)
                    {
                        Debug.LogWarning("Invalid frame magic: " + magic);
                        break;
                    }

                    if (width <= 0 || height <= 0 || length <= 0)
                    {
                        Debug.LogWarning("Invalid frame size.");
                        break;
                    }

                    int bytesPerPixel = magic == ColorMagic ? 4 : 2;
                    int expected = width * height * bytesPerPixel;
                    if (length != expected)
                    {
                        Debug.LogWarning($"Frame length mismatch: width={width}, height={height}, length={length}, expected={expected}");
                        break;
                    }

                    byte[] frame = ReadExact(stream, length);
                    if (frame == null)
                    {
                        break;
                    }

                    lock (frameLock)
                    {
                        if (magic == ColorMagic)
                        {
                            latestBgraFrame = frame;
                            latestWidth = width;
                            latestHeight = height;
                            frameReady = true;
                        }
                        else
                        {
                            latestDepthFrame = frame;
                            latestDepthWidth = width;
                            latestDepthHeight = height;
                            depthReady = true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("TCP color receiver reconnecting: " + ex.Message);
            }

            try
            {
                stream?.Close();
                client?.Close();
            }
            catch { }

            Thread.Sleep(1000);
        }
    }

    byte[] ReadExact(NetworkStream ns, int size)
    {
        byte[] buffer = new byte[size];
        int offset = 0;

        while (offset < size && running)
        {
            int read = ns.Read(buffer, offset, size - offset);
            if (read <= 0)
            {
                return null;
            }

            offset += read;
        }

        return buffer;
    }

    void Update()
    {
        UpdateDepthScreenRect();
        byte[] bgra = null;
        int width = 0;
        int height = 0;

        lock (frameLock)
        {
            if (frameReady && latestBgraFrame != null)
            {
                bgra = latestBgraFrame;
                width = latestWidth;
                height = latestHeight;
                frameReady = false;
            }
        }

        if (bgra != null && targetRawImage != null)
        {
            if (tex == null || tex.width != width || tex.height != height)
            {
                tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;

                targetRawImage.texture = tex;
                FitCover(width, height);

                rgbaBuffer = new byte[width * height * 4];

                Debug.Log($"Created color texture: {width}x{height}");
            }

            // BGRA -> RGBA and vertically flip into Unity texture space.
            for (int y = 0; y < height; y++)
            {
                int dstY = height - 1 - y;
                for (int x = 0; x < width; x++)
                {
                    int src = (y * width + x) * 4;
                    int dst = (dstY * width + x) * 4;

                    rgbaBuffer[dst + 0] = bgra[src + 2];
                    rgbaBuffer[dst + 1] = bgra[src + 1];
                    rgbaBuffer[dst + 2] = bgra[src + 0];
                    rgbaBuffer[dst + 3] = bgra[src + 3];
                }
            }

            tex.LoadRawTextureData(rgbaBuffer);
            tex.Apply(false);
            ColorSequence++;
            ColorUpdatedAt = Time.realtimeSinceStartup;
        }

        UploadDepthIfReady();
    }

    private void UpdateDepthScreenRect()
    {
        if (targetRawImage == null || Screen.width <= 0 || Screen.height <= 0)
            return;
        RectTransform rect = targetRawImage.rectTransform;
        Vector3[] corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        Canvas canvas = rect.GetComponentInParent<Canvas>();
        Camera canvasCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? canvas.worldCamera
            : null;
        Vector2 bottomLeft = RectTransformUtility.WorldToScreenPoint(canvasCamera, corners[0]);
        Vector2 topRight = RectTransformUtility.WorldToScreenPoint(canvasCamera, corners[2]);
        Shader.SetGlobalVector("_MirrorXDepthScreenRect", new Vector4(
            bottomLeft.x / Screen.width,
            bottomLeft.y / Screen.height,
            Mathf.Max(1f, topRight.x - bottomLeft.x) / Screen.width,
            Mathf.Max(1f, topRight.y - bottomLeft.y) / Screen.height));
    }

    private void UploadDepthIfReady()
    {
        byte[] depth = null;
        int width = 0;
        int height = 0;
        lock (frameLock)
        {
            if (depthReady && latestDepthFrame != null)
            {
                depth = latestDepthFrame;
                width = latestDepthWidth;
                height = latestDepthHeight;
                depthReady = false;
            }
        }

        if (depth == null)
            return;

        if (depthTex == null || depthTex.width != width || depthTex.height != height)
        {
            depthTex = new Texture2D(width, height, TextureFormat.R16, false, true);
            depthTex.wrapMode = TextureWrapMode.Clamp;
            depthTex.filterMode = FilterMode.Point;
            if (depthPreview != null)
                depthPreview.texture = depthTex;
        }

        // Sensor rows are top-to-bottom. The shader flips screen UV, so retain
        // the original byte order and avoid another full-frame CPU copy.
        depthTex.LoadRawTextureData(depth);
        depthTex.Apply(false, false);
        HasAlignedDepth = true;
        DepthUpdatedAt = Time.realtimeSinceStartup;
        receivedDepthFrames++;
        int centerIndex = ((height / 2) * width + width / 2) * 2;
        if (centerIndex + 1 < depth.Length)
            centerDepthMm = depth[centerIndex] | (depth[centerIndex + 1] << 8);
        Shader.SetGlobalTexture("_MirrorXSensorDepth", depthTex);
        Shader.SetGlobalFloat("_MirrorXHasSensorDepth", 1f);
        if (receivedDepthFrames == 1)
            Debug.Log($"MirrorX aligned depth ready: {width}x{height}, center={centerDepthMm} mm");
    }

    void OnDestroy()
    {
        Shader.SetGlobalFloat("_MirrorXHasSensorDepth", 0f);
        running = false;

        try { stream?.Close(); } catch { }
        try { client?.Close(); } catch { }

        if (recvThread != null && recvThread.IsAlive)
        {
            try { recvThread.Abort(); } catch { }
        }
    }
    void FitCover(int texW, int texH)
    {
        RectTransform rt = targetRawImage.rectTransform;
        RectTransform parentRect = rt.parent as RectTransform;

        float pw = parentRect.rect.width;
        float ph = parentRect.rect.height;

        float scale = Mathf.Max(pw / texW, ph / texH);

        float w = texW * scale;
        float h = texH * scale;

        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(w, h);
        rt.anchoredPosition = Vector2.zero;
    }
}
