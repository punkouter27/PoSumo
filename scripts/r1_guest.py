"""A guest creature on a MuJoCo dohyo: the Unitree R1 driven by an UNCHANGED portable UNITE brain.

PoSumo itself is a Unity Physics2D game (AGENTS.md: "No MuJoCo anywhere"), so it has no MJCF of its own.
This module builds a minimal MuJoCo host whose ring matches the game's dohyo, read from this repo's
tuning (``Assets/_Project/Data/Settings/GameTuning.asset``), and mounts the UNITE R1 on it.

    uv run --no-project --python 3.12 --with mujoco==4.1.0 --with onnxruntime --with onnx --with numpy ^
        python scripts/r1_guest.py --policy <policy.onnx> [--seconds 30] [--replay trace.npz] [--json out.json]

The UNITE v3 contract pins MuJoCo 4.1.0 (R17/R46), which needs Python >= 3.11, so the run uses an ephemeral uv
environment; ``Training/venv`` (Python 3.10, the pinned ML-Agents venv) cannot take that pin and is left alone.

What is this app's, and what is the brain's:

* **This app's:** the dohyo (clay surface friction, ring half-width, tawara band width/height/friction and
  the drop to the arena floor, from ``GameTuning.asset`` / ``SCN_SUMO.unity``), the role-interface builder
  below (RoleObs / RoleActionMap / for_policy, written from the contract, no UNITE code imported), and the
  MuJoCo loop.
* **The brain's:** the ``.onnx`` + sidecar, read in place (never copied, never re-exported), and the R1
  creature + contract read from ``PoPunkouterSoftware/docs/unite`` (R26/R27: read, never vendored).

R14: the sidecar's contract major (R46), MuJoCo (R17) and interface, morphology and physics hashes must equal
the contract's or the brain is refused and never run; the refusal is recorded in the ``--json`` output. The host scene, the golden
reproduction and the observation half of ``--replay`` (which need no brain) are still checked and recorded.

Scenario: stand ``--seconds`` at command 0 with a base push every 5 s. Fall = pelvis below 0.55 x home
or |g_z| < 0.3.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import pathlib
import subprocess
import sys
import tempfile
from collections.abc import Sequence
from dataclasses import dataclass

import numpy as np

ROOT = pathlib.Path(__file__).resolve().parents[1]
UNITE = ROOT.parent / "PoPunkouterSoftware" / "docs" / "unite"
CREATURE = "unitree_r1_a5"
CREATURE_DIR = UNITE / "creatures" / CREATURE
VERIFY = UNITE / "tools" / "verify_policy.py"
GAME_TUNING = ROOT / "Assets" / "_Project" / "Data" / "Settings" / "GameTuning.asset"
SUMO_SCENE = ROOT / "Assets" / "_Project" / "Scenes" / "SCN_SUMO.unity"

PUSHES = ((0.0, 0.5), (0.5, 0.0), (0.0, -0.5), (-0.5, 0.0))
PUSH_EVERY_S = 5.0
SPAWN_XY = (0.0, 0.0)  # dohyo centre: 2.275 m from the tawara on every side
DEFAULT_GAIT_PERIOD_S = 0.8  # used only when the sidecar does not carry gait_period_s
MOVING_COMMAND_THRESHOLD = 0.1
ROLE_SLOTS = (
    "joint_pos_rel",
    "joint_vel",
    "prev_action",
    "base_ang_vel",
    "projected_gravity",
    "velocity_commands",
    "gait_phase",
    "role_mask",
    "morphology_desc",
)
CONTRACT_MAJOR = 3  # UNITE contract major this runtime implements (R46)
MUJOCO_PIN = "4.1.0"  # the MuJoCo the v3 contract pins (R17)
INTEGRATORS = {0: "Euler", 1: "RK4", 2: "implicit", 3: "implicitfast"}
CONES = {0: "pyramidal", 1: "elliptic"}
SOLVERS = {0: "PGS", 1: "CG", 2: "Newton"}
JACOBIANS = {0: "dense", 1: "sparse", 2: "auto"}


class ContractMismatch(RuntimeError):
    """The policy does not match the contract it would drive (R14): refuse, never degrade."""


# ---------------------------------------------------------------- contract


def load_r1_contract() -> dict:
    p = CREATURE_DIR / "contract.json"
    if not p.is_file():
        raise SystemExit(f"no UNITE contract for {CREATURE} at {p}; stop and report (R28)")
    c = json.loads(p.read_text(encoding="utf-8"))
    major = int(c.get("contract_version", 1))
    if major != CONTRACT_MAJOR:
        raise SystemExit(
            f"contract is UNITE v{major}, this runtime implements v{CONTRACT_MAJOR}; stop and report (R46)"
        )
    if c["physics"]["mujoco"] != MUJOCO_PIN:
        raise SystemExit(f"contract pins mujoco {c['physics']['mujoco']}, this runtime {MUJOCO_PIN} (R17)")
    return c


def check_mujoco(version: str, contract: dict) -> None:
    """R17: one MuJoCo per contract; a different one is a different contract."""
    if version != contract["physics"]["mujoco"]:
        raise SystemExit(f"mujoco {version} is installed but the contract pins {contract['physics']['mujoco']} (R17)")


# ---------------------------------------------------------------- the role interface (131 in, 28 out)


def quat_to_mat(q: Sequence[float]) -> np.ndarray:
    """(w, x, y, z) -> 3x3 rotation matrix, MuJoCo convention."""
    w, x, y, z = (float(v) for v in q)
    n = w * w + x * x + y * y + z * z
    if n < 1e-12:
        return np.eye(3)
    s = 2.0 / n
    return np.array(
        [
            [1 - s * (y * y + z * z), s * (x * y - z * w), s * (x * z + y * w)],
            [s * (x * y + z * w), 1 - s * (x * x + z * z), s * (y * z - x * w)],
            [s * (x * z - y * w), s * (y * z + x * w), 1 - s * (x * x + y * y)],
        ]
    )


def projected_gravity(quat: Sequence[float]) -> np.ndarray:
    """World gravity (0, 0, -1) in the body frame: ``R^T g``."""
    return quat_to_mat(quat).T @ np.array([0.0, 0.0, -1.0])


@dataclass
class RoleState:
    """The inputs the universal observation needs, in ``joint_names`` order."""

    q: np.ndarray
    dq: np.ndarray
    imu_quat: np.ndarray  # (w, x, y, z), pelvis in world
    gyro: np.ndarray  # free-joint angular velocity, body frame

    @classmethod
    def from_mjdata(cls, d, qadr, vadr, root_q: int, root_v: int) -> RoleState:
        return cls(
            q=np.asarray(d.qpos[qadr], dtype=np.float64).copy(),
            dq=np.asarray(d.qvel[vadr], dtype=np.float64).copy(),
            imu_quat=np.asarray(d.qpos[root_q + 3 : root_q + 7], dtype=np.float64).copy(),
            gyro=np.asarray(d.qvel[root_v + 3 : root_v + 6], dtype=np.float64).copy(),
        )


class RoleObs:
    """131 floats, role ordered, zero where this body has no joint for a role (R6/R8)."""

    def __init__(self, contract: dict, joint_names: Sequence[str]):
        self.roles = list(contract["roles"]["canonical_order"])
        self.n_roles = len(self.roles)
        self.mask = np.asarray(contract["roles"]["mask"], dtype=np.float32)
        self.slots = {
            s["name"]: (int(s["start"]), int(s["size"]), float(s["scale"])) for s in contract["observation"]["slots"]
        }
        missing = [n for n in ROLE_SLOTS if n not in self.slots]
        # UNITE v3 before the morphology_desc change named the last slot morphology_onehot (same 8 floats)
        if missing == ["morphology_desc"] and "morphology_onehot" in self.slots:
            missing = []
        self.morph_slot = "morphology_desc" if "morphology_desc" in self.slots else "morphology_onehot"
        if missing:
            raise ContractMismatch(f"contract is missing observation slots {missing}")
        self.n_obs = int(contract["observation"]["n_obs"])
        self.onehot_size = int(contract["roles"]["morphology_onehot_size"])
        self.morphology_id = int(contract["roles"]["morphology_id"])
        # UNITE role_obs.py: the 8 continuous physical descriptors from the contract, else the legacy one-hot
        if "morphology_desc" in contract["roles"]:
            self.morphology_desc = np.asarray(contract["roles"]["morphology_desc"], dtype=np.float64)
        else:
            self.morphology_desc = np.zeros(self.onehot_size)
            if 0 <= self.morphology_id < self.onehot_size:
                self.morphology_desc[self.morphology_id] = 1.0
        index = {n: i for i, n in enumerate(joint_names)}
        self.joint_of_role: dict[int, int] = {}
        self.default_of_role = np.zeros(self.n_roles, dtype=np.float64)
        for j in contract["morphology"]["joints"]:
            role, i = j.get("role"), index.get(j["name"])
            if role in self.roles and i is not None:
                self.joint_of_role[self.roles.index(role)] = i
                self.default_of_role[self.roles.index(role)] = float(j.get("default") or 0.0)

    def build_phase(self, state: RoleState, prev_action, command, phase: float) -> np.ndarray:
        """``phase`` is the gait-cycle fraction p in [0, 1)."""
        pos = np.zeros(self.n_roles)
        vel = np.zeros(self.n_roles)
        act = np.zeros(self.n_roles)
        prev = np.zeros(self.n_roles) if prev_action is None else np.asarray(prev_action, np.float64).reshape(-1)
        for r, j in self.joint_of_role.items():
            if self.mask[r] == 0:
                continue
            pos[r] = float(state.q[j]) - self.default_of_role[r]
            vel[r] = float(state.dq[j])
            act[r] = float(prev[r])
        cmd = np.zeros(3)
        if command is not None:
            c = np.asarray(command, np.float64).reshape(-1)
            cmd[: min(3, c.shape[0])] = c[:3]
        if float(np.linalg.norm(cmd)) >= MOVING_COMMAND_THRESHOLD:
            gait = np.array([math.sin(2.0 * math.pi * phase), math.cos(2.0 * math.pi * phase)])
        else:
            gait = np.zeros(2)
        blocks = {
            "joint_pos_rel": pos,
            "joint_vel": vel,
            "prev_action": act,
            "base_ang_vel": np.asarray(state.gyro, np.float64).reshape(3),
            "projected_gravity": projected_gravity(state.imu_quat),
            "velocity_commands": cmd,
            "gait_phase": gait,
            "role_mask": self.mask.astype(np.float64),
            self.morph_slot: self.morphology_desc,
        }
        obs = np.zeros(self.n_obs, dtype=np.float32)
        for name, values in blocks.items():
            start, size, scale = self.slots[name]
            if len(values) != size:
                raise ContractMismatch(f"slot {name}: built {len(values)} values, contract says {size}")
            obs[start : start + size] = values * scale
        return obs


class RoleActionMap:
    """28 role actions -> joint targets: clip(default + a*scale, soft_lo, soft_hi); masked roles held (R7)."""

    def __init__(self, contract: dict, joint_names: Sequence[str]):
        self.roles = list(contract["roles"]["canonical_order"])
        self.mask = np.asarray(contract["roles"]["mask"], dtype=np.float64)
        index = {n: i for i, n in enumerate(joint_names)}
        n = len(joint_names)
        factor = float(contract["action"]["soft_limit_factor"])
        self.q_default, self.scale, self.lo, self.hi = (np.zeros(n) for _ in range(4))
        self.joint_of_role: dict[int, int] = {}
        for j in contract["morphology"]["joints"]:
            i = index.get(j["name"])
            if i is None:
                continue
            self.q_default[i] = float(j.get("default") or 0.0)
            self.scale[i] = float(j.get("action_scale") or 0.0)
            lo, hi = (float(x) for x in j["range"])
            pad = (1.0 - factor) * 0.5 * (hi - lo)
            self.lo[i], self.hi[i] = lo + pad, hi - pad
            if j.get("role") in self.roles:
                self.joint_of_role[self.roles.index(j["role"])] = i

    def targets(self, action) -> np.ndarray:
        a = np.asarray(action, dtype=np.float64).reshape(-1)  # raw: no clip on a
        if a.shape[0] != len(self.roles):
            raise ContractMismatch(f"action has {a.shape[0]} values, the role interface wants {len(self.roles)}")
        q = self.q_default.copy()
        for r, j in self.joint_of_role.items():
            if self.mask[r] != 0:
                q[j] = min(max(self.q_default[j] + a[r] * self.scale[j], self.lo[j]), self.hi[j])
        return q


class RoleInterface:
    def __init__(self, contract: dict, joint_names: Sequence[str], gait_period_s: float = DEFAULT_GAIT_PERIOD_S):
        self.obs = RoleObs(contract, joint_names)
        self.action = RoleActionMap(contract, joint_names)
        self.n_obs, self.n_action = self.obs.n_obs, self.obs.n_roles
        if self.n_action != int(contract["action"]["n_action"]):
            raise ContractMismatch(f"roles ({self.n_action}) != action.n_action ({contract['action']['n_action']})")
        self.gait_period_s = float(gait_period_s)
        self.foreign = False
        self.trained_for: str | None = None

    def build(self, state: RoleState, prev_action, command=None, t: float = 0.0) -> np.ndarray:
        return self.obs.build_phase(state, prev_action, command, (t / self.gait_period_s) % 1.0)

    def targets(self, action) -> np.ndarray:
        return self.action.targets(action)


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def read_sidecar(policy: pathlib.Path) -> dict:
    p = policy.with_suffix(".json")
    return json.loads(p.read_text(encoding="utf-8")) if p.is_file() else {}


def sidecar_problems(policy: pathlib.Path, contract: dict, *, foreign: bool = False) -> list[str]:
    """R10/R14: empty list = loadable. ``foreign`` (R13) relaxes to the interface hash only."""
    if not policy.with_suffix(".json").is_file():
        return [f"{policy.name} has no sidecar; R10 requires one beside every onnx"]
    sc = read_sidecar(policy)
    problems = [
        f"sidecar is missing {k}"
        for k in ("interface_sha256", "morphology_sha256", "physics_sha256", "policy_sha256")
        if not sc.get(k)
    ]
    # R46: compatible only within one major; a sidecar without contract_version predates R46 and is v1.
    major, want_major = int(sc.get("contract_version", 1)), int(contract["contract_version"])
    if major != want_major:
        problems.append(f"brain is UNITE v{major} but the contract is v{want_major} (R46)")
    if sc.get("mujoco") != contract["physics"]["mujoco"]:
        problems.append(f"brain mujoco {sc.get('mujoco')} != contract {contract['physics']['mujoco']} (R17)")
    keys = ("interface_sha256",) if foreign else ("interface_sha256", "morphology_sha256", "physics_sha256")
    for k in keys:
        want, got = contract["hashes"][k], sc.get(k)
        if got and got != want:
            problems.append(f"sidecar {k} = {got[:16]}... but contract has {want[:16]}...")
    if sc.get("policy_sha256") and sc["policy_sha256"] != sha256_file(policy):
        problems.append("policy_sha256 does not match the onnx")
    if int(sc.get("n_obs", -1)) != int(contract["observation"]["n_obs"]):
        problems.append(f"sidecar n_obs {sc.get('n_obs')} != contract {contract['observation']['n_obs']}")
    if int(sc.get("n_action", -1)) != int(contract["action"]["n_action"]):
        problems.append(f"sidecar n_action {sc.get('n_action')} != contract {contract['action']['n_action']}")
    return problems


def for_policy(nn, joint_names: Sequence[str], contract: dict) -> RoleInterface:
    """Interface for a conforming ONNX, or raise ContractMismatch: this path never degrades (R14)."""
    want = (int(contract["observation"]["n_obs"]), int(contract["action"]["n_action"]))
    if (int(nn.num_obs), int(nn.num_actions)) != want:
        raise ContractMismatch(f"policy io {nn.num_obs}->{nn.num_actions} is not the role interface {want}")
    path = pathlib.Path(nn.path)
    sc = read_sidecar(path)
    foreign = bool(sc.get("creature")) and sc.get("creature") != contract["creature"]
    problems = sidecar_problems(path, contract, foreign=foreign)
    if problems:
        raise ContractMismatch("policy incompatible: " + "; ".join(problems))
    iface = RoleInterface(contract, joint_names, float(sc.get("gait_period_s") or DEFAULT_GAIT_PERIOD_S))
    iface.foreign, iface.trained_for = foreign, sc.get("creature")
    return iface


class Onnx:
    def __init__(self, path: pathlib.Path):
        import onnxruntime as ort

        self.path = path
        self.session = ort.InferenceSession(str(path), providers=["CPUExecutionProvider"])
        self.input_name = self.session.get_inputs()[0].name
        self.num_obs = int(self.session.get_inputs()[0].shape[-1])
        self.num_actions = int(self.session.get_outputs()[0].shape[-1])

    def act(self, obs) -> np.ndarray:
        out = self.session.run(None, {self.input_name: np.asarray(obs, np.float32).reshape(1, -1)})[0]
        return np.asarray(out, np.float32).reshape(-1)


# ---------------------------------------------------------------- the host scene (PoSumo's dohyo)


def _asset_value(path: pathlib.Path, key: str) -> tuple[float, str]:
    """``key: value`` from a Unity YAML asset, with ``file:line`` evidence."""
    for n, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        s = line.strip()
        if s.startswith(f"{key}:"):
            return float(s.split(":", 1)[1]), f"{path.relative_to(ROOT).as_posix()}:{n}"
    raise SystemExit(f"{key} not found in {path}")


def dohyo() -> dict:
    """The game's ring, from the tuning the referees apply at startup (Systems_GameMatchManager.cs:577-581)."""
    keys = {
        "ring_half_width_m": (GAME_TUNING, "ringHalfWidth"),
        "clay_friction": (GAME_TUNING, "surfaceFriction"),
        "tawara_band_width_m": (GAME_TUNING, "tawaraBandWidth"),
        "tawara_friction": (GAME_TUNING, "tawaraFriction"),
        "tawara_height_m": (GAME_TUNING, "tawaraHeight"),
        "platform_drop_m": (SUMO_SCENE, "platformDrop"),
    }
    out, evidence = {}, {}
    for k, (path, key) in keys.items():
        out[k], evidence[k] = _asset_value(path, key)
    out["evidence"] = evidence
    return out


