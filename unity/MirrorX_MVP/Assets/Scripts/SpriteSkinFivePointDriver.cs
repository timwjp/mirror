using UnityEngine;
using UnityEngine.U2D.Animation;

/// <summary>
/// Fits a Sprite Skin garment to five tracked body landmarks. The garment is
/// aligned from its bind pose first; only bounded residual motion deforms it.
/// </summary>
public sealed class SpriteSkinFivePointDriver : MonoBehaviour
{
    [Header("Tracked data")]
    public SkeletonUdpReceiver receiver;
    public RectTransform cameraRect;
    public Camera garmentCamera;

    [Header("Sprite Skin bones")]
    public Transform neckBone;
    public Transform leftShoulderBone;
    public Transform rightShoulderBone;
    public Transform leftHipBone;
    public Transform rightHipBone;

    [Header("Optional short sleeves")]
    [Tooltip("Usually the existing LeftShoulderTip transform.")]
    public Transform leftSleeveBone;
    [Tooltip("Usually the existing RightShoulderTip transform.")]
    public Transform rightSleeveBone;
    [Tooltip("Short-sleeve endpoint between shoulder (0) and elbow (1).")]
    [Range(0.25f, 0.85f)] public float sleeveReach = 0.55f;
    [Range(0f, 1f)] public float sleeveDeformationStrength = 0.7f;
    [Tooltip("Small, clamped share applied to the shoulder parent because some generated meshes ignore the tip bone at runtime.")]
    [Range(0f, 0.5f)] public float shoulderChainInfluence = 0f;
    [Range(0f, 30f)] public float maxShoulderChainDegrees = 18f;
    [Tooltip("Compensates for the downward sleeve angle in the source garment image.")]
    [Range(-30f, 30f)] public float sleeveVisualLiftDegrees = 0f;

    [Header("Fit")]
    [Range(0.8f, 1.5f)] public float widthFit = 1.08f;
    [Range(0.8f, 1.5f)] public float heightFit = 1.08f;
    [Range(0f, 1f)] public float deformationStrength = 0.55f;
    [Range(0.05f, 0.8f)] public float maxResidualRatio = 0.35f;
    [Range(1.01f, 1.5f)] public float maxScaleChangePerFrame = 1.12f;
    [Tooltip("Prevents off-screen hips or seated poses from stretching a square garment into a long strip.")]
    [Range(1f, 2f)] public float maxHeightToWidthScale = 1.32f;
    [Tooltip("When tracked hips leave the color frame, estimate the hem from chest/navel motion.")]
    [Range(1f, 1.8f)] public float navelHemExtrapolation = 1.28f;

    [Header("Placement")]
    public float garmentWorldZ;
    [Range(0.01f, 1f)] public float smoothing = 0.35f;
    public float hideSideRatio = 0.16f;
    public float fullFrontRatio = 0.42f;

    private SpriteRenderer garmentRenderer;
    private bool bindPoseCaptured;
    private bool hasPose;

    private Vector3 bindNeckLocal;
    private Vector3 bindLeftShoulderLocal;
    private Vector3 bindRightShoulderLocal;
    private Vector3 bindLeftHipLocal;
    private Vector3 bindRightHipLocal;
    private Quaternion bindNeckRotation;
    private Quaternion bindLeftShoulderRotation;
    private Quaternion bindRightShoulderRotation;
    private Quaternion bindLeftHipRotation;
    private Quaternion bindRightHipRotation;
    private Vector3 bindLeftSleeveLocal;
    private Vector3 bindRightSleeveLocal;
    private Quaternion bindLeftSleeveRotation;
    private Quaternion bindRightSleeveRotation;
    private float bindShoulderWidth;
    private float bindTorsoLength;
    private float bindShoulderAngle;

    private Vector3 smoothNeck;
    private Vector3 smoothLeftShoulder;
    private Vector3 smoothRightShoulder;
    private Vector3 smoothLeftHip;
    private Vector3 smoothRightHip;
    private Vector2 smoothScale;

    private void Awake()
    {
        garmentRenderer = GetComponent<SpriteRenderer>();
        if (garmentCamera == null)
            garmentCamera = Camera.main;
        AutoAssignSleeveBones();
        CaptureBindPose();
    }

