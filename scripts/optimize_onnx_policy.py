"""Policy distillation (3x512 -> 2x192) & FP16/INT8 ONNX quantization (#17).

Audits shipped ONNX fighter policies under Assets/_Project/RL_Models/, computes
exact MLP parameter/memory budgets, generates compact 2x192 distilled student
ML-Agents YAML configs, and optionally quantizes ONNX models to FP16 or dynamic
INT8 when `onnx`/`onnxruntime` are available in the active Python environment.
"""

from __future__ import annotations

import argparse
import json
import sys
from dataclasses import asdict, dataclass
from pathlib import Path

import yaml

ROOT = Path(__file__).resolve().parent.parent


@dataclass
class PolicySizeReport:
    fighter: str
    path: str
    current_bytes: int
    teacher_params: int
    student_params: int
    estimated_student_fp32_bytes: int
    estimated_student_fp16_bytes: int
    estimated_student_int8_bytes: int
    estimated_savings_pct: float


def count_mlp_params(obs_dim: int, hidden_units: int, num_layers: int, action_dim: int) -> int:
    """Counts dense actor+critic MLP parameters for a standard ML-Agents PPO policy."""
    if num_layers <= 0:
        return (obs_dim + 1) * action_dim
    # Shared/actor encoder + mean output head + value head
    params = (obs_dim + 1) * hidden_units
    for _ in range(num_layers - 1):
        params += (hidden_units + 1) * hidden_units
    actor_head = (hidden_units + 1) * action_dim + action_dim  # mean + log_std
    critic_head = (hidden_units + 1) * 1
    return params + actor_head + critic_head


def audit_policy_file(
    onnx_path: Path,
    obs_dim: int = 53,
    action_dim: int = 14,
    teacher_hidden: int = 512,
    teacher_layers: int = 3,
    student_hidden: int = 192,
    student_layers: int = 2,
) -> PolicySizeReport:
    current_bytes = onnx_path.stat().st_size if onnx_path.exists() else 0
    teacher_params = count_mlp_params(obs_dim, teacher_hidden, teacher_layers, action_dim)
    student_params = count_mlp_params(obs_dim, student_hidden, student_layers, action_dim)

    overhead = 12 * 1024  # ONNX graph metadata + normalizer buffers
    est_fp32 = student_params * 4 + overhead
    est_fp16 = student_params * 2 + overhead
    est_int8 = student_params * 1 + overhead
    base = max(current_bytes, teacher_params * 4 + overhead)
    savings = max(0.0, (1.0 - (est_fp16 / base)) * 100.0)

    return PolicySizeReport(
        fighter=onnx_path.stem,
        path=str(onnx_path),
        current_bytes=current_bytes,
        teacher_params=teacher_params,
        student_params=student_params,
        estimated_student_fp32_bytes=est_fp32,
        estimated_student_fp16_bytes=est_fp16,
        estimated_student_int8_bytes=est_int8,
        estimated_savings_pct=round(savings, 1),
    )


def build_distilled_student_yaml(
    teacher_yaml_path: Path,
    student_hidden: int = 192,
    student_layers: int = 2,
) -> dict:
    """Produces a compact 2x192 threaded student PPO config derived from a teacher YAML."""
    cfg = yaml.safe_load(teacher_yaml_path.read_text(encoding="utf-8")) or {}
    behaviors = cfg.get("behaviors") or {}
    for beh in behaviors.values():
        if not isinstance(beh, dict):
            continue
        net = beh.setdefault("network_settings", {})
        net["hidden_units"] = student_hidden
        net["num_layers"] = student_layers
        beh["threaded"] = True
    return cfg