def host_xml(contract: dict, creature: pathlib.Path, ring: dict) -> str:
    """Dohyo + arena floor, the creature by path, the contract's <option>, and a home keyframe.

    The clay is the ``floor`` geom (R2/R3). It has priority 2 over the creature's priority-1 collision geoms,
    so the game's clay friction and a condim-3 contact actually apply (equal priority would take the max,
    i.e. the foot's 1.0). The game is a 2D sagittal strip; the ring is made square in plan here.
    """
    o = contract["physics"]["option"]
    joints = {j["name"]: j for j in contract["morphology"]["joints"]}
    root_z = float(contract["morphology"]["bodies"][contract["morphology"]["root_body"]]["pos"][2])
    key = []
    for n in contract["morphology"]["qpos_names"]:
        if n.endswith("[0]"):
            key.append(SPAWN_XY[0])
        elif n.endswith("[1]"):
            key.append(SPAWN_XY[1])
        elif n.endswith("[2]"):
            key.append(root_z)  # clay top is z = 0
        elif n.endswith("[3]"):
            key.append(1.0)
        elif n[-3:] in ("[4]", "[5]", "[6]"):
            key.append(0.0)
        else:
            key.append(float(joints[n].get("default") or 0.0))
    h, drop = ring["ring_half_width_m"], ring["platform_drop_m"]
    bw, bh, mu_t = ring["tawara_band_width_m"], ring["tawara_height_m"], ring["tawara_friction"]
    c = h - bw / 2  # tawara band centre line, inside the ring edge
    tawara = "\n".join(
        f'    <geom name="tawara_{i}" type="box" pos="{x:g} {y:g} {bh / 2:g}" size="{sx:g} {sy:g} {bh / 2:g}" '
        f'friction="{mu_t:g} 0.005 0.0001" condim="3" priority="2" rgba="0.75 0.65 0.4 1"/>'
        for i, (x, y, sx, sy) in enumerate(
            ((c, 0, bw / 2, h), (-c, 0, bw / 2, h), (0, c, h, bw / 2), (0, -c, h, bw / 2))
        )
    )
    return f"""<mujoco model="posumo_dohyo_with_{CREATURE}">
  <compiler angle="radian" autolimits="true" meshdir="{CREATURE_DIR.as_posix()}"/>
  <include file="{creature.as_posix()}"/>
  <option timestep="{o["timestep"]:g}" integrator="{INTEGRATORS[int(o["integrator"])]}" cone="{CONES[int(o["cone"])]}"
    solver="{SOLVERS[int(o["solver"])]}" jacobian="{JACOBIANS[int(o["jacobian"])]}" iterations="{int(o["iterations"])}"
    ls_iterations="{int(o["ls_iterations"])}" impratio="{o["impratio"]:g}" tolerance="{o["tolerance"]:g}"
    gravity="{" ".join(f"{g:g}" for g in o["gravity"])}"/>
  <worldbody>
    <light name="key" pos="0 0 4" dir="0 0 -1" directional="true"/>
    <geom name="arena_floor" type="plane" pos="0 0 {-drop:g}" size="0 0 0.05" condim="3" rgba="0.2 0.15 0.1 1"/>
    <geom name="floor" type="box" pos="0 0 {-drop / 2:g}" size="{h:g} {h:g} {drop / 2:g}"
      friction="{ring["clay_friction"]:g} 0.005 0.0001" condim="3" priority="2" rgba="0.72 0.55 0.38 1"/>
{tawara}
  </worldbody>
  <keyframe><key name="home" qpos="{" ".join(f"{v:.6g}" for v in key)}"/></keyframe>
</mujoco>
"""


