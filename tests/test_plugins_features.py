"""Unit tests for the PoSumo plugins & automation pipelines (items #16, #17, #20)."""

from __future__ import annotations

import json
import wave
from pathlib import Path

import analytics_dashboard
import audio_matrix_ingest
import generate_side_profiles
import generate_voice_bank
import optuna_reward_sweep


def test_voice_bank_generator_writes_valid_wav_and_updates_manifest(tmp_path: Path) -> None:
    manifest = {
        "schema": "po-voice-manifest/1",
        "characters": [
            {
                "id": "matt",
                "name": "MATT",
                "voice": {"pitchHz": 115, "formantScale": 1.02, "breath": 0.3, "rasp": 0.25, "tempo": 1.0},
                "clips": {
                    "angry": [{"level": 1, "file": "matt/angry-1.wav", "exists": False}],
                    "celebrate": [{"level": 5, "file": "matt/celebrate-5.wav", "exists": False}],
                },
            }
        ],
    }
    (tmp_path / "voices.json").write_text(json.dumps(manifest), encoding="utf-8")

    summary = generate_voice_bank.generate_missing_voices(tmp_path, fighter_filter="matt", dry_run=False)
    assert summary["missingFound"] == 2
    assert summary["writtenCount"] == 2

    wav_path = tmp_path / "matt" / "angry-1.wav"
    assert wav_path.is_file()
    with wave.open(str(wav_path), "rb") as wf:
        assert wf.getnchannels() == 1
        assert wf.getsampwidth() == 2
        assert wf.getnframes() > 1000

    updated = json.loads((tmp_path / "voices.json").read_text(encoding="utf-8"))
    assert updated["characters"][0]["clips"]["angry"][0]["exists"] is True


def test_side_profile_generator_creates_naming_compliant_moods(tmp_path: Path) -> None:
    png_bytes = generate_side_profiles.encode_minimal_rgba_png(8, 8, bytes([200, 150, 120, 255] * 64))
    (tmp_path / "Matt_Neutral.png").write_bytes(png_bytes)

    summary = generate_side_profiles.audit_and_generate_faces(tmp_path, levels=(1, 5), fighter_filter="Matt")
    assert summary["fightersFound"] == 1
    assert summary["writtenCount"] == 10
    assert (tmp_path / "Matt_Celebrate_5.png").read_bytes().startswith(b"\x89PNG\r\n\x1a\n")


def test_optuna_reward_sweep_returns_valid_params_and_yaml() -> None:
    result = optuna_reward_sweep.run_sweep(n_trials=8, seed=7)
    assert result["trials"] == 8
    assert result["bestScore"] > 0.0
    assert set(result["bestParams"]) == set(optuna_reward_sweep.DEFAULT_SPACE)

    yaml_text = optuna_reward_sweep.render_env_params_yaml(result["bestParams"])
    assert "environment_parameters:" in yaml_text
    assert "slip_penalty:" in yaml_text


def test_analytics_dashboard_summarizes_bouts_and_renders_html(tmp_path: Path) -> None:
    csv_path = tmp_path / "bouts_test.csv"
    csv_path.write_text(
        "bout,fighterA,fighterB,winner,technique,seconds\n"
        "1,Matt,Kim,Matt,Oshidashi,6.5\n"
        "2,Matt,Kim,Kim,Yorikiri,9.5\n"
        "3,Matt,Nick,Matt,Oshidashi,4.0\n",
        encoding="utf-8",
    )
    bouts = analytics_dashboard.load_bouts(tmp_path)
    summary = analytics_dashboard.summarize_bouts(bouts)
    assert summary["totalBouts"] == 3
    assert summary["techniques"]["Oshidashi"] == 2
    assert analytics_dashboard.estimate_training_eta_minutes(1_000_000, 400_000, 1000.0) == 10.0

    html_doc = analytics_dashboard.render_html_dashboard(summary, eta_minutes=10.0)
    assert "PoSumo Analytics Dashboard" in html_doc
    assert "Oshidashi" in html_doc


def test_audio_matrix_ingest_validates_naming_and_normalizes_48khz(tmp_path: Path) -> None:
    assert audio_matrix_ingest.validate_matrix_filename("VOX_Matt_Celebrate_05.wav") is not None
    assert audio_matrix_ingest.validate_matrix_filename("SFX_Dohyo_Hurt_02.ogg") is not None
    assert audio_matrix_ingest.validate_matrix_filename("BAD_matt_Celebrate_5.wav") is None

    src_dir = tmp_path / "src"
    out_dir = tmp_path / "out"
    src_dir.mkdir()
    pcm = generate_voice_bank.synthesize_glottal_wav_bytes(130.0, 1.0, "celebrate", 5, sample_rate=22050)
    generate_voice_bank.write_wav(src_dir / "VOX_Matt_Celebrate_05.wav", pcm, sample_rate=22050)

    manifest = audio_matrix_ingest.audit_and_build_manifest(src_dir, out_dir)
    assert manifest["entryCount"] == 1
    assert not manifest["violations"]
    out_wav = out_dir / "VOX_Matt_Celebrate_05.wav"
    assert out_wav.is_file()
    with wave.open(str(out_wav), "rb") as wf:
        assert wf.getframerate() == 48000
        assert wf.getnchannels() == 1
