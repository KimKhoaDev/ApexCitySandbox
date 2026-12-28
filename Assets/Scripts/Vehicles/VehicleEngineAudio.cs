using ApexCity.Core;
using UnityEngine;

namespace ApexCity.Vehicles
{
    /// <summary>
    /// Procedural and pitch-modulated engine + tire screech audio controller.
    /// Generates lightweight harmonic AudioClips at runtime if none are assigned
    /// so vehicles always have responsive audio out of the box with zero GC in Update.
    /// </summary>
    [RequireComponent(typeof(ApexVehicleController))]
    public sealed class VehicleEngineAudio : MonoBehaviour
    {
        [Header("Optional Custom Clips")]
        [SerializeField] private AudioClip engineLoopClip;
        [SerializeField] private AudioClip screechLoopClip;

        [Header("Engine Tuning")]
        [SerializeField] private float minPitch = 0.72f;
        [SerializeField] private float maxPitch = 2.45f;
        [SerializeField] private float idleVolume = 0.14f;
        [SerializeField] private float maxEngineVolume = 0.48f;

        [Header("Tire Screech Tuning")]
        [SerializeField] private float maxScreechVolume = 0.35f;
        [SerializeField] private float driftThresholdDeg = 12f;

        private ApexVehicleController _vehicle;
        private AudioSource _engineSource;
        private AudioSource _screechSource;

        private void Awake()
        {
            _vehicle = GetComponent<ApexVehicleController>();

            _engineSource = gameObject.AddComponent<AudioSource>();
            _engineSource.loop = true;
            _engineSource.spatialBlend = 0.85f;
            _engineSource.playOnAwake = false;
            _engineSource.dopplerLevel = 0.35f;
            _engineSource.minDistance = 4f;
            _engineSource.maxDistance = 65f;
            _engineSource.clip = engineLoopClip != null ? engineLoopClip : GenerateEngineClip();
            _engineSource.volume = idleVolume;
            _engineSource.Play();

            _screechSource = gameObject.AddComponent<AudioSource>();
            _screechSource.loop = true;
            _screechSource.spatialBlend = 0.85f;
            _screechSource.playOnAwake = false;
            _screechSource.minDistance = 4f;
            _screechSource.maxDistance = 55f;
            _screechSource.clip = screechLoopClip != null ? screechLoopClip : GenerateScreechClip();
            _screechSource.volume = 0f;
            _screechSource.Play();
        }

        private void Update()
        {
            if (_vehicle == null) return;
            VehicleTelemetry t = _vehicle.Telemetry;

            float rpmNorm = t.MaxRpm > 1f ? Mathf.Clamp01(t.Rpm / t.MaxRpm) : 0f;
            float speedNorm = Mathf.Clamp01(t.SpeedKmh / 220f);
            float dt = Time.deltaTime;

            float targetPitch = Mathf.Lerp(minPitch, maxPitch, rpmNorm * 0.82f + speedNorm * 0.18f);
            float baseVol = t.IsDriving ? Mathf.Lerp(idleVolume, maxEngineVolume, rpmNorm) : idleVolume * 0.45f;

            _engineSource.pitch = Mathf.Lerp(_engineSource.pitch, targetPitch, dt * 12f);
            _engineSource.volume = Mathf.Lerp(_engineSource.volume, baseVol, dt * 10f);

            float driftExcess = Mathf.Max(0f, Mathf.Abs(t.DriftAngleDeg) - driftThresholdDeg);
            float screechTarget = Mathf.Clamp01(driftExcess / 28f) * maxScreechVolume;
            if ((t.AbsActive || t.TcsActive) && t.SpeedKmh > 25f)
            {
                screechTarget = Mathf.Max(screechTarget, maxScreechVolume * 0.55f);
            }

            _screechSource.volume = Mathf.Lerp(_screechSource.volume, screechTarget, dt * 14f);
            _screechSource.pitch = Mathf.Lerp(0.88f, 1.24f, speedNorm);
        }

        private static AudioClip GenerateEngineClip()
        {
            const int sampleRate = 22050;
            const float duration = 0.5f;
            int length = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[length];

            // Warm V8-style harmonic sawtooth blend
            float baseFreq = 92f;
            for (int i = 0; i < length; i++)
            {
                float t = (float)i / sampleRate;
                float phase = t * baseFreq;
                float h1 = Mathf.Sin(phase * Mathf.PI * 2f) * 0.45f;
                float h2 = Mathf.Sin(phase * 2f * Mathf.PI * 2f) * 0.25f;
                float h3 = Mathf.Sin(phase * 3f * Mathf.PI * 2f) * 0.18f;
                float rumble = Mathf.Sin(phase * 0.5f * Mathf.PI * 2f) * 0.22f;
                float saw = ((phase % 1f) * 2f - 1f) * 0.12f;
                data[i] = Mathf.Clamp(h1 + h2 + h3 + rumble + saw, -1f, 1f);
            }

            AudioClip clip = AudioClip.Create("ProceduralEngineLoop", length, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip GenerateScreechClip()
        {
            const int sampleRate = 22050;
            const float duration = 0.4f;
            int length = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[length];

            // Band-limited resonant tire squeal using deterministic LCG noise + high sine harmonic
            uint seed = 0x1337BEEFu;
            float prev = 0f;
            for (int i = 0; i < length; i++)
            {
                seed = seed * 1664525u + 1013904223u;
                float noise = ((seed & 0xFFFFu) / 32768f) - 1f;
                float filtered = prev * 0.72f + noise * 0.28f;
                prev = filtered;
                float squeal = Mathf.Sin((float)i / sampleRate * 1480f * Mathf.PI * 2f) * 0.3f;
                data[i] = Mathf.Clamp(filtered * 0.65f + squeal, -1f, 1f);
            }

            AudioClip clip = AudioClip.Create("ProceduralTireScreech", length, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
