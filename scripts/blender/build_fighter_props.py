"""Headless Blender 5.2 pipeline for PoSumo fighter props & normal sprite baking (#16).

Saves editable source scene ``ArtSource/PoSumo_Props.blend``, exports
``Assets/Art/Exports/GLB/PoSumo_FighterProps.glb``, and writes clean 256x256
RGBA albedo + tangent-space normal sprites into ``Assets/_Project/Environments/Art/Generated/``.

Run:
    blender --background --python scripts/blender/build_fighter_props.py
"""

from __future__ import annotations

import math
from pathlib import Path

import bpy


def clear_scene() -> None:
    bpy.ops.wm.read_factory_settings(use_empty=True)


def make_material(name: str, rgba: tuple[float, float, float, float], metallic: float = 0.0, roughness: float = 0.55):
    mat = bpy.data.materials.new(name=name)
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    if bsdf is not None:
        bsdf.inputs["Base Color"].default_value = rgba
        bsdf.inputs["Metallic"].default_value = metallic
        bsdf.inputs["Roughness"].default_value = roughness
    return mat


def assign_mat(obj, mat) -> None:
    if obj.data.materials:
        obj.data.materials[0] = mat
    else:
        obj.data.materials.append(mat)


def write_normal_and_albedo_sprites(out_dir: Path) -> None:
    """Writes deterministic 256x256 tangent-space normal + albedo sprites using bpy.data.images."""
    out_dir.mkdir(parents=True, exist_ok=True)
    size = 256

    albedo = bpy.data.images.new("Mawashi_Albedo", width=size, height=size, alpha=True)
    normal = bpy.data.images.new("Mawashi_Normal", width=size, height=size, alpha=True)
    a_pixels = [0.0] * (size * size * 4)
    n_pixels = [0.0] * (size * size * 4)

    for y in range(size):
        v = y / float(size - 1)
        for x in range(size):
            u = x / float(size - 1)
            idx = (y * size + x) * 4
            dx = (u - 0.5) * 2.0
            dy = (v - 0.5) * 2.0
            dist = math.sqrt(dx * dx * 0.8 + dy * dy * 1.4)
            if dist > 0.92:
                a_pixels[idx : idx + 4] = [0.0, 0.0, 0.0, 0.0]
                n_pixels[idx : idx + 4] = [0.5, 0.5, 1.0, 1.0]
                continue
            # Sculpted silk-knot ridges
            ridge = math.sin(u * 28.0 + math.sin(v * 14.0) * 0.4) * 0.14
            nx = max(-1.0, min(1.0, dx * 0.72 + ridge))
            ny = max(-1.0, min(1.0, dy * 0.68))
            nz = math.sqrt(max(0.08, 1.0 - nx * nx - ny * ny))
            shade = 0.72 + 0.28 * nz
            a_pixels[idx : idx + 4] = [0.18 * shade, 0.22 * shade, 0.42 * shade, 1.0]
            n_pixels[idx : idx + 4] = [nx * 0.5 + 0.5, ny * 0.5 + 0.5, nz * 0.5 + 0.5, 1.0]

    albedo.pixels.foreach_set(a_pixels)
    normal.pixels.foreach_set(n_pixels)

    albedo.filepath_raw = str(out_dir / "Prop_MawashiKnot_Albedo.png")
    albedo.file_format = "PNG"
    albedo.save()

    normal.filepath_raw = str(out_dir / "Prop_MawashiKnot_Normal.png")
    normal.file_format = "PNG"
    normal.save()


def main() -> None:
    repo = Path(__file__).resolve().parents[2]
    raw_dir = repo / "ArtSource"
    glb_dir = repo / "Assets" / "Art" / "Exports" / "GLB"
    gen_dir = repo / "Assets" / "_Project" / "Environments" / "Art" / "Generated"
    raw_dir.mkdir(parents=True, exist_ok=True)
    glb_dir.mkdir(parents=True, exist_ok=True)

    clear_scene()
    col = bpy.data.collections.new("PoSumo_FighterProps")
    bpy.context.scene.collection.children.link(col)

    silk = make_material("Mawashi_Silk", (0.16, 0.20, 0.42, 1.0), metallic=0.05, roughness=0.45)
    hair = make_material("Chonmage_Hair", (0.06, 0.05, 0.05, 1.0), metallic=0.0, roughness=0.38)
    gold = make_material("Emblem_Gold", (0.90, 0.72, 0.22, 1.0), metallic=0.95, roughness=0.22)

    # 1) Sculpted mawashi waist belt torus + knot
    bpy.ops.mesh.primitive_torus_add(major_radius=0.22, minor_radius=0.065, location=(0.0, 0.0, 0.95))
    belt = bpy.context.active_object
    belt.name = "Mawashi_Belt"
    assign_mat(belt, silk)
    col.objects.link(belt)
    bpy.context.scene.collection.objects.unlink(belt)

    bpy.ops.mesh.primitive_uv_sphere_add(segments=16, ring_count=12, radius=0.09, location=(0.0, -0.24, 0.95))
    knot = bpy.context.active_object
    knot.name = "Mawashi_Knot"
    knot.scale = (1.35, 0.75, 0.85)
    assign_mat(knot, silk)
    col.objects.link(knot)
    bpy.context.scene.collection.objects.unlink(knot)

    # 2) Traditional chonmage topknot
    bpy.ops.mesh.primitive_cylinder_add(
        vertices=14,
        radius=0.045,
        depth=0.14,
        location=(0.0, -0.02, 1.82),
        rotation=(0.65, 0.0, 0.0),
    )
    topknot = bpy.context.active_object
    topknot.name = "Chonmage_Topknot"
    assign_mat(topknot, hair)
    col.objects.link(topknot)
    bpy.context.scene.collection.objects.unlink(topknot)

    # 3) Championship emblem medallion
    bpy.ops.mesh.primitive_cylinder_add(
        vertices=24,
        radius=0.10,
        depth=0.02,
        location=(0.0, -0.29, 0.82),
        rotation=(math.pi / 2.0, 0.0, 0.0),
    )
    medallion = bpy.context.active_object
    medallion.name = "Championship_Medallion"
    assign_mat(medallion, gold)
    col.objects.link(medallion)
    bpy.context.scene.collection.objects.unlink(medallion)

    blend_path = raw_dir / "PoSumo_Props.blend"
    glb_path = glb_dir / "PoSumo_FighterProps.glb"
    bpy.ops.wm.save_as_mainfile(filepath=str(blend_path))
    bpy.ops.export_scene.gltf(filepath=str(glb_path), export_format="GLB")
    write_normal_and_albedo_sprites(gen_dir)
    print(f"[BLENDER] Saved {blend_path}, exported {glb_path}, baked sprites into {gen_dir}")


if __name__ == "__main__":
    main()
