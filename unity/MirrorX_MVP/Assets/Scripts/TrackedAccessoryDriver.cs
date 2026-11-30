using UnityEngine;

/// <summary>
/// Drives a tie, shoulder bag, cross-body bag or hairstyle from the existing
/// MirrorX skeleton stream. Adds bounded inertial motion without accumulating
/// drift, and fades gracefully when tracking confidence is lost.
/// </summary>
[RequireComponent(typeof(SpriteRenderer))]
public sealed class TrackedAccessoryDriver : MonoBehaviour
{
    public enum AccessoryKind { Tie, LeftShoulderBag, RightShoulderBag, CrossBodyBag, Hair }

    [Header("Tracking")]
    public SkeletonUdpReceiver receiver;
    public RectTransform cameraRect;
    public Camera accessoryCamera;
    public AccessoryKind kind = AccessoryKind.Tie;

    [Header("Fit")]
    public Vector2 normalizedOffset;
    [Range(0.2f, 3f)] public float widthFit = 1f;
    [Range(0.2f, 3f)] public float lengthFit = 1f;
    public float worldZ;
    [Tooltip("Extra sensor-space depth offset. Negative moves toward camera.")]
    public float depthOffsetMm = -20f;

    [Header("Secondary motion")]
    [Range(0.01f, 1f)] public float positionSmoothing = 0.3f;
    [Range(0f, 20f)] public float motionLagDegrees = 4f;
    [Range(0f, 35f)] public float maxSwingDegrees = 12f;
    [Range(0f, 1f)] public float visibilitySmoothing = 0.2f;

    private SpriteRenderer spriteRenderer;
    private MaterialPropertyBlock properties;
    private Vector3 smoothPosition;
    private Vector3 previousTarget;
    private float smoothAngle;
    private float smoothAlpha;
    private bool hasPose;
    private Vector2 sourceSize;

    private void Awake()
    {
        spriteRenderer = GetComponent<SpriteRenderer>();
        properties = new MaterialPropertyBlock();
        if (accessoryCamera == null)
            accessoryCamera = Camera.main;
        if (spriteRenderer.sprite != null)
            sourceSize = spriteRenderer.sprite.bounds.size;
    }

    private void LateUpdate()
    {
        SkeletonData skeleton = receiver != null ? receiver.LatestSkeleton : null;
        bool valid = TryGetLayout(skeleton, out Vector3 top, out Vector3 bottom, out float sensorDepth);
        float alphaTarget = valid ? 1f : 0f;
        float alphaBlend = 1f - Mathf.Exp(-Mathf.Max(0.01f, visibilitySmoothing) * Time.deltaTime * 60f);
        smoothAlpha = Mathf.Lerp(smoothAlpha, alphaTarget, alphaBlend);
        SetAlpha(smoothAlpha);
        if (!valid)
        {
            hasPose = false;
            return;
        }

        Vector3 axis = bottom - top;
        float length = Mathf.Max(0.001f, axis.magnitude);
        Vector3 right = new Vector3(-axis.y, axis.x, 0f).normalized;
        Vector3 target = Vector3.Lerp(top, bottom, PlacementAlongAxis());
        target += right * normalizedOffset.x * length;
        target += axis.normalized * normalizedOffset.y * length;
        target.z = worldZ;

        float blend = hasPose
            ? 1f - Mathf.Exp(-Mathf.Max(0.01f, positionSmoothing) * Time.deltaTime * 60f)
            : 1f;
        Vector3 velocity = hasPose ? (target - previousTarget) / Mathf.Max(0.001f, Time.deltaTime) : Vector3.zero;
        smoothPosition = Vector3.Lerp(smoothPosition, target, blend);
        previousTarget = target;

        float baseAngle = Mathf.Atan2(axis.y, axis.x) * Mathf.Rad2Deg - 90f;
        float inertialSwing = Mathf.Clamp(-velocity.x * motionLagDegrees, -maxSwingDegrees, maxSwingDegrees);
        float targetAngle = baseAngle + (kind == AccessoryKind.Hair ? 0f : inertialSwing);
        smoothAngle = hasPose ? Mathf.LerpAngle(smoothAngle, targetAngle, blend) : targetAngle;

        transform.position = smoothPosition;
        transform.rotation = Quaternion.Euler(0f, 0f, smoothAngle);

        float sourceHeight = Mathf.Max(0.001f, sourceSize.y);
        float sourceWidth = Mathf.Max(0.001f, sourceSize.x);
        float targetWidth = ReferenceWidth(skeleton, length) * widthFit;
        transform.localScale = new Vector3(
            targetWidth / sourceWidth,
            length * lengthFit / sourceHeight,
            1f);

        spriteRenderer.GetPropertyBlock(properties);
        properties.SetFloat("_VirtualDepthMm", sensorDepth + depthOffsetMm);
        properties.SetFloat("_OcclusionBiasMm", 45f);
        properties.SetFloat("_OcclusionFeatherMm", 30f);
        spriteRenderer.SetPropertyBlock(properties);
        hasPose = true;
    }

