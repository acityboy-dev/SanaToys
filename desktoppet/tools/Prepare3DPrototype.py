"""Prepare a Hunyuan character blockout for deterministic rigging experiments.

Run with Blender in background mode.  The script deliberately avoids add-ons so the
prototype can be reproduced with a clean portable Blender installation.
"""

from __future__ import annotations

import argparse
import json
import math
import sys
from pathlib import Path

import bpy
from mathutils import Vector


def parse_args() -> argparse.Namespace:
    args = sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else []
    parser = argparse.ArgumentParser()
    parser.add_argument("--input", type=Path, required=True)
    parser.add_argument("--blend", type=Path, required=True)
    parser.add_argument("--glb", type=Path, required=True)
    parser.add_argument("--preview", type=Path, required=True)
    parser.add_argument("--side-preview", type=Path)
    parser.add_argument("--back-preview", type=Path)
    parser.add_argument("--posed-preview", type=Path, required=True)
    parser.add_argument("--video", type=Path, required=True)
    parser.add_argument("--front-texture", type=Path)
    parser.add_argument("--side-texture", type=Path)
    parser.add_argument("--back-texture", type=Path)
    parser.add_argument("--report", type=Path, required=True)
    parser.add_argument("--target-faces", type=int, default=140_000)
    return parser.parse_args(args)


def clear_scene() -> None:
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    for datablocks in (bpy.data.meshes, bpy.data.curves, bpy.data.armatures, bpy.data.materials):
        for datablock in list(datablocks):
            if datablock.users == 0:
                datablocks.remove(datablock)


def import_join_mesh(path: Path) -> bpy.types.Object:
    bpy.ops.import_scene.gltf(filepath=str(path))
    meshes = [obj for obj in bpy.context.scene.objects if obj.type == "MESH"]
    if not meshes:
        raise RuntimeError(f"No mesh objects were imported from {path}")

    bpy.ops.object.select_all(action="DESELECT")
    for obj in meshes:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = meshes[0]
    if len(meshes) > 1:
        bpy.ops.object.join()
    mesh = bpy.context.view_layer.objects.active
    mesh.name = "Sana_Blockout"
    return mesh


def world_bounds(obj: bpy.types.Object) -> tuple[Vector, Vector]:
    corners = [obj.matrix_world @ Vector(corner) for corner in obj.bound_box]
    return (
        Vector((min(p.x for p in corners), min(p.y for p in corners), min(p.z for p in corners))),
        Vector((max(p.x for p in corners), max(p.y for p in corners), max(p.z for p in corners))),
    )


def normalize_mesh(obj: bpy.types.Object, target_height: float = 1.70) -> None:
    # Hunyuan emits X horizontal, Y vertical, Z depth. Blender uses Z vertical.
    obj.rotation_euler.x = math.radians(90.0)
    bpy.context.view_layer.objects.active = obj
    obj.select_set(True)
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=False)

    lower, upper = world_bounds(obj)
    scale = target_height / max(upper.z - lower.z, 1e-6)
    obj.scale = (scale, scale, scale)
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)

    lower, upper = world_bounds(obj)
    obj.location -= Vector(((lower.x + upper.x) * 0.5, (lower.y + upper.y) * 0.5, lower.z))
    bpy.ops.object.transform_apply(location=True, rotation=False, scale=False)


def decimate_mesh(obj: bpy.types.Object, target_faces: int) -> tuple[int, int]:
    before = len(obj.data.polygons)
    if before <= target_faces:
        return before, before

    modifier = obj.modifiers.new(name="Rigging_Decimate", type="DECIMATE")
    modifier.decimate_type = "COLLAPSE"
    modifier.ratio = max(0.02, min(1.0, target_faces / before))
    modifier.use_collapse_triangulate = True
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.modifier_apply(modifier=modifier.name)
    return before, len(obj.data.polygons)


def add_bone(
    armature: bpy.types.Armature,
    name: str,
    head: tuple[float, float, float],
    tail: tuple[float, float, float],
    parent: str | None = None,
    connected: bool = False,
) -> None:
    bone = armature.edit_bones.new(name)
    bone.head = head
    bone.tail = tail
    bone.use_deform = name != "root"
    if parent:
        bone.parent = armature.edit_bones[parent]
        bone.use_connect = connected


