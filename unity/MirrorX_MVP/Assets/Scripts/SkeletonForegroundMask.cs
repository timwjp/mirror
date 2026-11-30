using UnityEngine;

/// <summary>
/// Builds a low-cost foreground mask from tracked 3D arm depth. Arm segments
/// that are measurably closer than the chest hide virtual garments/accessories.
/// This avoids a blocking full-frame depth alignment on the Orbbec K4A wrapper.
/// </summary>
public sealed class SkeletonForegroundMask : MonoBehaviour
{
    public SkeletonUdpReceiver receiver;
    [Range(64, 512)] public int maskWidth = 256;
    [Range(36, 288)] public int maskHeight = 144;
    [Min(0f)] public float foregroundMarginMm = 45f;
    [Range(0.03f, 0.25f)] public float armRadiusToShoulderWidth = 0.075f;
    [Range(0.5f, 2f)] public float handRadiusMultiplier = 1.35f;
    [Header("Temporal stability")]
    [Tooltip("Keeps a just-detected foreground hand briefly visible to prevent one-frame holes.")]
    [Range(0f, 0.5f)] public float foregroundHoldSeconds = 0.09f;
    [Tooltip("How quickly an arm mask fades in. Lower values are smoother but lag slightly.")]
    [Range(0.01f, 1f)] public float maskResponse = 0.55f;

    private Texture2D maskTexture;
    private byte[] pixels;
    private byte[] targetPixels;
    private float[] holdUntil;

    private void Awake()
    {
        maskTexture = new Texture2D(maskWidth, maskHeight, TextureFormat.R8, false, true)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            name = "MirrorX Skeleton Foreground Mask"
        };
        pixels = new byte[maskWidth * maskHeight];
        targetPixels = new byte[pixels.Length];
        holdUntil = new float[pixels.Length];
        Shader.SetGlobalTexture("_MirrorXSkeletonForegroundMask", maskTexture);
    }

    private void LateUpdate()
    {
        System.Array.Clear(targetPixels, 0, targetPixels.Length);
        SkeletonData s = receiver != null ? receiver.LatestSkeleton : null;
        if (s != null && s.tracked && Valid(s.spine_chest))
        {
            float colorWidth = s.color_width > 0 ? s.color_width : 1280f;
            float colorHeight = s.color_height > 0 ? s.color_height : 720f;
            float shoulderPixels = Valid(s.left_shoulder_2d) && Valid(s.right_shoulder_2d)
                ? Vector2.Distance(ToMask(s.left_shoulder_2d, colorWidth, colorHeight),
                    ToMask(s.right_shoulder_2d, colorWidth, colorHeight))
                : maskWidth * 0.2f;
            float radius = Mathf.Clamp(
                shoulderPixels * armRadiusToShoulderWidth, 3f, maskWidth * 0.04f);

            DrawArm(
                s.left_shoulder_2d, s.left_elbow_2d, s.left_wrist_2d,
                s.left_shoulder, s.left_elbow, s.left_wrist,
                s.spine_chest.z, colorWidth, colorHeight, radius);
            DrawArm(
                s.right_shoulder_2d, s.right_elbow_2d, s.right_wrist_2d,
                s.right_shoulder, s.right_elbow, s.right_wrist,
                s.spine_chest.z, colorWidth, colorHeight, radius);
        }

        // A short per-pixel hold is deliberately used only for the lightweight
        // skeleton mask. The aligned depth map remains the precise occluder;
        // this layer fills its occasional hand/arm tracking holes.
        float rise = 1f - Mathf.Exp(-Mathf.Max(0.01f, maskResponse) * Time.deltaTime * 60f);
        float now = Time.unscaledTime;
        for (int i = 0; i < pixels.Length; i++)
        {
            if (targetPixels[i] != 0)
                holdUntil[i] = now + foregroundHoldSeconds;

            float target = (targetPixels[i] != 0 || now < holdUntil[i]) ? 255f : 0f;
            pixels[i] = (byte)Mathf.RoundToInt(Mathf.Lerp(pixels[i], target, target > pixels[i] ? rise : 1f));
        }

        maskTexture.LoadRawTextureData(pixels);
        maskTexture.Apply(false, false);
        Shader.SetGlobalFloat("_MirrorXHasSkeletonForegroundMask", 1f);
    }

    private void DrawArm(
        Joint2DData shoulder2D, Joint2DData elbow2D, Joint2DData wrist2D,
        Joint3DData shoulder3D, Joint3DData elbow3D, Joint3DData wrist3D,
        float chestDepth, float colorWidth, float colorHeight, float radius)
    {
        bool elbowFront = IsInFront(elbow3D, chestDepth);
        bool wristFront = IsInFront(wrist3D, chestDepth);
        if (elbowFront && Valid(shoulder2D) && Valid(elbow2D))
            DrawCapsule(ToMask(shoulder2D, colorWidth, colorHeight),
                ToMask(elbow2D, colorWidth, colorHeight), radius);
        if ((elbowFront || wristFront) && Valid(elbow2D) && Valid(wrist2D))
            DrawCapsule(ToMask(elbow2D, colorWidth, colorHeight),
                ToMask(wrist2D, colorWidth, colorHeight), radius * 0.9f);
        if (wristFront && Valid(wrist2D))
            DrawCircle(ToMask(wrist2D, colorWidth, colorHeight), radius * handRadiusMultiplier);
    }

    private bool IsInFront(Joint3DData joint, float chestDepth)
    {
        return Valid(joint) && joint.z < chestDepth - foregroundMarginMm;
    }

    private Vector2 ToMask(Joint2DData joint, float colorWidth, float colorHeight)
    {
        return new Vector2(
            joint.x / colorWidth * (maskWidth - 1),
            joint.y / colorHeight * (maskHeight - 1));
    }

    private void DrawCapsule(Vector2 a, Vector2 b, float radius)
    {
        int minX = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(a.x, b.x) - radius), 0, maskWidth - 1);
        int maxX = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(a.x, b.x) + radius), 0, maskWidth - 1);
        int minY = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(a.y, b.y) - radius), 0, maskHeight - 1);
        int maxY = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(a.y, b.y) + radius), 0, maskHeight - 1);
        Vector2 ab = b - a;
        float lengthSquared = Mathf.Max(0.0001f, ab.sqrMagnitude);
        float radiusSquared = radius * radius;
        for (int y = minY; y <= maxY; y++)
        for (int x = minX; x <= maxX; x++)
        {
            Vector2 p = new Vector2(x, y);
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lengthSquared);
            if ((p - (a + ab * t)).sqrMagnitude <= radiusSquared)
                targetPixels[y * maskWidth + x] = 255;
        }
    }

    private void DrawCircle(Vector2 center, float radius)
    {
        DrawCapsule(center, center + Vector2.right * 0.001f, radius);
    }

    private void OnDestroy()
    {
        Shader.SetGlobalFloat("_MirrorXHasSkeletonForegroundMask", 0f);
    }

    private static bool Valid(Joint2DData joint) => joint != null && joint.valid != 0;
    private static bool Valid(Joint3DData joint) =>
        joint != null && joint.confidence > 0 && joint.z > 0f;
}
