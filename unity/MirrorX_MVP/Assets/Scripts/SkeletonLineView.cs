using UnityEngine;

public class SkeletonLineView : MonoBehaviour
{
    public Transform leftShoulder;
    public Transform rightShoulder;
    public Transform chest;
    public Transform pelvis;

    private LineRenderer shoulderLine;
    private LineRenderer leftChestLine;
    private LineRenderer rightChestLine;
    private LineRenderer chestPelvisLine;

    public float lineWidth = 0.03f;

    void Start()
    {
        shoulderLine = CreateLine("ShoulderLine");
        leftChestLine = CreateLine("LeftChestLine");
        rightChestLine = CreateLine("RightChestLine");
        chestPelvisLine = CreateLine("ChestPelvisLine");
    }

    void Update()
    {
        DrawLine(shoulderLine, leftShoulder, rightShoulder);
        DrawLine(leftChestLine, leftShoulder, chest);
        DrawLine(rightChestLine, rightShoulder, chest);
        DrawLine(chestPelvisLine, chest, pelvis);
    }

    private LineRenderer CreateLine(string name)
    {
        GameObject obj = new GameObject(name);
        obj.transform.parent = transform;

        LineRenderer lr = obj.AddComponent<LineRenderer>();
        lr.positionCount = 2;
        lr.startWidth = lineWidth;
        lr.endWidth = lineWidth;
        lr.useWorldSpace = true;

        Material mat = new Material(Shader.Find("Sprites/Default"));
        lr.material = mat;

        return lr;
    }

    private void DrawLine(LineRenderer line, Transform a, Transform b)
    {
        if (line == null || a == null || b == null)
        {
            return;
        }

        line.SetPosition(0, a.position);
        line.SetPosition(1, b.position);
    }
}