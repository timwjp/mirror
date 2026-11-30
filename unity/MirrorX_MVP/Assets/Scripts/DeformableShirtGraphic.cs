using UnityEngine;
using UnityEngine.Sprites;
using UnityEngine.UI;

/// <summary>
/// Draws a garment sprite as a live-deformed UI grid. The top edge follows the
/// shoulders and the bottom edge follows the hips, avoiding one global scale.
/// Garment artwork should be a transparent, front-facing PNG.
/// </summary>
[RequireComponent(typeof(CanvasRenderer))]
public class DeformableShirtGraphic : MaskableGraphic
{
    [Header("Data")]
    public SkeletonUdpReceiver receiver;
    public RectTransform cameraRect;
    public Sprite sprite;

    [Header("Mesh")]
    [Range(2, 20)] public int columns = 8;
    [Range(2, 20)] public int rows = 10;
    [Tooltip("Compensates for transparent margins and K4A shoulder joints being inside the garment seam.")]
    public float shoulderWidthFactor = 0.78f;
    public float hipWidthFactor = 1.30f;
    [Tooltip("Minimum full mesh width relative to shoulder-to-hip length. Prevents narrow K4A shoulder joints from shrinking the garment.")]
    public float minimumCanvasWidthToTorso = 0.92f;
    public float topOffsetInTorso = -0.20f;
    public float bottomOffsetInTorso = 0.08f;
    [Header("Pose limits")]
    [Tooltip("Below this projected shoulder/torso ratio a 2D garment is hidden instead of collapsing into a line.")]
    public float hideSideRatio = 0.16f;
    public float fullFrontRatio = 0.42f;
    [Range(0.4f, 1f)] public float minimumHipToShoulderWidth = 0.82f;
    [Range(0f, 1f)] public float smoothing = 0.35f;

    private Vector2 smoothLeftShoulder;
    private Vector2 smoothRightShoulder;
    private Vector2 smoothLeftHip;
    private Vector2 smoothRightHip;
    private bool hasPose;

    public override Texture mainTexture => sprite != null ? sprite.texture : s_WhiteTexture;

    protected override void Awake()
    {
        base.Awake();
        raycastTarget = false;
    }

    private void Update()
    {
        SkeletonData skeleton = receiver != null ? receiver.LatestSkeleton : null;
        bool valid = IsValid(skeleton);

        if (!valid)
        {
            canvasRenderer.SetAlpha(0f);
            hasPose = false;
            return;
        }

        Vector2 leftShoulder = CameraPixelToLocal(skeleton.left_shoulder_2d, skeleton);
        Vector2 rightShoulder = CameraPixelToLocal(skeleton.right_shoulder_2d, skeleton);
        Vector2 leftHip = CameraPixelToLocal(skeleton.left_hip_2d, skeleton);
        Vector2 rightHip = CameraPixelToLocal(skeleton.right_hip_2d, skeleton);

        float torsoLength = Vector2.Distance(
            (leftShoulder + rightShoulder) * 0.5f,
            (leftHip + rightHip) * 0.5f);
        float projectedShoulderWidth = Vector2.Distance(leftShoulder, rightShoulder);
        float facingRatio = projectedShoulderWidth / Mathf.Max(1f, torsoLength);
        float poseAlpha = Mathf.InverseLerp(hideSideRatio, fullFrontRatio, facingRatio);
        poseAlpha = poseAlpha * poseAlpha * (3f - 2f * poseAlpha);
        canvasRenderer.SetAlpha(poseAlpha);

        float blend = hasPose ? 1f - Mathf.Exp(-Mathf.Max(0.01f, smoothing) * Time.deltaTime * 60f) : 1f;
        smoothLeftShoulder = Vector2.Lerp(smoothLeftShoulder, leftShoulder, blend);
        smoothRightShoulder = Vector2.Lerp(smoothRightShoulder, rightShoulder, blend);
        smoothLeftHip = Vector2.Lerp(smoothLeftHip, leftHip, blend);
        smoothRightHip = Vector2.Lerp(smoothRightHip, rightHip, blend);
        hasPose = true;
        SetVerticesDirty();
    }

