"""The incremental asset naming check must not force renames of existing assets."""

import subprocess

import naming_audit


def git(root, *args):
    return subprocess.run(
        ["git", "-c", "user.name=Test", "-c", "user.email=test@example.invalid", *args],
        cwd=root,
        check=True,
        capture_output=True,
        text=True,
    ).stdout.strip()


def test_added_asset_names_only(tmp_path, monkeypatch):
    git(tmp_path, "init", "-q")
    asset_dir = tmp_path / "Assets" / "_Project"
    asset_dir.mkdir(parents=True)
    (asset_dir / "old material.mat").write_text("legacy", encoding="utf-8")
    git(tmp_path, "add", ".")
    git(tmp_path, "commit", "-qm", "baseline")
    baseline = git(tmp_path, "rev-parse", "HEAD")

    for name in ("MAT_Ring.mat", "VFX_Dust.vfx", "Ring.prefab", "bad material.mat", "bad_prefab.prefab"):
        (asset_dir / name).write_text(name, encoding="utf-8")
    git(tmp_path, "add", ".")
    git(tmp_path, "commit", "-qm", "add assets")

    monkeypatch.setattr(naming_audit, "ROOT", tmp_path)
    naming_audit.violations.clear()
    naming_audit.audit_added_assets(baseline)
    assert len(naming_audit.violations) == 2
    assert any("bad material.mat" in finding for finding in naming_audit.violations)
    assert any("bad_prefab.prefab" in finding for finding in naming_audit.violations)
    naming_audit.violations.clear()


def test_renamed_legacy_asset_is_not_new(tmp_path, monkeypatch):
    git(tmp_path, "init", "-q")
    asset_dir = tmp_path / "Assets" / "_Project"
    asset_dir.mkdir(parents=True)
    (asset_dir / "legacy.mat").write_text("unchanged", encoding="utf-8")
    git(tmp_path, "add", ".")
    git(tmp_path, "commit", "-qm", "baseline")
    baseline = git(tmp_path, "rev-parse", "HEAD")
    git(tmp_path, "mv", "Assets/_Project/legacy.mat", "Assets/_Project/legacy renamed.mat")
    git(tmp_path, "commit", "-qm", "move legacy asset")

    monkeypatch.setattr(naming_audit, "ROOT", tmp_path)
    naming_audit.violations.clear()
    naming_audit.audit_added_assets(baseline)
    assert not naming_audit.violations
