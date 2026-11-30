using UnityEngine;

public class ShirtFollower : MonoBehaviour
{
    public Transform leftShoulder;
    public Transform rightShoulder;
    public Transform chest;
    public Transform pelvis;

    public Transform shirtQuad;

    public float widthMultiplier = 1.6f;
    public float heightMultiplier = 1.3f;
    public float forwardOffset = -0.02f;
    public float verticalOffset = 0.15f;

    void Update()
    {
        if (leftShoulder == null || rightShoulder == null || chest == null || pelvis == null || shirtQuad == null)
        {
            return;
        }

        Vector3 shoulderCenter = (leftShoulder.position + rightShoulder.position) * 0.5f;
        Vector3 bodyCenter = Vector3.Lerp(chest.position, pelvis.position, 0.45f);

        float shoulderWidth = Vector3.Distance(leftShoulder.position, rightShoulder.position);
        float bodyHeight = Vector3.Distance(chest.position, pelvis.position);

        shirtQuad.position = bodyCenter + new Vector3(0, verticalOffset, forwardOffset);

        shirtQuad.localScale = new Vector3(
            shoulderWidth * widthMultiplier,
            -bodyHeight * heightMultiplier,
            1f
        );

        Vector3 shoulderDir = rightShoulder.position - leftShoulder.position;
        float angleZ = Mathf.Atan2(shoulderDir.y, shoulderDir.x) * Mathf.Rad2Deg;

        shirtQuad.rotation = Quaternion.Euler(0, 0, angleZ);
    }
}