def create_armature() -> bpy.types.Object:
    armature_data = bpy.data.armatures.new("Sana_Rig")
    rig = bpy.data.objects.new("Sana_Rig", armature_data)
    bpy.context.collection.objects.link(rig)
    bpy.context.view_layer.objects.active = rig
    rig.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")

    add_bone(armature_data, "root", (0, 0, 0.0), (0, 0, 0.18))
    add_bone(armature_data, "hips", (0, 0, 0.72), (0, 0, 0.91), "root")
    add_bone(armature_data, "spine", (0, 0, 0.91), (0, 0, 1.16), "hips", True)
    add_bone(armature_data, "chest", (0, 0, 1.16), (0, 0, 1.40), "spine", True)
    add_bone(armature_data, "neck", (0, 0, 1.40), (0, 0, 1.49), "chest", True)
    add_bone(armature_data, "head", (0, 0, 1.49), (0, 0, 1.68), "neck", True)

    for side, sign in (("L", 1.0), ("R", -1.0)):
        add_bone(armature_data, f"thigh.{side}", (0.115 * sign, 0, 0.78), (0.13 * sign, 0, 0.45), "hips")
        add_bone(armature_data, f"shin.{side}", (0.13 * sign, 0, 0.45), (0.12 * sign, 0, 0.10), f"thigh.{side}", True)
        add_bone(armature_data, f"foot.{side}", (0.12 * sign, 0, 0.10), (0.12 * sign, -0.16, 0.06), f"shin.{side}")

        add_bone(armature_data, f"shoulder.{side}", (0.05 * sign, 0, 1.35), (0.25 * sign, 0, 1.34), "chest")
        add_bone(armature_data, f"upper_arm.{side}", (0.25 * sign, 0, 1.34), (0.32 * sign, 0, 1.08), f"shoulder.{side}", True)
        add_bone(armature_data, f"forearm.{side}", (0.32 * sign, 0, 1.08), (0.34 * sign, 0, 0.84), f"upper_arm.{side}", True)
        add_bone(armature_data, f"hand.{side}", (0.34 * sign, 0, 0.84), (0.34 * sign, -0.01, 0.72), f"forearm.{side}", True)

        root_x = 0.18 * sign
        add_bone(armature_data, f"hair_01.{side}", (root_x, 0.01, 1.58), (0.29 * sign, 0.01, 1.30), "head")
        add_bone(armature_data, f"hair_02.{side}", (0.29 * sign, 0.01, 1.30), (0.38 * sign, 0.01, 0.98), f"hair_01.{side}", True)
        add_bone(armature_data, f"hair_03.{side}", (0.38 * sign, 0.01, 0.98), (0.39 * sign, 0.01, 0.62), f"hair_02.{side}", True)

    bpy.ops.object.mode_set(mode="OBJECT")
    rig.show_in_front = True
    return rig


def bind_automatic(mesh: bpy.types.Object, rig: bpy.types.Object) -> tuple[bool, str]:
    bpy.ops.object.select_all(action="DESELECT")
    mesh.select_set(True)
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    try:
        bpy.ops.object.parent_set(type="ARMATURE_AUTO")
        return True, "automatic bone heat"
    except RuntimeError as exc:
        # Preserve a usable rigged scene even when disconnected accessories prevent
        # Blender's heat solver from finding a global solution.
        bpy.ops.object.mode_set(mode="OBJECT") if bpy.context.object.mode != "OBJECT" else None
        mesh.parent = rig
        modifier = mesh.modifiers.get("Armature") or mesh.modifiers.new("Armature", "ARMATURE")
        modifier.object = rig
        return False, str(exc)