    private bool IsValid(SkeletonData s)
    {
        return s != null && s.tracked && cameraRect != null && sprite != null &&
               Valid(s.left_shoulder_2d) && Valid(s.right_shoulder_2d) &&
               Valid(s.left_hip_2d) && Valid(s.right_hip_2d);
    }

    private static bool Valid(Joint2DData joint)
    {
        return joint != null && joint.valid != 0;
    }

    private Vector2 CameraPixelToLocal(Joint2DData joint, SkeletonData s)
    {
        float width = s.color_width > 0 ? s.color_width : 1280f;
        float height = s.color_height > 0 ? s.color_height : 720f;
        Vector2 cameraLocal = new Vector2(
            (joint.x / width - 0.5f) * cameraRect.rect.width,
            (0.5f - joint.y / height) * cameraRect.rect.height);
        Vector3 world = cameraRect.TransformPoint(cameraLocal);
        return rectTransform.InverseTransformPoint(world);
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        if (!hasPose || sprite == null)
            return;

        int xCount = Mathf.Max(2, columns);
        int yCount = Mathf.Max(2, rows);
        Vector2 shoulderCenter = (smoothLeftShoulder + smoothRightShoulder) * 0.5f;
        Vector2 hipCenter = (smoothLeftHip + smoothRightHip) * 0.5f;
        Vector2 torso = hipCenter - shoulderCenter;
        float torsoLength = torso.magnitude;

        Vector2 shoulderAxis = smoothRightShoulder - smoothLeftShoulder;
        float shoulderWidth = shoulderAxis.magnitude;
        if (shoulderWidth < 0.001f)
            return;

        // Use one stable horizontal garment axis. Raw hip direction becomes noisy
        // and may reverse when the user turns sideways.
        Vector2 widthDirection = shoulderAxis / shoulderWidth;
        float minimumCanvasWidth = torsoLength * minimumCanvasWidthToTorso;
        float shoulderCanvasWidth = Mathf.Max(
            shoulderWidth * shoulderWidthFactor,
            minimumCanvasWidth);
        float shoulderHalfWidth = shoulderCanvasWidth * 0.5f;
        float rawHipWidth = Vector2.Distance(smoothLeftHip, smoothRightHip) * hipWidthFactor;
        float hipWidth = Mathf.Max(rawHipWidth, shoulderCanvasWidth * minimumHipToShoulderWidth);
        Vector2 shoulderHalf = widthDirection * shoulderHalfWidth;
        Vector2 hipHalf = widthDirection * (hipWidth * 0.5f);
        Vector2 topCenter = shoulderCenter + torso * topOffsetInTorso;
        Vector2 bottomCenter = hipCenter + torso * bottomOffsetInTorso;

        Vector4 uv = DataUtility.GetOuterUV(sprite);
        Color32 vertexColor = color;

        for (int y = 0; y < yCount; y++)
        {
            float v = y / (float)(yCount - 1);
            Vector2 center = Vector2.Lerp(bottomCenter, topCenter, v);
            Vector2 halfWidth = Vector2.Lerp(hipHalf, shoulderHalf, v);

            for (int x = 0; x < xCount; x++)
            {
                float u = x / (float)(xCount - 1);
                Vector2 position = center + halfWidth * Mathf.Lerp(-1f, 1f, u);
                vh.AddVert(position, vertexColor,
                    new Vector2(Mathf.Lerp(uv.x, uv.z, u), Mathf.Lerp(uv.y, uv.w, v)));
            }
        }

        for (int y = 0; y < yCount - 1; y++)
        {
            for (int x = 0; x < xCount - 1; x++)
            {
                int a = y * xCount + x;
                int b = a + 1;
                int c = a + xCount;
                int d = c + 1;
                vh.AddTriangle(a, c, b);
                vh.AddTriangle(b, c, d);
            }
        }
    }
}