def assert_physics(m, contract: dict) -> dict:
    """R15: the contract's solver settings survived the include."""
    o = contract["physics"]["option"]
    got = {
        "timestep": m.opt.timestep,
        "integrator": int(m.opt.integrator),
        "cone": int(m.opt.cone),
        "solver": int(m.opt.solver),
        "jacobian": int(m.opt.jacobian),
        "iterations": int(m.opt.iterations),
        "ls_iterations": int(m.opt.ls_iterations),
        "impratio": m.opt.impratio,
        "tolerance": m.opt.tolerance,
        "gravity": [float(g) for g in m.opt.gravity],
    }
    for k, v in got.items():
        want = o[k]
        bad = (v != [float(x) for x in want]) if isinstance(v, list) else abs(float(v) - float(want)) > 1e-12
        if bad:
            raise SystemExit(f"R15: model {k} = {v}, contract says {want}")
    dt, dec = float(contract["physics"]["control_dt"]), int(contract["physics"]["decimation"])
    if abs(m.opt.timestep * dec - dt) > 1e-12:
        raise SystemExit(f"R19: timestep {m.opt.timestep} x decimation {dec} != control_dt {dt}")
    return got


# ---------------------------------------------------------------- run / replay / verify


def build_scene(c: dict):
    """Compile the dohyo + R1, assert the contract physics (R15). Needs no brain."""
    import mujoco

    with tempfile.TemporaryDirectory() as td:
        xml = pathlib.Path(td) / "host.xml"
        xml.write_text(host_xml(c, CREATURE_DIR / "creature.xml", dohyo()), encoding="utf-8")
        m = mujoco.MjModel.from_xml_path(str(xml))
    check_mujoco(mujoco.__version__, c)
    opt = assert_physics(m, c)
    act_ids = np.array(
        [mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_ACTUATOR, j["actuator"]) for j in c["morphology"]["joints"]]
    )
    if (act_ids < 0).any():
        raise SystemExit("an actuator named in the contract is missing from the compiled model")
    floor = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_GEOM, "floor")
    root_body = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_BODY, c["morphology"]["root_body"])
    info = {
        "mujoco": mujoco.__version__,
        "option_asserted": opt,
        "floor": {
            "friction": [float(x) for x in m.geom_friction[floor]],
            "condim": int(m.geom_condim[floor]),
            "priority": int(m.geom_priority[floor]),
            "solref": [float(x) for x in m.geom_solref[floor]],
            "solimp": [float(x) for x in m.geom_solimp[floor]],
        },
        "creature_mass_kg": round(float(m.body_subtreemass[root_body]), 3),
    }
    return m, act_ids, info


