"""scripts/r1_guest.py: the R1 role interface reproduces the UNITE golden and refuses a mismatched sidecar (R12/R14).

Skips on a checkout without numpy or without ``PoPunkouterSoftware/docs/unite`` beside this repo (CI, a fresh clone).
"""

import hashlib
import json

import pytest

np = pytest.importorskip("numpy")
r1_guest = pytest.importorskip("r1_guest")

pytestmark = pytest.mark.skipif(
    not (r1_guest.CREATURE_DIR / "contract.json").is_file(), reason="UNITE contract not present beside this repo"
)


def test_golden_role_obs_reproduced():
    res = r1_guest.golden_check()
    assert res["samples"] > 0
    assert res["within_1e-5"], res


class _FakeNet:
    def __init__(self, path, n_obs=131, n_act=28):
        self.path, self.num_obs, self.num_actions = path, n_obs, n_act


def _policy_with_sidecar(tmp_path, contract, **overrides):
    onnx = tmp_path / "policy.onnx"
    onnx.write_bytes(b"not a real network")
    sc = {
        "creature": contract["creature"],
        "n_obs": contract["observation"]["n_obs"],
        "n_action": contract["action"]["n_action"],
        "policy_sha256": hashlib.sha256(onnx.read_bytes()).hexdigest(),
        "contract_version": contract["contract_version"],
        "mujoco": contract["physics"]["mujoco"],
        **{k: contract["hashes"][k] for k in ("interface_sha256", "morphology_sha256", "physics_sha256")},
    }
    sc.update(overrides)
    (tmp_path / "policy.json").write_text(json.dumps(sc), encoding="utf-8")
    return onnx


def test_matching_sidecar_loads(tmp_path):
    c = r1_guest.load_r1_contract()
    names = [j["name"] for j in c["morphology"]["joints"]]
    iface = r1_guest.for_policy(_FakeNet(_policy_with_sidecar(tmp_path, c)), names, c)
    assert (iface.n_obs, iface.n_action) == (131, 28)
    assert not iface.foreign


@pytest.mark.parametrize("key", ["interface_sha256", "morphology_sha256", "physics_sha256"])
def test_corrupt_sidecar_hash_is_refused(tmp_path, key):
    c = r1_guest.load_r1_contract()
    names = [j["name"] for j in c["morphology"]["joints"]]
    onnx = _policy_with_sidecar(tmp_path, c, **{key: "0" * 64})
    with pytest.raises(r1_guest.ContractMismatch):
        r1_guest.for_policy(_FakeNet(onnx), names, c)


def test_action_map_holds_masked_roles_and_clips_to_soft_limits():
    c = r1_guest.load_r1_contract()
    names = [j["name"] for j in c["morphology"]["joints"]]
    amap = r1_guest.RoleActionMap(c, names)
    assert np.allclose(amap.targets(np.zeros(28)), amap.q_default)
    q = amap.targets(np.full(28, 1e3))
    assert np.all(q <= amap.hi + 1e-12)


def test_contract_is_the_v3_mujoco_4_1_pin():
    c = r1_guest.load_r1_contract()
    assert (c["contract_version"], c["physics"]["mujoco"]) == (r1_guest.CONTRACT_MAJOR, r1_guest.MUJOCO_PIN)


def test_brain_from_an_older_contract_or_mujoco_is_refused(tmp_path):
    c = r1_guest.load_r1_contract()
    names = [j["name"] for j in c["morphology"]["joints"]]
    onnx = _policy_with_sidecar(tmp_path, c, contract_version=2, mujoco="4.0.0")
    with pytest.raises(r1_guest.ContractMismatch, match=r"UNITE v2 .*R46.*mujoco 4\.0\.0"):
        r1_guest.for_policy(_FakeNet(onnx), names, c)
