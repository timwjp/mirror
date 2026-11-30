using UnityEngine;

public class ShirtUIFollower : MonoBehaviour
{
    public SkeletonUdpReceiver receiver;

    // 背景 RawImage 的 RectTransform
    public RectTransform backgroundRect;

    // 衣服图片本身的 RectTransform
    public RectTransform shirtRect;

    public float widthMultiplier = 1.25f;
    public float heightMultiplier = 1.65f;
    public float verticalOffsetFactor = 0.55f;

    void Update()
    {
        if (receiver == null || backgroundRect == null || shirtRect == null)
            return;

        SkeletonData s = receiver.LatestSkeleton;
        if (s == null || !s.tracked)
            return;

        if (s.left_shoulder_2d == null || s.right_shoulder_2d == null ||
            s.spine_chest_2d == null || s.pelvis_2d == null)
            return;

        if (s.left_shoulder_2d.valid == 0 || s.right_shoulder_2d.valid == 0 ||
            s.spine_chest_2d.valid == 0 || s.pelvis_2d.valid == 0)
            return;

        Vector2 ls = new Vector2(s.left_shoulder_2d.x, s.left_shoulder_2d.y);
        Vector2 rs = new Vector2(s.right_shoulder_2d.x, s.right_shoulder_2d.y);
        Vector2 chest = new Vector2(s.spine_chest_2d.x, s.spine_chest_2d.y);
        Vector2 pelvis = new Vector2(s.pelvis_2d.x, s.pelvis_2d.y);

        Vector2 shoulderMid = (ls + rs) * 0.5f;

        float shoulderWidthPx = Vector2.Distance(ls, rs);
        float torsoHeightPx = Mathf.Max(40f, Mathf.Abs(pelvis.y - chest.y));

        // 衣服中心：从肩膀中点往下挪一点
        Vector2 shirtCenterPx = shoulderMid + new Vector2(0f, torsoHeightPx * verticalOffsetFactor);

        float bgW = backgroundRect.rect.width;
        float bgH = backgroundRect.rect.height;

        // 像素坐标 -> UI 局部坐标
        float localX = (shirtCenterPx.x / s.color_width - 0.5f) * bgW;
        float localY = (0.5f - shirtCenterPx.y / s.color_height) * bgH;

        shirtRect.anchoredPosition = new Vector2(localX, localY);

        float scaleX = bgW / s.color_width;
        float scaleY = bgH / s.color_height;

        float shirtWidth = shoulderWidthPx * scaleX * widthMultiplier;
        float shirtHeight = torsoHeightPx * scaleY * heightMultiplier;

        shirtRect.sizeDelta = new Vector2(shirtWidth, shirtHeight);

        float angle = Mathf.Atan2(rs.y - ls.y, rs.x - ls.x) * Mathf.Rad2Deg;
        shirtRect.localRotation = Quaternion.Euler(0, 0, -angle);
    }
}