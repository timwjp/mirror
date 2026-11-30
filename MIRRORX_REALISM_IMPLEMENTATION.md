# MirrorX realism implementation

This update keeps the existing five-point Sprite Skin path as the reliable
real-time baseline and adds optional layers around it.

## Implemented

- The native skeleton service now sends a 1280 x 720 depth image aligned to
  the color camera on the existing TCP 6001 connection (`MRX2`, uint16 mm).
- `TcpColorReceiver` accepts both `MRX1` color and `MRX2` depth packets and
  exposes the aligned depth texture globally to shaders.
- `MirrorX/Depth Occluded Sprite` compares sensor depth with virtual-item
  depth, so a real hand, arm, head, or other foreground surface can pass in
  front of a virtual garment/accessory.
- The current `polo_black_standard` scene object already uses the depth
  material and `DepthOccludedSprite`; no scene wiring is needed for the polo.
- `TrackedAccessoryDriver` supports ties, left/right shoulder bags,
  cross-body bags, and hairstyles with tracking fade and bounded secondary
  motion.
- `AiGarmentReceiver` accepts an optional external RTV/TCE-style RGBA stream
  and automatically restores Sprite Skin when AI confidence drops or the
  service disconnects.

## Rebuild and run

1. Rebuild `mirrorx_skeleton_service` as x64 Debug or Release. The native
   executable must be rebuilt because the TCP protocol now includes depth.
2. Open `unity/MirrorX_MVP` in Unity 2022.3.62f2 and allow assets to import.
3. Open `Assets/Scenes/MirrorXMain.unity`.
4. Start the native service, then enter Play mode. The polo should behave as
   before; moving a hand clearly in front of the chest should now hide the
   covered polo pixels with a soft edge.

If occlusion is too aggressive, raise `occlusionBiasMm` on the polo's
`DepthOccludedSprite` from 55 to 70-90 mm. If the edge is hard/noisy, raise
`featherMm` from 35 to 45-60 mm.

## Add a tie, bag, or hairstyle

1. Import a transparent, front-facing PNG as `Sprite (2D and UI)`.
2. Drag it into the scene to create a `SpriteRenderer`.
3. Assign `Assets/Materials/MirrorXDepthOccludedSprite.mat`.
4. Add `TrackedAccessoryDriver`.
5. Assign `SkeletonReceiver`, `ColorBackground`, and `Main Camera`.
6. Select the accessory kind and tune `normalizedOffset`, `widthFit`, and
   `lengthFit`. Use a small negative `depthOffsetMm` (about -15 to -35) so the
   accessory sits just in front of the torso but can still be covered by a
   raised hand.

Recommended starting values:

| Item | Kind | Width fit | Length fit | Depth offset |
| --- | --- | ---: | ---: | ---: |
| Tie | Tie | 1.0 | 0.9 | -25 mm |
| Shoulder bag | Left/Right Shoulder Bag | 0.75 | 0.8 | -35 mm |
| Cross-body bag | CrossBodyBag | 0.7 | 0.9 | -30 mm |
| 2D hairstyle | Hair | 1.0 | 1.15 | -20 mm |

## Optional AI garment stream

Add a full-screen transparent `RawImage`, then add `AiGarmentReceiver` to a
manager object. Assign the RawImage to `aiOverlay` and the existing
`SpriteSkinFivePointDriver` to `realtimeFallbacks`.

The external service connects on TCP 6002 and sends:

```text
uint32 magic       0x31564941 ("AIV1")
int32  width
int32  height
int32  byteLength  width * height * 4
float  confidence  0..1
byte[] RGBA         top/bottom orientation chosen by the AI service
```

Four consecutive frames at confidence >= 0.72 activate the AI layer. A gap
longer than 350 ms or low confidence fades it out and restores Sprite Skin.
The external model is deliberately optional because the current MX450 2 GB
GPU is not suitable for the heavy research models.

## Acceptance test

- Color and skeleton continue at their previous frame rate.
- A hand 100-300 mm in front of the chest correctly covers the polo.
- A hand resting behind/beside the torso does not punch a hole in the polo.
- Tracking loss fades accessories instead of leaving them frozen.
- Bag/tie motion stays bounded during fast lateral movement.
- Stopping the optional AI process restores Sprite Skin within 0.5 seconds.

