from pathlib import Path
import bpy


# Build a clean source scene without touching the existing rig work files.
bpy.ops.object.mode_set(mode="OBJECT") if bpy.context.object and bpy.context.object.mode != "OBJECT" else None
bpy.ops.object.select_all(action="SELECT")
bpy.ops.object.delete(use_global=False)

bpy.ops.import_scene.gltf(
    filepath=str(Path(__file__).resolve().parents[1] / "unity/MirrorX_MVP/Assets/Models/Polo/short_sleeve_polo.glb")
)

bpy.ops.wm.save_as_mainfile(
    filepath=str(Path(__file__).resolve().parents[1] / "Models/polo_clean_source.blend")
)