def limit_vertex_influences(mesh: bpy.types.Object, maximum: int = 4) -> dict[str, int]:
    """Match common realtime skinning limits and report uncovered vertices."""
    bpy.ops.object.select_all(action="DESELECT")
    mesh.select_set(True)
    bpy.context.view_layer.objects.active = mesh
    bpy.ops.object.vertex_group_limit_total(group_select_mode="ALL", limit=maximum)
    bpy.ops.object.vertex_group_normalize_all(group_select_mode="ALL", lock_active=False)

    unweighted = 0
    max_influences = 0
    for vertex in mesh.data.vertices:
        influences = sum(1 for group in vertex.groups if group.weight > 1e-6)
        max_influences = max(max_influences, influences)
        if influences == 0:
            unweighted += 1
    return {"max_influences": max_influences, "unweighted_vertices": unweighted}


def make_image_material(name: str, path: Path) -> bpy.types.Material:
    material = bpy.data.materials.new(name)
    material.use_nodes = True
    nodes = material.node_tree.nodes
    links = material.node_tree.links
    principled = nodes.get("Principled BSDF")
    image_node = nodes.new("ShaderNodeTexImage")
    image_node.image = bpy.data.images.load(str(path), check_existing=True)
    image_node.image.colorspace_settings.name = "sRGB"
    image_node.interpolation = "Linear"
    links.new(image_node.outputs["Color"], principled.inputs["Base Color"])
    principled.inputs["Roughness"].default_value = 0.62
    principled.inputs["Metallic"].default_value = 0.0
    return material


def add_material(
    mesh: bpy.types.Object,
    front_texture: Path | None = None,
    side_texture: Path | None = None,
    back_texture: Path | None = None,
) -> None:
    material = bpy.data.materials.new("Blockout_Material")
    material.diffuse_color = (0.16, 0.42, 0.70, 1.0)
    material.metallic = 0.05
    material.roughness = 0.52
    mesh.data.materials.clear()
    mesh.data.materials.append(material)
    texture_paths = (front_texture, side_texture, back_texture)
    texture_names = ("Turnaround_Front", "Turnaround_Side", "Turnaround_Back")
    material_indices: list[int | None] = []
    for name, path in zip(texture_names, texture_paths):
        if path and path.exists():
            mesh.data.materials.append(make_image_material(name, path))
            material_indices.append(len(mesh.data.materials) - 1)
        else:
            material_indices.append(None)

    uv_layer = mesh.data.uv_layers.get("TurnaroundUV") or mesh.data.uv_layers.new(name="TurnaroundUV")
    vertices = mesh.data.vertices
    loops = mesh.data.loops
    lower = Vector((min(v.co.x for v in vertices), min(v.co.y for v in vertices), min(v.co.z for v in vertices)))
    upper = Vector((max(v.co.x for v in vertices), max(v.co.y for v in vertices), max(v.co.z for v in vertices)))
    span = Vector((max(upper.x - lower.x, 1e-6), max(upper.y - lower.y, 1e-6), max(upper.z - lower.z, 1e-6)))

    for polygon in mesh.data.polygons:
        polygon.use_smooth = True
        normal = polygon.normal
        if normal.y <= -0.34 and material_indices[0] is not None:
            material_index = material_indices[0]
            projection = "front"
        elif normal.y >= 0.34 and material_indices[2] is not None:
            material_index = material_indices[2]
            projection = "back"
        elif material_indices[1] is not None:
            material_index = material_indices[1]
            projection = "side"
        else:
            material_index = 0
            projection = "neutral"
        polygon.material_index = material_index

        for loop_index in polygon.loop_indices:
            co = vertices[loops[loop_index].vertex_index].co
            v = (co.z - lower.z) / span.z
            if projection == "front":
                u = (co.x - lower.x) / span.x
            elif projection == "back":
                u = 1.0 - (co.x - lower.x) / span.x
            elif projection == "side":
                u = (co.y - lower.y) / span.y
                if normal.x < 0:
                    u = 1.0 - u
            else:
                u = 0.5
                v = 0.5
            uv_layer.data[loop_index].uv = (max(0.0, min(1.0, u)), max(0.0, min(1.0, v)))


def look_at(obj: bpy.types.Object, point: Vector) -> None:
    obj.rotation_euler = (point - obj.location).to_track_quat("-Z", "Y").to_euler()