    private void OnEnable()
    {
        if (!bindPoseCaptured)
            CaptureBindPose();
    }

    private void OnValidate()
    {
        // Keep the optional sleeve references visible and serialized in the
        // scene instead of relying only on runtime discovery in Awake.
        AutoAssignSleeveBones();
    }

    private void LateUpdate()
    {
        SkeletonData skeleton = receiver != null ? receiver.LatestSkeleton : null;
        if (!bindPoseCaptured || !IsValid(skeleton))
        {
            SetVisible(false, 0f);
            hasPose = false;
            return;
        }

        Vector3 neck = ColorPixelToWorld(skeleton.neck_2d, skeleton);
        Vector3 leftShoulder = ColorPixelToWorld(skeleton.left_shoulder_2d, skeleton);
        Vector3 rightShoulder = ColorPixelToWorld(skeleton.right_shoulder_2d, skeleton);
        Vector3 leftHip;
        Vector3 rightHip;
        bool hipsOnScreen = OnScreen(skeleton.left_hip_2d, skeleton) &&
                            OnScreen(skeleton.right_hip_2d, skeleton);
        if (hipsOnScreen)
        {
            leftHip = ColorPixelToWorld(skeleton.left_hip_2d, skeleton);
            rightHip = ColorPixelToWorld(skeleton.right_hip_2d, skeleton);
        }
        else
        {
            EstimateHemFromNavel(
                skeleton, leftShoulder, rightShoulder,
                out leftHip, out rightHip);
        }

        float blend = hasPose
            ? 1f - Mathf.Exp(-Mathf.Max(0.01f, smoothing) * Time.deltaTime * 60f)
            : 1f;

        smoothNeck = Vector3.Lerp(smoothNeck, neck, blend);
        smoothLeftShoulder = Vector3.Lerp(smoothLeftShoulder, leftShoulder, blend);
        smoothRightShoulder = Vector3.Lerp(smoothRightShoulder, rightShoulder, blend);
        smoothLeftHip = Vector3.Lerp(smoothLeftHip, leftHip, blend);
        smoothRightHip = Vector3.Lerp(smoothRightHip, rightHip, blend);

        Vector3 shoulderCenter = (smoothLeftShoulder + smoothRightShoulder) * 0.5f;
        Vector3 hipCenter = (smoothLeftHip + smoothRightHip) * 0.5f;
        float shoulderWidth = Vector2.Distance(smoothLeftShoulder, smoothRightShoulder);
        float torsoLength = Vector2.Distance(shoulderCenter, hipCenter);

        float facingRatio = shoulderWidth / Mathf.Max(0.0001f, torsoLength);
        float alpha = Mathf.SmoothStep(0f, 1f,
            Mathf.InverseLerp(hideSideRatio, fullFrontRatio, facingRatio));
        SetVisible(alpha > 0.001f, alpha);

        float fittedShoulderWidth = shoulderWidth;
        if (skeleton.proportions_locked && facingRatio > fullFrontRatio &&
            skeleton.calibrated_shoulder_to_torso_ratio > 0f)
        {
            fittedShoulderWidth = torsoLength *
                skeleton.calibrated_shoulder_to_torso_ratio;
        }
        Vector2 requestedScale = new Vector2(
            fittedShoulderWidth / bindShoulderWidth * widthFit,
            torsoLength / bindTorsoLength * heightFit);
        requestedScale.y = Mathf.Min(
            requestedScale.y,
            requestedScale.x * Mathf.Max(1f, maxHeightToWidthScale));
        if (!hasPose)
        {
            smoothScale = requestedScale;
        }
        else
        {
            requestedScale.x = LimitScaleStep(smoothScale.x, requestedScale.x);
            requestedScale.y = LimitScaleStep(smoothScale.y, requestedScale.y);
            smoothScale = Vector2.Lerp(smoothScale, requestedScale, blend);
        }
        hasPose = true;

        RestoreControlledBindPose();

        float shoulderAngle = Mathf.Atan2(
            smoothLeftShoulder.y - smoothRightShoulder.y,
            smoothLeftShoulder.x - smoothRightShoulder.x) * Mathf.Rad2Deg;
        transform.rotation = Quaternion.Euler(0f, 0f, shoulderAngle - bindShoulderAngle);
        transform.localScale = new Vector3(smoothScale.x, smoothScale.y, 1f);

        Vector3 bindShoulderCenter =
            (bindLeftShoulderLocal + bindRightShoulderLocal) * 0.5f;
        Vector3 mappedShoulderCenter = transform.TransformVector(bindShoulderCenter);
        transform.position = new Vector3(
            shoulderCenter.x - mappedShoulderCenter.x,
            shoulderCenter.y - mappedShoulderCenter.y,
            garmentWorldZ);

        float maxResidual = Mathf.Max(0.01f, shoulderWidth * maxResidualRatio);
        ApplyResidual(neckBone, smoothNeck, maxResidual);
        ApplyResidual(leftShoulderBone, smoothLeftShoulder, maxResidual);
        ApplyResidual(rightShoulderBone, smoothRightShoulder, maxResidual);
        ApplyResidual(leftHipBone, smoothLeftHip, maxResidual);
        ApplyResidual(rightHipBone, smoothRightHip, maxResidual);

        // ShoulderTip is a long bone whose pivot is at the shoulder. Keep that
        // pivot in place and rotate the bone toward the elbow; translating the
        // pivot to the elbow collapses the sleeve into a triangular shape.
        if (leftSleeveBone != null &&
            TryGetSleeveTarget(skeleton.left_elbow_2d, skeleton.left_wrist_2d,
                smoothLeftShoulder, skeleton, out Vector3 leftElbow))
        {
            ApplySleeveChainRotation(
                leftShoulderBone, leftSleeveBone,
                smoothLeftShoulder, leftElbow,
                sleeveDeformationStrength, 1f);
        }
        if (rightSleeveBone != null &&
            TryGetSleeveTarget(skeleton.right_elbow_2d, skeleton.right_wrist_2d,
                smoothRightShoulder, skeleton, out Vector3 rightElbow))
        {
            ApplySleeveChainRotation(
                rightShoulderBone, rightSleeveBone,
                smoothRightShoulder, rightElbow,
                sleeveDeformationStrength, -1f);
        }
    }

