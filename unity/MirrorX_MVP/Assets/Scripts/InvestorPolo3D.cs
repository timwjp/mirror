using UnityEngine;

public sealed class InvestorPolo3D : MonoBehaviour
{
    SkeletonUdpReceiver receiver;
    RectTransform cameraRect;
    Camera viewCamera;
    Transform leftSleeve, rightSleeve;
    Renderer[] garmentRenderers;
    Vector3 filteredPosition, filteredScale;
    Quaternion filteredRotation = Quaternion.identity;
    bool hasPose;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        if (FindObjectOfType<InvestorPolo3D>() != null) return;
        if (FindObjectOfType<PoloSkeletonDriver3D>() != null ||
            GameObject.Find("polo_rigged") != null) return;
        SkeletonUdpReceiver skeleton = FindObjectOfType<SkeletonUdpReceiver>();
        GameObject background = GameObject.Find("CameraBackground");
        if (skeleton == null || background == null) return;
        GameObject oldGarment = GameObject.Find("polo_black_standard");
        if (oldGarment != null) oldGarment.SetActive(false);
        InvestorPolo3D demo = new GameObject("InvestorPolo3D").AddComponent<InvestorPolo3D>();
        demo.receiver = skeleton;
        demo.cameraRect = background.GetComponent<RectTransform>();
        demo.viewCamera = Camera.main;
    }

    void Awake()
    {
        Material cloth = new Material(Shader.Find("Standard"));
        cloth.color = new Color(.012f, .028f, .026f, 1f);
        cloth.SetFloat("_Metallic", .02f);
        cloth.SetFloat("_Glossiness", .33f);

        Vector2[] torsoShape = {
            new Vector2(-.22f,.42f), new Vector2(-.52f,.32f),
            new Vector2(-.46f,-.62f), new Vector2(.46f,-.62f),
            new Vector2(.52f,.32f), new Vector2(.22f,.42f)
        };
        GameObject torso = MeshPart("PoloBody", torsoShape, .18f, transform, cloth);
        torso.transform.localPosition = new Vector3(0, -.18f, 0);
        leftSleeve = Sleeve("LeftSleeve", .64f, cloth);
        rightSleeve = Sleeve("RightSleeve", -.64f, cloth);
        Collar("LeftCollar", .13f, 22f, cloth);
        Collar("RightCollar", -.13f, -22f, cloth);
        garmentRenderers = GetComponentsInChildren<Renderer>();
        Visible(false);
    }

    GameObject Part(PrimitiveType type, string name, Transform parent, Material material)
    {
        GameObject go = GameObject.CreatePrimitive(type);
        go.name = name; go.transform.SetParent(parent, false);
        Destroy(go.GetComponent<Collider>());
        go.GetComponent<Renderer>().sharedMaterial = material;
        return go;
    }

    Transform Sleeve(string name, float x, Material material)
    {
        Vector2[] shape = {
            new Vector2(-.18f,-.32f), new Vector2(-.22f,.32f),
            new Vector2(.22f,.32f), new Vector2(.18f,-.32f)
        };
        Transform sleeve = MeshPart(name, shape, .17f, transform, material).transform;
        sleeve.localPosition = new Vector3(x, .02f, 0);
        sleeve.localRotation = Quaternion.Euler(0, 0, 90);
        return sleeve;
    }

    GameObject MeshPart(string name, Vector2[] polygon, float depth, Transform parent, Material material)
    {
        int n = polygon.Length;
        Vector3[] vertices = new Vector3[n * 2];
        for (int i = 0; i < n; i++)
        {
            vertices[i] = new Vector3(polygon[i].x, polygon[i].y, -depth * .5f);
            vertices[i + n] = new Vector3(polygon[i].x, polygon[i].y, depth * .5f);
        }
        int[] triangles = new int[(n - 2) * 6 + n * 6];
        int t = 0;
        for (int i = 1; i < n - 1; i++)
        {
            triangles[t++] = 0; triangles[t++] = i + 1; triangles[t++] = i;
            triangles[t++] = n; triangles[t++] = n + i; triangles[t++] = n + i + 1;
        }
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            triangles[t++] = i; triangles[t++] = j; triangles[t++] = n + j;
            triangles[t++] = i; triangles[t++] = n + j; triangles[t++] = n + i;
        }
        Mesh mesh = new Mesh { name = name + "Mesh", vertices = vertices, triangles = triangles };
        mesh.RecalculateNormals(); mesh.RecalculateBounds();
        GameObject go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(parent, false);
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        go.GetComponent<MeshRenderer>().sharedMaterial = material;
        return go;
    }

    void Collar(string name, float x, float angle, Material material)
    {
        Transform collar = Part(PrimitiveType.Cube, name, transform, material).transform;
        collar.localPosition = new Vector3(x, .18f, -.15f);
        collar.localScale = new Vector3(.26f, .06f, .035f);
        collar.localRotation = Quaternion.Euler(0, 0, angle);
    }

    void LateUpdate()
    {
        SkeletonData s = receiver != null ? receiver.LatestSkeleton : null;
        if (s == null || !s.tracked || !Valid(s.left_shoulder_2d) || !Valid(s.right_shoulder_2d)
            || !Valid(s.left_hip_2d) || !Valid(s.right_hip_2d))
        { Visible(false); hasPose = false; return; }

        Vector3 ls = World(s.left_shoulder_2d, s), rs = World(s.right_shoulder_2d, s);
        Vector3 lh = World(s.left_hip_2d, s), rh = World(s.right_hip_2d, s);
        Vector3 shoulders = (ls + rs) * .5f, hips = (lh + rh) * .5f;
        float width = Vector2.Distance(ls, rs), length = Vector2.Distance(shoulders, hips);
        float roll = Mathf.Atan2(ls.y - rs.y, ls.x - rs.x) * Mathf.Rad2Deg;
        float yaw = s.left_shoulder != null && s.right_shoulder != null
            ? Mathf.Clamp((s.left_shoulder.z - s.right_shoulder.z) * .11f, -55f, 55f) : 0f;
        Vector3 scale = new Vector3(width / 1.28f, length / 1.1f, Mathf.Min(width, length));
        Quaternion rotation = Quaternion.Euler(0, yaw, roll);
        float t = hasPose ? 1f - Mathf.Exp(-.32f * Time.deltaTime * 60f) : 1f;
        filteredPosition = Vector3.Lerp(filteredPosition, shoulders, t);
        filteredScale = Vector3.Lerp(filteredScale, scale, t);
        filteredRotation = Quaternion.Slerp(filteredRotation, rotation, t);
        transform.SetPositionAndRotation(filteredPosition, filteredRotation);
        transform.localScale = filteredScale;
        Aim(leftSleeve, ls, s.left_elbow_2d, s.left_wrist_2d, s);
        Aim(rightSleeve, rs, s.right_elbow_2d, s.right_wrist_2d, s);
        hasPose = true; Visible(true);
    }

    void Aim(Transform sleeve, Vector3 shoulder, Joint2DData elbow, Joint2DData wrist, SkeletonData s)
    {
        Joint2DData joint = Valid(elbow) ? elbow : wrist;
        if (!Valid(joint)) return;
        Vector3 target = World(joint, s);
        Vector2 direction = target - shoulder;
        sleeve.position = shoulder + (Vector3)(direction.normalized * .16f);
        sleeve.rotation = Quaternion.Euler(0, transform.eulerAngles.y,
            Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg - 90f);
    }

    Vector3 World(Joint2DData joint, SkeletonData s)
    {
        float w = s.color_width > 0 ? s.color_width : 1280f;
        float h = s.color_height > 0 ? s.color_height : 720f;
        Vector2 local = new Vector2((joint.x / w - .5f) * cameraRect.rect.width,
            (.5f - joint.y / h) * cameraRect.rect.height);
        Canvas canvas = cameraRect.GetComponentInParent<Canvas>();
        Camera canvasCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
        Vector2 screen = RectTransformUtility.WorldToScreenPoint(canvasCamera, cameraRect.TransformPoint(local));
        Vector3 result = viewCamera.ScreenToWorldPoint(new Vector3(screen.x, screen.y,
            Mathf.Abs(viewCamera.transform.position.z)));
        result.z = 0; return result;
    }

    void Visible(bool value) { if (garmentRenderers != null) foreach (Renderer r in garmentRenderers) r.enabled = value; }
    static bool Valid(Joint2DData joint) { return joint != null && joint.valid != 0; }
}
