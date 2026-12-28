using ApexCity.Core;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace ApexCity.Vehicles
{
    /// <summary>
    /// Production 4-wheel raycast supercar controller using Burst-compiled WheelSuspensionJob,
    /// multi-gear transmission, nitro boost, lights, pooled skidmark/smoke hooks,
    /// throttled crash mesh deformation, and WorldEventBus integration. Zero GC in Update/FixedUpdate.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public sealed class ApexVehicleController : MonoBehaviour, IInteractableVehicle, IDamageable
    {
        [Header("Seat & Interaction")]
        [SerializeField] private Transform driverSeat;
        [SerializeField] private Transform exitPoint;

        [Header("Wheel Transforms (FL, FR, RL, RR)")]
        [SerializeField] private Transform[] wheelVisuals = new Transform[4];
        [SerializeField] private Vector3[] wheelLocalOffsets = new Vector3[4]
        {
            new Vector3(-0.92f, 0.42f,  1.42f),
            new Vector3( 0.92f, 0.42f,  1.42f),
            new Vector3(-0.92f, 0.42f, -1.38f),
            new Vector3( 0.92f, 0.42f, -1.38f)
        };

        [Header("Suspension & Tires")]
        [SerializeField] private float suspensionRestLength = 0.52f;
        [SerializeField] private float wheelRadius = 0.36f;
        [SerializeField] private float springStiffness = 46000f;
        [SerializeField] private float damperStiffness = 5200f;
        [SerializeField] private float antiRollFront = 11000f;
        [SerializeField] private float antiRollRear = 9500f;
        [SerializeField] private float tireGripMu = 1.45f;
        [SerializeField] private float maxSteerAngleDeg = 32f;
        [SerializeField] private float steerSpeed = 7f;
        [SerializeField] private LayerMask groundMask = ~0;

        [Header("Drivetrain & Transmission")]
        [SerializeField] private float peakEngineTorqueNm = 780f;
        [SerializeField] private float idleRpm = 950f;
        [SerializeField] private float maxRpm = 8600f;
        [SerializeField] private float finalDriveRatio = 3.55f;
        [SerializeField] private float[] forwardGearRatios = { 3.35f, 2.22f, 1.58f, 1.22f, 0.97f, 0.79f };
        [SerializeField] private float reverseGearRatio = -3.1f;
        [SerializeField] private float brakeTorqueNm = 2400f;
        [SerializeField] private float downforceCoefficient = 1.4f;
        [SerializeField] private bool absEnabled = true;
        [SerializeField] private bool tcsEnabled = true;

        [Header("Nitro & Durability")]
        [SerializeField] private float nitroForce = 16000f;
        [SerializeField] private float nitroDrainRate = 0.32f;
        [SerializeField] private float nitroRechargeRate = 0.12f;
        [SerializeField] private float maxHealth = 1000f;
        [SerializeField] private float minCrashSpeedForEvent = 8f;

        [Header("Lights & FX Hooks")]
        [SerializeField] private Light[] headlights;
        [SerializeField] private Light[] brakeLights;
        [SerializeField] private Renderer[] brakeLightRenderers;
        [SerializeField] private GameObject skidMarkPrefab;
        [SerializeField] private GameObject tireSmokePrefab;
        [SerializeField] private float skidEmitInterval = 0.06f;

        [Header("Mesh Deformation")]
        [SerializeField] private MeshFilter deformableBodyFilter;
        [SerializeField] private bool enableMeshDeformation = true;
        [SerializeField] private float deformRadius = 1.2f;
        [SerializeField] private float deformStrength = 0.16f;
        [SerializeField] private float deformCooldown = 0.18f;

        [Header("Telemetry State")]
        [SerializeField] private bool headlightsOn = true;

        public Transform Transform => transform;
        public Transform DriverSeat => driverSeat != null ? driverSeat : transform;
        public Transform ExitPoint => exitPoint != null ? exitPoint : transform;
        public bool IsOccupied => _driver != null;
        public bool IsDestroyed => _health <= 0f;
        public VehicleTelemetry Telemetry => _telemetry;

        private Rigidbody _rb;
        private GameObject _driver;
        private VehicleTelemetry _telemetry;

        // Native buffers for zero-GC Burst physics
        private NativeArray<RaycastCommand> _rayCommands;
        private NativeArray<RaycastHit> _rayHits;
        private NativeArray<WheelJobInput> _wheelInputs;
        private NativeArray<WheelJobOutput> _wheelOutputs;
        private NativeArray<float> _wheelCompressions;
        private readonly float[] _prevCompressions = new float[4];
        private readonly float[] _wheelSpinRad = new float[4];

        // Transmission & controls
        private int _currentGear = 1; // -1 = R, 0 = N, 1..6
        private float _currentRpm = 950f;
        private float _shiftCooldown;
        private float _currentSteerDeg;
        private float _nitro = 1f;
        private float _health;

        // AI control overrides
        private bool _useAiInput;
        private float _aiThrottle;
        private float _aiBrake;
        private float _aiSteer;
        private bool _aiHandbrake;
        private bool _aiBoost;

        // Event & FX timers
        private float _highSpeedEventTimer;
        private float _skidTimer;
        private float _lastDeformTime = -10f;

        // Deformation cache
        private Mesh _deformMeshInstance;
        private Vector3[] _deformVertices;
        private bool _deformInitialized;

        // Cached shader property
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private MaterialPropertyBlock _brakeMpb;

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            _rb.mass = Mathf.Max(_rb.mass, 1480f);
            _rb.centerOfMass = new Vector3(0f, -0.35f, 0.05f);
            _rb.interpolation = RigidbodyInterpolation.Interpolate;
            _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

            _health = maxHealth;
            _currentRpm = idleRpm;
            _brakeMpb = new MaterialPropertyBlock();

            _rayCommands = new NativeArray<RaycastCommand>(4, Allocator.Persistent);
            _rayHits = new NativeArray<RaycastHit>(4, Allocator.Persistent);
            _wheelInputs = new NativeArray<WheelJobInput>(4, Allocator.Persistent);
            _wheelOutputs = new NativeArray<WheelJobOutput>(4, Allocator.Persistent);
            _wheelCompressions = new NativeArray<float>(4, Allocator.Persistent);

            ApplyHeadlightState(headlightsOn);
        }

        private void OnDestroy()
        {
            if (_rayCommands.IsCreated) _rayCommands.Dispose();
            if (_rayHits.IsCreated) _rayHits.Dispose();
            if (_wheelInputs.IsCreated) _wheelInputs.Dispose();
            if (_wheelOutputs.IsCreated) _wheelOutputs.Dispose();
            if (_wheelCompressions.IsCreated) _wheelCompressions.Dispose();
        }

        public void ConfigureProceduralRig(Transform[] wheels, Transform seat, Transform exit, Light[] frontLights, Light[] rearLights, MeshFilter bodyFilter)
        {
            if (wheels != null && wheels.Length == 4) wheelVisuals = wheels;
            driverSeat = seat;
            exitPoint = exit;
            headlights = frontLights;
            brakeLights = rearLights;
            deformableBodyFilter = bodyFilter;
            ApplyHeadlightState(headlightsOn);
        }

        public void SetAiInputs(float throttle, float brake, float steer, bool handbrake, bool boost = false)
        {
            _useAiInput = true;
            _aiThrottle = Mathf.Clamp01(throttle);
            _aiBrake = Mathf.Clamp01(brake);
            _aiSteer = Mathf.Clamp(steer, -1f, 1f);
            _aiHandbrake = handbrake;
            _aiBoost = boost;
        }

        public void ClearAiControl()
        {
            _useAiInput = false;
            _aiThrottle = 0f;
            _aiBrake = 0f;
            _aiSteer = 0f;
            _aiHandbrake = false;
            _aiBoost = false;
        }

        public void EnterVehicle(GameObject driver)
        {
            if (driver == null || _driver != null) return;
            _driver = driver;
            _useAiInput = false;

            if (WorldEventBus.Instance != null)
            {
                WorldEventBus.Instance.Publish(WorldEventType.VehicleTheft, transform.position, 42f, 0.7f);
            }
            if (GameDirector.Instance != null)
            {
                GameDirector.Instance.SetActiveVehicle(this);
            }
        }

        public void ExitVehicle()
        {
            if (_driver == null) return;
            _driver = null;

            if (GameDirector.Instance != null && ReferenceEquals(GameDirector.Instance.ActiveVehicle, this))
            {
                GameDirector.Instance.SetActiveVehicle(null);
            }
        }

        public VehicleTelemetry GetTelemetry() => _telemetry;

        public void ApplyDamage(float amount, Vector3 hitPoint, Vector3 impulse)
        {
            if (IsDestroyed || amount <= 0f) return;
            _health = Mathf.Max(0f, _health - amount);
            _rb.AddForceAtPosition(impulse, hitPoint, ForceMode.Impulse);

            if (enableMeshDeformation)
            {
                TryDeformMesh(hitPoint, impulse.magnitude * 0.0025f);
            }

            if (IsDestroyed && WorldEventBus.Instance != null)
            {
                WorldEventBus.Instance.Publish(WorldEventType.Explosion, transform.position, 70f, 1f);
                _rb.AddForce(Vector3.up * 6f, ForceMode.VelocityChange);
            }
        }

        private void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;
            if (dt <= 0.0001f) return;

            float throttle = 0f;
            float brake = 0f;
            float steerInput = 0f;
            bool handbrake = false;
            bool boost = false;

            if (_driver != null && ApexInputHub.Instance != null)
            {
                InputFrame frame = ApexInputHub.Instance.Current;
                throttle = frame.Throttle;
                brake = frame.Brake;
                steerInput = frame.Steer;
                handbrake = frame.HandbrakeOrDescend;
                boost = frame.SprintOrBoost;

                if (frame.ToggleVisorPressed)
                {
                    headlightsOn = !headlightsOn;
                    ApplyHeadlightState(headlightsOn);
                }
            }
            else if (_useAiInput)
            {
                throttle = _aiThrottle;
                brake = _aiBrake;
                steerInput = _aiSteer;
                handbrake = _aiHandbrake;
                boost = _aiBoost;
            }
            else
            {
                brake = 0.35f; // gentle parking hold when unoccupied
            }

            float forwardSpeed = Vector3.Dot(_rb.linearVelocity, transform.forward);
            float speedKmh = _rb.linearVelocity.magnitude * 3.6f;

            // Smooth steering with slight high-speed sensitivity reduction
            float speedFactor = Mathf.Lerp(1f, 0.45f, Mathf.Clamp01(speedKmh / 240f));
            float targetSteerDeg = steerInput * maxSteerAngleDeg * speedFactor;
            _currentSteerDeg = Mathf.MoveTowards(_currentSteerDeg, targetSteerDeg, steerSpeed * maxSteerAngleDeg * dt);

            // Multi-gear transmission & RPM simulation
            UpdateTransmission(ref throttle, ref brake, forwardSpeed, dt);

            float gearRatio = GetActiveGearRatio();
            float torqueCurve = EvaluateTorqueCurve(_currentRpm / maxRpm);
            float engineTorque = throttle * peakEngineTorqueNm * torqueCurve * gearRatio * finalDriveRatio;
            if (_shiftCooldown > 0f || IsDestroyed) engineTorque = 0f;

            // All-wheel drive split (35% front / 65% rear for sports drift balance)
            float frontTorquePerWheel = engineTorque * 0.175f;
            float rearTorquePerWheel = engineTorque * 0.325f;
            float brakePerWheel = brake * brakeTorqueNm;

            Vector3 up = transform.up;
            Vector3 right = transform.right;
            Vector3 forward = transform.forward;
            float rayLength = suspensionRestLength + wheelRadius;
            QueryParameters qp = new QueryParameters(groundMask, false, QueryTriggerInteraction.Ignore, false);

            for (int i = 0; i < 4; i++)
            {
                Vector3 worldAnchor = transform.TransformPoint(wheelLocalOffsets[i]);
                _rayCommands[i] = new RaycastCommand(worldAnchor, -up, qp, rayLength);
            }

            JobHandle rayHandle = RaycastCommand.ScheduleBatch(_rayCommands, _rayHits, 1, default);
            rayHandle.Complete();

            int groundedCount = 0;
            float massShare = _rb.mass * 0.25f;

            for (int i = 0; i < 4; i++)
            {
                RaycastHit hit = _rayHits[i];
                bool grounded = hit.collider != null;
                if (grounded) groundedCount++;

                float comp = grounded ? Mathf.Max(0f, suspensionRestLength - Mathf.Clamp(hit.distance - wheelRadius, 0f, suspensionRestLength)) : 0f;
                _wheelCompressions[i] = comp;

                Vector3 worldAnchor = transform.TransformPoint(wheelLocalOffsets[i]);
                Vector3 pointVel = _rb.GetPointVelocity(worldAnchor);

                bool isFront = i < 2;
                bool isLeft = (i % 2) == 0;

                _wheelInputs[i] = new WheelJobInput
                {
                    Grounded = grounded ? 1 : 0,
                    HitDistance = hit.distance,
                    RestLength = suspensionRestLength,
                    WheelRadius = wheelRadius,
                    PrevCompression = _prevCompressions[i],
                    SpringStiffness = springStiffness,
                    DamperStiffness = damperStiffness,
                    DriveTorque = isFront ? frontTorquePerWheel : rearTorquePerWheel,
                    BrakeTorque = brakePerWheel,
                    SteerAngleRad = isFront ? _currentSteerDeg * Mathf.Deg2Rad : 0f,
                    TireGripMu = tireGripMu,
                    MassShare = massShare,
                    IsFront = isFront ? 1 : 0,
                    IsLeft = isLeft ? 1 : 0,
                    HandbrakeActive = handbrake ? 1 : 0,
                    WheelUp = up,
                    WheelRight = right,
                    WheelForward = forward,
                    PointVelocity = pointVel
                };
            }

            WheelSuspensionJob job = new WheelSuspensionJob
            {
                Inputs = _wheelInputs,
                CurrentCompressions = _wheelCompressions,
                Outputs = _wheelOutputs,
                DeltaTime = dt,
                AntiRollStiffnessFront = antiRollFront,
                AntiRollStiffnessRear = antiRollRear,
                AbsEnabled = absEnabled ? 1f : 0f,
                TcsEnabled = tcsEnabled ? 1f : 0f,
                BrakeInput = brake,
                ThrottleInput = throttle
            };

            JobHandle jobHandle = job.Schedule(4, 1);
            jobHandle.Complete();

            bool anyAbs = false;
            bool anyTcs = false;
            float maxSlip = 0f;

            for (int i = 0; i < 4; i++)
            {
                WheelJobOutput outp = _wheelOutputs[i];
                _prevCompressions[i] = outp.Compression;

                if (outp.AbsTriggered != 0) anyAbs = true;
                if (outp.TcsTriggered != 0) anyTcs = true;
                float slipMag = Mathf.Abs(outp.SlipRatio);
                if (slipMag > maxSlip) maxSlip = slipMag;

                if (_rayHits[i].collider != null)
                {
                    Vector3 worldAnchor = transform.TransformPoint(wheelLocalOffsets[i]);
                    _rb.AddForceAtPosition(outp.TotalForce, worldAnchor, ForceMode.Force);
                }

                UpdateWheelVisual(i, outp.Compression, forwardSpeed, dt);
            }

            // Aerodynamic downforce keeps supercar planted at high speed
            if (groundedCount > 0)
            {
                float speedSq = _rb.linearVelocity.sqrMagnitude;
                _rb.AddForce(-up * (speedSq * downforceCoefficient), ForceMode.Force);
            }

            // Nitro boost
            bool boosting = boost && _nitro > 0.05f && throttle > 0.1f && !IsDestroyed;
            if (boosting)
            {
                _nitro = Mathf.Max(0f, _nitro - nitroDrainRate * dt);
                _rb.AddForce(forward * nitroForce, ForceMode.Force);
                if (_driver != null && SpringCameraRig.Instance != null)
                {
                    SpringCameraRig.Instance.AddShake(0.015f);
                }
            }
            else
            {
                _nitro = Mathf.Min(1f, _nitro + nitroRechargeRate * dt);
            }

            // Drift angle calculation
            float driftAngleDeg = 0f;
            Vector3 horizVel = _rb.linearVelocity;
            horizVel.y = 0f;
            if (horizVel.sqrMagnitude > 4f)
            {
                Vector3 fwdFlat = forward;
                fwdFlat.y = 0f;
                driftAngleDeg = Vector3.SignedAngle(fwdFlat.normalized, horizVel.normalized, Vector3.up);
            }

            // Brake lights
            UpdateBrakeLights(brake > 0.1f || handbrake);

            // Pooled skidmarks & smoke
            UpdateTireEffects(Mathf.Abs(driftAngleDeg), maxSlip, groundedCount, dt);

            // High-speed world event publishing
            if (speedKmh > 85f)
            {
                _highSpeedEventTimer -= dt;
                if (_highSpeedEventTimer <= 0f && WorldEventBus.Instance != null)
                {
                    _highSpeedEventTimer = 0.75f;
                    WorldEventBus.Instance.Publish(WorldEventType.HighSpeedVehicle, transform.position, 45f, Mathf.Clamp01(speedKmh / 240f));
                }
            }

            _telemetry = new VehicleTelemetry
            {
                IsDriving = IsOccupied,
                SpeedKmh = speedKmh,
                Rpm = _currentRpm,
                MaxRpm = maxRpm,
                Gear = _currentGear,
                NitroNormalized = _nitro,
                DriftAngleDeg = driftAngleDeg,
                AbsActive = anyAbs,
                TcsActive = anyTcs,
                HeadlightsOn = headlightsOn,
                HealthNormalized = maxHealth > 0f ? _health / maxHealth : 0f
            };

            if (IsOccupied && GameDirector.Instance != null)
            {
                GameDirector.Instance.LatestVehicleTelemetry = _telemetry;
            }
        }

        private void UpdateTransmission(ref float throttle, ref float brake, float forwardSpeed, float dt)
        {
            if (_shiftCooldown > 0f) _shiftCooldown -= dt;

            // Swap into reverse seamlessly when holding brake at low speed
            if (brake > 0.2f && throttle < 0.05f && forwardSpeed < 1.2f)
            {
                _currentGear = -1;
                float temp = throttle;
                throttle = brake;
                brake = temp;
            }
            else if (throttle > 0.2f && _currentGear < 1 && forwardSpeed > -1.2f)
            {
                _currentGear = 1;
            }

            float wheelRpm = Mathf.Abs(forwardSpeed) / Mathf.Max(0.2f, 2f * Mathf.PI * wheelRadius) * 60f;
            float ratioAbs = Mathf.Abs(GetActiveGearRatio());
            float targetRpm = Mathf.Clamp(wheelRpm * ratioAbs * finalDriveRatio, idleRpm, maxRpm);
            if (throttle > 0.1f && Mathf.Abs(forwardSpeed) < 2f)
            {
                targetRpm = Mathf.Max(targetRpm, idleRpm + throttle * 3200f);
            }

            _currentRpm = Mathf.Lerp(_currentRpm, targetRpm, dt * 10f);

            // Auto-shift forward gears
            if (_currentGear >= 1 && _shiftCooldown <= 0f)
            {
                if (_currentRpm > maxRpm * 0.9f && _currentGear < forwardGearRatios.Length)
                {
                    _currentGear++;
                    _shiftCooldown = 0.14f;
                }
                else if (_currentRpm < maxRpm * 0.42f && _currentGear > 1)
                {
                    _currentGear--;
                    _shiftCooldown = 0.12f;
                }
            }
        }

        private float GetActiveGearRatio()
        {
            if (_currentGear == -1) return reverseGearRatio;
            if (_currentGear == 0) return 0f;
            int idx = Mathf.Clamp(_currentGear - 1, 0, forwardGearRatios.Length - 1);
            return forwardGearRatios[idx];
        }

        private static float EvaluateTorqueCurve(float rpmNorm)
        {
            rpmNorm = Mathf.Clamp01(rpmNorm);
            // Smooth sports engine curve peaking around 70% redline
            return Mathf.Clamp(0.55f + 0.55f * Mathf.Sin(rpmNorm * Mathf.PI * 0.85f), 0.45f, 1.05f);
        }

        private void UpdateWheelVisual(int index, float compression, float forwardSpeed, float dt)
        {
            if (wheelVisuals == null || index >= wheelVisuals.Length) return;
            Transform wt = wheelVisuals[index];
            if (wt == null) return;

            Vector3 localPos = wheelLocalOffsets[index];
            localPos.y -= (suspensionRestLength - compression);
            wt.localPosition = localPos;

            float spinDelta = (forwardSpeed / Mathf.Max(0.15f, wheelRadius)) * dt;
            _wheelSpinRad[index] += spinDelta;
            float steerDeg = index < 2 ? _currentSteerDeg : 0f;
            wt.localRotation = Quaternion.Euler(_wheelSpinRad[index] * Mathf.Rad2Deg, steerDeg, 0f);
        }

        private void UpdateBrakeLights(bool braking)
        {
            if (brakeLights != null)
            {
                for (int i = 0; i < brakeLights.Length; i++)
                {
                    if (brakeLights[i] != null) brakeLights[i].enabled = braking;
                }
            }

            if (brakeLightRenderers != null && _brakeMpb != null)
            {
                Color c = braking ? new Color(3.2f, 0.08f, 0.08f) : new Color(0.25f, 0.01f, 0.01f);
                _brakeMpb.SetColor(EmissionColorId, c);
                for (int i = 0; i < brakeLightRenderers.Length; i++)
                {
                    if (brakeLightRenderers[i] != null) brakeLightRenderers[i].SetPropertyBlock(_brakeMpb);
                }
            }
        }

        private void ApplyHeadlightState(bool enabledState)
        {
            if (headlights == null) return;
            for (int i = 0; i < headlights.Length; i++)
            {
                if (headlights[i] != null) headlights[i].enabled = enabledState;
            }
        }

        private void UpdateTireEffects(float absDriftDeg, float maxSlip, int groundedCount, float dt)
        {
            if (groundedCount == 0 || (absDriftDeg < 14f && maxSlip < 0.45f)) return;
            if (skidMarkPrefab == null && tireSmokePrefab == null) return;
            if (ObjectPoolManager.Instance == null) return;

            _skidTimer -= dt;
            if (_skidTimer > 0f) return;
            _skidTimer = skidEmitInterval;

            for (int i = 2; i < 4; i++)
            {
                RaycastHit hit = _rayHits[i];
                if (hit.collider == null) continue;

                if (skidMarkPrefab != null)
                {
                    Quaternion rot = Quaternion.LookRotation(transform.forward, hit.normal);
                    ObjectPoolManager.Instance.Spawn(skidMarkPrefab, hit.point + hit.normal * 0.02f, rot);
                }
                if (tireSmokePrefab != null)
                {
                    ObjectPoolManager.Instance.Spawn(tireSmokePrefab, hit.point + hit.normal * 0.1f, Quaternion.identity);
                }
            }
        }

        private void OnCollisionEnter(Collision collision)
        {
            float impactSpeed = collision.relativeVelocity.magnitude;
            if (impactSpeed < minCrashSpeedForEvent) return;

            float severity = Mathf.Clamp01(impactSpeed / 38f);
            ContactPoint contact = collision.GetContact(0);

            if (WorldEventBus.Instance != null)
            {
                WorldEventBus.Instance.Publish(WorldEventType.VehicleCrash, contact.point, 55f, severity);
            }

            if (_driver != null && SpringCameraRig.Instance != null)
            {
                SpringCameraRig.Instance.AddShake(severity * 0.65f);
            }

            float dmg = impactSpeed * 2.4f;
            _health = Mathf.Max(0f, _health - dmg);

            if (enableMeshDeformation)
            {
                TryDeformMesh(contact.point, severity);
            }
        }

        private void TryDeformMesh(Vector3 worldHitPoint, float severity)
        {
            if (deformableBodyFilter == null) return;
            if (Time.time - _lastDeformTime < deformCooldown) return;
            _lastDeformTime = Time.time;

            if (!_deformInitialized)
            {
                _deformInitialized = true;
                Mesh src = deformableBodyFilter.sharedMesh;
                if (src == null || !src.isReadable) return;
                _deformMeshInstance = Instantiate(src);
                deformableBodyFilter.sharedMesh = _deformMeshInstance;
                _deformVertices = _deformMeshInstance.vertices;
            }

            if (_deformMeshInstance == null || _deformVertices == null) return;

            Transform mt = deformableBodyFilter.transform;
            Vector3 localHit = mt.InverseTransformPoint(worldHitPoint);
            float radiusSq = deformRadius * deformRadius;
            Vector3 inwardDir = -localHit.normalized;
            bool modified = false;

            for (int i = 0; i < _deformVertices.Length; i++)
            {
                Vector3 v = _deformVertices[i];
                float dSq = (v - localHit).sqrMagnitude;
                if (dSq > radiusSq) continue;

                float falloff = 1f - Mathf.Sqrt(dSq) / deformRadius;
                _deformVertices[i] = v + inwardDir * (deformStrength * severity * falloff);
                modified = true;
            }

            if (modified)
            {
                _deformMeshInstance.vertices = _deformVertices;
                _deformMeshInstance.RecalculateNormals();
            }
        }
    }
}