    private void CaptureBindPose()
    {
        if (!BonesAssigned())
            return;

        bindNeckLocal = transform.InverseTransformPoint(neckBone.position);
        bindLeftShoulderLocal = transform.InverseTransformPoint(leftShoulderBone.position);
        bindRightShoulderLocal = transform.InverseTransformPoint(rightShoulderBone.position);
        bindLeftHipLocal = transform.InverseTransformPoint(leftHipBone.position);
        bindRightHipLocal = transform.InverseTransformPoint(rightHipBone.position);

        bindNeckRotation = neckBone.localRotation;
        bindLeftShoulderRotation = leftShoulderBone.localRotation;
        bindRightShoulderRotation = rightShoulderBone.localRotation;
        bindLeftHipRotation = leftHipBone.localRotation;
        bindRightHipRotation = rightHipBone.localRotation;

        if (leftSleeveBone != null)
        {
            bindLeftSleeveLocal = transform.InverseTransformPoint(leftSleeveBone.position);
            bindLeftSleeveRotation = leftSleeveBone.localRotation;
        }
        if (rightSleeveBone != null)
        {
            bindRightSleeveLocal = transform.InverseTransformPoint(rightSleeveBone.position);
            bindRightSleeveRotation = rightSleeveBone.localRotation;
        }

        bindShoulderWidth = Mathf.Max(0.0001f,
            Vector2.Distance(bindLeftShoulderLocal, bindRightShoulderLocal));
        Vector3 bindShoulderCenter =
            (bindLeftShoulderLocal + bindRightShoulderLocal) * 0.5f;
        Vector3 bindHipCenter = (bindLeftHipLocal + bindRightHipLocal) * 0.5f;
        bindTorsoLength = Mathf.Max(0.0001f,
            Vector2.Distance(bindShoulderCenter, bindHipCenter));
        bindShoulderAngle = Mathf.Atan2(
            bindLeftShoulderLocal.y - bindRightShoulderLocal.y,
            bindLeftShoulderLocal.x - bindRightShoulderLocal.x) * Mathf.Rad2Deg;

        bindPoseCaptured = true;
    }

