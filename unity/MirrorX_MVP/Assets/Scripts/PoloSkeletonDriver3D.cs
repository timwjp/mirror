using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// Fits the rigged Polo FBX to the tracked user and aims its weighted sleeves
/// at the tracked upper arms. The existing UDP receiver remains unchanged.
/// </summary>
public sealed class PoloSkeletonDriver3D : MonoBehaviour
{
    [Header("Tracked data")]
    public SkeletonUdpReceiver receiver;
    public RectTransform cameraRect;
    public Camera garmentCamera;

    [Header("Rig bones (auto assigned by name)")]
    public Transform hips;
    public Transform chest;
    public Transform leftUpperArm;
    public Transform rightUpperArm;
    public Transform leftLowerArm;
    public Transform rightLowerArm;

    [Header("Fit")]
    [Range(0.7f, 1.5f)] public float widthFit = 1.35f;
    [Tooltip("Visible shirt length relative to tracked shoulder width; does not depend on occluded hips.")]
    [Range(0.85f, 1.25f)] public float shirtLengthToShoulderRatio = 1.05f;
    [Tooltip("Fit the body of the shirt to the visible neck and hip joints when available.")]
    public bool fitLengthToHips;
    [Range(-0.5f, 0.5f)] public float verticalOffsetRatio = -0.03f;
    [Range(0.01f, 1f)] public float smoothing = 0.28f;
    [Range(0f, 1f)] public float sleeveFollow = 0.9f;
    [Tooltip("Enable only after the base body fit is stable; sleeve bones can exaggerate tracker noise.")]
    public bool enableSleeveArmAnimation;
    [Tooltip("Follow elbow-to-wrist motion on garments with weighted forearm bones.")]
    public bool enableForearmAnimation;
    public float garmentWorldZ = 0f;

    [Header("Editor / kiosk preview")]
    [Tooltip("Shows the rigged 3D garment at its authored pose until a valid skeleton arrives. Disable only for a production kiosk that must stay blank when nobody is tracked.")]
    public bool showPreviewWhenTrackingMissing;
    [Tooltip("Calibration safety mode: show the complete white 3D garment before enabling real-person depth clipping.")]
    public bool forceUnoccludedCalibrationPreview = true;
    [Tooltip("Keep the last valid live pose briefly when the body tracker misses a frame.")]
    [Range(0f, 1.5f)] public float trackingLossGraceSeconds = 0.65f;
    [Tooltip("Fade the garment after the grace period before hiding it.")]
    [Range(0.01f, 0.5f)] public float trackingLossFadeSeconds = 0.2f;

    [Header("Depth/yaw")]
    [Tooltip("Authored model facing correction around its upright axis. This polo needs 180 degrees to show its front to the camera.")]
    public float modelFacingOffsetDegrees = 180f;
    public float yawDegreesPerMillimeter = 0.11f;
    [Range(0f, 70f)] public float maxYawDegrees = 50f;
    [Range(0f, 45f)] public float maxShoulderRollDegrees = 24f;

    [Header("Fit stability")]
    [Tooltip("Emergency bounds for corrupt tracking samples. Normal distance changes should fit inside these bounds.")]
    public float minimumUniformScale = 1f;
    public float maximumUniformScale = 22f;

    [Header("Sensor depth occlusion")]
    [Tooltip("Uses the aligned Orbbec depth texture to hide garment pixels behind the user.")]
    public bool enableSensorDepthOcclusion = true;
    public float depthOffsetMm = -20f;
    [Min(0f)] public float occlusionBiasMm = 55f;
    [Min(1f)] public float occlusionFeatherMm = 35f;
    [Range(0.01f, 1f)] public float depthSmoothing = 0.25f;

    [Header("Side pose visibility")]
    [Range(0f, 1f)] public float hideSideRatio = 0.16f;
    [Range(0f, 1f)] public float fullFrontRatio = 0.42f;

    [Header("Appearance")]
    public bool forceWhiteMaterial = true;
    [Tooltip("B: physically based cloth. Disable for the original A material; fitting and occlusion stay identical.")]
    public bool usePbrMaterial = true;
    [Tooltip("Render an opaque garment for a compositor that applies foreground protection itself.")]
    public bool useOpaqueCaptureMaterial;
    public Texture2D clothNormalMap;
    public Texture2D clothRoughnessMap;
    [Range(0f, 1f)] public float clothNormalStrength = 0.35f;
    [Range(0f, 0.15f)] public float weaveStrength = 0.035f;
    [Range(16f, 512f)] public float weaveRepeat = 160f;
    public Color garmentColor = new Color(0.92f, 0.92f, 0.92f, 1f);
    [Range(0f, 1f)] public float garmentSmoothness = 0.28f;
    [Range(0f, 1f)] public float garmentEmission = 0.55f;