def create_render_setup() -> bpy.types.Object:
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE_NEXT"
    scene.render.resolution_x = 640
    scene.render.resolution_y = 820
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "PNG"
    scene.render.film_transparent = True
    scene.render.image_settings.color_mode = "RGBA"

    world = bpy.data.worlds.new("Prototype_World") if not scene.world else scene.world
    scene.world = world
    world.color = (0.025, 0.035, 0.055)

    camera_data = bpy.data.cameras.new("Preview_Camera")
    camera = bpy.data.objects.new("Preview_Camera", camera_data)
    bpy.context.collection.objects.link(camera)
    camera.location = (0.0, -4.0, 0.86)
    camera.data.type = "ORTHO"
    camera.data.ortho_scale = 1.95
    look_at(camera, Vector((0, 0, 0.85)))
    scene.camera = camera

    for name, location, energy, size in (
        ("Key", (-2.0, -2.5, 3.1), 1100.0, 4.0),
        ("Fill", (2.0, -1.0, 2.0), 650.0, 3.0),
        ("Rim", (0.0, 2.0, 2.5), 900.0, 3.0),
    ):
        light_data = bpy.data.lights.new(name, type="AREA")
        light_data.energy = energy
        light_data.shape = "DISK"
        light_data.size = size
        light = bpy.data.objects.new(name, light_data)
        bpy.context.collection.objects.link(light)
        light.location = location
        look_at(light, Vector((0, 0, 0.95)))
    return camera


def render(path: Path) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    bpy.context.scene.render.filepath = str(path)
    bpy.ops.render.render(write_still=True)


def render_turntable_views(camera: bpy.types.Object, side: Path | None, back: Path | None) -> None:
    target = Vector((0, 0, 0.85))
    original_location = camera.location.copy()
    if side:
        camera.location = (4.0, 0.0, 0.86)
        look_at(camera, target)
        render(side)
    if back:
        camera.location = (0.0, 4.0, 0.86)
        look_at(camera, target)
        render(back)
    camera.location = original_location
    look_at(camera, target)


def pose_test(rig: bpy.types.Object) -> None:
    bpy.context.view_layer.objects.active = rig
    rig.select_set(True)
    bpy.ops.object.mode_set(mode="POSE")
    for name, values in {
        "upper_arm.L": (0.12, -0.08, -0.28),
        "forearm.L": (0.0, 0.08, -0.20),
        "thigh.R": (0.10, -0.04, 0.04),
        "shin.R": (-0.12, 0.0, 0.0),
        "hair_01.L": (0.08, 0.0, 0.10),
        "hair_02.L": (0.10, 0.0, 0.12),
    }.items():
        bone = rig.pose.bones.get(name)
        if bone:
            bone.rotation_mode = "XYZ"
            bone.rotation_euler = values
    bpy.ops.object.mode_set(mode="OBJECT")


def clear_pose(rig: bpy.types.Object) -> None:
    for bone in rig.pose.bones:
        bone.rotation_mode = "XYZ"
        bone.rotation_euler = (0, 0, 0)
        bone.location = (0, 0, 0)
        bone.scale = (1, 1, 1)


