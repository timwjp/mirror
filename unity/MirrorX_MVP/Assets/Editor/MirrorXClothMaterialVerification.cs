using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class MirrorXClothMaterialVerification
{
    // Isolated synthetic render checks. Does not open/save the production scene.
    public static void Run()
    {
        try
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var shader = Shader.Find("MirrorX/PBR Depth Occluded Garment");
            Require(shader != null && shader.isSupported, "PBR shader unavailable");
            string dir = Path.GetFullPath("Logs/ClothMaterialVerification");
            Directory.CreateDirectory(dir);
            var camera = new GameObject("Test camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.transform.position = new Vector3(0,0,-10);
            camera.orthographic = true; camera.orthographicSize = 5;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.12f,0.15f,0.18f,1);
            var rt = new RenderTexture(1280,720,24);
            camera.targetTexture = rt;
            var light = new GameObject("Test light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.transform.rotation = Quaternion.Euler(35,-30,0);
            light.color = Color.white; light.intensity = 1;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.3f,0.3f,0.3f);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/Polo/polo_rigged.fbx");
            Require(prefab != null, "Polo FBX missing");
            var garment = UnityEngine.Object.Instantiate(prefab);
            var driver = garment.AddComponent<PoloSkeletonDriver3D>();
            driver.garmentCamera = camera;
            driver.cameraRect = new GameObject("Reference rect", typeof(RectTransform)).GetComponent<RectTransform>();
            driver.showPreviewWhenTrackingMissing = false;
            driver.SendMessage("Awake");
            var pose = new SkeletonData {
                tracked = true, color_width=1280, color_height=720,
                neck_2d=Joint(640,150), spine_navel_2d=Joint(640,390),
                left_shoulder_2d=Joint(820,190), right_shoulder_2d=Joint(460,190),
                left_hip_2d=Joint(765,540), right_hip_2d=Joint(515,540),
                left_shoulder=new Joint3DData {z=1500,confidence=2},
                right_shoulder=new Joint3DData {z=1500,confidence=2},
                spine_chest=new Joint3DData {z=1500,confidence=2}
            };
            Shader.SetGlobalFloat("_MirrorXHasSensorDepth",0);
            Shader.SetGlobalFloat("_MirrorXHasSkeletonForegroundMask",0);
            Shader.SetGlobalVector("_MirrorXDepthScreenRect",new Vector4(0,0,1,1));
            driver.SetPbrAppearance(false);
            driver.ApplyVerificationPose(pose,1f/30);
            var legacy = Capture(camera,dir,"A_legacy");
            Vector3 position=garment.transform.position, scale=garment.transform.localScale;
            driver.SetPbrAppearance(true);
            driver.ApplyVerificationPose(pose,1f/30);
            var pbr = Capture(camera,dir,"B_pbr");
            float garmentTopY = float.NegativeInfinity;
            foreach(var renderer in garment.GetComponentsInChildren<Renderer>())
                garmentTopY = Mathf.Max(garmentTopY,
                    camera.WorldToScreenPoint(renderer.bounds.max).y);
            Require(Mathf.Abs(garmentTopY - (720f-pose.neck_2d.y)) < 25f,
                "Collar did not align with tracked neck");
            Require(!ShaderUtil.ShaderHasError(shader), "PBR shader compilation error");
            Require(Vector3.Distance(position,garment.transform.position)<0.0001f && Vector3.Distance(scale,garment.transform.localScale)<0.0001f,"A/B changed fit");
            Require(Difference(legacy,pbr)>1000,"A/B material did not change visible pixels");
            int meshCount=0;
            foreach(var renderer in garment.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                var mesh=renderer.sharedMesh;
                Require(mesh.uv.Length==mesh.vertexCount && mesh.tangents.Length==mesh.vertexCount,"Missing UV/tangents: "+renderer.name);
                meshCount++;
            }
            Require(meshCount>0,"No skinned mesh");
            pose.left_hip_2d.valid=0;
            pose.right_hip_2d.valid=0;
            driver.ApplyVerificationPose(pose,1f/30);
            bool visibleWithoutHips=false;
            foreach(var renderer in garment.GetComponentsInChildren<Renderer>())
                visibleWithoutHips |= renderer.enabled;
            Require(visibleWithoutHips,"Upper-body tracking lost garment when hips are occluded");
            pose.tracked=false;
            driver.ApplyVerificationPose(pose,1f/30);
            var empty=Capture(camera,dir,"C_no_person");
            foreach(var renderer in garment.GetComponentsInChildren<Renderer>()) Require(!renderer.enabled,"Untracked garment visible");
            Require(Difference(pbr,empty)>1000,"PBR garment invisible");
            pose.tracked=true;
            driver.forceUnoccludedCalibrationPreview=false;
            driver.enableSensorDepthOcclusion=true;
            var depth=new Texture2D(1,1,TextureFormat.RFloat,false,true);
            depth.SetPixel(0,0,new Color(1000f/65535f,0,0,1)); depth.Apply();
            Shader.SetGlobalTexture("_MirrorXSensorDepth",depth);
            Shader.SetGlobalFloat("_MirrorXHasSensorDepth",1);
            driver.ApplyVerificationPose(pose,1f/30);
            var hidden=Capture(camera,dir,"D_front_depth");
            Require(Difference(empty,hidden)<10,"Foreground sensor depth did not hide garment");
            depth.SetPixel(0,0,new Color(2000f/65535f,0,0,1)); depth.Apply();
            var behind=Capture(camera,dir,"E_back_depth");
            Require(Difference(pbr,behind)<10,"Background depth incorrectly hid garment");
            Shader.SetGlobalFloat("_MirrorXHasSensorDepth",0);
            Shader.SetGlobalTexture("_MirrorXSkeletonForegroundMask",Texture2D.whiteTexture);
            Shader.SetGlobalFloat("_MirrorXHasSkeletonForegroundMask",1);
            var mask=Capture(camera,dir,"F_foreground_mask");
            Require(Difference(empty,mask)<10,"Foreground mask not preserved");
            Shader.SetGlobalFloat("_MirrorXHasSkeletonForegroundMask",0);
            driver.forceWhiteMaterial=false;
            driver.SetPbrAppearance(true);
            foreach(var renderer in garment.GetComponentsInChildren<Renderer>())
                foreach(var material in renderer.sharedMaterials)
                    Require(material==null || !material.name.EndsWith("_WhiteRuntime"),"Original material not restored");
            File.WriteAllText(Path.Combine(dir,"verification.txt"),"PASS: PBR compilation/render, actual FBX UV/tangents, collar-to-neck alignment, visible shirt without hips, A/B identical fit, no-person hide, synthetic front/back depth, foreground mask, original material restore.\nNOT real-camera quality, calibrated depth, or GPU performance acceptance.\n");
            Debug.Log("MIRRORX_CLOTH_PASS "+dir);
            EditorApplication.Exit(0);
        }
        catch(Exception e) { Debug.LogException(e); EditorApplication.Exit(1); }
    }
    static Joint2DData Joint(float x,float y) => new Joint2DData {x=x,y=y,valid=1};
    static void Require(bool condition,string message) { if(!condition) throw new Exception(message); }
    static Color32[] Capture(Camera camera,string dir,string name)
    {
        camera.Render(); var previous=RenderTexture.active;
        RenderTexture.active=camera.targetTexture;
        var image=new Texture2D(1280,720,TextureFormat.RGB24,false);
        image.ReadPixels(new Rect(0,0,1280,720),0,0); image.Apply();
        File.WriteAllBytes(Path.Combine(dir,name+".png"),image.EncodeToPNG());
        var pixels=image.GetPixels32(); UnityEngine.Object.DestroyImmediate(image);
        RenderTexture.active=previous; return pixels;
    }
    static int Difference(Color32[] a,Color32[] b)
    {
        int changed=0;
        for(int i=0;i<a.Length;i++)
            if(Math.Abs(a[i].r-b[i].r)+Math.Abs(a[i].g-b[i].g)+Math.Abs(a[i].b-b[i].b)>12) changed++;
        return changed;
    }
}
