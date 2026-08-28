"""Validate that an exported desktop-pet GLB survives a clean Blender import."""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

import bpy


def parse_args() -> argparse.Namespace:
    values = sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else []
    parser = argparse.ArgumentParser()
    parser.add_argument("--input", type=Path, required=True)
    parser.add_argument("--report", type=Path, required=True)
    return parser.parse_args(values)


def main() -> int:
    args = parse_args()
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    bpy.ops.import_scene.gltf(filepath=str(args.input))

    imported_meshes = [obj for obj in bpy.context.scene.objects if obj.type == "MESH"]
    meshes = [
        obj
        for obj in imported_meshes
        if any(modifier.type == "ARMATURE" for modifier in obj.modifiers)
    ]
    armatures = [obj for obj in bpy.context.scene.objects if obj.type == "ARMATURE"]
    actions = list(bpy.data.actions)
    material_slots = sum(len(obj.material_slots) for obj in meshes)
    armature_modifiers = sum(
        1 for obj in meshes for modifier in obj.modifiers if modifier.type == "ARMATURE"
    )
    report = {
        "input": str(args.input),
        "meshes": len(meshes),
        "import_auxiliary_meshes": [obj.name for obj in imported_meshes if obj not in meshes],
        "mesh_details": [
            {
                "name": obj.name,
                "vertices": len(obj.data.vertices),
                "faces": len(obj.data.polygons),
                "parent": obj.parent.name if obj.parent else None,
            }
            for obj in meshes
        ],
        "vertices": sum(len(obj.data.vertices) for obj in meshes),
        "faces": sum(len(obj.data.polygons) for obj in meshes),
        "armatures": len(armatures),
        "bones": sum(len(obj.data.bones) for obj in armatures),
        "armature_modifiers": armature_modifiers,
        "materials": material_slots,
        "actions": [action.name for action in actions],
        "action_frame_ranges": {
            action.name: [round(action.frame_range[0], 3), round(action.frame_range[1], 3)]
            for action in actions
        },
    }
    report["valid"] = bool(
        meshes
        and armatures
        and report["bones"] >= 20
        and armature_modifiers >= 1
        and actions
    )
    args.report.parent.mkdir(parents=True, exist_ok=True)
    args.report.write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))
    return 0 if report["valid"] else 2


if __name__ == "__main__":
    raise SystemExit(main())
