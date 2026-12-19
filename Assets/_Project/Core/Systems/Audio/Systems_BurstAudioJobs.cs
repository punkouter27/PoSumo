using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace PoSumo
{
    /// Burst-compiled SIMD job kernels (item #7) accelerating modal impact synthesis,
    /// granular noise-grain mixing, and per-part kinetic-energy biomechanics reductions
    /// using `Unity.Burst`, `Unity.Collections`, and `Unity.Mathematics`.
    /// <summary>
    /// Planned-feature module (currently test-only; live audio runs in <see cref="Systems_MatchAudio"/> / <see cref="Systems_GranularAudioEngine"/>).
    /// </summary>
    public static class Systems_BurstAudioJobs
    {
        [BurstCompile]
        public struct ModalImpactBurstJob : IJobParallelFor
        {
            public float SampleRate;
            public float BaseFreqHz;
            public float Damping;
            public float Energy01;
            public uint Seed;

            [WriteOnly] public NativeArray<float> Output;

            public void Execute(int index)
            {
                float t = index / math.max(1f, SampleRate);
                float env = math.exp(-Damping * t);
                float mode1 = math.sin(2f * math.PI * BaseFreqHz * t);
                float mode2 = 0.55f * math.sin(2f * math.PI * (BaseFreqHz * 2.13f) * t) * math.exp(-Damping * 1.4f * t);
                float mode3 = 0.25f * math.sin(2f * math.PI * (BaseFreqHz * 3.71f) * t) * math.exp(-Damping * 2.2f * t);

                // Deterministic hash noise for transient contact grit.
                uint h = math.hash(new uint2((uint)index, Seed));
                float grit = ((h & 0xFFFF) / 32767.5f - 1f) * math.exp(-42f * t) * (0.2f + 0.35f * Energy01);

                float sample = (mode1 + mode2 + mode3) * env * (0.35f + 0.55f * Energy01) + grit;
                Output[index] = math.clamp(sample, -0.98f, 0.98f);
            }
        }

        [BurstCompile]
        public struct KineticEnergyBurstJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> Masses;
            [ReadOnly] public NativeArray<float2> LinearVelocities;
            [WriteOnly] public NativeArray<float> KineticEnergies;

            public void Execute(int index)
            {
                float2 v = LinearVelocities[index];
                KineticEnergies[index] = 0.5f * Masses[index] * math.dot(v, v);
            }
        }

        /// Runs the Burst-compiled modal impact kernel and copies into a managed float buffer.
        public static float[] SynthesizeModalImpact(int sampleCount, float sampleRate, float baseFreqHz, float damping, float energy01, uint seed)
        {
            int count = math.max(1, sampleCount);
            using var native = new NativeArray<float>(count, Allocator.TempJob);
            var job = new ModalImpactBurstJob
            {
                SampleRate = sampleRate,
                BaseFreqHz = baseFreqHz,
                Damping = damping,
                Energy01 = math.saturate(energy01),
                Seed = seed,
                Output = native,
            };
            job.Schedule(count, 128).Complete();
            return native.ToArray();
        }

        /// Computes total translational kinetic energy (Joules) across a fighter's body parts in Burst.
        public static float ComputeTotalKineticEnergy(float[] masses, float2[] velocities)
        {
            int count = math.min(masses.Length, velocities.Length);
            if (count <= 0) return 0f;

            using var mArr = new NativeArray<float>(masses, Allocator.TempJob);
            using var vArr = new NativeArray<float2>(velocities, Allocator.TempJob);
            using var eArr = new NativeArray<float>(count, Allocator.TempJob);

            var job = new KineticEnergyBurstJob
            {
                Masses = mArr,
                LinearVelocities = vArr,
                KineticEnergies = eArr,
            };
            job.Schedule(count, 4).Complete();

            float total = 0f;
            for (int i = 0; i < count; i++) total += eArr[i];
            return total;
        }
    }
}
