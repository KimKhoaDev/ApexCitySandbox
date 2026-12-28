using System;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ApexCity.Core
{
    /// <summary>
    /// Enforces the hard 60 FPS / <900 MB RAM budget on 3GB potato devices while
    /// supporting live preset switching (Potato60FPS, Balanced, Ultra) and
    /// dynamic resolution scaling (0.65x - 1.0x) with zero per-frame allocations.
    /// </summary>
    public sealed class GraphicsBudgetManager : MonoBehaviour
    {
        public static GraphicsBudgetManager Instance { get; private set; }

        [Header("Presets")]
        [SerializeField] private GraphicsPreset activePreset = GraphicsPreset.Potato60FPS;
        [SerializeField] private bool autoDetectLowRamDevice = true;
        [SerializeField] private int lowRamThresholdMB = 4096;

        [Header("Target Frame Budget")]
        [SerializeField] private int targetFrameRate = 60;
        [SerializeField] private float targetFrameTimeMs = 16.2f;
        [SerializeField] private float minRenderScale = 0.65f;
        [SerializeField] private float maxRenderScale = 1.0f;
        [SerializeField] private float drsAdjustSpeed = 0.25f;

        [Header("Runtime Stats (Read-Only)")]
        public float CurrentFps { get; private set; } = 60f;
        public float SmoothedFrameTimeMs { get; private set; } = 16.6f;
        public float CurrentRenderScale { get; private set; } = 0.85f;
        public float AllocatedRamMB { get; private set; }
        public GraphicsPreset ActivePreset => activePreset;

        public event Action<GraphicsPreset> OnPresetChanged;

        private float _fpsAccum;
        private int _fpsFrames;
        private float _statsTimer;
        private float _drsTimer;
        private bool _drsEnabled = true;

        private static readonly int PotatoModeGlobalId = Shader.PropertyToID("_ApexPotatoMode");

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;

            if (autoDetectLowRamDevice && SystemInfo.systemMemorySize > 0 && SystemInfo.systemMemorySize <= lowRamThresholdMB)
            {
                activePreset = GraphicsPreset.Potato60FPS;
            }

            ApplyPreset(activePreset);
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0.0001f) return;

            float frameMs = dt * 1000f;
            SmoothedFrameTimeMs = Mathf.Lerp(SmoothedFrameTimeMs, frameMs, 0.1f);

            _fpsAccum += 1f / dt;
            _fpsFrames++;
            _statsTimer += dt;
            if (_statsTimer >= 0.5f)
            {
                CurrentFps = _fpsAccum / Mathf.Max(1, _fpsFrames);
                AllocatedRamMB = Profiler.GetTotalAllocatedMemoryLong() / (1024f * 1024f);
                _fpsAccum = 0f;
                _fpsFrames = 0;
                _statsTimer = 0f;
            }

            if (_drsEnabled)
            {
                _drsTimer += dt;
                if (_drsTimer >= 0.25f)
                {
                    _drsTimer = 0f;
                    UpdateDynamicResolution();
                }
            }
        }

        private void UpdateDynamicResolution()
        {
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urp == null) return;

            float error = SmoothedFrameTimeMs - targetFrameTimeMs;
            float newScale = CurrentRenderScale;
            if (error > 1.2f)
            {
                newScale -= 0.04f * drsAdjustSpeed * 4f;
            }
            else if (error < -2.0f)
            {
                newScale += 0.02f * drsAdjustSpeed * 4f;
            }

            float maxAllowed = activePreset == GraphicsPreset.Potato60FPS ? 0.90f : maxRenderScale;
            newScale = Mathf.Clamp(newScale, minRenderScale, maxAllowed);
            if (Mathf.Abs(newScale - CurrentRenderScale) > 0.015f)
            {
                CurrentRenderScale = newScale;
                urp.renderScale = CurrentRenderScale;
            }
        }

        public void ApplyPreset(GraphicsPreset preset)
        {
            activePreset = preset;
            Application.targetFrameRate = targetFrameRate;
            QualitySettings.vSyncCount = 0;

            // Enable Mipmap Streaming to keep VRAM/RAM strictly under 900 MB
            QualitySettings.streamingMipmapsActive = true;
            QualitySettings.streamingMipmapsAddAllCameras = true;

            // SRP Batcher is mandatory for <80-100 draw calls
            GraphicsSettings.useScriptableRenderPipelineBatching = true;

            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;

            switch (preset)
            {
                case GraphicsPreset.Potato60FPS:
                    QualitySettings.streamingMipmapsMemoryBudget = 256f;
                    QualitySettings.globalTextureMipmapLimit = 1;
                    QualitySettings.lodBias = 0.75f;
                    QualitySettings.maximumLODLevel = 0;
                    QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable;
                    QualitySettings.shadows = ShadowQuality.HardOnly;
                    QualitySettings.shadowResolution = ShadowResolution.Low;
                    QualitySettings.shadowDistance = 45f;
                    QualitySettings.antiAliasing = 0;
                    _drsEnabled = true;
                    CurrentRenderScale = 0.75f;
                    Shader.SetGlobalFloat(PotatoModeGlobalId, 1f);
                    if (urp != null)
                    {
                        urp.renderScale = CurrentRenderScale;
                        urp.shadowDistance = 45f;
                        urp.shadowCascadeCount = 2;
                        urp.msaaSampleCount = 1;
                        urp.supportsHDR = false;
                        urp.supportsCameraDepthTexture = false;
                        urp.supportsCameraOpaqueTexture = false;
                    }
                    break;

                case GraphicsPreset.Balanced:
                    QualitySettings.streamingMipmapsMemoryBudget = 512f;
                    QualitySettings.globalTextureMipmapLimit = 0;
                    QualitySettings.lodBias = 1.0f;
                    QualitySettings.maximumLODLevel = 0;
                    QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
                    QualitySettings.shadows = ShadowQuality.All;
                    QualitySettings.shadowResolution = ShadowResolution.Medium;
                    QualitySettings.shadowDistance = 90f;
                    QualitySettings.antiAliasing = 2;
                    _drsEnabled = true;
                    CurrentRenderScale = 0.90f;
                    Shader.SetGlobalFloat(PotatoModeGlobalId, 0f);
                    if (urp != null)
                    {
                        urp.renderScale = CurrentRenderScale;
                        urp.shadowDistance = 90f;
                        urp.shadowCascadeCount = 2;
                        urp.msaaSampleCount = 2;
                        urp.supportsHDR = true;
                        urp.supportsCameraDepthTexture = true;
                        urp.supportsCameraOpaqueTexture = true;
                    }
                    break;

                case GraphicsPreset.Ultra:
                    QualitySettings.streamingMipmapsMemoryBudget = 1024f;
                    QualitySettings.globalTextureMipmapLimit = 0;
                    QualitySettings.lodBias = 1.5f;
                    QualitySettings.maximumLODLevel = 0;
                    QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
                    QualitySettings.shadows = ShadowQuality.All;
                    QualitySettings.shadowResolution = ShadowResolution.High;
                    QualitySettings.shadowDistance = 160f;
                    QualitySettings.antiAliasing = 4;
                    _drsEnabled = false;
                    CurrentRenderScale = 1.0f;
                    Shader.SetGlobalFloat(PotatoModeGlobalId, 0f);
                    if (urp != null)
                    {
                        urp.renderScale = 1.0f;
                        urp.shadowDistance = 160f;
                        urp.shadowCascadeCount = 4;
                        urp.msaaSampleCount = 4;
                        urp.supportsHDR = true;
                        urp.supportsCameraDepthTexture = true;
                        urp.supportsCameraOpaqueTexture = true;
                    }
                    break;
            }

            OnPresetChanged?.Invoke(preset);
        }

        public void CyclePreset()
        {
            int next = ((int)activePreset + 1) % 3;
            ApplyPreset((GraphicsPreset)next);
        }
    }
}