    private Renderer[] garmentRenderers;
    private readonly List<Material> runtimeMaterials = new List<Material>();
    private readonly Dictionary<Renderer, Material[]> originalMaterials = new Dictionary<Renderer, Material[]>();
    private bool appearanceDirty;
    private Vector3 bindRootPosition;
    private Vector3 bindRootScale;
    private float bindVisibleMeshHeightLocal;
    private Vector3 bindNecklineLocal;
    private Quaternion bindRootRotation;
    private Vector3 bindShoulderCenterLocal;
    private float bindShoulderWidth;
    private Quaternion bindLeftUpperArmLocalRotation;
    private Quaternion bindRightUpperArmLocalRotation;
    private Quaternion bindLeftLowerArmLocalRotation;
    private Quaternion bindRightLowerArmLocalRotation;
    private Vector3 bindLeftForearmDirection;
    private Vector3 bindRightForearmDirection;
    private Rect colorScreenRect;
    private float shoulderSpanAtOneMeter;
    private int fittedBodyId;
    private bool forearmsDriven;
    private bool bindCaptured;
    private bool hasPose;
    private Vector3 filteredPosition;
    private Vector3 filteredScale;
    private Quaternion filteredRotation;
    private MaterialPropertyBlock depthProperties;
    private float smoothSensorDepth;
    private bool hasSensorDepth;
    private bool runtimeDiagnosticsLogged;
    private bool invalidDiagnosticsLogged;
    private float poseDeltaTime;
    private float lastValidLivePoseAt = -1000f;
    private float lastSideVisibility;

    public bool IsRigReady => bindCaptured && BonesAssigned();
    public bool LivePreviewEnabled { get; private set; } = true;

    public void SetLivePreviewEnabled(bool enabled)
    {
        LivePreviewEnabled = enabled;
        if (enabled) return;
        hasPose = false;
        hasSensorDepth = false;
        SetVisible(false);
    }

    public void SetGarmentColor(Color color)
    {
        if (!forceWhiteMaterial || garmentColor == color) return;
        garmentColor = color;
        ApplyGarmentAppearance();
    }

#if UNITY_EDITOR
    public void ApplyVerificationPose(SkeletonData data, float deltaTime)
    {
        UpdatePose(data, deltaTime, useLiveTrackingGrace: false);
    }
#endif

    private void Awake()
    {
        AutoAssignReferences();
        ConfigureCameraSpaceBackground();
        CaptureBindPose();
        garmentRenderers = GetComponentsInChildren<Renderer>(true);
        ActivateRenderableChildren();
        depthProperties = new MaterialPropertyBlock();
        SetVisible(false);
    }

    private void OnEnable()
    {
        if (!Application.isPlaying)
            return;
        garmentRenderers = GetComponentsInChildren<Renderer>(true);
        ActivateRenderableChildren();
        ApplyGarmentAppearance();
    }

    private void Reset()
    {
        AutoAssignReferences();
    }

    private void OnValidate()
    {
        AutoAssignReferences();
        appearanceDirty = true;
    }

    private void LateUpdate()
    {
        if (!LivePreviewEnabled) return;
        SkeletonData skeleton = receiver != null ? receiver.LatestSkeleton : null;
        UpdatePose(skeleton, Time.deltaTime, useLiveTrackingGrace: true);
    }