def run(policy: pathlib.Path, seconds: float, c: dict, m, act_ids) -> dict:
    import mujoco

    names = [j["name"] for j in c["morphology"]["joints"]]
    nn = Onnx(policy)
    iface = for_policy(nn, names, c)  # R14: raises on any sidecar mismatch, before a single step
    d = mujoco.MjData(m)
    mujoco.mj_resetDataKeyframe(m, d, 0)
    mujoco.mj_forward(m, d)
    qadr = np.array([m.jnt_qposadr[mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_JOINT, n)] for n in names])
    vadr = np.array([m.jnt_dofadr[mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_JOINT, n)] for n in names])
    fj = mujoco.mj_name2id(m, mujoco.mjtObj.mjOBJ_JOINT, "floating_base_joint")
    rq, rv = int(m.jnt_qposadr[fj]), int(m.jnt_dofadr[fj])
    dec, dt = int(c["physics"]["decimation"]), float(c["physics"]["control_dt"])
    home_z = float(d.qpos[rq + 2])
    xy0 = d.qpos[rq : rq + 2].copy()
    prev = np.zeros(iface.n_action, np.float32)
    cmd = (0.0, 0.0, 0.0)
    falls, fallen, worst_tilt = 0, False, 0.0
    steps, every = int(round(seconds / dt)), int(round(PUSH_EVERY_S / dt))
    for k in range(steps):
        if k > 0 and k % every == 0:
            dv = PUSHES[(k // every - 1) % len(PUSHES)]
            d.qvel[rv] += dv[0]
            d.qvel[rv + 1] += dv[1]
        state = RoleState.from_mjdata(d, qadr, vadr, rq, rv)
        a = nn.act(iface.build(state, prev, cmd, k * dt))
        d.ctrl[act_ids] = iface.targets(a)
        for _ in range(dec):
            mujoco.mj_step(m, d)
        prev = a
        g = projected_gravity(d.qpos[rq + 3 : rq + 7])
        worst_tilt = max(worst_tilt, float(np.degrees(np.arccos(np.clip(-g[2], -1, 1)))))
        down = d.qpos[rq + 2] < 0.55 * home_z or abs(g[2]) < 0.3
        if down and not fallen:
            falls += 1
        fallen = bool(down)
    return {
        "trained_for": iface.trained_for,
        "foreign": iface.foreign,
        "gait_period_s": iface.gait_period_s,
        "seconds": seconds,
        "pushes_mps": [list(p) for p in PUSHES],
        "falls": falls,
        "standing_at_end": not fallen,
        "height_start_end": [round(home_z, 3), round(float(d.qpos[rq + 2]), 3)],
        "worst_tilt_deg": round(worst_tilt, 2),
        "drift_m": round(float(np.linalg.norm(d.qpos[rq : rq + 2] - xy0)), 3),
    }


def replay(policy: pathlib.Path, trace: pathlib.Path, c: dict) -> dict:
    """Same sensor stream -> same 131 floats -> same 28 actions, in this app's code.

    The observation half needs no brain and always runs. The action half runs the ONNX, so it runs only
    when the sidecar passes R14; otherwise ``max_action_diff`` is None and the refusal is recorded.
    """
    z = np.load(trace)
    names = [str(n) for n in z["joint_names"]]
    sc = read_sidecar(policy)
    iface = RoleInterface(c, names, float(sc.get("gait_period_s") or DEFAULT_GAIT_PERIOD_S))
    nn, refused = Onnx(policy), None
    try:
        for_policy(nn, names, c)
    except ContractMismatch as exc:
        nn, refused = None, str(exc)
    cmd = z["cmd"] if "cmd" in z.files else np.zeros((z["obs"].shape[0], 3))
    obs_err, act_err = 0.0, (0.0 if nn is not None else None)
    for i in range(z["obs"].shape[0]):
        s = RoleState(q=z["q"][i], dq=z["dq"][i], imu_quat=z["quat"][i], gyro=z["gyro"][i])
        obs = iface.build(s, z["prev"][i], cmd[i], float(z["t"][i]))
        obs_err = max(obs_err, float(np.abs(obs - z["obs"][i]).max()))
        if nn is not None:
            act_err = max(act_err, float(np.abs(nn.act(obs) - z["act"][i]).max()))
    out = {
        "trace": str(trace),
        "replayed_steps": int(z["obs"].shape[0]),
        "max_obs_diff": obs_err,
        "max_action_diff": act_err,
        "obs_identical_to_1e-5": obs_err <= 1e-5,
        "identical_to_1e-5": bool(obs_err <= 1e-5 and act_err is not None and act_err <= 1e-5),
    }
    if refused:
        out["actions_not_replayed"] = f"R14 refusal, ONNX not run: {refused}"
    return out


def golden_check(contract: dict | None = None) -> dict:
    """Reproduce the creature's golden_role_obs.npz with this module's builder (R12)."""
    c = contract if contract is not None else load_r1_contract()
    z = np.load(CREATURE_DIR / "golden_role_obs.npz")
    if str(z["interface_sha256_16"][0]) != c["hashes"]["interface_sha256_16"]:
        raise ContractMismatch("golden was written against a different interface")
    names = [j["name"] for j in c["morphology"]["joints"]]
    b = RoleObs(c, names)
    worst = 0.0
    for i in range(z["obs"].shape[0]):
        jp, jv = json.loads(z["joint_pos_json"][i]), json.loads(z["joint_vel_json"][i])
        s = RoleState(
            q=np.array([jp.get(n, 0.0) for n in names]),
            dq=np.array([jv.get(n, 0.0) for n in names]),
            imu_quat=z["pelvis_quat"][i],
            gyro=z["pelvis_angvel"][i],
        )
        got = b.build_phase(s, z["prev_action"][i], z["command"][i], float(z["gait_phase"][i]))
        worst = max(worst, float(np.abs(got - z["obs"][i]).max()))
    return {"samples": int(z["obs"].shape[0]), "max_diff": worst, "within_1e-5": worst <= 1e-5}


def verify_portable(policy: pathlib.Path) -> dict:
    r = subprocess.run(
        [sys.executable, str(VERIFY), str(policy), "--creature", CREATURE, "--verify-sidecar", "--require-portable"],
        capture_output=True,
        text=True,
    )
    lines = [ln[:400] for ln in (r.stdout + r.stderr).strip().splitlines()]
    return {"exit": r.returncode, "output": lines[-8:]}


def main() -> int:
    ap = argparse.ArgumentParser(description="Drive the UNITE R1 on PoSumo's dohyo with an unchanged brain")
    ap.add_argument("--policy", required=True, type=pathlib.Path)
    ap.add_argument("--seconds", type=float, default=30.0)
    ap.add_argument("--replay", type=pathlib.Path, help="trace.npz recorded by another app")
    ap.add_argument("--json", type=pathlib.Path)
    a = ap.parse_args()
    policy = a.policy.resolve()
    c = load_r1_contract()
    sc = read_sidecar(policy)
    m, act_ids, scene = build_scene(c)
    res: dict = {
        "app": "PoSumo",
        "runtime": "scripts/r1_guest.py (RoleObs, RoleActionMap, for_policy) + mujoco",
        "scene": "minimal MuJoCo dohyo built from GameTuning.asset (PoSumo is Physics2D, no MJCF) + UNITE "
        f"{CREATURE} creature",
        "dohyo": dohyo(),
        **scene,
        "policy": str(policy),
        "policy_sha256": sha256_file(policy),
        "contract_version": int(c["contract_version"]),
        "contract_mujoco": c["physics"]["mujoco"],
        "sidecar": {
            k: sc.get(k)
            for k in (
                "creature",
                "contract_version",
                "mujoco",
                "interface_sha256",
                "morphology_sha256",
                "physics_sha256",
            )
        },
        "contract": {k: c["hashes"][k] for k in ("interface_sha256", "morphology_sha256", "physics_sha256")},
        "golden_role_obs": golden_check(c),
    }
    ok = False
    try:
        res.update(run(policy, a.seconds, c, m, act_ids))
        ok = res["golden_role_obs"]["within_1e-5"] and res["falls"] == 0
    except ContractMismatch as exc:
        res["refused"] = f"R14 policy incompatible, not run: {exc}"
        print(f"REFUSED (R14): {exc}")
    if a.replay:
        res["replay"] = replay(policy, a.replay.resolve(), c)
        ok = ok and res["replay"]["identical_to_1e-5"]
    res["verify_portable"] = verify_portable(policy)
    print(json.dumps(res, indent=2))
    if a.json:
        a.json.parent.mkdir(parents=True, exist_ok=True)
        a.json.write_text(json.dumps(res, indent=2) + "\n", encoding="utf-8")
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
