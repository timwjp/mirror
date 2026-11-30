using UnityEngine;

/// <summary>
/// Supplies a virtual item's camera depth to MirrorX/Depth Occluded Sprite.
/// Real sensor pixels that are closer than this value hide the virtual item.
/// </summary>
[RequireComponent(typeof(SpriteRenderer))]
public sealed class DepthOccludedSprite : MonoBehaviour
{
    public SkeletonUdpReceiver receiver;
    [Tooltip("Use chest depth for clothing/ties, shoulder depth for bags/head depth for hair.")]
    public DepthAnchor anchor = DepthAnchor.Chest;
    public float depthOffsetMm;
    [Min(0f)] public float occlusionBiasMm = 55f;
    [Min(1f)] public float featherMm = 35f;
    [Range(0.01f, 1f)] public float smoothing = 0.25f;

    public enum DepthAnchor { Chest, Neck, LeftShoulder, RightShoulder, Pelvis }

    private SpriteRenderer spriteRenderer;
    private MaterialPropertyBlock properties;
    private float smoothDepth;
    private bool hasDepth;

    private void Awake()
    {
        spriteRenderer = GetComponent<SpriteRenderer>();
        properties = new MaterialPropertyBlock();
    }

    private void LateUpdate()
    {
        // Unity can preserve scene objects across a script domain reload while
        // clearing these non-serialized fields, so initialise lazily as well.
        if (spriteRenderer == null)
            spriteRenderer = GetComponent<SpriteRenderer>();
        if (properties == null)
            properties = new MaterialPropertyBlock();

        SkeletonData skeleton = receiver != null ? receiver.LatestSkeleton : null;
        Joint3DData joint = SelectJoint(skeleton);
        if (joint == null || joint.confidence <= 0 || joint.z <= 0f)
            return;

        float targetDepth = joint.z + depthOffsetMm;
        float blend = hasDepth
            ? 1f - Mathf.Exp(-Mathf.Max(0.01f, smoothing) * Time.deltaTime * 60f)
            : 1f;
        smoothDepth = Mathf.Lerp(smoothDepth, targetDepth, blend);
        hasDepth = true;

        spriteRenderer.GetPropertyBlock(properties);
        properties.SetFloat("_VirtualDepthMm", smoothDepth);
        properties.SetFloat("_OcclusionBiasMm", occlusionBiasMm);
        properties.SetFloat("_OcclusionFeatherMm", featherMm);
        spriteRenderer.SetPropertyBlock(properties);
    }

    private Joint3DData SelectJoint(SkeletonData skeleton)
    {
        if (skeleton == null || !skeleton.tracked)
            return null;

        switch (anchor)
        {
            case DepthAnchor.Neck: return skeleton.neck;
            case DepthAnchor.LeftShoulder: return skeleton.left_shoulder;
            case DepthAnchor.RightShoulder: return skeleton.right_shoulder;
            case DepthAnchor.Pelvis: return skeleton.pelvis;
            default: return skeleton.spine_chest;
        }
    }
}
