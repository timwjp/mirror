using UnityEngine;

public class ShirtUIFollower2D : MonoBehaviour
{
    [Header("Data Source")]
    public SkeletonUdpReceiver receiver;

    [Header("UI References")]
    public RectTransform backgroundRect;   // ColorBackground
    public RectTransform shirtRect;        // ShirtImage

    [Header("Size")]
    public float widthMultiplier = 1.25f;
    public float heightMultiplier = 1.55f;
    public float minWidth = 80f;
    public float maxWidth = 520f;
    public float minHeight = 100f;
    public float maxHeight = 650f;

    [Header("Position")]
    public float verticalOffsetFactor = 0.42f;
    public float extraYOffset = 0f;
    public float extraXOffset = 0f;

    [Header("Rotation")]
    public bool followShoulderRotation = true;
    public float extraRotationZ = 0f;

    [Header("Image Fix")]
    public bool flipShirtVertical = true;

    void Update()
    {
        if (receiver == null || backgroundRect == null || shirtRect == null)
        {
            return;
        }

        if (!receiver.HasData || receiver.LatestSkeleton == null)
        {
            shirtRect.gameObject.SetActive(false);
            return;
        }

        SkeletonData s = receiver.LatestSkeleton;

        if (!s.tracked)
        {
            shirtRect.gameObject.SetActive(false);
            return;
        }

        if (s.left_shoulder_2d == null ||
            s.right_shoulder_2d == null ||
            s.spine_chest_2d == null ||
            s.pelvis_2d == null)
        {
            shirtRect.gameObject.SetActive(false);
            return;
        }

        if (s.left_shoulder_2d.valid == 0 ||
            s.right_shoulder_2d.valid == 0 ||
            s.spine_chest_2d.valid == 0 ||
            s.pelvis_2d.valid == 0)
        {
            shirtRect.gameObject.SetActive(false);
            return;
        }

        float colorW = s.color_width > 0 ? s.color_width : 1280f;
        float colorH = s.color_height > 0 ? s.color_height : 720f;

        Vector2 leftShoulder = new Vector2(s.left_shoulder_2d.x, s.left_shoulder_2d.y);
        Vector2 rightShoulder = new Vector2(s.right_shoulder_2d.x, s.right_shoulder_2d.y);
        Vector2 chest = new Vector2(s.spine_chest_2d.x, s.spine_chest_2d.y);
        Vector2 pelvis = new Vector2(s.pelvis_2d.x, s.pelvis_2d.y);

        Vector2 shoulderCenter = (leftShoulder + rightShoulder) * 0.5f;

        float shoulderWidthPx = Vector2.Distance(leftShoulder, rightShoulder);
        float torsoHeightPx = Mathf.Abs(pelvis.y - chest.y);

        if (shoulderWidthPx < 10f || torsoHeightPx < 10f)
        {
            shirtRect.gameObject.SetActive(false);
            return;
        }

        shirtRect.gameObject.SetActive(true);

        float bgW = backgroundRect.rect.width;
        float bgH = backgroundRect.rect.height;

        float scaleX = bgW / colorW;
        float scaleY = bgH / colorH;

        // 衣服中心：从肩膀中心往下移动
        Vector2 shirtCenterPx = shoulderCenter + new Vector2(0f, torsoHeightPx * verticalOffsetFactor);

        // 摄像头像素坐标 -> UI 局部坐标
        float localX = (shirtCenterPx.x / colorW - 0.5f) * bgW;
        float localY = (0.5f - shirtCenterPx.y / colorH) * bgH;

        shirtRect.anchoredPosition = new Vector2(
            localX + extraXOffset,
            localY + extraYOffset
        );

        float shirtWidth = shoulderWidthPx * scaleX * widthMultiplier;
        float shirtHeight = torsoHeightPx * scaleY * heightMultiplier;

        shirtWidth = Mathf.Clamp(shirtWidth, minWidth, maxWidth);
        shirtHeight = Mathf.Clamp(shirtHeight, minHeight, maxHeight);

        shirtRect.sizeDelta = new Vector2(shirtWidth, shirtHeight);

        // 根据肩膀倾斜角旋转
        float angleZ = 0f;
        if (followShoulderRotation)
        {
            Vector2 shoulderDir = rightShoulder - leftShoulder;
            angleZ = -Mathf.Atan2(shoulderDir.y, shoulderDir.x) * Mathf.Rad2Deg;
        }

        shirtRect.localRotation = Quaternion.Euler(0f, 0f, angleZ + extraRotationZ);

        // 修正衣服图片上下反的问题
        if (flipShirtVertical)
        {
            shirtRect.localScale = new Vector3(1f, -1f, 1f);
        }
        else
        {
            shirtRect.localScale = Vector3.one;
        }
    }
}