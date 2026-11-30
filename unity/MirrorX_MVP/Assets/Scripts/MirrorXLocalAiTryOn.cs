using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

public sealed class MirrorXLocalAiTryOn : MonoBehaviour
{
    private const string Endpoint = "http://127.0.0.1:8765/try-on";
    private const int RequestTimeoutSeconds = 120;
    private static readonly string[] GarmentIds = { "polo", "crewneck" };
    private static readonly string[] GarmentLabels = { "灰白短袖 Polo", "松绿圆领长袖" };
    private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false
    })
    {
        Timeout = TimeSpan.FromSeconds(RequestTimeoutSeconds),
        MaxResponseContentBufferSize = 24 * 1024 * 1024
    };

    [Serializable]
    private sealed class ErrorResponse
    {
        public string detail = null;
    }

    private int selectedGarment;
    private CancellationTokenSource pending;
    private Texture2D capturedPhoto;
    private Texture2D generatedPhoto;
    private string resultGarment;
    private string status;
    private bool showOriginal;
    private Rect resultUv = new Rect(0f, 0f, 1f, 1f);
    private GUIStyle statusStyle;

    internal void DrawControls(TcpColorReceiver colorSource)
    {
        GUILayout.Label("MirrorX · 本地 AI 换衣");
        bool fresh = colorSource != null && colorSource.HasFreshColor;
        using (new GUILayout.VerticalScope())
        {
            if (statusStyle == null)
                statusStyle = new GUIStyle(GUI.skin.label) { wordWrap = true };
            GUILayout.Label(fresh ? "请让头部和上半身完整入镜。" : "正在等待相机画面。", statusStyle);

            bool previousEnabled = GUI.enabled;
            GUI.enabled = previousEnabled && pending == null;
            selectedGarment = GUILayout.Toolbar(selectedGarment, GarmentLabels);
            GUI.enabled = previousEnabled && pending == null && fresh;
            if (GUILayout.Button("拍照并换衣"))
                StartTryOn(colorSource);
            GUI.enabled = previousEnabled;

            GUILayout.Label(status ?? "按所选参考款式拍照试穿。", statusStyle);
            GUI.enabled = previousEnabled && generatedPhoto != null;
            showOriginal = GUILayout.Toggle(showOriginal, "对比拍摄原图");
            GUI.enabled = previousEnabled;
        }
    }

    internal void DrawResult(float controlWidth, float controlHeight)
    {
        Texture2D texture = showOriginal ? capturedPhoto : generatedPhoto;
        if (texture == null)
            return;

        const float margin = 12f;
        float rightOfControls = margin * 2f + controlWidth;
        float roomOnRight = Screen.width - rightOfControls - margin;
        float x = roomOnRight >= 280f ? rightOfControls : margin;
        float y = roomOnRight >= 280f ? margin : margin * 2f + controlHeight;
        float width = Mathf.Min(900f, Screen.width - x - margin);
        float height = Mathf.Min(660f, Screen.height - y - margin);
        if (width < 80f || height < 64f)
            return;

        GUI.Box(new Rect(x, y, width, height), GUIContent.none);
        GUI.Label(new Rect(x + 8f, y + 4f, width - 16f, 22f),
            showOriginal ? "拍摄原图" : "AI 换衣结果 · " + resultGarment);
        float availableWidth = width - 16f;
        float availableHeight = height - 34f;
        float scale = Mathf.Min(availableWidth / texture.width, availableHeight / texture.height);
        float imageWidth = texture.width * scale;
        float imageHeight = texture.height * scale;
        Rect imageRect = new Rect(
            x + 8f + (availableWidth - imageWidth) * 0.5f,
            y + 26f + (availableHeight - imageHeight) * 0.5f,
            imageWidth, imageHeight);
        GUI.DrawTextureWithTexCoords(imageRect, texture, resultUv);
    }

    private void StartTryOn(TcpColorReceiver colorSource)
    {
        if (pending != null || colorSource == null || !colorSource.HasFreshColor)
            return;

        // The receiver has already put the upright sensor frame into Unity texture space.
        // Sample the uncomposited texture so neither the 3D garment nor the UI enters the input.
        byte[] jpeg;
        try
        {
            jpeg = colorSource.ColorTexture.EncodeToJPG(90);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("MirrorX local try-on capture failed: " + ex.Message);
            status = "无法读取相机画面，请重新拍摄。";
            return;
        }

        if (jpeg == null || jpeg.Length == 0)
        {
            status = "没有捕获到照片，请重新拍摄。";
            return;
        }

        int garmentIndex = selectedGarment;
        status = "正在本机生成 · " + GarmentLabels[garmentIndex];
        pending = new CancellationTokenSource();
        _ = GenerateAsync(pending, jpeg, garmentIndex, GetDisplayUv(colorSource));
    }

    private async Task GenerateAsync(CancellationTokenSource job, byte[] jpeg, int garmentIndex, Rect displayUv)
    {
        try
        {
            // This Windows client sends only to loopback. Await on Unity's main thread
            // because the returned image is decoded into a Texture2D.
            using (var message = new HttpRequestMessage(HttpMethod.Post, Endpoint))
            {
                message.Content = new ByteArrayContent(jpeg);
                message.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                message.Headers.Add("X-Garment-Id", GarmentIds[garmentIndex]);

                using (HttpResponseMessage response = await Client.SendAsync(message, job.Token))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        string body = await response.Content.ReadAsStringAsync();
                        if (pending == job)
                            status = FormatFailure((int)response.StatusCode, body);
                        return;
                    }

                    byte[] output = await response.Content.ReadAsByteArrayAsync();
                    if (pending == job)
                        ShowPhotos(jpeg, output, GarmentLabels[garmentIndex], displayUv);
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (pending == job)
                status = "等待本地换衣超时，请检查推理服务后重试。";
        }
        catch (HttpRequestException ex)
        {
            if (pending == job)
            {
                Debug.LogWarning("MirrorX local try-on connection failed: " + ex.Message);
                status = "无法连接本地换衣服务，请确认服务已启动。";
            }
        }
        catch (Exception ex)
        {
            if (pending == job)
            {
                Debug.LogWarning("MirrorX local try-on failed: " + ex.Message);
                status = "处理本地换衣结果失败，请重试。";
            }
        }
        finally
        {
            if (pending == job) pending = null;
            job.Dispose();
        }
    }

    private void ShowPhotos(byte[] jpeg, byte[] output, string garmentLabel, Rect displayUv)
    {
        Texture2D result = DecodePhoto(output);
        Texture2D original = result != null ? DecodePhoto(jpeg) : null;
        if (result == null || original == null)
        {
            if (result != null) Destroy(result);
            status = "换衣服务返回的图片无法读取。";
            return;
        }

        ClearResult();
        generatedPhoto = result;
        capturedPhoto = original;
        resultGarment = garmentLabel;
        resultUv = displayUv;
        showOriginal = false;
        status = "生成完成。";
    }

    private static string FormatFailure(int statusCode, string body)
    {
        if (!string.IsNullOrEmpty(body) && body.Length < 4096)
        {
            try
            {
                var error = JsonUtility.FromJson<ErrorResponse>(body);
                if (error != null && !string.IsNullOrWhiteSpace(error.detail))
                    return error.detail.Length <= 120 ? error.detail : error.detail.Substring(0, 117) + "…";
            }
            catch (ArgumentException)
            {
                // An HTTP or proxy error page may not be a JSON response.
            }
        }

        return $"本地换衣服务出错（HTTP {statusCode}）。";
    }

    private static Texture2D DecodePhoto(byte[] data)
    {
        if (data == null || data.Length == 0)
            return null;

        var texture = new Texture2D(2, 2, TextureFormat.RGB24, false);
        texture.wrapMode = TextureWrapMode.Clamp;
        if (texture.LoadImage(data, true))
            return texture;

        Destroy(texture);
        return null;
    }

    private static Rect GetDisplayUv(TcpColorReceiver source)
    {
        if (source.targetRawImage == null)
            return new Rect(0f, 0f, 1f, 1f);

        var image = source.targetRawImage;
        Vector3 right = image.rectTransform.TransformVector(Vector3.right);
        Vector3 up = image.rectTransform.TransformVector(Vector3.up);
        // Match display orientation for both snapshots without changing the inference input.
        bool flipX = (right.x < 0f) != (image.uvRect.width < 0f);
        bool flipY = (up.y < 0f) != (image.uvRect.height < 0f);
        return new Rect(flipX ? 1f : 0f, flipY ? 1f : 0f, flipX ? -1f : 1f, flipY ? -1f : 1f);
    }

    internal void LeaveMode()
    {
        var job = pending;
        pending = null;
        job?.Cancel();
        ClearResult();
        showOriginal = false;
        status = null;
    }

    private void ClearResult()
    {
        if (generatedPhoto != null) Destroy(generatedPhoto);
        if (capturedPhoto != null) Destroy(capturedPhoto);
        generatedPhoto = null;
        capturedPhoto = null;
        resultGarment = null;
    }

    private void OnDisable()
    {
        LeaveMode();
    }
}