    private void UpdatePose(SkeletonData skeleton, float deltaTime, bool useLiveTrackingGrace)
    {
        if (appearanceDirty) ApplyGarmentAppearance();
        poseDeltaTime = Mathf.Clamp(deltaTime, 0.0001f, 0.1f);
        if (!bindCaptured || !ValidSkeleton(skeleton))
        {
            LogInvalidDiagnostics(skeleton);
            if (useLiveTrackingGrace && hasPose && HoldLastLivePose())
                return;
            ShowTrackingPreview();
            hasPose = false;
            return;
        }

        if (!TcpColorReceiver.TryGetColorScreenRect(cameraRect, out colorScreenRect))
            colorScreenRect = garmentCamera.pixelRect;

        Vector3 leftShoulder = ColorPixelToWorld(skeleton.left_shoulder_2d, skeleton);
        Vector3 rightShoulder = ColorPixelToWorld(skeleton.right_shoulder_2d, skeleton);
        Vector3 shoulderCenter = (leftShoulder + rightShoulder) * 0.5f;
        float trackedShoulderWidth = Vector2.Distance(leftShoulder, rightShoulder);
        float trackedTorsoLength = trackedShoulderWidth;
        if (Valid(skeleton.spine_navel_2d))
            trackedTorsoLength = Vector2.Distance(shoulderCenter,
                ColorPixelToWorld(skeleton.spine_navel_2d, skeleton)) * 1.65f;
        else if (Valid(skeleton.left_hip_2d) && Valid(skeleton.right_hip_2d))
        {
            Vector3 hipCenter = (ColorPixelToWorld(skeleton.left_hip_2d, skeleton) +
                                 ColorPixelToWorld(skeleton.right_hip_2d, skeleton)) * 0.5f;
            trackedTorsoLength = Vector2.Distance(shoulderCenter, hipCenter);
        }
        float facingRatio = trackedShoulderWidth / Mathf.Max(0.0001f, trackedTorsoLength);
        float yaw = CalculateYaw(skeleton);
        float fitShoulderWidth = DistanceScaledShoulderWidth(skeleton, trackedShoulderWidth, yaw);
        float uniformScale = Mathf.Clamp(
            fitShoulderWidth / bindShoulderWidth * widthFit,
            minimumUniformScale, maximumUniformScale);
        Vector3 neckline = Valid(skeleton.neck_2d)
            ? ColorPixelToWorld(skeleton.neck_2d, skeleton)
            : shoulderCenter;
        float desiredLength = fitShoulderWidth * shirtLengthToShoulderRatio;
        float maximumHeightScale = 1.1f;
        if (fitLengthToHips && Valid(skeleton.neck_2d) && Valid(skeleton.left_hip_2d) &&
            Valid(skeleton.right_hip_2d))
        {
            Vector3 hipCenter = (ColorPixelToWorld(skeleton.left_hip_2d, skeleton) +
                ColorPixelToWorld(skeleton.right_hip_2d, skeleton)) * 0.5f;
            float visibleTorso = neckline.y - hipCenter.y;
            if (visibleTorso >= fitShoulderWidth * 0.7f && visibleTorso <= fitShoulderWidth * 2.6f)
            {
                desiredLength = visibleTorso * 1.08f + fitShoulderWidth * verticalOffsetRatio;
                maximumHeightScale = 1.85f;
            }
        }
        float heightScale = bindVisibleMeshHeightLocal > 0.0001f
            ? Mathf.Clamp(desiredLength / bindVisibleMeshHeightLocal,
                uniformScale * 0.5f, uniformScale * maximumHeightScale)
            : uniformScale;
        Vector3 desiredScale = new Vector3(
            bindRootScale.x * uniformScale,
            bindRootScale.y * heightScale,
            bindRootScale.z * uniformScale);

        float rawShoulderRoll = Mathf.Atan2(
            leftShoulder.y - rightShoulder.y,
            leftShoulder.x - rightShoulder.x) * Mathf.Rad2Deg;
        // Shoulder lines have no direction: reversing joint order must not
        // introduce a 180-degree roll or a permanent clamped tilt.
        rawShoulderRoll = Mathf.Repeat(rawShoulderRoll + 90f, 180f) - 90f;
        // A left/right joint swap yields an angle near 180 degrees and used to
        // turn the garment upside down. Human shoulder tilt is small, so reject
        // that impossible roll rather than passing it to the FBX rig.
        float shoulderRoll = Mathf.Clamp(rawShoulderRoll,
            -maxShoulderRollDegrees, maxShoulderRollDegrees);
        Quaternion desiredRotation =
            Quaternion.Euler(0f, yaw, shoulderRoll) * bindRootRotation *
            Quaternion.Euler(0f, modelFacingOffsetDegrees, 0f);

        // The shoulder bones are the stable anchor. Centering the whole FBX
        // on the torso put its collar on the chest and pushed the hem low.
        Matrix4x4 fitMatrix = Matrix4x4.TRS(
            Vector3.zero, desiredRotation, desiredScale);
        Vector3 mappedShoulderCenter =
            fitMatrix.MultiplyPoint3x4(bindShoulderCenterLocal);
        Vector3 desiredPosition = shoulderCenter - mappedShoulderCenter;
        if (Valid(skeleton.neck_2d))
            desiredPosition = neckline -
                              fitMatrix.MultiplyPoint3x4(bindNecklineLocal);
        desiredPosition.y += fitShoulderWidth * verticalOffsetRatio;
        desiredPosition.z = garmentWorldZ;

        float blend = hasPose
            ? 1f - Mathf.Exp(-Mathf.Max(0.01f, smoothing) * poseDeltaTime * 60f)
            : 1f;
        filteredPosition = Vector3.Lerp(filteredPosition, desiredPosition, blend);
        filteredScale = Vector3.Lerp(filteredScale, desiredScale, blend);
        filteredRotation = Quaternion.Slerp(filteredRotation, desiredRotation, blend);

        transform.SetPositionAndRotation(filteredPosition, filteredRotation);
        transform.localScale = filteredScale;

        float sideVisibility = Mathf.SmoothStep(0f, 1f,
            Mathf.InverseLerp(hideSideRatio, fullFrontRatio, facingRatio));
        ApplyDepthOcclusion(skeleton, sideVisibility);
        if (useLiveTrackingGrace)
            lastValidLivePoseAt = Time.realtimeSinceStartup;
        lastSideVisibility = sideVisibility;

        leftUpperArm.localRotation = bindLeftUpperArmLocalRotation;
        rightUpperArm.localRotation = bindRightUpperArmLocalRotation;
        if (enableSleeveArmAnimation)
        {
            AimUpperArm(
                leftUpperArm, leftLowerArm, leftShoulder,
                skeleton.left_elbow_2d, skeleton.left_wrist_2d, skeleton);
            AimUpperArm(
                rightUpperArm, rightLowerArm, rightShoulder,
                skeleton.right_elbow_2d, skeleton.right_wrist_2d, skeleton);
            if (enableForearmAnimation)
            {
                AimForearm(leftLowerArm, bindLeftLowerArmLocalRotation, bindLeftForearmDirection,
                    skeleton.left_elbow_2d, skeleton.left_wrist_2d, skeleton, blend);
                AimForearm(rightLowerArm, bindRightLowerArmLocalRotation, bindRightForearmDirection,
                    skeleton.right_elbow_2d, skeleton.right_wrist_2d, skeleton, blend);
                forearmsDriven = true;
            }
        }
        if (!enableSleeveArmAnimation || !enableForearmAnimation)
            ResetForearms();

        hasPose = true;
        SetVisible(sideVisibility > 0.001f);
        LogRuntimeDiagnostics(sideVisibility, skeleton,
            trackedShoulderWidth, trackedTorsoLength);
    }

