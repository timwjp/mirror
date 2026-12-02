using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

// Isolated offline fixture using the shipping FBXs and pose driver.
public static class MirrorXFbxReplacementVerification
{
    private const int Width = 960;
    private const int Height = 540;
    private const string ReportDirectory = "Logs/FbxReplacementVerification";

    public static void Run() => Verify(includeReplay: false);

    public static void RunAsyncReplay() => Verify(includeReplay: true);

    private static void Verify(bool includeReplay)
    {
        try
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var camera = new GameObject("Verification camera").AddComponent<Camera>();
            camera.transform.position = new Vector3(0f, 1f, -5f);
            camera.allowHDR = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.fieldOfView = 60f;
            var light = new GameObject("Key light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 0.95f;
            light.transform.rotation = Quaternion.Euler(35f, -30f, 0f);
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.45f, 0.45f, 0.45f);

            var shader = Shader.Find("Hidden/MirrorX/FBX Replacement");
            Require(shader != null && shader.isSupported, "FBX compositor shader is unavailable.");
            var coverageShader = Shader.Find("Hidden/MirrorX/FBX Coverage");
            Require(coverageShader != null && coverageShader.isSupported, "FBX coverage shader is unavailable.");
            var compositor = new Material(shader);
            var emptyMask = MakeImage(new Color32[Width * Height], FilterMode.Point);
            var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32)
            {
                antiAliasing = 1,
                filterMode = FilterMode.Point
            };
            camera.targetTexture = target;
            var reference = new GameObject("Sensor image rect", typeof(RectTransform))
                .GetComponent<RectTransform>();
            string directory = Path.GetFullPath(ReportDirectory);
            Directory.CreateDirectory(directory);

            var pose = new SkeletonData
            {
                tracked = true, color_width = Width, color_height = Height,
                neck_2d = Joint(480, 115), spine_navel_2d = Joint(480, 286),
                right_shoulder_2d = Joint(368, 147), left_shoulder_2d = Joint(592, 147),
                right_hip_2d = Joint(407, 354), left_hip_2d = Joint(553, 354),
                right_elbow_2d = Joint(328, 249), left_elbow_2d = Joint(635, 255),
                right_wrist_2d = Joint(311, 345), left_wrist_2d = Joint(600, 341),
                right_shoulder = new Joint3DData { z = 1600, confidence = 2 },
                left_shoulder = new Joint3DData { z = 1600, confidence = 2 },
                spine_chest = new Joint3DData { z = 1600, confidence = 2 }
            };

            camera.backgroundColor = new Color(0.15f, 0.20f, 0.26f);
            var proxy = MakeBodyProxy(camera, pose);
            camera.Render();
            var body = ReadImage(target);
            Object.DestroyImmediate(proxy);
            camera.backgroundColor = Color.clear;

            const string poloPath = "Assets/Models/Polo/polo_rigged.fbx";
            const string crewneckPath = "Assets/Resources/LocalWardrobe/Crewneck.fbx";
            var crewneckColor = new Color(0.14f, 0.37f, 0.29f);
            var polo = RenderGarment(poloPath, new Color(0.78f, 0.80f, 0.82f), false);
            var crewneck = RenderGarment(crewneckPath, crewneckColor, true);
            Require(!ShaderUtil.ShaderHasError(shader) && !ShaderUtil.ShaderHasError(coverageShader),
                "FBX replacement shader compilation failed.");
            string poloRemoval = VerifyRemoval("remove-polo", polo, checkMissedHem: false);
            string crewneckRemoval = VerifyRemoval("remove-crewneck", crewneck, checkMissedHem: true);
            string growing = VerifyReplacement("short-to-long", polo, crewneck, requireGrowth: true);
            string shrinking = VerifyReplacement("long-to-short", crewneck, polo, requireGrowth: false);
            pose.left_wrist_2d = Joint(535, 220);
            var bentCrewneck = RenderGarment(crewneckPath, crewneckColor, true);
            Color32[] neutralCoverage = crewneck.Coverage.GetPixels32();
            Color32[] bentCoverage = bentCrewneck.Coverage.GetPixels32();
            int bendChanged = 0;
            for (int i = 0; i < neutralCoverage.Length; i++)
                if (neutralCoverage[i].r != bentCoverage[i].r) bendChanged++;
            Require(bendChanged > 800, "The FBX coverage did not follow wrist motion.");

