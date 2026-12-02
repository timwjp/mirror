using System;
using UnityEngine;

/// <summary>Composites a fitted FBX over a camera-aligned body and background proxy.</summary>
public static class MirrorXFbxReplacement
{
    private static readonly int BodyAndBackgroundId = Shader.PropertyToID("_BodyAndBackground");
    private static readonly int OldGarmentMaskId = Shader.PropertyToID("_OldGarmentMask");
    private static readonly int GarmentRenderId = Shader.PropertyToID("_GarmentRender");
    private static readonly int GarmentCoverageId = Shader.PropertyToID("_GarmentCoverage");
    private static readonly int ProtectedMaskId = Shader.PropertyToID("_ProtectedMask");

    public static void Composite(Material material, Texture cameraFrame, Texture bodyAndBackground,
        Texture oldGarmentMask, Texture garmentRender, Texture garmentCoverage, Texture protectedMask,
        RenderTexture output)
    {
        if (material == null || output == null)
            throw new ArgumentException("FBX replacement requires a compositor and an output target.");

        RequireMatchingFrame(output, cameraFrame, nameof(cameraFrame));
        RequireMatchingFrame(output, bodyAndBackground, nameof(bodyAndBackground));
        RequireMatchingFrame(output, oldGarmentMask, nameof(oldGarmentMask));
        RequireMatchingFrame(output, garmentRender, nameof(garmentRender));
        RequireMatchingFrame(output, garmentCoverage, nameof(garmentCoverage));
        RequireMatchingFrame(output, protectedMask, nameof(protectedMask));

        material.SetTexture(BodyAndBackgroundId, bodyAndBackground);
        material.SetTexture(OldGarmentMaskId, oldGarmentMask);
        material.SetTexture(GarmentRenderId, garmentRender);
        material.SetTexture(GarmentCoverageId, garmentCoverage);
        material.SetTexture(ProtectedMaskId, protectedMask);
        Graphics.Blit(cameraFrame, output, material);
    }

    private static void RequireMatchingFrame(RenderTexture output, Texture input, string name)
    {
        if (input == null || input == output || input.width != output.width || input.height != output.height)
            throw new ArgumentException("Inputs must be separate, registered, full-resolution textures.", name);
    }
}