    private bool HoldLastLivePose()
    {
        float elapsed = Time.realtimeSinceStartup - lastValidLivePoseAt;
        float fade = Mathf.Max(0.01f, trackingLossFadeSeconds);
        if (elapsed >= trackingLossGraceSeconds + fade)
            return false;

        float visibility = elapsed <= trackingLossGraceSeconds
            ? 1f
            : 1f - (elapsed - trackingLossGraceSeconds) / fade;
        float sideVisibility = lastSideVisibility * visibility;
        if (garmentRenderers != null)
        {
            foreach (Renderer garmentRenderer in garmentRenderers)
            {
                if (garmentRenderer == null) continue;
                garmentRenderer.GetPropertyBlock(depthProperties);
                depthProperties.SetFloat("_MirrorXSideFade", sideVisibility);
                garmentRenderer.SetPropertyBlock(depthProperties);
            }
        }
        SetVisible(sideVisibility > 0.001f);
        return true;
    }

    private void AimUpperArm(
        Transform upperArm, Transform lowerArm, Vector3 shoulder,
        Joint2DData elbow, Joint2DData wrist, SkeletonData skeleton)
    {
        Joint2DData targetJoint = Valid(elbow) ? elbow : wrist;
        if (!Valid(targetJoint))
            return;

        Vector3 target = ColorPixelToWorld(targetJoint, skeleton);
        Vector3 targetDirection = target - shoulder;
        Vector3 bindDirection = lowerArm.position - upperArm.position;
        targetDirection.z = 0f;
        bindDirection.z = 0f;
        if (targetDirection.sqrMagnitude < 0.000001f ||
            bindDirection.sqrMagnitude < 0.000001f)
            return;

        Quaternion delta = Quaternion.FromToRotation(
            bindDirection.normalized, targetDirection.normalized);
        Quaternion targetRotation = delta * upperArm.rotation;
        upperArm.rotation = Quaternion.Slerp(
            upperArm.rotation, targetRotation, sleeveFollow);
    }

    private float CalculateYaw(SkeletonData skeleton)
    {
        if (!Valid(skeleton.left_shoulder) || !Valid(skeleton.right_shoulder))
            return 0f;

        return Mathf.Clamp(
            (skeleton.left_shoulder.z - skeleton.right_shoulder.z) *
            yawDegreesPerMillimeter,
            -maxYawDegrees, maxYawDegrees);
    }