            var markedPixels = new Color32[Width * Height];
            Color32[] poloPixels = polo.Coverage.GetPixels32();
            int protectedIndex = Array.FindIndex(poloPixels, pixel => pixel.r == 255);
            Require(protectedIndex >= 0, "Polo produced no solid silhouette.");
            markedPixels[protectedIndex] = new Color32(255, 255, 255, 255);
            var foreground = MakeImage(markedPixels, FilterMode.Point);
            MirrorXFbxReplacement.Composite(compositor, body, body, foreground, polo.Image, polo.Coverage,
                foreground, target);
            Require(ReadImage(target).GetPixels32()[protectedIndex].Equals(body.GetPixels32()[protectedIndex]),
                "Protected foreground was edited.");

            if (includeReplay)
                VerifyAsyncFrame();

            File.WriteAllText(Path.Combine(directory, "verification.txt"),
                poloRemoval + Environment.NewLine + crewneckRemoval + Environment.NewLine +
                growing + Environment.NewLine + shrinking + Environment.NewLine +
                $"PASS wrist motion changed {bendChanged} garment coverage pixels." + Environment.NewLine +
                "PASS protected pixel and area outside the work mask preserved." + Environment.NewLine +
                "Inputs: actual skinned FBXs, synthetic pose and body/background, reference masks from asset silhouettes." +
                Environment.NewLine);
            Debug.Log("MIRRORX_FBX_REPLACEMENT_PASS " + directory);
            EditorApplication.Exit(0);

            void VerifyAsyncFrame()
            {
                string replay = Path.GetFullPath(Environment.GetEnvironmentVariable("MIRRORX_FBX_REPLAY_DIRECTORY")
                    ?? "Logs/AsyncFbxReplayFrame");
                pose = JsonUtility.FromJson<SkeletonData>(File.ReadAllText(Path.Combine(replay, "pose.json")));
                Require(pose != null && pose.tracked && pose.capture_id > 0, "Replay pose is missing a capture ID.");
                var rgb = Read("camera");
                var proxyImage = Read("body-proxy");
                var matte = Read("old-mask");
                var protectedFrame = Read("protected-mask");
                Require(pose.color_width == rgb.width && pose.color_height == rgb.height, "Replay pose dimensions differ from RGB.");

                target = new RenderTexture(rgb.width, rgb.height, 24, RenderTextureFormat.ARGB32)
                {
                    antiAliasing = 1,
                    filterMode = FilterMode.Point
                };
                camera.targetTexture = target;
                var rendered = RenderGarment(poloPath, new Color(0.80f, 0.82f, 0.84f), false,
                    fitLengthToHips: true);
                MirrorXFbxReplacement.Composite(compositor, rgb, proxyImage, matte, rendered.Image,
                    rendered.Coverage, protectedFrame, target);
                var result = ReadImage(target);
                var original = rgb.GetPixels32();
                var composite = result.GetPixels32();
                var garment = rendered.Image.GetPixels32();
                var coverage = rendered.Coverage.GetPixels32();
                var removal = matte.GetPixels32();
                var keep = protectedFrame.GetPixels32();
                int renderedPixels = 0;
                int removedOnly = 0;
                int hem = 0;
                float hip = (pose.left_hip_2d.y + pose.right_hip_2d.y) * 0.5f;
                float torsoCenter = (pose.left_hip_2d.x + pose.right_hip_2d.x) * 0.5f;
                for (int i = 0; i < composite.Length; i++)
                {
                    if (coverage[i].r == 255)
                    {
                        Require(garment[i].a == 255, "Solid coverage had no opaque garment color.");
                        if (Mathf.Abs(i % rgb.width - torsoCenter) < rgb.width * 0.02f)
                            hem = Mathf.Max(hem, rgb.height - 1 - i / rgb.width);
                    }
                    if (keep[i].r >= 128 || (coverage[i].r == 0 && removal[i].r < 128))
                        Require(composite[i].Equals(original[i]), "Async replay changed an uneditable pixel.");
                    else if (coverage[i].r == 255)
                        renderedPixels++;
                    else if (removal[i].r >= 128)
                        removedOnly++;
                }
                Require(renderedPixels > 1000 && removedOnly > 1000, "Replay did not exercise FBX and removal composition.");
                Save(replay, "fbx-result", result);
                Save(replay, "fbx-coverage", rendered.Coverage);
                Require(Mathf.Abs(hem - hip) < rgb.height * 0.05f, "The Polo hem missed the tracked hips.");
                Debug.Log($"MIRRORX_FBX_ASYNC_COMPOSITE_PASS id={pose.capture_id} " +
                          $"fbxPixels={renderedPixels} removalOnlyPixels={removedOnly} hemY={hem} hipY={hip:F1}");

                Texture2D Read(string name)
                {
                    var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
                    Require(texture.LoadImage(File.ReadAllBytes(Path.Combine(replay, name + ".png"))),
                        "Could not read replay input " + name);
                    return texture;
                }
            }

