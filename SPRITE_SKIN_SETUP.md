# MirrorX Sprite Skin five-point setup

The tracking protocol already provides the five required 2D points: neck,
left/right shoulder, and left/right hip.

## Garment asset

1. Select `Assets/Textures/polo_black_standard.png`.
2. Set Texture Type to **Sprite (2D and UI)** and Mesh Type to **Tight**.
3. Open Sprite Editor, then select **Skinning Editor**.
4. Create five bones named exactly:
   - `Neck`
   - `LeftShoulder`
   - `RightShoulder`
   - `LeftHip`
   - `RightHip`
5. Generate Geometry, Generate Weights (Auto), then Apply.

Place Neck at the collar center, shoulders at the two shoulder seams, and hips
at the two lower side seams. Manually move each bone before connecting live data
to verify that weights deform the intended garment region without tearing.

## Scene

Drag the skinned sprite into the scene. On its object:

1. Keep the generated `SpriteRenderer` and `SpriteSkin` components.
2. Add `SpriteSkinFivePointDriver`.
3. Assign `SkeletonReceiver`, `ColorBackground`, Main Camera, and the five
   generated bone transforms.
4. Disable the old `ShirtImage` object while testing Sprite Skin. Keep it in
   the scene as a rollback path until the new rig is validated.

The driver maps K4A color pixels into the displayed RawImage rectangle, then
into the garment camera world space. It also smooths motion and fades the 2D
garment when the user turns too far sideways.
