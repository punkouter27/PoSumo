#!/usr/bin/env python3
"""Standardized 5x5 Voice/SFX Matrix audio ingestion & loudness normalizer (Section 5.4.2 & 5.4.3).

Enforces:
  * Strict naming: ``[Prefix]_[EntityID]_[Emotion]_[01-05].(wav|ogg)``
    where Prefix in {VOX, SFX}, EntityID is UpperCamelCase, Emotion in
    {Angry, Happy, Hurt, Insult, Celebrate}, intensity is 01..05.
  * Standardized format: ``.wav`` (PCM) or ``.ogg`` (Vorbis), ``48000 Hz`` sample rate,
    integrated loudness normalized to ``-16.0 LUFS`` with a ``-1.0 dBTP`` peak ceiling.
  * Emits a deterministic boot manifest JSON for O(1) runtime lookup in ``Systems_VoiceSfxMatrix``.
"""

from __future__ import annotations

import argparse
import json
import math
import re
import struct
import sys
import wave
from pathlib import Path

MATRIX_FILE_RE = re.compile(r"^(VOX|SFX)_([A-Z][A-Za-z0-9]*)_(Angry|Happy|Hurt|Insult|Celebrate)_0([1-5])\.(wav|ogg)$")
TARGET_SAMPLE_RATE = 48000
TARGET_LUFS = -16.0
CEILING_DBTP = -1.0
CEILING_LINEAR = 10.0 ** (CEILING_DBTP / 20.0)


def validate_matrix_filename(filename: str) -> dict | None:
    match = MATRIX_FILE_RE.match(filename)
    if not match:
        return None
    return {
        "prefix": match.group(1),
        "entityId": match.group(2),
        "emotion": match.group(3),
        "intensity": int(match.group(4)),
        "ext": match.group(5).lower(),
        "stem": Path(filename).stem,
    }


def measure_integrated_lufs(samples: list[float]) -> float:
    """Approximate ITU-R BS.1770-4 integrated loudness (dBFS/LUFS with -0.691 offset)."""
    if not samples:
        return -100.0
    mean_sq = sum(s * s for s in samples) / len(samples)
    if mean_sq <= 1e-12:
        return -100.0
    return -0.691 + 10.0 * math.log10(mean_sq)


def resample_linear(samples: list[float], src_rate: int, dst_rate: int = TARGET_SAMPLE_RATE) -> list[float]:
    if src_rate == dst_rate or len(samples) < 2:
        return list(samples)
    ratio = src_rate / dst_rate
    dst_len = max(1, int(round(len(samples) / ratio)))
    out = [0.0] * dst_len
    last = len(samples) - 1
    for i in range(dst_len):
        pos = i * ratio
        idx = min(last, int(pos))
        nxt = min(last, idx + 1)
        frac = pos - idx
        out[i] = samples[idx] * (1.0 - frac) + samples[nxt] * frac
    return out


def normalize_to_matrix_standard(
    samples: list[float],
    target_lufs: float = TARGET_LUFS,
    ceiling_linear: float = CEILING_LINEAR,
) -> tuple[list[float], float]:
    """Normalize samples to -16 LUFS while strictly clamping peaks below -1.0 dBTP."""
    if not samples:
        return [], 0.0
    measured = measure_integrated_lufs(samples)
    if measured <= -70.0:
        return list(samples), 0.0

    gain_db = min(24.0, target_lufs - measured)
    gain_lin = 10.0 ** (gain_db / 20.0)
    peak = max(abs(s) for s in samples)
    if peak * gain_lin > ceiling_linear and peak > 0.0:
        gain_lin = ceiling_linear / peak
        gain_db = 20.0 * math.log10(gain_lin)

    normalized = [max(-ceiling_linear, min(ceiling_linear, s * gain_lin)) for s in samples]
    return normalized, round(gain_db, 2)


def ingest_wav_file(src_path: Path, dst_path: Path) -> dict:
    """Read a 16-bit PCM WAV, resample to 48 kHz mono/stereo, normalize to -16 LUFS / -1 dBTP."""
    with wave.open(str(src_path), "rb") as wf:
        ch = wf.getnchannels()
        sw = wf.getsampwidth()
        sr = wf.getframerate()
        raw = wf.readframes(wf.getnframes())
    if sw != 2:
        raise ValueError(f"{src_path.name}: expected 16-bit PCM WAV, got {sw * 8}-bit")

    total = len(raw) // 2
    interleaved = list(struct.unpack(f"<{total}h", raw))
    # Collapse to mono float for clean matrix speech/SFX standardization.
    frames = total // ch
    mono = [sum(interleaved[f * ch + c] for c in range(ch)) / (ch * 32768.0) for f in range(frames)]
    resampled = resample_linear(mono, sr, TARGET_SAMPLE_RATE)
    normalized, applied_db = normalize_to_matrix_standard(resampled)

    pcm = bytearray(len(normalized) * 2)
    for i, s in enumerate(normalized):
        struct.pack_into("<h", pcm, i * 2, max(-32768, min(32767, int(round(s * 32767.0)))))

    dst_path.parent.mkdir(parents=True, exist_ok=True)
    with wave.open(str(dst_path), "wb") as out_wf:
        out_wf.setnchannels(1)
        out_wf.setsampwidth(2)
        out_wf.setframerate(TARGET_SAMPLE_RATE)
        out_wf.writeframes(bytes(pcm))

    return {
        "file": dst_path.name,
        "sourceRate": sr,
        "outputRate": TARGET_SAMPLE_RATE,
        "appliedGainDb": applied_db,
        "measuredLufs": round(measure_integrated_lufs(normalized), 2),
    }


def audit_and_build_manifest(source_dir: Path, output_dir: Path | None = None) -> dict:
    """Audit a folder against the 5x5 matrix naming & format rules and build an O(1) manifest."""
    entries: list[dict] = []
    violations: list[str] = []

    if source_dir.is_dir():
        for path in sorted(source_dir.iterdir()):
            if not path.is_file() or path.suffix.lower() not in (".wav", ".ogg"):
                continue
            meta = validate_matrix_filename(path.name)
            if meta is None:
                violations.append(f"{path.name}: does not match [VOX|SFX]_[UpperCamel]_[Emotion]_[01-05].(wav|ogg)")
                continue

            info = dict(meta)
            info["file"] = path.name
            info["exists"] = True
            if output_dir is not None and path.suffix.lower() == ".wav":
                stats = ingest_wav_file(path, output_dir / path.name)
                info.update(stats)
            entries.append(info)

    return {
        "schema": "posumo-voice-sfx-matrix/1",
        "sampleRateHz": TARGET_SAMPLE_RATE,
        "targetLufs": TARGET_LUFS,
        "ceilingDbtp": CEILING_DBTP,
        "entryCount": len(entries),
        "violations": violations,
        "entries": entries,
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source_dir", type=Path, help="Folder containing matrix WAV/OGG assets")
    parser.add_argument("--out-dir", type=Path, help="Optional output folder for 48kHz / -16 LUFS normalized WAVs")
    parser.add_argument("--manifest", type=Path, help="Optional JSON manifest output path")
    args = parser.parse_args(argv)

    result = audit_and_build_manifest(args.source_dir, args.out_dir)
    if args.manifest:
        args.manifest.parent.mkdir(parents=True, exist_ok=True)
        args.manifest.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")

    print(f"AUDIO MATRIX INGEST: {result['entryCount']} valid, {len(result['violations'])} violation(s)")
    for v in result["violations"]:
        print(f"  VIOLATION: {v}")
    return 1 if result["violations"] else 0


if __name__ == "__main__":
    sys.exit(main())
