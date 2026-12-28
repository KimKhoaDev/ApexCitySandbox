using System;
using UnityEngine;

namespace ApexCity.Core
{
    /// <summary>
    /// Top-level runtime coordinator linking Hero switching, active Vehicle telemetry,
    /// Graphics presets, Time/Weather, and HUD data access without circular dependencies.
    /// </summary>
    public sealed class GameDirector : MonoBehaviour
    {
        public static GameDirector Instance { get; private set; }

        public HeroMode ActiveHeroMode { get; private set; } = HeroMode.Civilian;
        public Transform ActivePlayerTransform { get; private set; }
        public IInteractableVehicle ActiveVehicle { get; private set; }

        public HeroTelemetry LatestHeroTelemetry;
        public VehicleTelemetry LatestVehicleTelemetry;
        public int CurrentWantedStars;

        public event Action<HeroMode> OnHeroModeChanged;
        public event Action<IInteractableVehicle> OnActiveVehicleChanged;
        public event Action OnSpawnVehicleRequested;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
        }

        private void Update()
        {
            if (ApexInputHub.Instance != null && ApexInputHub.Instance.Current.SpawnVehiclePressed)
            {
                RequestSpawnVehicle();
            }
        }

        public void RegisterPlayerTransform(Transform t)
        {
            ActivePlayerTransform = t;
            if (SpringCameraRig.Instance != null && ActiveVehicle == null)
            {
                SpringCameraRig.Instance.SetTarget(t);
            }
        }

        public void SwitchHeroMode(HeroMode mode)
        {
            if (ActiveHeroMode == mode) return;
            ActiveHeroMode = mode;
            LatestHeroTelemetry.Mode = mode;
            OnHeroModeChanged?.Invoke(mode);
        }

        public void SetActiveVehicle(IInteractableVehicle vehicle)
        {
            ActiveVehicle = vehicle;
            OnActiveVehicleChanged?.Invoke(vehicle);
            if (SpringCameraRig.Instance != null)
            {
                if (vehicle != null)
                {
                    SpringCameraRig.Instance.SetTarget(vehicle.Transform);
                    SpringCameraRig.Instance.ConfigureMode(isDriving: true, isFlying: false);
                }
                else if (ActivePlayerTransform != null)
                {
                    SpringCameraRig.Instance.SetTarget(ActivePlayerTransform);
                    SpringCameraRig.Instance.ConfigureMode(isDriving: false, isFlying: ActiveHeroMode == HeroMode.IronMan);
                }
            }
        }

        public void RequestSpawnVehicle()
        {
            OnSpawnVehicleRequested?.Invoke();
        }
    }
}
