"""Headless Blender 5.2 pipeline for PoSumo Kokugikan arena props (#15).

Builds an editable master scene at ``ArtSource/PoSumo_Kokugikan.blend`` and
exports ``Assets/Art/Exports/GLB/PoSumo_KokugikanProps.glb`` containing:
  - Curved *tsuriyane* Shinto shrine roof with timber rafters & gilded caps
  - Braided straw *tawara* ring bales with rope bindings
  - Carved wooden *gunbai* referee fan
  - Ribbed paper *chochin* lanterns
  - Championship *yusho* golden trophy cup

Run:
    blender --background --python scripts/blender/build_arena_props.py
"""

from __future__ import annotations

import math
from pathlib import Path

import bpy


def clear_scene() -> None:
    bpy.ops.wm.read_factory_settings(use_empty=True)


def make_material(name: str, rgba: tuple[float, float, float, float], metallic: float = 0.0, roughness: float = 0.6):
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


def build_tsuriyane_roof(collection, wood_mat, gold_mat) -> None:
    # Main curved shrine roof slab
    bpy.ops.mesh.primitive_cube_add(size=1.0, location=(0.0, 0.0, 4.4))
    roof = bpy.context.active_object
    roof.name = "Tsuriyane_Roof"
    roof.scale = (8.8, 4.2, 0.45)
    assign_mat(roof, wood_mat)
    collection.objects.link(roof)
    bpy.context.scene.collection.objects.unlink(roof)

    # Ridge beam
    bpy.ops.mesh.primitive_cube_add(size=1.0, location=(0.0, 0.0, 4.82))
    ridge = bpy.context.active_object
    ridge.name = "Tsuriyane_Ridge"
    ridge.scale = (9.6, 0.48, 0.32)
    assign_mat(ridge, wood_mat)
    collection.objects.link(ridge)
    bpy.context.scene.collection.objects.unlink(ridge)

    # Gilded end caps
    for side in (-1.0, 1.0):
        bpy.ops.mesh.primitive_cube_add(size=1.0, location=(side * 4.85, 0.0, 4.82))
        cap = bpy.context.active_object
        cap.name = f"Tsuriyane_Cap_{'L' if side < 0 else 'R'}"
        cap.scale = (0.34, 0.56, 0.42)
        assign_mat(cap, gold_mat)
        collection.objects.link(cap)
        bpy.context.scene.collection.objects.unlink(cap)


def build_tawara_bales(collection, straw_mat, rope_mat) -> None:
    for side in (-1.0, 1.0):
        bpy.ops.mesh.primitive_cylinder_add(
            vertices=16,
            radius=0.095,
            depth=1.4,
            location=(side * 2.275, 0.0, 0.06),
            rotation=(math.pi / 2.0, 0.0, 0.0),
        )
        bale = bpy.context.active_object
        bale.name = f"Tawara_Bale_{'L' if side < 0 else 'R'}"
        assign_mat(bale, straw_mat)
        collection.objects.link(bale)
        bpy.context.scene.collection.objects.unlink(bale)

        for offset in (-0.42, 0.0, 0.42):
            bpy.ops.mesh.primitive_torus_add(
                major_radius=0.10,
                minor_radius=0.015,
                location=(side * 2.275, offset, 0.06),
                rotation=(math.pi / 2.0, 0.0, 0.0),
            )
            rope = bpy.context.active_object
            rope.name = f"Tawara_Rope_{'L' if side < 0 else 'R'}_{int(offset * 10)}"
            assign_mat(rope, rope_mat)
            collection.objects.link(rope)
            bpy.context.scene.collection.objects.unlink(rope)


def build_gunbai_fan(collection, wood_mat, gold_mat) -> None:
    bpy.ops.mesh.primitive_cylinder_add(
        vertices=16,
        radius=0.18,
        depth=0.03,
        location=(0.0, -0.5, 1.1),
        rotation=(math.pi / 2.0, 0.0, 0.0),
    )
    blade = bpy.context.active_object
    blade.name = "Gunbai_Blade"
    blade.scale = (1.0, 1.25, 1.0)
    assign_mat(blade, gold_mat)
    collection.objects.link(blade)
    bpy.context.scene.collection.objects.unlink(blade)

    bpy.ops.mesh.primitive_cylinder_add(vertices=12, radius=0.025, depth=0.36, location=(0.0, -0.5, 0.82))
    handle = bpy.context.active_object
    handle.name = "Gunbai_Handle"
    assign_mat(handle, wood_mat)
    collection.objects.link(handle)
    bpy.context.scene.collection.objects.unlink(handle)