    private void RestoreControlledBindPose()
    {
        SetBind(neckBone, bindNeckLocal, bindNeckRotation);
        SetBind(leftShoulderBone, bindLeftShoulderLocal, bindLeftShoulderRotation);
        SetBind(rightShoulderBone, bindRightShoulderLocal, bindRightShoulderRotation);
        SetBind(leftHipBone, bindLeftHipLocal, bindLeftHipRotation);
        SetBind(rightHipBone, bindRightHipLocal, bindRightHipRotation);
        if (leftSleeveBone != null)
            SetBind(leftSleeveBone, bindLeftSleeveLocal, bindLeftSleeveRotation);
        if (rightSleeveBone != null)
            SetBind(rightSleeveBone, bindRightSleeveLocal, bindRightSleeveRotation);
    }

    private void SetBind(Transform bone, Vector3 garmentLocalPosition, Quaternion localRotation)
    {
        bone.position = transform.TransformPoint(garmentLocalPosition);
        bone.localRotation = localRotation;
        bone.localScale = Vector3.one;
    }

    private void ApplyResidual(Transform bone, Vector3 trackedTarget, float maxResidual)
    {
        ApplyResidual(bone, trackedTarget, maxResidual, deformationStrength);
    }

    private void ApplyResidual(
        Transform bone, Vector3 trackedTarget, float maxResidual, float strength)
    {
        Vector3 residual = trackedTarget - bone.position;
        residual.z = 0f;
        residual = Vector3.ClampMagnitude(residual, maxResidual);
        bone.position += residual * strength;
        Vector3 position = bone.position;
        position.z = garmentWorldZ;
        bone.position = position;
    }

    private void ApplySleeveChainRotation(
        Transform shoulderRoot, Transform sleeveBone,
        Vector3 shoulder, Vector3 elbow, float strength, float outwardSign)
    {
        Vector2 upperArm = elbow - shoulder;
        if (upperArm.sqrMagnitude < 0.0001f)
            return;

        float targetAngle = Mathf.Atan2(upperArm.y, upperArm.x) * Mathf.Rad2Deg;
        targetAngle += sleeveVisualLiftDegrees * outwardSign;
        float currentAngle = sleeveBone.eulerAngles.z;
        float delta = Mathf.DeltaAngle(currentAngle, targetAngle) * strength;

        // The imported garment currently has several large triangles whose
        // inner sleeve vertices remain influenced by the shoulder parent.
        // Give that parent only a small, clamped part of the rotation so the
        // sleeve visibly follows the arm without collapsing the chest. The
        // remaining rotation stays on the tip for the explicitly painted
        // cuff vertices.
        float parentDelta = Mathf.Clamp(
            delta * shoulderChainInfluence,
            -maxShoulderChainDegrees,
            maxShoulderChainDegrees);
        if (Mathf.Abs(parentDelta) > 0.001f)
            shoulderRoot.rotation =
                Quaternion.AngleAxis(parentDelta, Vector3.forward) * shoulderRoot.rotation;

        // Set the child to an explicit world-space arm direction. This avoids
        // accumulating the imported source-image sleeve angle every frame.
        float childTargetAngle = targetAngle - parentDelta;
        sleeveBone.rotation = Quaternion.Euler(0f, 0f, childTargetAngle);
    }

    private bool TryGetSleeveTarget(
        Joint2DData elbow, Joint2DData wrist, Vector3 shoulder,
        SkeletonData skeleton, out Vector3 target)
    {
        if (Valid(elbow))
        {
            target = ColorPixelToWorld(elbow, skeleton);
            return true;
        }

        if (Valid(wrist))
        {
            Vector3 wristWorld = ColorPixelToWorld(wrist, skeleton);
            target = Vector3.Lerp(shoulder, wristWorld, sleeveReach);
            return true;
        }

        target = default;
        return false;
    }

    private void AutoAssignSleeveBones()
    {
        Transform[] descendants = GetComponentsInChildren<Transform>(true);
        foreach (Transform candidate in descendants)
        {
            if (leftSleeveBone == null && candidate.name == "LeftShoulderTip")
                leftSleeveBone = candidate;
            else if (rightSleeveBone == null && candidate.name == "RightShoulderTip")
                rightSleeveBone = candidate;
        }

        // SpriteSkin can reference generated bone transforms that are hidden
        // from the ordinary Hierarchy traversal, so also inspect its bone list.
        SpriteSkin spriteSkin = GetComponent<SpriteSkin>();
        if (spriteSkin == null || spriteSkin.boneTransforms == null)
            return;

        foreach (Transform candidate in spriteSkin.boneTransforms)
        {
            if (candidate == null)
                continue;
            if (leftSleeveBone == null && candidate.name == "LeftShoulderTip")
                leftSleeveBone = candidate;
            else if (rightSleeveBone == null && candidate.name == "RightShoulderTip")
                rightSleeveBone = candidate;
        }
    }