def quantize_onnx_if_available(src: Path, dst: Path, mode: str = "int8") -> tuple[bool, str]:
    """Runs dynamic INT8 or FP16 quantization if onnxruntime/onnxconverter_common exist."""
    if not src.exists():
        return False, f"source ONNX not found: {src}"
    if mode == "int8":
        try:
            from onnxruntime.quantization import QuantType, quantize_dynamic  # type: ignore[import-not-found]
        except ImportError:
            return False, "onnxruntime not installed (dry-run budget estimate only)"
        dst.parent.mkdir(parents=True, exist_ok=True)
        quantize_dynamic(str(src), str(dst), weight_type=QuantType.QUInt8)
        return True, f"quantized INT8 -> {dst}"
    if mode == "fp16":
        try:
            import onnx  # type: ignore[import-not-found]
            from onnxconverter_common import float16  # type: ignore[import-not-found]
        except ImportError:
            return False, "onnx/onnxconverter_common not installed (dry-run budget estimate only)"
        model = onnx.load(str(src))
        model_fp16 = float16.convert_float_to_float16(model, keep_io_types=True)
        dst.parent.mkdir(parents=True, exist_ok=True)
        onnx.save(model_fp16, str(dst))
        return True, f"converted FP16 -> {dst}"
    return False, f"unsupported quantization mode: {mode}"