    private float DistanceScaledShoulderWidth(SkeletonData skeleton, float projectedShoulderWidth, float yaw)
    {
        if (!hasPose || fittedBodyId != skeleton.body_id)
        {
            fittedBodyId = skeleton.body_id;
            shoulderSpanAtOneMeter = 0f;
        }

        Joint3DData chest = skeleton.spine_chest;
        if (chest == null || chest.confidence < 2 || !(chest.z >= 450f && chest.z <= 5000f))
            return projectedShoulderWidth;

        float projectionDepth = Mathf.Abs(garmentWorldZ - garmentCamera.transform.position.z);
        Vector3 bottom = garmentCamera.ScreenToWorldPoint(
            new Vector3(colorScreenRect.center.x, colorScreenRect.yMin, projectionDepth));
        Vector3 top = garmentCamera.ScreenToWorldPoint(
            new Vector3(colorScreenRect.center.x, colorScreenRect.yMax, projectionDepth));
        float colorHeight = Vector2.Distance(bottom, top);
        if (colorHeight < 0.0001f)
            return projectedShoulderWidth;

        // Learn shoulders as a fraction of the RGB image height at one metre.
        // A slow update absorbs measured body size while depth drives fast zoom.
        float depthMeters = chest.z * 0.001f;
        float colorPixelHeight = skeleton.color_height > 0 ? skeleton.color_height : 720f;
        float span = Vector2.Distance(
            new Vector2(skeleton.left_shoulder_2d.x, skeleton.left_shoulder_2d.y),
            new Vector2(skeleton.right_shoulder_2d.x, skeleton.right_shoulder_2d.y)) *
            depthMeters / colorPixelHeight;
        if (Mathf.Abs(yaw) <= 20f && span > 0.01f && span < 2f)
        {
            shoulderSpanAtOneMeter = shoulderSpanAtOneMeter > 0f
                ? Mathf.Lerp(shoulderSpanAtOneMeter, span, 1f - Mathf.Exp(-poseDeltaTime))
                : span;
        }

        return shoulderSpanAtOneMeter > 0f
            ? shoulderSpanAtOneMeter / depthMeters * colorHeight
            : projectedShoulderWidth;
    }

    private void AimForearm(Transform lowerArm, Quaternion bindRotation, Vector3 bindDirection,
        Joint2DData elbow, Joint2DData wrist, SkeletonData skeleton, float blend)
    {
        Quaternion targetRotation = bindRotation;
        if (Valid(elbow) && Valid(wrist))
        {
            Vector3 direction = ColorPixelToWorld(wrist, skeleton) -
                                ColorPixelToWorld(elbow, skeleton);
            Vector3 bindWorldDirection = lowerArm.parent.TransformVector(bindDirection);
            if (direction.sqrMagnitude > 0.000001f && bindWorldDirection.sqrMagnitude > 0.000001f)
            {
                // Limit and blend the visible bend before removing non-uniform torso scale.
                Quaternion bend = Quaternion.FromToRotation(bindWorldDirection, direction);
                bend = Quaternion.RotateTowards(Quaternion.identity, bend, 120f);
                Vector3 aimWorld = Quaternion.Slerp(Quaternion.identity, bend, sleeveFollow) *
                                   bindWorldDirection;
                Vector3 aimLocal = lowerArm.parent.InverseTransformVector(aimWorld);
                targetRotation = Quaternion.FromToRotation(bindDirection, aimLocal) * bindRotation;
            }
        }

        lowerArm.localRotation = Quaternion.Slerp(lowerArm.localRotation, targetRotation, blend);
    }

    private void ResetForearms()
    {
        if (!forearmsDriven)
            return;
        leftLowerArm.localRotation = bindLeftLowerArmLocalRotation;
        rightLowerArm.localRotation = bindRightLowerArmLocalRotation;
        forearmsDriven = false;
    }

    private void CaptureBindPose()
    {
        if (!BonesAssigned())
            return;

        bindRootPosition = transform.position;
        bindRootScale = transform.localScale;
        Renderer[] bindRenderers = GetComponentsInChildren<Renderer>(true);
        float localTopY = 0f;
        if (bindRenderers.Length > 0)
        {
            bool hasBounds = false;
            Bounds visibleBounds = new Bounds();
            foreach (Renderer renderer in bindRenderers)
            {
                if (renderer == null)
                    continue;
                if (!hasBounds)
                {
                    visibleBounds = renderer.bounds;
                    hasBounds = true;
                }
                else
                    visibleBounds.Encapsulate(renderer.bounds);
            }
            if (hasBounds)
            {
                Vector3 top = new Vector3(visibleBounds.center.x, visibleBounds.max.y,
                    visibleBounds.center.z);
                Vector3 bottom = new Vector3(visibleBounds.center.x, visibleBounds.min.y,
                    visibleBounds.center.z);
                localTopY = transform.InverseTransformPoint(top).y;
                bindVisibleMeshHeightLocal = Mathf.Abs(localTopY -
                    transform.InverseTransformPoint(bottom).y);
            }
        }
        bindRootRotation = transform.rotation;
        Vector3 leftShoulderLocal =
            transform.InverseTransformPoint(leftUpperArm.position);
        Vector3 rightShoulderLocal =
            transform.InverseTransformPoint(rightUpperArm.position);
        bindShoulderCenterLocal =
            (leftShoulderLocal + rightShoulderLocal) * 0.5f;
        bindNecklineLocal = bindVisibleMeshHeightLocal > 0f
            ? new Vector3(bindShoulderCenterLocal.x, localTopY,
                bindShoulderCenterLocal.z)
            : bindShoulderCenterLocal;
        bindShoulderWidth = Mathf.Max(
            0.0001f, Vector3.Distance(leftShoulderLocal, rightShoulderLocal));
        bindLeftUpperArmLocalRotation = leftUpperArm.localRotation;
        bindRightUpperArmLocalRotation = rightUpperArm.localRotation;
        bindLeftLowerArmLocalRotation = leftLowerArm.localRotation;
        bindRightLowerArmLocalRotation = rightLowerArm.localRotation;
        // These rigs end at the forearm. Extend the bind shoulder-to-elbow axis toward the cuff.
        bindLeftForearmDirection = leftLowerArm.parent.InverseTransformVector(
            leftLowerArm.position - leftUpperArm.position).normalized;
        bindRightForearmDirection = rightLowerArm.parent.InverseTransformVector(
            rightLowerArm.position - rightUpperArm.position).normalized;
        filteredRotation = bindRootRotation;
        filteredScale = bindRootScale;
        bindCaptured = true;
    }

