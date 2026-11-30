# MirrorX garment asset specification

Garment assets used by `DeformableShirtGraphic` should follow one shared template:

- PNG with a transparent background (alpha), front-facing and without a model.
- Keep the garment centered and fill roughly 90% of the canvas.
- Keep equal transparent padding on the left and right.
- Put the shoulder line at a consistent normalized height across garments.
- Keep the collar center on the horizontal center line.
- Do not bake shadows or a room/background into the image.

Recommended source size: 1024 x 1024 or 1536 x 1536. Unity import type should be
`Sprite (2D and UI)`, with mipmaps disabled.

The current `Assets/Textures/image.png` contains a gray background and is suitable
only for testing geometry. Replace it with a transparent asset before visual QA.