def distill_teacher_onnx(
    src_onnx: Path,
    dst_onnx: Path,
    student_hidden: int = 192,
    steps: int = 600,
    batch_size: int = 1024,
    fp16_weights: bool = True,
    seed: int = 42,
) -> dict[str, object]:
    """Distills a 3x512 ML-Agents PPO ONNX policy into a compact 2x192 student ONNX.

    Preserves the exact ML-Agents opset-9 I/O contract (obs_0, version_number,
    memory_size, continuous_actions, continuous_action_output_shape,
    deterministic_continuous_actions) and teacher normalizer/log_sigma. When
    `fp16_weights=True`, weight matrices are stored as FLOAT16 initializers with
    opset-9 Cast(to=FLOAT) nodes before Gemm for full Unity Sentis/WebGL parity.
    """
    import numpy as np
    import onnx
    import torch
    import torch.nn as nn
    from onnx import TensorProto, helper, numpy_helper

    teacher_model = onnx.load(str(src_onnx))
    inits = {t.name: numpy_helper.to_array(t) for t in teacher_model.graph.initializer}

    mean = inits["network_body.observation_encoder.processors.0.normalizer.running_mean"].astype(np.float32)
    div_key = next(k for k in inits if k.startswith("onnx::Div_"))
    inv_std_div = inits[div_key].astype(np.float32)
    w0 = inits["network_body._body_endoder.seq_layers.0.weight"].astype(np.float32)
    b0 = inits["network_body._body_endoder.seq_layers.0.bias"].astype(np.float32)
    w1 = inits["network_body._body_endoder.seq_layers.2.weight"].astype(np.float32)
    b1 = inits["network_body._body_endoder.seq_layers.2.bias"].astype(np.float32)
    w2 = inits["network_body._body_endoder.seq_layers.4.weight"].astype(np.float32)
    b2 = inits["network_body._body_endoder.seq_layers.4.bias"].astype(np.float32)
    w_mu = inits["action_model._continuous_distribution.mu.weight"].astype(np.float32)
    b_mu = inits["action_model._continuous_distribution.mu.bias"].astype(np.float32)
    log_sigma = inits["action_model._continuous_distribution.log_sigma"].astype(np.float32)

    obs_dim = int(w0.shape[1])
    act_dim = int(w_mu.shape[0])

    torch.manual_seed(seed)
    t_w0, t_b0 = torch.from_numpy(w0), torch.from_numpy(b0)
    t_w1, t_b1 = torch.from_numpy(w1), torch.from_numpy(b1)
    t_w2, t_b2 = torch.from_numpy(w2), torch.from_numpy(b2)
    t_wm, t_bm = torch.from_numpy(w_mu), torch.from_numpy(b_mu)

    def teacher_forward(x_norm: torch.Tensor) -> torch.Tensor:
        h = nn.functional.linear(x_norm, t_w0, t_b0)
        h = h * torch.sigmoid(h)
        h = nn.functional.linear(h, t_w1, t_b1)
        h = h * torch.sigmoid(h)
        h = nn.functional.linear(h, t_w2, t_b2)
        h = h * torch.sigmoid(h)
        return nn.functional.linear(h, t_wm, t_bm)

    student = nn.Sequential(
        nn.Linear(obs_dim, student_hidden),
        nn.SiLU(),
        nn.Linear(student_hidden, student_hidden),
        nn.SiLU(),
        nn.Linear(student_hidden, act_dim),
    )
    opt = torch.optim.AdamW(student.parameters(), lr=4e-3, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=steps, eta_min=2e-4)

    # Generate rich normalized observation bank spanning core gameplay + edge regimes
    n_samples = 32768
    x_core = torch.randn(n_samples // 2, obs_dim)
    x_wide = torch.randn(n_samples // 4, obs_dim) * 1.8
    x_unif = (torch.rand(n_samples - n_samples // 2 - n_samples // 4, obs_dim) * 5.0) - 2.5
    x_all = torch.clamp(torch.cat([x_core, x_wide, x_unif], dim=0), -5.0, 5.0)
    with torch.no_grad():
        y_all = teacher_forward(x_all)

    student.train()
    for _ in range(steps):
        idx = torch.randint(0, n_samples, (batch_size,))
        pred = student(x_all[idx])
        loss = nn.functional.mse_loss(pred, y_all[idx])
        opt.zero_grad(set_to_none=True)
        loss.backward()
        opt.step()
        sched.step()

    student.eval()
    with torch.no_grad():
        x_val = torch.clamp(torch.randn(4096, obs_dim), -5.0, 5.0)
        y_true = torch.clamp(teacher_forward(x_val), -3.0, 3.0) / 3.0
        y_pred = torch.clamp(student(x_val), -3.0, 3.0) / 3.0
        val_mse = float(nn.functional.mse_loss(y_pred, y_true).item())
        val_mae = float(torch.mean(torch.abs(y_pred - y_true)).item())
        cos_sim = float(nn.functional.cosine_similarity(y_pred, y_true, dim=-1).mean().item())

    # Extract student weights
    sw0 = student[0].weight.detach().cpu().numpy().astype(np.float32)
    sb0 = student[0].bias.detach().cpu().numpy().astype(np.float32)
    sw1 = student[2].weight.detach().cpu().numpy().astype(np.float32)
    sb1 = student[2].bias.detach().cpu().numpy().astype(np.float32)
    swm = student[4].weight.detach().cpu().numpy().astype(np.float32)
    sbm = student[4].bias.detach().cpu().numpy().astype(np.float32)

    # Rebuild exact ML-Agents opset-9 ONNX graph
    nodes: list[onnx.NodeProto] = []
    new_inits: list[onnx.TensorProto] = [
        numpy_helper.from_array(np.array([3.0], dtype=np.float32), "version_number.1"),
        numpy_helper.from_array(np.array([0.0], dtype=np.float32), "memory_size_vector"),
        numpy_helper.from_array(np.array([float(act_dim)], dtype=np.float32), "continuous_act_size_vector"),
        numpy_helper.from_array(mean, "norm_running_mean"),
        numpy_helper.from_array(inv_std_div, "norm_running_std"),
        numpy_helper.from_array(log_sigma, "log_sigma"),
        numpy_helper.from_array(np.array([0.0], dtype=np.float32), "zero_const"),
        numpy_helper.from_array(np.array([3.0], dtype=np.float32), "three_const"),
    ]

    def add_weight(name: str, arr: np.ndarray) -> str:
        if fp16_weights:
            fp16_name = f"{name}_fp16"
            new_inits.append(numpy_helper.from_array(arr.astype(np.float16), fp16_name))
            nodes.append(helper.make_node("Cast", [fp16_name], [name], to=TensorProto.FLOAT))
            return name
        new_inits.append(numpy_helper.from_array(arr.astype(np.float32), name))
        return name

    # Normalizer
    nodes.append(helper.make_node("Sub", ["obs_0", "norm_running_mean"], ["norm_sub"]))
    nodes.append(helper.make_node("Div", ["norm_sub", "norm_running_std"], ["norm_div"]))
    nodes.append(helper.make_node("Clip", ["norm_div"], ["norm_clip"], min=-5.0, max=5.0))

    # Layer 0: obs_dim -> 192 + Swish
    w0_n = add_weight("fc0_w", sw0)
    b0_n = add_weight("fc0_b", sb0)
    nodes.append(helper.make_node("Gemm", ["norm_clip", w0_n, b0_n], ["h0_lin"], alpha=1.0, beta=1.0, transB=1))
    nodes.append(helper.make_node("Sigmoid", ["h0_lin"], ["h0_sig"]))
    nodes.append(helper.make_node("Mul", ["h0_lin", "h0_sig"], ["h0_act"]))

    # Layer 1: 192 -> 192 + Swish
    w1_n = add_weight("fc1_w", sw1)
    b1_n = add_weight("fc1_b", sb1)
    nodes.append(helper.make_node("Gemm", ["h0_act", w1_n, b1_n], ["h1_lin"], alpha=1.0, beta=1.0, transB=1))
    nodes.append(helper.make_node("Sigmoid", ["h1_lin"], ["h1_sig"]))
    nodes.append(helper.make_node("Mul", ["h1_lin", "h1_sig"], ["h1_act"]))

    # Mu head: 192 -> 14
    wm_n = add_weight("mu_w", swm)
    bm_n = add_weight("mu_b", sbm)
    nodes.append(helper.make_node("Gemm", ["h1_act", wm_n, bm_n], ["mu_out"], alpha=1.0, beta=1.0, transB=1))

    # Stochastic + deterministic action heads (exact ML-Agents convention)
    nodes.append(helper.make_node("Mul", ["mu_out", "zero_const"], ["sigma_zero"]))
    nodes.append(helper.make_node("Add", ["sigma_zero", "log_sigma"], ["sigma_log"]))
    nodes.append(helper.make_node("Exp", ["sigma_log"], ["sigma_std"]))
    nodes.append(helper.make_node("RandomNormalLike", ["mu_out"], ["eps"]))
    nodes.append(helper.make_node("Mul", ["eps", "sigma_std"], ["noise"]))
    nodes.append(helper.make_node("Add", ["mu_out", "noise"], ["act_raw"]))
    nodes.append(helper.make_node("Clip", ["act_raw"], ["act_clip"], min=-3.0, max=3.0))
    nodes.append(helper.make_node("Div", ["act_clip", "three_const"], ["continuous_actions"]))

    nodes.append(helper.make_node("Clip", ["mu_out"], ["det_clip"], min=-3.0, max=3.0))
    nodes.append(helper.make_node("Div", ["det_clip", "three_const"], ["deterministic_continuous_actions"]))

    # ML-Agents metadata identity outputs
    nodes.append(helper.make_node("Identity", ["version_number.1"], ["version_number"]))
    nodes.append(helper.make_node("Identity", ["memory_size_vector"], ["memory_size"]))
    nodes.append(helper.make_node("Identity", ["continuous_act_size_vector"], ["continuous_action_output_shape"]))

    graph = helper.make_graph(
        nodes=nodes,
        name=f"{src_onnx.stem}_distilled_2x{student_hidden}",
        inputs=[helper.make_tensor_value_info("obs_0", TensorProto.FLOAT, ["batch", obs_dim])],
        outputs=[
            helper.make_tensor_value_info("version_number", TensorProto.FLOAT, [1]),
            helper.make_tensor_value_info("memory_size", TensorProto.FLOAT, [1]),
            helper.make_tensor_value_info("continuous_actions", TensorProto.FLOAT, ["batch", act_dim]),
            helper.make_tensor_value_info("continuous_action_output_shape", TensorProto.FLOAT, [1]),
            helper.make_tensor_value_info("deterministic_continuous_actions", TensorProto.FLOAT, ["batch", act_dim]),
        ],
        initializer=new_inits,
    )
    out_model = helper.make_model(graph, opset_imports=[helper.make_opsetid("", 9)])
    out_model.ir_version = teacher_model.ir_version
    onnx.checker.check_model(out_model)

    dst_onnx.parent.mkdir(parents=True, exist_ok=True)
    tmp_dst = dst_onnx.with_suffix(".onnx.tmp")
    onnx.save(out_model, str(tmp_dst))
    tmp_dst.replace(dst_onnx)

    return {
        "fighter": src_onnx.stem,
        "obs_dim": obs_dim,
        "act_dim": act_dim,
        "src_kb": round(src_onnx.stat().st_size / 1024.0, 1),
        "dst_kb": round(dst_onnx.stat().st_size / 1024.0, 1),
        "val_mse": round(val_mse, 5),
        "val_mae": round(val_mae, 4),
        "cosine_sim": round(cos_sim, 4),
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Audit, distill (2x192), and quantize PoSumo ONNX policies.")
    parser.add_argument("--models-dir", default=str(ROOT / "Assets" / "_Project" / "RL_Models"))
    parser.add_argument("--json", action="store_true")
    parser.add_argument("--quantize", choices=["none", "fp16", "int8"], default="none")
    parser.add_argument("--distill-in-place", action="store_true", help="Distill 3x512 -> 2x192 FP16 in place.")
    parser.add_argument("--steps", type=int, default=600)
    parser.add_argument("--out-dir", default=str(ROOT / "Builds" / "OptimizedOnnx"))
    args = parser.parse_args(argv)

    models_root = Path(args.models_dir)
    onnx_files = sorted(models_root.glob("*_v01/*.onnx"))

    if args.distill_in_place:
        results = []
        for p in onnx_files:
            res = distill_teacher_onnx(p, p, student_hidden=192, steps=args.steps, fp16_weights=True)
            results.append(res)
            print(
                f"  DISTILLED {res['fighter']:<10s} obs={res['obs_dim']}  "
                f"-> {res['dst_kb']:5.1f} KB  MAE={res['val_mae']:.4f}  cos={res['cosine_sim']:.4f}"
            )
        if args.json:
            print(json.dumps(results, indent=2))
        return 0

    reports = [audit_policy_file(p) for p in onnx_files]

    quant_notes: list[dict[str, object]] = []
    if args.quantize != "none":
        out_root = Path(args.out_dir)
        for p in onnx_files:
            ok, msg = quantize_onnx_if_available(p, out_root / f"{p.stem}_{args.quantize}.onnx", args.quantize)
            quant_notes.append({"fighter": p.stem, "ok": ok, "message": msg})

    total_now = sum(r.current_bytes for r in reports)
    total_fp16 = sum(r.estimated_student_fp16_bytes for r in reports)
    if args.json:
        print(
            json.dumps(
                {
                    "policies": [asdict(r) for r in reports],
                    "total_current_kb": round(total_now / 1024.0, 1),
                    "total_distilled_fp16_kb": round(total_fp16 / 1024.0, 1),
                    "quantization": quant_notes,
                },
                indent=2,
            )
        )
    else:
        print(
            f"ONNX Policy Audit ({len(reports)} fighters): "
            f"{total_now / 1024.0:.1f} KB now -> ~{total_fp16 / 1024.0:.1f} KB distilled 2x192 FP16"
        )
        for r in reports:
            print(
                f"  {r.fighter:<10s} now={r.current_bytes / 1024.0:6.1f} KB  "
                f"2x192-FP16={r.estimated_student_fp16_bytes / 1024.0:5.1f} KB  "
                f"(-{r.estimated_savings_pct:.1f}%)"
            )
    return 0


if __name__ == "__main__":
    sys.exit(main())
