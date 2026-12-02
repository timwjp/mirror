using System;
using System.Globalization;
using System.IO;
using UnityEngine;

// Opt-in recorder for the paired verification preview. It consumes the final
// render targets without drawing the scene again or changing camera settings.
internal sealed class MirrorXFrameDumper : IDisposable
{
    private const int CaptureFps = 15;
    private const float Duration = 12f;
    private readonly string directory;
    private readonly Texture2D readback;
    private readonly byte[] emptyLayer;
    private StreamWriter meta;
    private float startedAt, nextFrameAt;
    private int frames, compositeFrames;
    private long lastCaptureId;
    private bool finished;

    public MirrorXFrameDumper(string directory, int width, int height)
    {
        this.directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(this.directory);
        readback = new Texture2D(width, height, TextureFormat.RGBA32, false);
        emptyLayer = new byte[width * height * 4];
        File.WriteAllText(Path.Combine(this.directory, "info.json"), FormattableString.Invariant(
            $"{{\"width\":{width},\"height\":{height},\"captureFps\":{CaptureFps},\"duration_s\":{Duration},\"row_order\":\"bottom-up\"}}"));
        Debug.Log("MIRRORX_TAKE_READY " + this.directory);
    }

    public void Update(float now)
    {
        if (finished) return;
        if (meta != null)
        {
            if (now - startedAt >= Duration) Finish();
            return;
        }

        string request = Path.Combine(directory, "take.request");
        if (!File.Exists(request)) return;
        File.Delete(request);
        meta = new StreamWriter(Path.Combine(directory, "meta.csv"));
        meta.WriteLine("index,capture_id,keyframe_id,elapsed_s,composed");
        startedAt = now;
        nextFrameAt = now;
        Debug.Log("MIRRORX_TAKE_RECORDING");
    }

    public void CaptureComposite(float now, long captureId, long keyframeId, RenderTexture composite,
        RenderTexture coverage, byte[] protectedPixels)
    {
        if (!ReadyForFrame(now, captureId)) return;
        byte[] pixels = Read(composite);
        byte[] layer = Read(coverage);
        for (int i = 0; i < protectedPixels.Length; i++)
        {
            int offset = i * 4;
            layer[offset + 3] = layer[offset] >= 128 && protectedPixels[i] < 128 ? (byte)255 : (byte)0;
        }
        Save(now, captureId, keyframeId, pixels, layer);
    }

    public void CaptureRaw(float now, long captureId, Texture2D source)
    {
        if (!ReadyForFrame(now, captureId)) return;
        Save(now, captureId, 0, source.GetRawTextureData<byte>().ToArray(), emptyLayer);
    }

    private bool ReadyForFrame(float now, long captureId) =>
        meta != null && now >= nextFrameAt && captureId > lastCaptureId;

    private void Save(float now, long captureId, long keyframeId, byte[] pixels, byte[] layer)
    {
        string suffix = frames.ToString("D6", CultureInfo.InvariantCulture) + ".rgba";
        File.WriteAllBytes(Path.Combine(directory, "comp_" + suffix), pixels);
        File.WriteAllBytes(Path.Combine(directory, "garment_" + suffix), layer);
        meta.WriteLine(FormattableString.Invariant(
            $"{frames},{captureId},{keyframeId},{now - startedAt:F4},{(keyframeId != 0 ? 1 : 0)}"));
        frames++;
        if (keyframeId != 0) compositeFrames++;
        lastCaptureId = captureId;
        nextFrameAt = now + 1f / CaptureFps;
    }

    private byte[] Read(RenderTexture source)
    {
        var previous = RenderTexture.active;
        try
        {
            RenderTexture.active = source;
            readback.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
            return readback.GetRawTextureData<byte>().ToArray();
        }
        finally
        {
            RenderTexture.active = previous;
        }
    }

    private void Finish()
    {
        meta.Dispose();
        meta = null;
        finished = true;
        File.WriteAllText(Path.Combine(directory, "complete.json"),
            FormattableString.Invariant($"{{\"frames\":{frames},\"composed_frames\":{compositeFrames}}}"));
        Debug.Log($"MIRRORX_TAKE_COMPLETE frames={frames} composed={compositeFrames}");
    }

    public void Dispose()
    {
        if (meta != null) Finish();
        UnityEngine.Object.Destroy(readback);
    }
}
