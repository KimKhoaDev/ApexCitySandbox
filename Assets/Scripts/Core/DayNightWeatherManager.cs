using System;
using UnityEngine;

namespace ApexCity.Core
{
    /// <summary>
    /// Controls dynamic 24-hour Day/Night lighting and Weather transitions
    /// (Clear, GoldenSunset, Overcast, Rain, Storm) with zero-GC shader globals
    /// for wet reflective asphalt and screen-space rain overlays.
    /// </summary>
    public sealed class DayNightWeatherManager : MonoBehaviour
    {
        public static DayNightWeatherManager Instance { get; private set; }

        [Header("Time of Day")]
        [Range(0f, 24f)]
        [SerializeField] private float timeOfDayHours = 16.8f; // Golden hour default
        [SerializeField] private float dayLengthMinutes = 24f;
        [SerializeField] private bool advanceTime = true;

        [Header("Weather")]
        [SerializeField] private WeatherType currentWeather = WeatherType.GoldenSunset;
        [SerializeField] private float weatherTransitionSpeed = 0.5f;

        [Header("Lighting")]
        [SerializeField] private Light sunLight;
        [SerializeField] private Color daySunColor = new Color(1f, 0.96f, 0.9f);
        [SerializeField] private Color sunsetSunColor = new Color(1f, 0.58f, 0.28f);
        [SerializeField] private Color nightMoonColor = new Color(0.28f, 0.38f, 0.62f);

        [SerializeField] private Color dayFogColor = new Color(0.68f, 0.78f, 0.88f);
        [SerializeField] private Color sunsetFogColor = new Color(0.85f, 0.52f, 0.36f);
        [SerializeField] private Color nightFogColor = new Color(0.05f, 0.07f, 0.14f);
        [SerializeField] private Color rainFogColor = new Color(0.32f, 0.38f, 0.44f);

        public float TimeOfDayHours => timeOfDayHours;
        public WeatherType CurrentWeather => currentWeather;
        public float RainWetness { get; private set; }
        public float RainIntensity { get; private set; }
        public bool IsNight => timeOfDayHours < 6f || timeOfDayHours > 19.5f;
        public bool IsRaining => currentWeather == WeatherType.Rain || currentWeather == WeatherType.Storm;

        public event Action<WeatherType> OnWeatherChanged;
        public event Action<bool> OnNightStateChanged;

        private bool _wasNight;
        private float _targetWetness;
        private float _targetRainIntensity;

        private static readonly int RainWetnessId = Shader.PropertyToID("_ApexRainWetness");
        private static readonly int RainIntensityId = Shader.PropertyToID("_ApexRainIntensity");
        private static readonly int NightFactorId = Shader.PropertyToID("_ApexNightFactor");

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            if (sunLight == null)
            {
                sunLight = FindFirstObjectByType<Light>();
            }
            SetWeather(currentWeather, immediate: true);
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (advanceTime && dayLengthMinutes > 0.01f)
            {
                timeOfDayHours += (dt / (dayLengthMinutes * 60f)) * 24f;
                if (timeOfDayHours >= 24f) timeOfDayHours -= 24f;
            }

            RainWetness = Mathf.MoveTowards(RainWetness, _targetWetness, dt * weatherTransitionSpeed);
            RainIntensity = Mathf.MoveTowards(RainIntensity, _targetRainIntensity, dt * weatherTransitionSpeed);

            UpdateLighting();

            bool night = IsNight;
            if (night != _wasNight)
            {
                _wasNight = night;
                OnNightStateChanged?.Invoke(night);
            }
        }

        public void SetTimeOfDay(float hours)
        {
            timeOfDayHours = Mathf.Repeat(hours, 24f);
            UpdateLighting();
        }

        public void SetWeather(WeatherType weather, bool immediate = false)
        {
            currentWeather = weather;
            switch (weather)
            {
                case WeatherType.Clear:
                    _targetWetness = 0f;
                    _targetRainIntensity = 0f;
                    break;
                case WeatherType.GoldenSunset:
                    timeOfDayHours = 17.5f;
                    _targetWetness = 0.15f;
                    _targetRainIntensity = 0f;
                    break;
                case WeatherType.Overcast:
                    _targetWetness = 0.35f;
                    _targetRainIntensity = 0f;
                    break;
                case WeatherType.Rain:
                    _targetWetness = 0.85f;
                    _targetRainIntensity = 0.7f;
                    break;
                case WeatherType.Storm:
                    _targetWetness = 1.0f;
                    _targetRainIntensity = 1.0f;
                    break;
            }

            if (immediate)
            {
                RainWetness = _targetWetness;
                RainIntensity = _targetRainIntensity;
            }

            OnWeatherChanged?.Invoke(weather);
        }

        public void CycleWeather()
        {
            int next = ((int)currentWeather + 1) % 5;
            SetWeather((WeatherType)next);
        }

        private void UpdateLighting()
        {
            float normalizedTime = timeOfDayHours / 24f;
            float sunPitch = (normalizedTime * 360f) - 90f;
            float sunHeight = Mathf.Sin(sunPitch * Mathf.Deg2Rad); // -1..1

            float dayFactor = Mathf.Clamp01((sunHeight + 0.1f) * 2.5f);
            float sunsetFactor = Mathf.Clamp01(1f - Mathf.Abs(sunHeight - 0.12f) * 4.5f);
            float nightFactor = 1f - dayFactor;

            if (sunLight != null)
            {
                sunLight.transform.rotation = Quaternion.Euler(sunPitch, 38f, 0f);
                Color baseColor = Color.Lerp(nightMoonColor, daySunColor, dayFactor);
                baseColor = Color.Lerp(baseColor, sunsetSunColor, sunsetFactor * 0.85f);
                float weatherDim = 1f - RainIntensity * 0.45f;
                sunLight.color = baseColor;
                sunLight.intensity = Mathf.Lerp(0.28f, 1.35f, dayFactor) * weatherDim;
            }

            Color fogCol = Color.Lerp(nightFogColor, dayFogColor, dayFactor);
            fogCol = Color.Lerp(fogCol, sunsetFogColor, sunsetFactor * 0.7f);
            fogCol = Color.Lerp(fogCol, rainFogColor, RainIntensity * 0.65f);

            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = fogCol;
            RenderSettings.fogDensity = Mathf.Lerp(0.0014f, 0.0042f, RainIntensity);
            RenderSettings.ambientLight = fogCol * Mathf.Lerp(0.45f, 0.75f, dayFactor);

            Shader.SetGlobalFloat(RainWetnessId, RainWetness);
            Shader.SetGlobalFloat(RainIntensityId, RainIntensity);
            Shader.SetGlobalFloat(NightFactorId, nightFactor);
        }
    }
}
