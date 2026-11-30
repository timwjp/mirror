using UnityEngine;

/// <summary>
/// Estimates ambient brightness and color from small areas outside the tracked
/// shoulders, then harmonizes a virtual garment through per-renderer shader
/// properties. Sampling stays on the existing CPU color buffer, so it causes
/// no Texture2D GPU readback stall.
/// </summary>
[RequireComponent(typeof(SpriteRenderer))]
public sealed class AdaptiveGarmentLighting : MonoBehaviour
{
    public TcpColorReceiver colorReceiver;
    public SkeletonUdpReceiver skeletonReceiver;

    [Header("Sampling")]
    [Min(0.05f)] public float sampleInterval = 0.2f;
    [Range(0.03f, 0.2f)] public float patchRadiusShoulderRatio = 0.07f;
    [Range(0.05f, 0.5f)] public float outwardOffsetRatio = 0.22f;
    [Range(0f, 0.4f)] public float upwardOffsetRatio = 0.12f;

    [Header("Harmonization")]
    [Range(0.2f, 0.8f)] public float authoredReferenceLuminance = 0.45f;
    [Range(0.5f, 1f)] public float minimumExposure = 0.68f;
    [Range(1f, 1.6f)] public float maximumExposure = 1.28f;
    [Range(0f, 0.5f)] public float tintStrength = 0.18f;
    [Range(0.01f, 1f)] public float smoothing = 0.18f;

    [Header("Runtime diagnostics (read only)")]
    public float sampledLuminance = 0.45f;
    public float appliedExposure = 1f;
    public Color sampledAmbient = Color.white;
    public Color appliedTint = Color.white;

    private SpriteRenderer spriteRenderer;
    private MaterialPropertyBlock properties;
    private float nextSampleTime;
    private float targetExposure = 1f;
    private Color targetTint = Color.white;

    private void Awake()
    {
        spriteRenderer = GetComponent<SpriteRenderer>();
        properties = new MaterialPropertyBlock();
    }

    private void LateUpdate()
    {
        if (Time.unscaledTime >= nextSampleTime)
        {
            nextSampleTime = Time.unscaledTime + sampleInterval;
            SampleLighting();
        }

        float blend = 1f - Mathf.Exp(-Mathf.Max(0.01f, smoothing) *
                                     Time.unscaledDeltaTime * 60f);
        appliedExposure = Mathf.Lerp(appliedExposure, targetExposure, blend);
        appliedTint = Color.Lerp(appliedTint, targetTint, blend);

        if (spriteRenderer == null)
            spriteRenderer = GetComponent<SpriteRenderer>();
        if (properties == null)
            properties = new MaterialPropertyBlock();
        spriteRenderer.GetPropertyBlock(properties);
        properties.SetFloat("_MirrorXExposure", appliedExposure);
        properties.SetColor("_MirrorXLightTint", appliedTint);
        spriteRenderer.SetPropertyBlock(properties);
    }

    private void SampleLighting()
    {
        SkeletonData skeleton = skeletonReceiver != null
            ? skeletonReceiver.LatestSkeleton
            : null;
        if (colorReceiver == null || skeleton == null || !skeleton.tracked ||
            !Valid(skeleton.left_shoulder_2d) || !Valid(skeleton.right_shoulder_2d))
            return;

        Vector2 left = ToVector(skeleton.left_shoulder_2d);
        Vector2 right = ToVector(skeleton.right_shoulder_2d);
        float shoulderWidth = Vector2.Distance(left, right);
        if (shoulderWidth < 20f)
            return;

        Vector2 axis = (left - right).normalized;
        Vector2 upward = Vector2.up * -1f;
        float outward = shoulderWidth * outwardOffsetRatio;
        float upwardOffset = shoulderWidth * upwardOffsetRatio;
        int radius = Mathf.Clamp(Mathf.RoundToInt(
            shoulderWidth * patchRadiusShoulderRatio), 4, 40);

        Color leftLight, rightLight, topLight;
        bool hasLeft = colorReceiver.TrySampleAverageColor(
            left + axis * outward + upward * upwardOffset, radius, out leftLight);
        bool hasRight = colorReceiver.TrySampleAverageColor(
            right - axis * outward + upward * upwardOffset, radius, out rightLight);
        Vector2 top = (left + right) * 0.5f + upward * shoulderWidth * 0.72f;
        bool hasTop = colorReceiver.TrySampleAverageColor(top, radius, out topLight);

        int count = (hasLeft ? 1 : 0) + (hasRight ? 1 : 0) + (hasTop ? 1 : 0);
        if (count == 0)
            return;
        Color ambient = Color.black;
        if (hasLeft) ambient += leftLight;
        if (hasRight) ambient += rightLight;
        if (hasTop) ambient += topLight;
        ambient /= count;
        sampledAmbient = ambient;

        Color linear = ambient.linear;
        sampledLuminance = Mathf.Max(0.01f,
            linear.r * 0.2126f + linear.g * 0.7152f + linear.b * 0.0722f);
        targetExposure = Mathf.Clamp(
            Mathf.Pow(sampledLuminance / authoredReferenceLuminance, 0.42f),
            minimumExposure, maximumExposure);

        float channelMean = Mathf.Max(0.01f,
            (linear.r + linear.g + linear.b) / 3f);
        Color chroma = new Color(
            Mathf.Clamp(linear.r / channelMean, 0.82f, 1.18f),
            Mathf.Clamp(linear.g / channelMean, 0.82f, 1.18f),
            Mathf.Clamp(linear.b / channelMean, 0.82f, 1.18f), 1f);
        targetTint = Color.Lerp(Color.white, chroma, tintStrength);
    }

    private static bool Valid(Joint2DData joint)
    {
        return joint != null && joint.valid != 0;
    }

    private static Vector2 ToVector(Joint2DData joint)
    {
        return new Vector2(joint.x, joint.y);
    }
}