    private void AutoAssignReferences()
    {
        if (receiver == null)
            receiver = FindObjectOfType<SkeletonUdpReceiver>();
        if (garmentCamera == null)
            garmentCamera = Camera.main;
        if (cameraRect == null)
        {
            GameObject background = GameObject.Find("CameraBackground");
            if (background == null)
                background = GameObject.Find("ColorBackground");
            if (background != null)
                cameraRect = background.GetComponent<RectTransform>();
        }

        Transform[] descendants = GetComponentsInChildren<Transform>(true);
        foreach (Transform candidate in descendants)
        {
            switch (candidate.name)
            {
                case "Hips": hips = hips != null ? hips : candidate; break;
                case "Chest": chest = chest != null ? chest : candidate; break;
                case "LeftUpperArm":
                    leftUpperArm = leftUpperArm != null ? leftUpperArm : candidate; break;
                case "RightUpperArm":
                    rightUpperArm = rightUpperArm != null ? rightUpperArm : candidate; break;
                case "LeftLowerArm":
                    leftLowerArm = leftLowerArm != null ? leftLowerArm : candidate; break;
                case "RightLowerArm":
                    rightLowerArm = rightLowerArm != null ? rightLowerArm : candidate; break;
            }
        }
    }

    private void ConfigureCameraSpaceBackground()
    {
        if (cameraRect == null || garmentCamera == null)
            return;

        // A Screen Space Overlay canvas is composited after every camera and
        // therefore hides all 3D garments. Put the live video canvas on this
        // camera, far behind the garment plane, so normal 3D depth/order can
        // place the shirt over the camera image.
        Canvas canvas = cameraRect.GetComponentInParent<Canvas>();
        if (canvas == null)
            return;
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = garmentCamera;
        canvas.planeDistance = 100f;
    }

    private Vector3 ColorPixelToWorld(Joint2DData joint, SkeletonData skeleton)
    {
        float colorWidth = skeleton.color_width > 0 ? skeleton.color_width : 1280f;
        float colorHeight = skeleton.color_height > 0 ? skeleton.color_height : 720f;

        // FitCover can place uncropped sensor pixels outside the visible viewport.
        Vector2 screenPoint = new Vector2(
            colorScreenRect.xMin + Mathf.Clamp01(joint.x / colorWidth) * colorScreenRect.width,
            colorScreenRect.yMin + (1f - Mathf.Clamp01(joint.y / colorHeight)) * colorScreenRect.height);
        float depth = Mathf.Abs(garmentWorldZ - garmentCamera.transform.position.z);
        Vector3 worldPoint = garmentCamera.ScreenToWorldPoint(
            new Vector3(screenPoint.x, screenPoint.y, depth));
        worldPoint.z = garmentWorldZ;
        return worldPoint;
    }

    private bool ValidSkeleton(SkeletonData skeleton)
    {
        return skeleton != null && skeleton.tracked && cameraRect != null &&
               garmentCamera != null && BonesAssigned() &&
               Valid(skeleton.left_shoulder_2d) &&
               Valid(skeleton.right_shoulder_2d);
    }

    private bool BonesAssigned()
    {
        return hips != null && chest != null && leftUpperArm != null &&
               rightUpperArm != null && leftLowerArm != null &&
               rightLowerArm != null;
    }

    private void SetVisible(bool visible)
    {
        if (garmentRenderers == null)
            return;
        foreach (Renderer garmentRenderer in garmentRenderers)
            garmentRenderer.enabled = visible;
    }