def create_idle_animation(rig: bpy.types.Object) -> None:
    """Create a short, silent breathing loop suitable for runtime validation."""
    scene = bpy.context.scene
    scene.render.fps = 24
    scene.frame_start = 1
    scene.frame_end = 48
    clear_pose(rig)

    animated = {
        "hips": ("location",),
        "chest": ("scale", "rotation_euler"),
        "head": ("rotation_euler",),
        "upper_arm.L": ("rotation_euler",),
        "upper_arm.R": ("rotation_euler",),
        "hair_01.L": ("rotation_euler",),
        "hair_02.L": ("rotation_euler",),
        "hair_03.L": ("rotation_euler",),
        "hair_01.R": ("rotation_euler",),
        "hair_02.R": ("rotation_euler",),
        "hair_03.R": ("rotation_euler",),
    }

    for frame in (1, 48):
        clear_pose(rig)
        for name, paths in animated.items():
            bone = rig.pose.bones.get(name)
            if bone:
                for path in paths:
                    bone.keyframe_insert(path, frame=frame, group=name)

    scene.frame_set(24)
    rig.pose.bones["hips"].location.z = 0.006
    rig.pose.bones["chest"].scale = (1.008, 1.008, 1.018)
    rig.pose.bones["chest"].rotation_euler.y = math.radians(-0.5)
    rig.pose.bones["head"].rotation_euler.y = math.radians(0.8)
    rig.pose.bones["upper_arm.L"].rotation_euler.z = math.radians(-0.8)
    rig.pose.bones["upper_arm.R"].rotation_euler.z = math.radians(0.8)
    for side, sign in (("L", 1.0), ("R", -1.0)):
        rig.pose.bones[f"hair_01.{side}"].rotation_euler.z = math.radians(1.2 * sign)
        rig.pose.bones[f"hair_02.{side}"].rotation_euler.z = math.radians(1.8 * sign)
        rig.pose.bones[f"hair_03.{side}"].rotation_euler.z = math.radians(2.5 * sign)
    for name, paths in animated.items():
        bone = rig.pose.bones.get(name)
        if bone:
            for path in paths:
                bone.keyframe_insert(path, frame=24, group=name)

    if rig.animation_data and rig.animation_data.action:
        rig.animation_data.action.name = "Idle_Breath"
        for fcurve in rig.animation_data.action.fcurves:
            for point in fcurve.keyframe_points:
                point.interpolation = "BEZIER"
                point.handle_left_type = "AUTO_CLAMPED"
                point.handle_right_type = "AUTO_CLAMPED"
    scene.frame_set(1)


def render_video(path: Path) -> None:
    scene = bpy.context.scene
    path.parent.mkdir(parents=True, exist_ok=True)
    scene.render.resolution_x = 480
    scene.render.resolution_y = 616
    scene.render.image_settings.file_format = "FFMPEG"
    scene.render.ffmpeg.format = "MPEG4"
    scene.render.ffmpeg.codec = "H264"
    scene.render.ffmpeg.constant_rate_factor = "MEDIUM"
    scene.render.ffmpeg.audio_codec = "NONE"
    scene.render.filepath = str(path)
    bpy.ops.render.render(animation=True)


def main() -> int:
    args = parse_args()
    output_paths = (args.blend, args.glb, args.preview, args.posed_preview, args.video, args.report)
    for path in (*output_paths, args.side_preview, args.back_preview):
        if path is None:
            continue
        path.parent.mkdir(parents=True, exist_ok=True)

    clear_scene()
    mesh = import_join_mesh(args.input)
    normalize_mesh(mesh)
    before_faces, after_faces = decimate_mesh(mesh, args.target_faces)
    add_material(mesh, args.front_texture, args.side_texture, args.back_texture)
    rig = create_armature()
    weighted, bind_detail = bind_automatic(mesh, rig)
    weight_stats = limit_vertex_influences(mesh)
    camera = create_render_setup()

    render(args.preview)
    render_turntable_views(camera, args.side_preview, args.back_preview)
    pose_test(rig)
    render(args.posed_preview)
    clear_pose(rig)
    create_idle_animation(rig)
    render_video(args.video)

    bpy.ops.wm.save_as_mainfile(filepath=str(args.blend))
    bpy.ops.object.select_all(action="DESELECT")
    mesh.select_set(True)
    rig.select_set(True)
    bpy.context.view_layer.objects.active = rig
    bpy.ops.export_scene.gltf(
        filepath=str(args.glb),
        export_format="GLB",
        use_selection=True,
        export_animations=True,
        export_apply=False,
    )

    report = {
        "source": str(args.input),
        "faces_before": before_faces,
        "faces_after": after_faces,
        "vertices_after": len(mesh.data.vertices),
        "bones": len(rig.data.bones),
        "automatic_weights": weighted,
        "binding_detail": bind_detail,
        **weight_stats,
        "height_m": round(world_bounds(mesh)[1].z - world_bounds(mesh)[0].z, 4),
        "animation": "Idle_Breath",
        "animation_frames": [1, 48],
        "animation_fps": 24,
    }
    args.report.write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
