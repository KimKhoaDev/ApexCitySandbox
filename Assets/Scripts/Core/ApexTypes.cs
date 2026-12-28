using System;
using UnityEngine;

namespace ApexCity.Core
{
    public enum GraphicsPreset
    {
        Potato60FPS = 0,
        Balanced = 1,
        Ultra = 2
    }

    public enum HeroMode
    {
        Civilian = 0,
        IronMan = 1,
        SpiderMan = 2
    }

    public enum WeatherType
    {
        Clear = 0,
        GoldenSunset = 1,
        Overcast = 2,
        Rain = 3,
        Storm = 4
    }

    public enum NpcState
    {
        Walking = 0,
        IdleChat = 1,
        PhoneCheck = 2,
        WaitingCrosswalk = 3,
        SeekingShelter = 4,
        FilmingHero = 5,
        Fleeing = 6,
        Cowering = 7,
        ReportingCrime = 8,
        Confronting = 9
    }

    public enum WorldEventType
    {
        None = 0,
        Explosion = 1,
        Gunfire = 2,
        HighSpeedVehicle = 3,
        VehicleCrash = 4,
        HeroFlight = 5,
        HeroWebSwing = 6,
        HeroCombat = 7,
        VehicleTheft = 8,
        PoliceSiren = 9
    }

    public struct WorldEvent
    {
        public WorldEventType Type;
        public Vector3 Position;
        public float Radius;
        public float Severity; // 0..1
        public float Timestamp;
    }

    public struct VehicleTelemetry
    {
        public bool IsDriving;
        public float SpeedKmh;
        public float Rpm;
        public float MaxRpm;
        public int Gear; // -1 = R, 0 = N, 1..6 = Forward
        public float NitroNormalized;
        public float DriftAngleDeg;
        public bool AbsActive;
        public bool TcsActive;
        public bool HeadlightsOn;
        public float HealthNormalized;
    }

    public struct HeroTelemetry
    {
        public HeroMode Mode;
        public float SpeedMs;
        public float AltitudeMeters;
        public float MachNumber;
        public float ThrusterHeatNormalized;
        public float PowerReserveNormalized;
        public bool IsFlying;
        public bool IsSupersonic;
        public bool TacticalVisorEnabled;
        public int LockedTargetCount;
        public bool IsWebSwinging;
        public bool IsWallRunning;
        public bool HasZipPoint;
        public Vector3 ZipPointWorldPos;
        public int TrickComboCount;
        public float TrickScore;
        public bool SpideySenseActive;
        public float HealthNormalized;
    }

    public interface IDamageable
    {
        void ApplyDamage(float amount, Vector3 hitPoint, Vector3 impulse);
        bool IsDestroyed { get; }
    }

    public interface IInteractableVehicle
    {
        Transform Transform { get; }
        Transform DriverSeat { get; }
        Transform ExitPoint { get; }
        bool IsOccupied { get; }
        void EnterVehicle(GameObject driver);
        void ExitVehicle();
        VehicleTelemetry GetTelemetry();
    }
}