    private float LimitScaleStep(float previous, float requested)
    {
        if (previous <= 0.0001f)
            return requested;
        return Mathf.Clamp(requested,
            previous / maxScaleChangePerFrame,
            previous * maxScaleChangePerFrame);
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

        float depth = Mathf.Abs(garmentWorldZ - garmentCamera.transform.position.z);
        Vector3 worldPoint = garmentCamera.ScreenToWorldPoint(
            new Vector3(screenPoint.x, screenPoint.y, depth));
        worldPoint.z = garmentWorldZ;
        return worldPoint;
    }

    private bool IsValid(SkeletonData skeleton)
    {
        return skeleton != null && skeleton.tracked && cameraRect != null &&
               garmentCamera != null && BonesAssigned() &&
               OnScreen(skeleton.neck_2d, skeleton) &&
               OnScreen(skeleton.left_shoulder_2d, skeleton) &&
               OnScreen(skeleton.right_shoulder_2d, skeleton);
    }

    private void EstimateHemFromNavel(
        SkeletonData skeleton, Vector3 leftShoulder, Vector3 rightShoulder,
        out Vector3 leftHem, out Vector3 rightHem)
    {
        Vector3 shoulderCenter = (leftShoulder + rightShoulder) * 0.5f;
        float shoulderWidth = Vector3.Distance(leftShoulder, rightShoulder);
        Vector3 navel;
        if (OnScreen(skeleton.spine_navel_2d, skeleton))
        {
            navel = ColorPixelToWorld(skeleton.spine_navel_2d, skeleton);
        }
        else if (OnScreen(skeleton.spine_chest_2d, skeleton))
        {
            Vector3 neck = ColorPixelToWorld(skeleton.neck_2d, skeleton);
            Vector3 chest = ColorPixelToWorld(skeleton.spine_chest_2d, skeleton);
            Vector3 torsoDirection = chest - neck;
            if (torsoDirection.sqrMagnitude < 0.0001f)
                torsoDirection = Vector3.down;
            navel = shoulderCenter + torsoDirection.normalized * shoulderWidth;
        }
        else
        {
            navel = shoulderCenter + Vector3.down * shoulderWidth;
        }
        Vector3 hemCenter = shoulderCenter +
            (navel - shoulderCenter) * navelHemExtrapolation;
        Vector3 shoulderAxis = (leftShoulder - rightShoulder).normalized;
        float halfHemWidth = shoulderWidth * 0.43f;
        leftHem = hemCenter + shoulderAxis * halfHemWidth;
        rightHem = hemCenter - shoulderAxis * halfHemWidth;
        leftHem.z = rightHem.z = garmentWorldZ;
    }

    private static bool OnScreen(Joint2DData joint, SkeletonData skeleton)
    {
        if (!Valid(joint) || skeleton == null)
            return false;
        float width = skeleton.color_width > 0 ? skeleton.color_width : 1280f;
        float height = skeleton.color_height > 0 ? skeleton.color_height : 720f;
        const float margin = 0.03f;
        return joint.x >= -width * margin && joint.x <= width * (1f + margin) &&
               joint.y >= -height * margin && joint.y <= height * (1f + margin);
    }

    private bool BonesAssigned()
    {
        return neckBone != null && leftShoulderBone != null &&
               rightShoulderBone != null && leftHipBone != null &&
               rightHipBone != null;
    }

    private static bool Valid(Joint2DData joint)
    {
        return joint != null && joint.valid != 0;
    }

    private void SetVisible(bool visible, float alpha)
    {
        if (garmentRenderer == null)
            return;

        garmentRenderer.enabled = visible;
        Color color = garmentRenderer.color;
        color.a = alpha;
        garmentRenderer.color = color;
    }
}