    private void ActivateRenderableChildren()
    {
        if (garmentRenderers == null)
            return;
        foreach (Renderer garmentRenderer in garmentRenderers)
        {
            if (garmentRenderer == null)
                continue;
            // Some FBX imports keep individual material mesh nodes inactive.
            // A disabled GameObject cannot draw even if Renderer.enabled is true.
            if (!garmentRenderer.gameObject.activeSelf)
                garmentRenderer.gameObject.SetActive(true);
        }
    }

    private void LogRuntimeDiagnostics(float sideVisibility, SkeletonData skeleton,
        float shoulderWidth, float torsoLength)
    {
        if (runtimeDiagnosticsLogged || garmentRenderers == null)
            return;

        runtimeDiagnosticsLogged = true;
        string rendererState = string.Empty;
        foreach (Renderer renderer in garmentRenderers)
        {
            if (renderer == null)
                continue;
            rendererState += renderer.name + " enabled=" + renderer.enabled +
                             " bounds=" + renderer.bounds + "; ";
        }
        Debug.Log("MirrorX Polo diagnostic: root=" + transform.position +
                  " scale=" + transform.localScale +
                  " side=" + sideVisibility +
                  " shoulderWidth=" + shoulderWidth +
                  " torsoLength=" + torsoLength +
                  " neck=" + JointDiagnostic(skeleton.neck_2d) +
                  " navel=" + JointDiagnostic(skeleton.spine_navel_2d) +
                  " LS=" + JointDiagnostic(skeleton.left_shoulder_2d) +
                  " RS=" + JointDiagnostic(skeleton.right_shoulder_2d) +
                  " LH=" + JointDiagnostic(skeleton.left_hip_2d) +
                  " RH=" + JointDiagnostic(skeleton.right_hip_2d) +
                  " renderers=" + rendererState);
    }

    private static string JointDiagnostic(Joint2DData joint)
    {
        return joint == null ? "null" :
            "(" + Mathf.RoundToInt(joint.x) + "," +
            Mathf.RoundToInt(joint.y) + "," + joint.valid + ")";
    }

    private void LogInvalidDiagnostics(SkeletonData skeleton)
    {
        if (invalidDiagnosticsLogged)
            return;
        invalidDiagnosticsLogged = true;
        Debug.Log("MirrorX Polo invalid diagnostic: bind=" + bindCaptured +
                  " receiver=" + (receiver != null) +
                  " tracked=" + (skeleton != null && skeleton.tracked) +
                  " cameraRect=" + (cameraRect != null) +
                  " garmentCamera=" + (garmentCamera != null) +
                  " bones=" + BonesAssigned() +
                  " LS=" + Valid(skeleton != null ? skeleton.left_shoulder_2d : null) +
                  " RS=" + Valid(skeleton != null ? skeleton.right_shoulder_2d : null) +
                  " LH=" + Valid(skeleton != null ? skeleton.left_hip_2d : null) +
                  " RH=" + Valid(skeleton != null ? skeleton.right_hip_2d : null));
    }

    private void ShowTrackingPreview()
    {
        if (!showPreviewWhenTrackingMissing || !bindCaptured)
        {
            SetVisible(false);
            return;
        }

        // Keep the authored prefab pose and transform. This makes the white
        // rigged garment inspectable in Unity before the external tracker is
        // running, but never overrides a live tracked pose.
        transform.position = bindRootPosition;
        transform.rotation = bindRootRotation;
        transform.localScale = bindRootScale;
        if (enableForearmAnimation)
        {
            leftUpperArm.localRotation = bindLeftUpperArmLocalRotation;
            rightUpperArm.localRotation = bindRightUpperArmLocalRotation;
        }
        ResetForearms();
        SetVisible(true);
    }

