from pathlib import Path
import bpy


SOURCE_NAME = "Short Sleeve Polo_Cotton_Heavy_Canvas_FRONT_232020_0"
OUTPUT_PATH = str(Path(__file__).resolve().parents[1] / "Models/polo_rig_v2_fixed.blend")
GROUP_NAMES = ("Chest", "LeftUpperArm", "RightUpperArm")


source = bpy.data.objects.get(SOURCE_NAME)
if source is None or source.type != "MESH":
    raise RuntimeError(f"Source mesh not found: {SOURCE_NAME}")

# Remove the unused transfer modifier from the already-weighted source mesh.
for modifier in list(source.modifiers):
    if modifier.type == "DATA_TRANSFER":
        source.modifiers.remove(modifier)

targets = [
    obj
    for obj in bpy.data.objects
    if obj.type == "MESH" and obj != source
]

for target in targets:
    # Recreate the destination layers explicitly so the transfer modifier has
    # stable vertex-group targets in Blender 5.2.
    for group_name in GROUP_NAMES:
        if target.vertex_groups.get(group_name) is None:
            target.vertex_groups.new(name=group_name)

    # Replace any incomplete Data Transfer setup with one authoritative copy
    # directly from the main garment mesh.
    for modifier in list(target.modifiers):
        if modifier.type == "DATA_TRANSFER":
            target.modifiers.remove(modifier)

    transfer = target.modifiers.new(name="CopyGarmentWeights", type="DATA_TRANSFER")
    transfer.object = source
    transfer.use_vert_data = True
    transfer.data_types_verts = {"VGROUP_WEIGHTS"}
    transfer.layers_vgroup_select_src = "ALL"
    transfer.layers_vgroup_select_dst = "NAME"
    transfer.vert_mapping = "POLYINTERP_NEAREST"
    transfer.mix_mode = "REPLACE"
    transfer.mix_factor = 1.0

    # Data Transfer must evaluate before Armature while it is being applied.
    target.modifiers.move(len(target.modifiers) - 1, 0)

    bpy.context.view_layer.objects.active = target
    target.select_set(True)
    bpy.ops.object.modifier_apply(modifier=transfer.name)
    target.select_set(False)

    armature_modifiers = [m for m in target.modifiers if m.type == "ARMATURE"]
    if not armature_modifiers:
        raise RuntimeError(f"No Armature modifier on target: {target.name}")
    for modifier in armature_modifiers:
        modifier.use_vertex_groups = True
        modifier.use_bone_envelopes = False

# Keep the source Armature modifier on the same vertex-group-only setup.
for modifier in source.modifiers:
    if modifier.type == "ARMATURE":
        modifier.use_vertex_groups = True
        modifier.use_bone_envelopes = False

bpy.ops.wm.save_as_mainfile(filepath=OUTPUT_PATH)

print("=== POLO WEIGHT TRANSFER RESULT ===")
for obj in [source, *targets]:
    counts = {}
    for group_name in GROUP_NAMES:
        group = obj.vertex_groups.get(group_name)
        counts[group_name] = (
            sum(
                1
                for vertex in obj.data.vertices
                for membership in vertex.groups
                if membership.group == group.index and membership.weight > 0.0001
            )
            if group is not None
            else 0
        )
    print(obj.name, counts)
print("SAVED", OUTPUT_PATH)