            (Texture2D Image, Texture2D Coverage) RenderGarment(string path, Color color, bool followSleeves,
                bool fitLengthToHips = false)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Require(prefab != null, "Garment missing at " + path);
                var model = Object.Instantiate(prefab);
                var driver = model.AddComponent<PoloSkeletonDriver3D>();
                driver.garmentCamera = camera;
                driver.cameraRect = reference;
                driver.enableSleeveArmAnimation = followSleeves;
                driver.enableForearmAnimation = followSleeves;
                driver.widthFit = followSleeves ? 1.05f : 1.08f;
                driver.fitLengthToHips = fitLengthToHips;
                if (fitLengthToHips) driver.verticalOffsetRatio = 0.12f;
                driver.useOpaqueCaptureMaterial = true;
                driver.garmentEmission = 0.12f;
                driver.SendMessage("Awake");
                Require(driver.IsRigReady, "Rig is incomplete for " + path);
                driver.SetGarmentColor(color);
                driver.ApplyVerificationPose(pose, 1f / 30);
                camera.Render();
                var image = ReadImage(target);
                camera.RenderWithShader(coverageShader, "");
                var coverage = ReadImage(target);
                Object.DestroyImmediate(model);
                return (image, coverage);
            }

            string VerifyRemoval(string name, (Texture2D Image, Texture2D Coverage) oldGarment,
                bool checkMissedHem)
            {
                MirrorXFbxReplacement.Composite(compositor, body, body, emptyMask, oldGarment.Image,
                    oldGarment.Coverage, emptyMask, target);
                var source = ReadImage(target);
                MirrorXFbxReplacement.Composite(compositor, source, body, oldGarment.Coverage, body,
                    emptyMask, emptyMask, target);
                var removed = ReadImage(target);

                Color32[] mask = oldGarment.Coverage.GetPixels32();
                Color32[] sourcePixels = source.GetPixels32();
                Color32[] bodyPixels = body.GetPixels32();
                Color32[] removedPixels = removed.GetPixels32();
                int oldPixelCount = 0;
                for (int i = 0; i < mask.Length; i++)
                {
                    if (mask[i].r >= 128)
                    {
                        oldPixelCount++;
                        Require(removedPixels[i].Equals(bodyPixels[i]),
                            "A covered pixel did not restore the supplied body/background proxy.");
                    }
                    else
                    {
                        Require(removedPixels[i].Equals(sourcePixels[i]),
                            "Removing the garment edited a pixel outside its mask.");
                    }
                }
                Require(oldPixelCount > 1000, "Old garment mask is empty or unexpectedly small.");

                string caseDir = Path.Combine(directory, name);
                Directory.CreateDirectory(caseDir);
                Save(caseDir, "source", source);
                Save(caseDir, "old-garment-mask", oldGarment.Coverage);
                Save(caseDir, "removed", removed);

                string result = $"PASS {name}: restored {oldPixelCount} old garment pixels. " +
                    "Zero changes outside the old garment mask.";
                if (checkMissedHem)
                {
                    // Pixel rows start at the bottom. Deliberately omit the lowest 16 rows of the hem.
                    int bottom = Array.FindIndex(mask, pixel => pixel.r >= 128) / Width;
                    Color32[] clippedMask = (Color32[])mask.Clone();
                    int end = Mathf.Min(Height, bottom + 16) * Width;
                    for (int i = bottom * Width; i < end; i++)
                        clippedMask[i] = MaskPixel(false);
                    var incompleteMask = MakeImage(clippedMask, FilterMode.Point);
                    MirrorXFbxReplacement.Composite(compositor, source, body, incompleteMask, body,
                        emptyMask, emptyMask, target);
                    var incomplete = ReadImage(target);
                    Color32[] incompletePixels = incomplete.GetPixels32();
                    int visibleResidue = 0;
                    for (int i = bottom * Width; i < end; i++)
                    {
                        if (mask[i].r < 128 || sourcePixels[i].Equals(bodyPixels[i]))
                            continue;
                        Require(incompletePixels[i].Equals(sourcePixels[i]), "A clipped hem pixel was edited.");
                        visibleResidue++;
                    }
                    Require(visibleResidue > 100, "The clipped mask did not produce a visible missed hem.");
                    Save(caseDir, "missed-hem-mask", incompleteMask);
                    Save(caseDir, "missed-hem-result", incomplete);
                    result += Environment.NewLine + $"PASS missed-hem control: {visibleResidue} old pixels remained.";
                }
                return result;
            }

            string VerifyReplacement(string name, (Texture2D Image, Texture2D Coverage) oldGarment,
                (Texture2D Image, Texture2D Coverage) newGarment, bool requireGrowth)
            {
                var oldPixels = oldGarment.Coverage.GetPixels32();
                var newPixels = newGarment.Coverage.GetPixels32();
                var oldMaskPixels = new Color32[oldPixels.Length];
                var newMaskPixels = new Color32[oldPixels.Length];
                var workMaskPixels = new Color32[oldPixels.Length];
                int newOnly = 0;
                int oldOnly = 0;
                for (int i = 0; i < oldPixels.Length; i++)
                {
                    bool old = oldPixels[i].r >= 128;
                    bool current = newPixels[i].r > 0;
                    oldMaskPixels[i] = MaskPixel(old);
                    newMaskPixels[i] = MaskPixel(current);
                    workMaskPixels[i] = MaskPixel(old || current);
                    if (current && !old) newOnly++;
                    if (old && !current) oldOnly++;
                }
                Require(requireGrowth ? newOnly > 800 : oldOnly > 800,
                    $"FBX silhouette did not exercise {name}: added={newOnly}, removed={oldOnly}.");

                // Construct a controlled camera stand-in with a known clean plate and old silhouette.
                MirrorXFbxReplacement.Composite(compositor, body, body, emptyMask, oldGarment.Image,
                    oldGarment.Coverage, emptyMask, target);
                var source = ReadImage(target);
                var oldMask = MakeImage(oldMaskPixels, FilterMode.Point);
                MirrorXFbxReplacement.Composite(compositor, source, body, oldMask, newGarment.Image,
                    newGarment.Coverage, emptyMask, target);
                var result = ReadImage(target);
                var sourcePixels = source.GetPixels32();
                var bodyPixels = body.GetPixels32();
                var resultPixels = result.GetPixels32();
                var garmentColors = newGarment.Image.GetPixels32();
                for (int i = 0; i < resultPixels.Length; i++)
                {
                    if (oldMaskPixels[i].r != 0 && newMaskPixels[i].r == 0)
                        Require(resultPixels[i].Equals(bodyPixels[i]), "An old-only pixel did not restore the proxy.");
                    if (workMaskPixels[i].r == 0)
                        Require(resultPixels[i].Equals(sourcePixels[i]), "A pixel outside the work mask changed.");
                    if (newPixels[i].r == 255)
                    {
                        Color32 expected = garmentColors[i];
                        expected.a = 255;
                        Require(resultPixels[i].Equals(expected), "A solid FBX pixel did not match the render.");
                    }
                }

                string caseDir = Path.Combine(directory, name);
                Directory.CreateDirectory(caseDir);
                Save(caseDir, "source", source);
                Save(caseDir, "result", result);
                Save(caseDir, "old-garment-mask", oldMask);
                Save(caseDir, "fbx-coverage", MakeImage(newMaskPixels, FilterMode.Point));
                Save(caseDir, "work-mask", MakeImage(workMaskPixels, FilterMode.Point));
                return $"PASS {name}: expanded {newOnly} pixels, restored {oldOnly} old-only pixels.";
            }
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            EditorApplication.Exit(1);
        }
    }

    private static GameObject MakeBodyProxy(Camera camera, SkeletonData pose)
    {
        var root = new GameObject("Synthetic body proxy");
        var skin = new Material(Shader.Find("Standard"))
        {
            color = new Color(0.65f, 0.48f, 0.34f)
        };
        var pants = new Material(skin) { color = new Color(0.18f, 0.22f, 0.30f) };
        ProxyPart(Joint(480, 208), Joint(480, 278), 173, skin);
        ProxyPart(Joint(480, 63), Joint(480, 86), 63, skin);
        ProxyPart(Joint(480, 102), Joint(480, 120), 37, skin);
        ProxyPart(Joint(421, 153), pose.right_shoulder_2d, 44, skin);
        ProxyPart(Joint(539, 153), pose.left_shoulder_2d, 44, skin);
        ProxyPart(pose.right_shoulder_2d, pose.right_elbow_2d, 48, skin);
        ProxyPart(pose.right_elbow_2d, pose.right_wrist_2d, 36, skin);
        ProxyPart(pose.left_shoulder_2d, pose.left_elbow_2d, 48, skin);
        ProxyPart(pose.left_elbow_2d, pose.left_wrist_2d, 36, skin);
        ProxyPart(Joint(435, 391), Joint(423, 550), 89, pants);
        ProxyPart(Joint(525, 391), Joint(537, 550), 89, pants);
        return root;

        void ProxyPart(Joint2DData from, Joint2DData to, float width, Material material)
        {
            const float depth = 5.65f;
            Vector3 Point(float x, float y) => camera.ScreenToWorldPoint(new Vector3(x, Height - y, depth));
            Vector3 a = Point(from.x, from.y);
            Vector3 b = Point(to.x, to.y);
            float diameter = Vector3.Distance(a, Point(from.x + width, from.y));
            var part = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            part.transform.SetParent(root.transform);
            part.transform.SetPositionAndRotation((a + b) * 0.5f,
                Quaternion.FromToRotation(Vector3.up, b - a));
            part.transform.localScale = new Vector3(diameter,
                (Vector3.Distance(a, b) + diameter) * 0.5f, diameter * 0.58f);
            part.GetComponent<Renderer>().sharedMaterial = material;
        }
    }

    private static Joint2DData Joint(float x, float y) => new Joint2DData { x = x, y = y, valid = 1 };

    private static Color32 MaskPixel(bool visible) => visible
        ? new Color32(255, 255, 255, 255)
        : new Color32(0, 0, 0, 255);

    private static Texture2D MakeImage(Color32[] pixels, FilterMode filter)
    {
        var texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false) { filterMode = filter };
        texture.SetPixels32(pixels);
        texture.Apply();
        return texture;
    }

    private static Texture2D ReadImage(RenderTexture target)
    {
        var previous = RenderTexture.active;
        try
        {
            RenderTexture.active = target;
            var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            image.Apply();
            return image;
        }
        finally
        {
            RenderTexture.active = previous;
        }
    }

    private static void Save(string directory, string name, Texture2D image) =>
        File.WriteAllBytes(Path.Combine(directory, name + ".png"), image.EncodeToPNG());

    private static void Require(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }
}