    private void ApplyGarmentAppearance()
    {
        appearanceDirty = false;
        if (garmentRenderers == null)
            return;

        RestoreOriginalMaterials();
        if (!forceWhiteMaterial) return;

        foreach (Renderer garmentRenderer in garmentRenderers)
        {
            Material[] sourceMaterials = garmentRenderer.sharedMaterials;
            if (!originalMaterials.ContainsKey(garmentRenderer))
                originalMaterials.Add(garmentRenderer, sourceMaterials);
            Material[] whiteMaterials = new Material[sourceMaterials.Length];
            for (int i = 0; i < sourceMaterials.Length; i++)
            {
                Material source = sourceMaterials[i];
                Shader whiteShader = useOpaqueCaptureMaterial ? Shader.Find("Standard") : Shader.Find(usePbrMaterial
                    ? "MirrorX/PBR Depth Occluded Garment" : "MirrorX/Depth Occluded Garment");
                if (whiteShader == null)
                    whiteShader = Shader.Find("MirrorX/Depth Occluded Garment");
                if (whiteShader == null)
                    whiteShader = Shader.Find("Standard");
                if (whiteShader == null)
                    whiteShader = Shader.Find("Universal Render Pipeline/Lit");
                Material material = new Material(whiteShader);
                material.name = (source != null ? source.name : "Polo") + "_WhiteRuntime";

                // Keep downloaded source assets untouched. White mode intentionally
                // removes their albedo; optional maps below supply surface detail.
                if (material.HasProperty("_Color"))
                    material.SetColor("_Color", garmentColor);
                if (material.HasProperty("_BaseColor"))
                    material.SetColor("_BaseColor", garmentColor);
                if (material.HasProperty("_MainTex"))
                    material.SetTexture("_MainTex", Texture2D.whiteTexture);
                if (material.HasProperty("_BaseMap"))
                    material.SetTexture("_BaseMap", Texture2D.whiteTexture);
                if (material.HasProperty("_Glossiness"))
                    material.SetFloat("_Glossiness", garmentSmoothness);
                if (material.HasProperty("_Smoothness"))
                    material.SetFloat("_Smoothness", garmentSmoothness);
                if (material.HasProperty("_Metallic"))
                    material.SetFloat("_Metallic", 0f);
                if (material.HasProperty("_WeaveStrength"))
                {
                    material.SetFloat("_WeaveStrength", weaveStrength);
                    material.SetFloat("_WeaveRepeat", weaveRepeat);
                    material.SetFloat("_BumpScale", clothNormalStrength);
                    if (clothNormalMap != null) material.SetTexture("_BumpMap", clothNormalMap);
                    if (clothRoughnessMap != null) material.SetTexture("_RoughnessMap", clothRoughnessMap);
                    material.SetFloat("_UseRoughnessMap", clothRoughnessMap != null ? 1f : 0f);
                }
                if (material.HasProperty("_EmissionColor"))
                {
                    material.EnableKeyword("_EMISSION");
                    material.SetColor("_EmissionColor", garmentColor * garmentEmission);
                }
                material.renderQueue = -1;

                whiteMaterials[i] = material;
                runtimeMaterials.Add(material);
            }
            garmentRenderer.materials = whiteMaterials;
        }
    }

    public void SetPbrAppearance(bool enabled)
    {
        usePbrMaterial = enabled;
        ApplyGarmentAppearance();
    }

    private void RestoreOriginalMaterials()
    {
        foreach (var pair in originalMaterials)
            if (pair.Key != null) pair.Key.sharedMaterials = pair.Value;
        foreach (Material material in runtimeMaterials)
            if (material != null)
            {
                if (Application.isPlaying) Destroy(material);
                else DestroyImmediate(material);
            }
        runtimeMaterials.Clear();
    }

    private void OnDisable()
    {
        RestoreOriginalMaterials();
    }

    private void ApplyDepthOcclusion(SkeletonData skeleton, float sideVisibility)
    {
        if (depthProperties == null)
            depthProperties = new MaterialPropertyBlock();

        Joint3DData chest = skeleton != null ? skeleton.spine_chest : null;
        if (chest != null && chest.confidence > 0 && chest.z > 0f)
        {
            float targetDepth = chest.z + depthOffsetMm;
            float blend = hasSensorDepth
                ? 1f - Mathf.Exp(-Mathf.Max(0.01f, depthSmoothing) * poseDeltaTime * 60f)
                : 1f;
            smoothSensorDepth = Mathf.Lerp(smoothSensorDepth, targetDepth, blend);
            hasSensorDepth = true;
        }

        foreach (Renderer garmentRenderer in garmentRenderers)
        {
            if (garmentRenderer == null)
                continue;
            garmentRenderer.GetPropertyBlock(depthProperties);
            depthProperties.SetFloat("_MirrorXSideFade", sideVisibility);
            bool useSensorDepth = enableSensorDepthOcclusion &&
                                  !forceUnoccludedCalibrationPreview &&
                                  hasSensorDepth;
            depthProperties.SetFloat("_MirrorXEnableDepthOcclusion", useSensorDepth ? 1f : 0f);
            if (useSensorDepth)
            {
                depthProperties.SetFloat("_VirtualDepthMm", smoothSensorDepth);
                depthProperties.SetFloat("_OcclusionBiasMm", occlusionBiasMm);
                depthProperties.SetFloat("_OcclusionFeatherMm", occlusionFeatherMm);
            }
            garmentRenderer.SetPropertyBlock(depthProperties);
        }
    }

    private void OnDestroy()
    {
        RestoreOriginalMaterials();
        originalMaterials.Clear();
    }

    private static bool Valid(Joint2DData joint)
    {
        return joint != null && joint.valid != 0;
    }

    private static bool Valid(Joint3DData joint)
    {
        return joint != null && joint.confidence > 0;
    }
}
