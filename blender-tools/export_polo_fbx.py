from pathlib import Path
import os

import bpy
from mathutils import Matrix


OUTPUT_PATH = str(Path(__file__).resolve().parents[1] / "unity/MirrorX_MVP/Assets/Models/Polo/polo_rigged.fbx")
ARMATURE_NAME = "Armature"


armature = bpy.data.objects.get(ARMATURE_NAME)
if armature is None or armature.type != "ARMATURE":
    raise RuntimeError(f"Armature not found: {ARMATURE_NAME}")

meshes = [obj for obj in bpy.data.objects if obj.type == "MESH"]
if not meshes:
    raise RuntimeError("No garment meshes found")

# Export a clean rest pose even if the artist last tested a temporary pose.
for pose_bone in armature.pose.bones:
    pose_bone.matrix_basis = Matrix.Identity(4)
bpy.context.view_layer.update()

# Validate that every mesh is connected to this armature and owns weights.
for mesh in meshes:
    armature_modifiers = [m for m in mesh.modifiers if m.type == "ARMATURE"]
    if not armature_modifiers or all(m.object != armature for m in armature_modifiers):
        raise RuntimeError(f"Mesh is not bound to {ARMATURE_NAME}: {mesh.name}")
    if not mesh.vertex_groups:
        raise RuntimeError(f"Mesh has no vertex groups: {mesh.name}")

bpy.ops.object.mode_set(mode="OBJECT") if bpy.context.object and bpy.context.object.mode != "OBJECT" else None
bpy.ops.object.select_all(action="DESELECT")
armature.select_set(True)
for mesh in meshes:
    mesh.select_set(True)
bpy.context.view_layer.objects.active = armature

os.makedirs(os.path.dirname(OUTPUT_PATH), exist_ok=True)

bpy.ops.export_scene.fbx(
    filepath=OUTPUT_PATH,
    use_selection=True,
    use_mesh_modifiers=True,
    object_types={"ARMATURE", "MESH"},
    global_scale=1.0,
    apply_unit_scale=True,
    apply_scale_options="FBX_SCALE_UNITS",
    axis_forward="-Z",
    axis_up="Y",
    add_leaf_bones=False,
    primary_bone_axis="Y",
    secondary_bone_axis="X",
    use_armature_deform_only=True,
    bake_anim=False,
    path_mode="COPY",
    embed_textures=True,
)

print("=== POLO FBX EXPORT ===")
print("OUTPUT", OUTPUT_PATH)
print("SIZE", os.path.getsize(OUTPUT_PATH))
print("ARMATURE", armature.name, "BONES", len(armature.data.bones))
for mesh in meshes:
    print("MESH", mesh.name, "VERTS", len(mesh.data.vertices), "GROUPS", [g.name for g in mesh.vertex_groups])