    private bool TryGetLayout(
        SkeletonData skeleton, out Vector3 top, out Vector3 bottom, out float sensorDepth)
    {
        top = bottom = default;
        sensorDepth = 0f;
        if (skeleton == null || !skeleton.tracked || cameraRect == null || accessoryCamera == null)
            return false;

        Joint2DData topJoint;
        Joint2DData bottomJoint;
        Joint3DData depthJoint;
        switch (kind)
        {
            case AccessoryKind.LeftShoulderBag:
                topJoint = skeleton.left_shoulder_2d;
                bottomJoint = skeleton.left_hip_2d;
                depthJoint = skeleton.left_shoulder;
                break;
            case AccessoryKind.RightShoulderBag:
                topJoint = skeleton.right_shoulder_2d;
                bottomJoint = skeleton.right_hip_2d;
                depthJoint = skeleton.right_shoulder;
                break;
            case AccessoryKind.CrossBodyBag:
                topJoint = skeleton.left_shoulder_2d;
                bottomJoint = skeleton.right_hip_2d;
                depthJoint = skeleton.spine_chest;
                break;
            case AccessoryKind.Hair:
                topJoint = skeleton.head_2d;
                bottomJoint = skeleton.neck_2d;
                depthJoint = skeleton.neck;
                break;
            default:
                topJoint = skeleton.neck_2d;
                bottomJoint = skeleton.spine_navel_2d;
                depthJoint = skeleton.spine_chest;
                break;
        }

        if (!Valid(topJoint) || !Valid(bottomJoint) || depthJoint == null || depthJoint.confidence <= 0)
            return false;
        top = ColorPixelToWorld(topJoint, skeleton);
        bottom = ColorPixelToWorld(bottomJoint, skeleton);
        sensorDepth = depthJoint.z;
        return true;
    }

    private float PlacementAlongAxis()
    {
        switch (kind)
        {
            case AccessoryKind.Hair: return 0.32f;
            case AccessoryKind.LeftShoulderBag:
            case AccessoryKind.RightShoulderBag:
            case AccessoryKind.CrossBodyBag: return 0.72f;
            default: return 0.5f;
        }
    }

    private float ReferenceWidth(SkeletonData skeleton, float length)
    {
        if (kind == AccessoryKind.Hair && Valid(skeleton.left_shoulder_2d) && Valid(skeleton.right_shoulder_2d))
            return Vector3.Distance(
                ColorPixelToWorld(skeleton.left_shoulder_2d, skeleton),
                ColorPixelToWorld(skeleton.right_shoulder_2d, skeleton)) * 0.72f;
        if (kind == AccessoryKind.Tie)
            return length * 0.24f;
        return length * 0.72f;
    }

    private Vector3 ColorPixelToWorld(Joint2DData joint, SkeletonData skeleton)
    {
        float colorWidth = skeleton.color_width > 0 ? skeleton.color_width : 1280f;
        float colorHeight = skeleton.color_height > 0 ? skeleton.color_height : 720f;
        Vector2 localPoint = new Vector2(
            (joint.x / colorWidth - 0.5f) * cameraRect.rect.width,
            (0.5f - joint.y / colorHeight) * cameraRect.rect.height);
        Canvas canvas = cameraRect.GetComponentInParent<Canvas>();
        Camera canvasCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? canvas.worldCamera
            : null;
        Vector2 screenPoint = RectTransformUtility.WorldToScreenPoint(
            canvasCamera, cameraRect.TransformPoint(localPoint));
        float depth = Mathf.Abs(worldZ - accessoryCamera.transform.position.z);
        Vector3 world = accessoryCamera.ScreenToWorldPoint(new Vector3(screenPoint.x, screenPoint.y, depth));
        world.z = worldZ;
        return world;
    }

    private void SetAlpha(float alpha)
    {
        Color color = spriteRenderer.color;
        color.a = alpha;
        spriteRenderer.color = color;
        spriteRenderer.enabled = alpha > 0.001f;
    }

    private static bool Valid(Joint2DData joint) => joint != null && joint.valid != 0;
}