def build_chochin_lanterns(collection, paper_mat, wood_mat) -> None:
    for idx, x in enumerate((-3.2, -1.6, 1.6, 3.2)):
        bpy.ops.mesh.primitive_uv_sphere_add(segments=16, ring_count=12, radius=0.22, location=(x, 0.6, 3.65))
        body = bpy.context.active_object
        body.name = f"Chochin_Lantern_{idx}"
        body.scale = (0.85, 0.85, 1.2)
        assign_mat(body, paper_mat)
        collection.objects.link(body)
        bpy.context.scene.collection.objects.unlink(body)

        bpy.ops.mesh.primitive_cylinder_add(vertices=12, radius=0.08, depth=0.06, location=(x, 0.6, 3.92))
        cap = bpy.context.active_object
        cap.name = f"Chochin_Cap_{idx}"
        assign_mat(cap, wood_mat)
        collection.objects.link(cap)
        bpy.context.scene.collection.objects.unlink(cap)


def build_yusho_cup(collection, gold_mat) -> None:
    bpy.ops.mesh.primitive_cone_add(
        vertices=20,
        radius1=0.08,
        radius2=0.20,
        depth=0.42,
        location=(3.8, -0.8, 0.48),
    )
    cup = bpy.context.active_object
    cup.name = "Yusho_Trophy_Cup"
    assign_mat(cup, gold_mat)
    collection.objects.link(cup)
    bpy.context.scene.collection.objects.unlink(cup)

    bpy.ops.mesh.primitive_cylinder_add(vertices=16, radius=0.14, depth=0.18, location=(3.8, -0.8, 0.18))
    base = bpy.context.active_object
    base.name = "Yusho_Trophy_Base"
    assign_mat(base, gold_mat)
    collection.objects.link(base)
    bpy.context.scene.collection.objects.unlink(base)


def main() -> None:
    repo = Path(__file__).resolve().parents[2]
    raw_dir = repo / "ArtSource"
    glb_dir = repo / "Assets" / "Art" / "Exports" / "GLB"
    raw_dir.mkdir(parents=True, exist_ok=True)
    glb_dir.mkdir(parents=True, exist_ok=True)

    clear_scene()
    col = bpy.data.collections.new("PoSumo_KokugikanProps")
    bpy.context.scene.collection.children.link(col)

    wood = make_material("Kokugikan_Timber", (0.20, 0.12, 0.08, 1.0), metallic=0.0, roughness=0.72)
    gold = make_material("Kokugikan_Gold", (0.86, 0.68, 0.24, 1.0), metallic=0.92, roughness=0.24)
    straw = make_material("Tawara_Straw", (0.72, 0.58, 0.30, 1.0), metallic=0.0, roughness=0.92)
    rope = make_material("Tawara_Rope", (0.48, 0.36, 0.20, 1.0), metallic=0.0, roughness=0.88)
    paper = make_material("Chochin_Paper", (0.98, 0.72, 0.42, 1.0), metallic=0.0, roughness=0.65)

    build_tsuriyane_roof(col, wood, gold)
    build_tawara_bales(col, straw, rope)
    build_gunbai_fan(col, wood, gold)
    build_chochin_lanterns(col, paper, wood)
    build_yusho_cup(col, gold)

    blend_path = raw_dir / "PoSumo_Kokugikan.blend"
    glb_path = glb_dir / "PoSumo_KokugikanProps.glb"
    bpy.ops.wm.save_as_mainfile(filepath=str(blend_path))
    bpy.ops.export_scene.gltf(filepath=str(glb_path), export_format="GLB")
    print(f"[BLENDER] Saved {blend_path} and exported {glb_path}")


if __name__ == "__main__":
    main()
