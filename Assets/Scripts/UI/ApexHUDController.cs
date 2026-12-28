using System.Text;
using UnityEngine;
using UnityEngine.UIElements;
using ApexCity.Core;

namespace ApexCity.UI
{
    /// <summary>
    /// AAA UI Toolkit HUD Controller featuring:
    /// - Liquid-glass floating panels (auto-switches to ultra-cheap flat alpha on Potato mode)
    /// - Context-aware Driving, Iron Man Visor, and Spider-Man Swing overlays
    /// - Slow-motion Radial Wheel (Hero switch, Vehicle spawn, Weather, Graphics preset)
    /// - Live FPS / Frame-Time / RAM profiler (F3 toggle)
    /// - Context-switching Android touch controls + optional Gyro steering
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class ApexHUDController : MonoBehaviour
    {
        [SerializeField] private UIDocument uiDocument;
        [SerializeField] private bool showProfilerByDefault = true;

        private VisualElement _root;
        private VisualElement _profilerPanel;
        private VisualElement _drivingHud;
        private VisualElement _ironManVisor;
        private VisualElement _spiderManHud;
        private VisualElement _spideySenseFlash;
        private VisualElement _radialWheel;
        private VisualElement _touchControls;
        private VisualElement _minimapGpsLine;
        private VisualElement _carRpmFill;
        private VisualElement _carNitroFill;

        private Label _fpsLabel;
        private Label _frameTimeLabel;
        private Label _ramLabel;
        private Label _presetLabel;
        private Label _heroModeLabel;
        private Label _weatherTimeLabel;
        private Label _carSpeedLabel;
        private Label _carGearLabel;
        private Label _carAbsLabel;
        private Label _carTcsLabel;
        private Label _carDriftLabel;
        private Label _imAltLabel;
        private Label _imMachLabel;
        private Label _imHeatLabel;
        private Label _imPowerLabel;
        private Label _imLockLabel;
        private Label _smSpeedLabel;
        private Label _smComboLabel;
        private Label _smZipLabel;
        private readonly Label[] _wantedStars = new Label[5];

        private readonly StringBuilder _sb = new StringBuilder(64);
        private bool _profilerVisible;
        private float _uiRefreshTimer;

        private void OnEnable()
        {
            if (uiDocument == null) uiDocument = GetComponent<UIDocument>();
            if (uiDocument == null || uiDocument.rootVisualElement == null) return;

            _root = uiDocument.rootVisualElement.Q<VisualElement>("hud-root");
            if (_root == null) return;

            QueryElements();
            BindButtons();

            _profilerVisible = showProfilerByDefault;
            SetVisible(_profilerPanel, _profilerVisible);

            if (GraphicsBudgetManager.Instance != null)
            {
                GraphicsBudgetManager.Instance.OnPresetChanged += HandlePresetChanged;
                HandlePresetChanged(GraphicsBudgetManager.Instance.ActivePreset);
            }

            if (ApexInputHub.Instance != null)
            {
                SetVisible(_touchControls, ApexInputHub.Instance.IsMobileTouchMode);
            }
        }

        private void OnDisable()
        {
            if (GraphicsBudgetManager.Instance != null)
            {
                GraphicsBudgetManager.Instance.OnPresetChanged -= HandlePresetChanged;
            }
        }

        private void QueryElements()
        {
            _profilerPanel = _root.Q<VisualElement>("profiler-panel");
            _drivingHud = _root.Q<VisualElement>("driving-hud");
            _ironManVisor = _root.Q<VisualElement>("ironman-visor");
            _spiderManHud = _root.Q<VisualElement>("spiderman-hud");
            _spideySenseFlash = _root.Q<VisualElement>("spidey-sense-flash");
            _radialWheel = _root.Q<VisualElement>("radial-wheel");
            _touchControls = _root.Q<VisualElement>("touch-controls");
            _minimapGpsLine = _root.Q<VisualElement>("minimap-gps-line");
            _carRpmFill = _root.Q<VisualElement>("car-rpm-fill");
            _carNitroFill = _root.Q<VisualElement>("car-nitro-fill");

            _fpsLabel = _root.Q<Label>("fps-label");
            _frameTimeLabel = _root.Q<Label>("frametime-label");
            _ramLabel = _root.Q<Label>("ram-label");
            _presetLabel = _root.Q<Label>("preset-label");
            _heroModeLabel = _root.Q<Label>("hero-mode-label");
            _weatherTimeLabel = _root.Q<Label>("weather-time-label");
            _carSpeedLabel = _root.Q<Label>("car-speed-label");
            _carGearLabel = _root.Q<Label>("car-gear-label");
            _carAbsLabel = _root.Q<Label>("car-abs-label");
            _carTcsLabel = _root.Q<Label>("car-tcs-label");
            _carDriftLabel = _root.Q<Label>("car-drift-label");
            _imAltLabel = _root.Q<Label>("im-alt-label");
            _imMachLabel = _root.Q<Label>("im-mach-label");
            _imHeatLabel = _root.Q<Label>("im-heat-label");
            _imPowerLabel = _root.Q<Label>("im-power-label");
            _imLockLabel = _root.Q<Label>("im-lock-label");
            _smSpeedLabel = _root.Q<Label>("sm-speed-label");
            _smComboLabel = _root.Q<Label>("sm-combo-label");
            _smZipLabel = _root.Q<Label>("sm-zip-label");

            for (int i = 0; i < 5; i++)
            {
                _wantedStars[i] = _root.Q<Label>($"star-{i + 1}");
            }
        }

        private void BindButtons()
        {
            BindClick("btn-hero-civilian", () => GameDirector.Instance?.SwitchHeroMode(HeroMode.Civilian));
            BindClick("btn-hero-ironman", () => GameDirector.Instance?.SwitchHeroMode(HeroMode.IronMan));
            BindClick("btn-hero-spiderman", () => GameDirector.Instance?.SwitchHeroMode(HeroMode.SpiderMan));
            BindClick("btn-spawn-car", () => GameDirector.Instance?.RequestSpawnVehicle());
            BindClick("btn-cycle-weather", () => DayNightWeatherManager.Instance?.CycleWeather());
            BindClick("btn-cycle-preset", () => GraphicsBudgetManager.Instance?.CyclePreset());

            // Android touch buttons
            BindClick("touch-gyro-btn", () =>
            {
                if (ApexInputHub.Instance != null)
                    ApexInputHub.Instance.GyroSteeringEnabled = !ApexInputHub.Instance.GyroSteeringEnabled;
            });
            BindClick("touch-interact", () => ApexInputHub.Instance?.TriggerVirtualInteract());
            BindClick("touch-radial", () =>
            {
                if (_radialWheel != null && ApexInputHub.Instance != null)
                {
                    bool next = _radialWheel.ClassListContains("hidden");
                    ApexInputHub.Instance.SetVirtualRadial(next);
                }
            });

            BindHold("touch-left-btn", v => ApexInputHub.Instance?.SetVirtualSteer(v ? -1f : 0f));
            BindHold("touch-right-btn", v => ApexInputHub.Instance?.SetVirtualSteer(v ? 1f : 0f));
            BindHold("touch-action-a", v => ApexInputHub.Instance?.SetVirtualJump(v, v));
            BindHold("touch-action-b", v =>
            {
                ApexInputHub.Instance?.SetVirtualBoost(v);
                ApexInputHub.Instance?.SetVirtualPrimary(v, v);
            });
        }

        private void BindClick(string name, System.Action callback)
        {
            var btn = _root.Q<Button>(name);
            if (btn != null) btn.clicked += callback;
        }

        private void BindHold(string name, System.Action<bool> onState)
        {
            var btn = _root.Q<Button>(name);
            if (btn == null) return;
            btn.RegisterCallback<PointerDownEvent>(_ => onState(true));
            btn.RegisterCallback<PointerUpEvent>(_ => onState(false));
            btn.RegisterCallback<PointerLeaveEvent>(_ => onState(false));
        }

        private void HandlePresetChanged(GraphicsPreset preset)
        {
            if (_root == null) return;
            _root.EnableInClassList("potato-mode", preset == GraphicsPreset.Potato60FPS);
        }

        private void Update()
        {
            if (_root == null) return;

            var input = ApexInputHub.Instance != null ? ApexInputHub.Instance.Current : default;
            if (input.ToggleProfilerPressed)
            {
                _profilerVisible = !_profilerVisible;
                SetVisible(_profilerPanel, _profilerVisible);
            }

            SetVisible(_radialWheel, input.RadialWheelHeld);

            // Throttle text rebuilds to 15 Hz to preserve 60 FPS on mobile CPUs
            _uiRefreshTimer += Time.unscaledDeltaTime;
            if (_uiRefreshTimer < 0.066f) return;
            _uiRefreshTimer = 0f;

            RefreshProfiler();
            RefreshContextHuds();
            RefreshWantedAndWorld();
        }

        private void RefreshProfiler()
        {
            if (!_profilerVisible || GraphicsBudgetManager.Instance == null) return;
            var g = GraphicsBudgetManager.Instance;

            _sb.Clear().Append(Mathf.RoundToInt(g.CurrentFps)).Append(" FPS");
            if (_fpsLabel != null) _fpsLabel.text = _sb.ToString();

            _sb.Clear().Append(g.SmoothedFrameTimeMs.ToString("F1")).Append(" ms");
            if (_frameTimeLabel != null) _frameTimeLabel.text = _sb.ToString();

            _sb.Clear().Append(Mathf.RoundToInt(g.AllocatedRamMB)).Append(" MB / 900 MB");
            if (_ramLabel != null) _ramLabel.text = _sb.ToString();

            _sb.Clear().Append(g.ActivePreset.ToString().ToUpperInvariant())
                .Append(" · DRS ").Append(g.CurrentRenderScale.ToString("F2")).Append('x');
            if (_presetLabel != null) _presetLabel.text = _sb.ToString();
        }

        private void RefreshContextHuds()
        {
            if (GameDirector.Instance == null) return;
            var dir = GameDirector.Instance;
            bool driving = dir.ActiveVehicle != null && dir.LatestVehicleTelemetry.IsDriving;
            var hero = dir.LatestHeroTelemetry;

            SetVisible(_drivingHud, driving);
            SetVisible(_ironManVisor, !driving && dir.ActiveHeroMode == HeroMode.IronMan && hero.TacticalVisorEnabled);
            SetVisible(_spiderManHud, !driving && dir.ActiveHeroMode == HeroMode.SpiderMan);

            if (_heroModeLabel != null)
            {
                _heroModeLabel.text = driving ? "DRIVING" : dir.ActiveHeroMode.ToString().ToUpperInvariant();
            }

            if (driving)
            {
                var vt = dir.LatestVehicleTelemetry;
                if (_carSpeedLabel != null) _carSpeedLabel.text = Mathf.RoundToInt(vt.SpeedKmh).ToString();
                if (_carGearLabel != null) _carGearLabel.text = vt.Gear < 0 ? "R" : (vt.Gear == 0 ? "N" : vt.Gear.ToString());
                if (_carRpmFill != null) _carRpmFill.style.width = Length.Percent(Mathf.Clamp01(vt.Rpm / Mathf.Max(1f, vt.MaxRpm)) * 100f);
                if (_carNitroFill != null) _carNitroFill.style.width = Length.Percent(Mathf.Clamp01(vt.NitroNormalized) * 100f);
                _carAbsLabel?.EnableInClassList("flag-pill-on", vt.AbsActive);
                _carTcsLabel?.EnableInClassList("flag-pill-on", vt.TcsActive);
                if (_carDriftLabel != null)
                {
                    _sb.Clear().Append("DRIFT ").Append(Mathf.RoundToInt(Mathf.Abs(vt.DriftAngleDeg))).Append('°');
                    _carDriftLabel.text = _sb.ToString();
                }
            }
            else if (dir.ActiveHeroMode == HeroMode.IronMan)
            {
                if (_imAltLabel != null) _imAltLabel.text = $"ALT {Mathf.RoundToInt(hero.AltitudeMeters)}m";
                if (_imMachLabel != null) _imMachLabel.text = $"MACH {hero.MachNumber:F2}";
                if (_imHeatLabel != null) _imHeatLabel.text = $"HEAT {Mathf.RoundToInt(hero.ThrusterHeatNormalized * 100f)}%";
                if (_imPowerLabel != null) _imPowerLabel.text = $"ARC {Mathf.RoundToInt(hero.PowerReserveNormalized * 100f)}%";
                if (_imLockLabel != null) _imLockLabel.text = $"LOCKS: {hero.LockedTargetCount}";
            }
            else if (dir.ActiveHeroMode == HeroMode.SpiderMan)
            {
                if (_smSpeedLabel != null) _smSpeedLabel.text = $"{Mathf.RoundToInt(hero.SpeedMs)} m/s";
                if (_smComboLabel != null) _smComboLabel.text = $"COMBO x{hero.TrickComboCount} · {Mathf.RoundToInt(hero.TrickScore)} PTS";
                SetVisible(_smZipLabel, hero.HasZipPoint);
                SetVisible(_spideySenseFlash, hero.SpideySenseActive);
            }
        }

        private void RefreshWantedAndWorld()
        {
            int stars = GameDirector.Instance != null ? GameDirector.Instance.CurrentWantedStars : 0;
            for (int i = 0; i < 5; i++)
            {
                _wantedStars[i]?.EnableInClassList("wanted-star-active", i < stars);
            }

            if (DayNightWeatherManager.Instance != null && _weatherTimeLabel != null)
            {
                float h = DayNightWeatherManager.Instance.TimeOfDayHours;
                int hr = Mathf.FloorToInt(h);
                int mn = Mathf.FloorToInt((h - hr) * 60f);
                _weatherTimeLabel.text = $"{hr:00}:{mn:00} · {DayNightWeatherManager.Instance.CurrentWeather.ToString().ToUpperInvariant()}";
            }

            if (_minimapGpsLine != null && SpringCameraRig.Instance != null)
            {
                _minimapGpsLine.style.rotate = new Rotate(Angle.Degrees(-SpringCameraRig.Instance.Yaw));
            }
        }

        private static void SetVisible(VisualElement el, bool visible)
        {
            if (el == null) return;
            el.EnableInClassList("hidden", !visible);
        }
    }
}
