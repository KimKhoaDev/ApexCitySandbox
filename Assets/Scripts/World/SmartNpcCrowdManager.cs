using ApexCity.Core;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace ApexCity.World
{
    /// <summary>
    /// Individual smart pedestrian component supporting procedural limb animation,
    /// daily routine state tracking, and IDamageable knockback/ragdoll reaction.
    /// </summary>
    public sealed class SmartNpcAgent : MonoBehaviour, IDamageable
    {
        public int SlotIndex { get; set; }
        public NpcState CurrentState { get; set; } = NpcState.Walking;
        public float Courage { get; set; } = 0.5f;
        public float Curiosity { get; set; } = 0.5f;
        public float WalkSpeed { get; set; } = 1.65f;
        public float RoutineTimer { get; set; }
        public float CrimeReportCooldown { get; set; }
        public float AnimPhase { get; set; }
        public Vector3 TargetPoint { get; set; }

        public Transform HeadPivot { get; set; }
        public Transform LeftArmPivot { get; set; }
        public Transform RightArmPivot { get; set; }
        public Transform LeftLegPivot { get; set; }
        public Transform RightLegPivot { get; set; }

        public bool IsDestroyed { get; private set; }
        public bool IsKnockedOut { get; private set; }

        private float _health = 60f;
        private float _knockoutTimer;
        private Vector3 _knockVelocity;

        public void ResetAgent(float courage, float curiosity, float walkSpeed, Vector3 spawnPos, Vector3 targetPos)
        {
            Courage = courage;
            Curiosity = curiosity;
            WalkSpeed = walkSpeed;
            TargetPoint = targetPos;
            CurrentState = NpcState.Walking;
            IsDestroyed = false;
            IsKnockedOut = false;
            _health = 60f;
            _knockoutTimer = 0f;
            _knockVelocity = Vector3.zero;
            RoutineTimer = UnityEngine.Random.Range(4f, 12f);
            AnimPhase = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            transform.SetPositionAndRotation(spawnPos, Quaternion.identity);
        }

        public void ApplyDamage(float amount, Vector3 hitPoint, Vector3 impulse)
        {
            if (IsKnockedOut) return;

            _health -= amount;
            _knockVelocity = Vector3.ClampMagnitude(impulse * 0.25f, 18f);
            _knockVelocity.y = Mathf.Clamp(_knockVelocity.y + 4.5f, 2f, 10f);
            IsKnockedOut = true;
            _knockoutTimer = _health <= 0f ? 6f : 3f;
            IsDestroyed = _health <= 0f;
            CurrentState = NpcState.Cowering;

            if (WorldEventBus.Instance != null)
            {
                WorldEventBus.Instance.Publish(WorldEventType.HeroCombat, hitPoint, 36f, 0.75f);
            }
        }

        public bool TickKnockout(float dt)
        {
            if (!IsKnockedOut) return false;

            _knockoutTimer -= dt;
            Vector3 pos = transform.position;
            pos += _knockVelocity * dt;
            _knockVelocity.y -= 18f * dt;
            if (pos.y < 0.2f)
            {
                pos.y = 0.2f;
                _knockVelocity.x *= 0.85f;
                _knockVelocity.z *= 0.85f;
                _knockVelocity.y = 0f;
            }
            transform.position = pos;
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.Euler(86f, transform.eulerAngles.y, 0f), dt * 10f);

            if (_knockoutTimer <= 0f)
            {
                IsKnockedOut = false;
                IsDestroyed = false;
                _health = 60f;
                Vector3 upRot = transform.eulerAngles;
                transform.rotation = Quaternion.Euler(0f, upRot.y, 0f);
                return false;
            }
            return true;
        }

        public void UpdateProceduralAnimation(float dt, float speed)
        {
            if (LeftLegPivot == null || RightLegPivot == null || LeftArmPivot == null || RightArmPivot == null) return;

            float swingFreq = CurrentState == NpcState.Fleeing ? 12f : 7.5f;
            float swingAmp = 0f;
            float rightArmLift = 0f;
            float leftArmLift = 0f;
            float headPitch = 0f;

            switch (CurrentState)
            {
                case NpcState.Walking:
                case NpcState.SeekingShelter:
                    AnimPhase += dt * swingFreq * Mathf.Clamp01(speed * 0.55f);
                    swingAmp = Mathf.Clamp(speed * 16f, 0f, 44f);
                    break;
                case NpcState.Fleeing:
                    AnimPhase += dt * swingFreq;
                    swingAmp = 52f;
                    break;
                case NpcState.FilmingHero:
                    swingAmp = 0f;
                    rightArmLift = -85f;
                    leftArmLift = -72f;
                    headPitch = -18f;
                    break;
                case NpcState.PhoneCheck:
                    swingAmp = 0f;
                    rightArmLift = -65f;
                    headPitch = 28f;
                    break;
                case NpcState.Cowering:
                    swingAmp = 0f;
                    leftArmLift = -115f;
                    rightArmLift = -115f;
                    headPitch = 38f;
                    break;
                case NpcState.IdleChat:
                    AnimPhase += dt * 3.5f;
                    rightArmLift = -22f + Mathf.Sin(AnimPhase) * 14f;
                    break;
                case NpcState.ReportingCrime:
                    swingAmp = 0f;
                    rightArmLift = -108f; // Holding phone to ear to call police
                    headPitch = 10f;
                    break;
                case NpcState.Confronting:
                    AnimPhase += dt * 5.0f;
                    rightArmLift = -75f + Mathf.Sin(AnimPhase) * 18f;
                    leftArmLift = -55f;
                    break;
                case NpcState.WaitingCrosswalk:
                    swingAmp = 0f;
                    break;
            }

            float legAngle = Mathf.Sin(AnimPhase) * swingAmp;
            LeftLegPivot.localRotation = Quaternion.Euler(legAngle, 0f, 0f);
            RightLegPivot.localRotation = Quaternion.Euler(-legAngle, 0f, 0f);

            if (CurrentState == NpcState.Walking || CurrentState == NpcState.Fleeing || CurrentState == NpcState.SeekingShelter)
            {
                LeftArmPivot.localRotation = Quaternion.Euler(-legAngle * 0.8f, 0f, 0f);
                RightArmPivot.localRotation = Quaternion.Euler(legAngle * 0.8f, 0f, 0f);
            }
            else
            {
                LeftArmPivot.localRotation = Quaternion.Euler(leftArmLift, 0f, 0f);
                RightArmPivot.localRotation = Quaternion.Euler(rightArmLift, 0f, 0f);
            }

            if (HeadPivot != null)
            {
                HeadPivot.localRotation = Quaternion.Euler(headPitch, 0f, 0f);
            }
        }
    }

    /// <summary>
    /// Manages a pooled crowd of smart NPCs around the player driven by Burst-compiled
    /// NpcSteeringJob with zero GC allocations in Update.
    /// Crowd density adapts to GraphicsPreset: Potato=60, Balanced=120, Ultra=200.
    /// </summary>
    public sealed class SmartNpcCrowdManager : MonoBehaviour
    {
        public static SmartNpcCrowdManager Instance { get; private set; }

        [Header("Crowd Density by Preset")]
        [SerializeField] private int potatoCrowdCount = 60;
        [SerializeField] private int balancedCrowdCount = 120;
        [SerializeField] private int ultraCrowdCount = 200;

        [Header("Streaming Ring")]
        [SerializeField] private float spawnRadius = 115f;
        [SerializeField] private float despawnRadius = 140f;

        private const int MaxCapacity = 200;
        private int _activeCount;
        private SmartNpcAgent[] _agents;
        private GameObject _npcPrefab;
        private Transform _crowdRoot;

        // Native buffers (allocated once, disposed in OnDestroy)
        private NativeArray<float3> _positions;
        private NativeArray<float3> _velocities;
        private NativeArray<float3> _targets;
        private NativeArray<float> _walkSpeeds;
        private NativeArray<float> _courage;
        private NativeArray<float> _curiosity;
        private NativeArray<float3> _outDesiredVelocities;
        private NativeArray<float3> _outLookDirections;
        private NativeArray<int> _outStates;
        private NativeArray<int> _shouldEvaluate;
        private int _frameCounter;
        private float _globalCrimeReportCooldown;

        private NativeArray<float3> _vehiclePositions;
        private NativeArray<float3> _vehicleVelocities;
        private NativeArray<float3> _shelterPositions;
        private NativeArray<float3> _crosswalkPositions;
        private NativeArray<int> _crosswalkLightStates;

        private Mesh _capsuleMesh;
        private Mesh _boxMesh;
        private Material[] _shirtMaterials;
        private Material _skinMaterial;
        private Material _pantsMaterial;
        private bool _initialized;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
        }

        private void Start()
        {
            InitializeCrowd();
        }

        private void OnDestroy()
        {
            if (_positions.IsCreated) _positions.Dispose();
            if (_velocities.IsCreated) _velocities.Dispose();
            if (_targets.IsCreated) _targets.Dispose();
            if (_walkSpeeds.IsCreated) _walkSpeeds.Dispose();
            if (_courage.IsCreated) _courage.Dispose();
            if (_curiosity.IsCreated) _curiosity.Dispose();
            if (_outDesiredVelocities.IsCreated) _outDesiredVelocities.Dispose();
            if (_outLookDirections.IsCreated) _outLookDirections.Dispose();
            if (_outStates.IsCreated) _outStates.Dispose();
            if (_shouldEvaluate.IsCreated) _shouldEvaluate.Dispose();
            if (_vehiclePositions.IsCreated) _vehiclePositions.Dispose();
            if (_vehicleVelocities.IsCreated) _vehicleVelocities.Dispose();
            if (_shelterPositions.IsCreated) _shelterPositions.Dispose();
            if (_crosswalkPositions.IsCreated) _crosswalkPositions.Dispose();
            if (_crosswalkLightStates.IsCreated) _crosswalkLightStates.Dispose();

            if (GraphicsBudgetManager.Instance != null)
            {
                GraphicsBudgetManager.Instance.OnPresetChanged -= OnPresetChanged;
            }
        }

        private void OnPresetChanged(GraphicsPreset preset)
        {
            ApplyTargetCrowdSize(GetTargetCountForPreset(preset));
        }

        private int GetTargetCountForPreset(GraphicsPreset preset)
        {
            switch (preset)
            {
                case GraphicsPreset.Potato60FPS: return Mathf.Min(potatoCrowdCount, MaxCapacity);
                case GraphicsPreset.Balanced: return Mathf.Min(balancedCrowdCount, MaxCapacity);
                default: return Mathf.Min(ultraCrowdCount, MaxCapacity);
            }
        }

        private void InitializeCrowd()
        {
            if (_initialized) return;

            _crowdRoot = new GameObject("[SmartNpcCrowd]").transform;
            _crowdRoot.SetParent(transform, false);

            BuildSharedNpcAssets();
            _npcPrefab = BuildNpcPrefab();

            _agents = new SmartNpcAgent[MaxCapacity];
            _positions = new NativeArray<float3>(MaxCapacity, Allocator.Persistent);
            _velocities = new NativeArray<float3>(MaxCapacity, Allocator.Persistent);
            _targets = new NativeArray<float3>(MaxCapacity, Allocator.Persistent);
            _walkSpeeds = new NativeArray<float>(MaxCapacity, Allocator.Persistent);
            _courage = new NativeArray<float>(MaxCapacity, Allocator.Persistent);
            _curiosity = new NativeArray<float>(MaxCapacity, Allocator.Persistent);
            _outDesiredVelocities = new NativeArray<float3>(MaxCapacity, Allocator.Persistent);
            _outLookDirections = new NativeArray<float3>(MaxCapacity, Allocator.Persistent);
            _outStates = new NativeArray<int>(MaxCapacity, Allocator.Persistent);
            _shouldEvaluate = new NativeArray<int>(MaxCapacity, Allocator.Persistent);

            _vehiclePositions = new NativeArray<float3>(64, Allocator.Persistent);
            _vehicleVelocities = new NativeArray<float3>(64, Allocator.Persistent);

            CityRoadGraph graph = CityWorldGenerator.Instance != null ? CityWorldGenerator.Instance.RoadGraph : null;
            int shelterCount = graph != null ? Mathf.Max(1, graph.ShelterAlcoves.Count) : 1;
            int cwCount = graph != null ? Mathf.Max(1, graph.Crosswalks.Count) : 1;

            _shelterPositions = new NativeArray<float3>(shelterCount, Allocator.Persistent);
            _crosswalkPositions = new NativeArray<float3>(cwCount, Allocator.Persistent);
            _crosswalkLightStates = new NativeArray<int>(cwCount, Allocator.Persistent);

            if (graph != null)
            {
                for (int i = 0; i < graph.ShelterAlcoves.Count; i++)
                {
                    Vector3 s = graph.ShelterAlcoves[i];
                    _shelterPositions[i] = new float3(s.x, s.y, s.z);
                }
                for (int i = 0; i < graph.Crosswalks.Count; i++)
                {
                    Vector3 c = graph.Crosswalks[i].Position;
                    _crosswalkPositions[i] = new float3(c.x, c.y, c.z);
                }
            }

            if (ObjectPoolManager.Instance != null)
            {
                ObjectPoolManager.Instance.Prewarm(_npcPrefab, MaxCapacity);
            }

            for (int i = 0; i < MaxCapacity; i++)
            {
                GameObject go = ObjectPoolManager.Instance != null
                    ? ObjectPoolManager.Instance.Spawn(_npcPrefab, Vector3.zero, Quaternion.identity, _crowdRoot)
                    : Instantiate(_npcPrefab, _crowdRoot);
                SmartNpcAgent agent = go.GetComponent<SmartNpcAgent>();
                agent.SlotIndex = i;
                go.SetActive(false);
                _agents[i] = agent;
            }

            GraphicsPreset preset = GraphicsBudgetManager.Instance != null
                ? GraphicsBudgetManager.Instance.ActivePreset
                : GraphicsPreset.Potato60FPS;
            ApplyTargetCrowdSize(GetTargetCountForPreset(preset));

            if (GraphicsBudgetManager.Instance != null)
            {
                GraphicsBudgetManager.Instance.OnPresetChanged += OnPresetChanged;
            }

            _initialized = true;
        }

        private void ApplyTargetCrowdSize(int newCount)
        {
            Vector3 center = GetPlayerPosition();
            for (int i = 0; i < MaxCapacity; i++)
            {
                SmartNpcAgent agent = _agents[i];
                if (i < newCount)
                {
                    if (!agent.gameObject.activeSelf)
                    {
                        agent.gameObject.SetActive(true);
                        RespawnAgent(agent, center);
                    }
                }
                else
                {
                    if (agent.gameObject.activeSelf)
                    {
                        agent.gameObject.SetActive(false);
                    }
                }
            }
            _activeCount = newCount;
        }

        private void Update()
        {
            if (!_initialized || _activeCount == 0) return;

            float dt = Time.deltaTime;
            Vector3 playerPos = GetPlayerPosition();
            float despawnDistSq = despawnRadius * despawnRadius;

            CityRoadGraph graph = CityWorldGenerator.Instance != null ? CityWorldGenerator.Instance.RoadGraph : null;
            float blockSpacing = graph != null ? graph.BlockSpacing : 64f;
            float roadHalfWidth = graph != null ? graph.RoadWidth * 0.5f : 7f;
            float sidewalkWidth = graph != null ? graph.SidewalkWidth : 4.5f;
            float gridHalfSpan = graph != null ? graph.GridMaxCoord : 256f;

            // Update crosswalk traffic signal phase
            if (graph != null)
            {
                float worldTime = Time.time;
                for (int c = 0; c < graph.Crosswalks.Count; c++)
                {
                    CrosswalkNode node = graph.Crosswalks[c];
                    CityIntersection inter = graph.Intersections[node.IntersectionIndex];
                    bool canCross = node.RequiresGreenX ? inter.IsGreenForX(worldTime) : inter.IsGreenForZ(worldTime);
                    _crosswalkLightStates[c] = canCross ? 1 : 0;
                }
            }

            // Pull vehicle obstacles from SmartTrafficManager if available
            FillVehicleObstacles();

            // Check strongest recent world event near player
            bool hasThreat = false;
            WorldEvent threat = default;
            if (WorldEventBus.Instance != null)
            {
                hasThreat = WorldEventBus.Instance.TryGetStrongestEventAt(playerPos, 6f, out threat);
            }

            bool isRaining = DayNightWeatherManager.Instance != null && DayNightWeatherManager.Instance.IsRaining;
            bool heroActive = GameDirector.Instance != null &&
                              (GameDirector.Instance.ActiveHeroMode == HeroMode.IronMan ||
                               GameDirector.Instance.ActiveHeroMode == HeroMode.SpiderMan);

            // Sync active NPC state into NativeArrays with distance-based LOD tick rates
            _frameCounter++;
            if (_globalCrimeReportCooldown > 0f) _globalCrimeReportCooldown -= dt;

            const float nearDistSq = 35f * 35f;
            const float midDistSq = 75f * 75f;

            for (int i = 0; i < _activeCount; i++)
            {
                SmartNpcAgent a = _agents[i];
                if (a.CrimeReportCooldown > 0f) a.CrimeReportCooldown -= dt;

                Vector3 p = a.transform.position;
                Vector3 delta = p - playerPos;
                delta.y = 0f;
                float distSq = delta.sqrMagnitude;
                if (distSq > despawnDistSq)
                {
                    RespawnAgent(a, playerPos);
                    p = a.transform.position;
                    distSq = (p - playerPos).sqrMagnitude;
                }

                // LOD tick rate: Near (<35m) every frame, Mid (35-75m) every 3rd frame, Far (>75m) every 6th frame
                int stride = distSq <= nearDistSq ? 1 : (distSq <= midDistSq ? 3 : 6);
                bool evalNow = ((_frameCounter + i) % stride) == 0;
                _shouldEvaluate[i] = evalNow ? 1 : 0;

                // Daily routine target refresh
                if (evalNow && (a.TargetPoint - p).sqrMagnitude < 6.25f)
                {
                    a.TargetPoint = PickSidewalkTarget(p);
                }

                _positions[i] = new float3(p.x, p.y, p.z);
                _targets[i] = new float3(a.TargetPoint.x, a.TargetPoint.y, a.TargetPoint.z);
                _walkSpeeds[i] = a.WalkSpeed;
                _courage[i] = a.Courage;
                _curiosity[i] = a.Curiosity;
            }

            // Run Burst-compiled crowd steering job
            NpcSteeringJob job = new NpcSteeringJob
            {
                DeltaTime = dt,
                BlockSpacing = blockSpacing,
                RoadHalfWidth = roadHalfWidth,
                SidewalkWidth = sidewalkWidth,
                GridHalfSpan = gridHalfSpan,
                IsRaining = isRaining,
                HeroActive = heroActive,
                HeroPosition = new float3(playerPos.x, playerPos.y, playerPos.z),
                HasGlobalThreat = hasThreat,
                ThreatType = (int)threat.Type,
                ThreatPosition = new float3(threat.Position.x, threat.Position.y, threat.Position.z),
                ThreatRadius = threat.Radius,
                ThreatSeverity = threat.Severity,
                Positions = _positions,
                Velocities = _velocities,
                TargetPoints = _targets,
                WalkSpeeds = _walkSpeeds,
                Courage = _courage,
                Curiosity = _curiosity,
                VehiclePositions = _vehiclePositions,
                VehicleVelocities = _vehicleVelocities,
                ShelterPositions = _shelterPositions,
                CrosswalkLightStates = _crosswalkLightStates,
                CrosswalkPositions = _crosswalkPositions,
                ShouldEvaluate = _shouldEvaluate,
                OutDesiredVelocities = _outDesiredVelocities,
                OutLookDirections = _outLookDirections,
                OutStates = _outStates
            };

            JobHandle handle = job.Schedule(_activeCount, 16);
            handle.Complete();

            // Apply steering results + LOD-gated procedural animation + crime reporting
            for (int i = 0; i < _activeCount; i++)
            {
                SmartNpcAgent a = _agents[i];
                if (a.TickKnockout(dt))
                {
                    _velocities[i] = float3.zero;
                    continue;
                }

                float3 desiredVel = _outDesiredVelocities[i];
                float3 vel = math.lerp(_velocities[i], desiredVel, math.saturate(dt * 8f));
                _velocities[i] = vel;

                Vector3 move = new Vector3(vel.x, 0f, vel.z);
                float speed = move.magnitude;

                Transform t = a.transform;
                Vector3 nextPos = t.position + move * dt;
                nextPos.y = 0.2f;
                t.position = nextPos;

                float3 look = _outLookDirections[i];
                Vector3 lookDir = new Vector3(look.x, 0f, look.z);
                if (lookDir.sqrMagnitude > 0.01f)
                {
                    Quaternion targetRot = Quaternion.LookRotation(lookDir, Vector3.up);
                    t.rotation = Quaternion.Slerp(t.rotation, targetRot, dt * 8f);
                }

                NpcState newState = (NpcState)_outStates[i];
                if (newState == NpcState.ReportingCrime && a.CrimeReportCooldown <= 0f && _globalCrimeReportCooldown <= 0f)
                {
                    a.CrimeReportCooldown = 12f;
                    _globalCrimeReportCooldown = 3.5f;
                    WantedPoliceManager.Instance?.AddWantedHeat(0.45f);
                }

                if (newState == NpcState.Walking && speed < 0.15f)
                {
                    a.RoutineTimer -= dt;
                    if (a.RoutineTimer <= 0f)
                    {
                        a.CurrentState = UnityEngine.Random.value < 0.5f ? NpcState.PhoneCheck : NpcState.IdleChat;
                        a.RoutineTimer = UnityEngine.Random.Range(3f, 8f);
                    }
                }
                else
                {
                    a.CurrentState = newState;
                }

                // Skip limb animation updates for far NPCs on off-frames
                if (_shouldEvaluate[i] == 1)
                {
                    a.UpdateProceduralAnimation(dt, speed);
                }
            }
        }

        private void FillVehicleObstacles()
        {
            int writeIdx = 0;
            if (SmartTrafficManager.Instance != null)
            {
                writeIdx = SmartTrafficManager.Instance.CopyVehicleStates(_vehiclePositions, _vehicleVelocities, _vehiclePositions.Length - 1);
            }

            if (GameDirector.Instance != null && GameDirector.Instance.ActiveVehicle != null && writeIdx < _vehiclePositions.Length)
            {
                Transform vt = GameDirector.Instance.ActiveVehicle.Transform;
                float speedMs = GameDirector.Instance.LatestVehicleTelemetry.SpeedKmh / 3.6f;
                Vector3 vel = vt.forward * speedMs;
                _vehiclePositions[writeIdx] = new float3(vt.position.x, vt.position.y, vt.position.z);
                _vehicleVelocities[writeIdx] = new float3(vel.x, vel.y, vel.z);
                writeIdx++;
            }

            for (int i = writeIdx; i < _vehiclePositions.Length; i++)
            {
                _vehiclePositions[i] = new float3(99999f, 0f, 99999f);
                _vehicleVelocities[i] = float3.zero;
            }
        }

        private void RespawnAgent(SmartNpcAgent agent, Vector3 center)
        {
            Vector3 spawn = PickSidewalkTarget(center);
            Vector3 target = PickSidewalkTarget(spawn);
            float courage = UnityEngine.Random.Range(0.15f, 0.95f);
            float curiosity = UnityEngine.Random.Range(0.25f, 0.98f);
            float walkSpeed = UnityEngine.Random.Range(1.35f, 2.05f);
            agent.ResetAgent(courage, curiosity, walkSpeed, spawn, target);
        }

        private Vector3 PickSidewalkTarget(Vector3 origin)
        {
            CityRoadGraph graph = CityWorldGenerator.Instance != null ? CityWorldGenerator.Instance.RoadGraph : null;
            if (graph != null && graph.SidewalkSpawnPoints.Count > 0)
            {
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    Vector3 candidate = graph.SidewalkSpawnPoints[UnityEngine.Random.Range(0, graph.SidewalkSpawnPoints.Count)];
                    if ((candidate - origin).sqrMagnitude <= spawnRadius * spawnRadius)
                    {
                        return candidate + new Vector3(UnityEngine.Random.Range(-1.5f, 1.5f), 0f, UnityEngine.Random.Range(-1.5f, 1.5f));
                    }
                }
                return graph.GetNearestSidewalkPoint(origin + new Vector3(UnityEngine.Random.Range(-45f, 45f), 0f, UnityEngine.Random.Range(-45f, 45f)));
            }

            Vector2 ring = UnityEngine.Random.insideUnitCircle * (spawnRadius * 0.7f);
            return new Vector3(origin.x + ring.x, 0.2f, origin.z + ring.y);
        }

        private Vector3 GetPlayerPosition()
        {
            if (GameDirector.Instance != null && GameDirector.Instance.ActivePlayerTransform != null)
            {
                return GameDirector.Instance.ActivePlayerTransform.position;
            }
            return Vector3.zero;
        }

        private void BuildSharedNpcAssets()
        {
            GameObject cap = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            _capsuleMesh = cap.GetComponent<MeshFilter>().sharedMesh;
            Destroy(cap);

            GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _boxMesh = box.GetComponent<MeshFilter>().sharedMesh;
            Destroy(box);

            Shader sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            _skinMaterial = new Material(sh) { color = new Color(0.84f, 0.66f, 0.52f), enableInstancing = true };
            _pantsMaterial = new Material(sh) { color = new Color(0.18f, 0.22f, 0.30f), enableInstancing = true };
            _shirtMaterials = new Material[]
            {
                new Material(sh) { color = new Color(0.22f, 0.48f, 0.76f), enableInstancing = true },
                new Material(sh) { color = new Color(0.76f, 0.24f, 0.22f), enableInstancing = true },
                new Material(sh) { color = new Color(0.22f, 0.62f, 0.42f), enableInstancing = true },
                new Material(sh) { color = new Color(0.84f, 0.72f, 0.26f), enableInstancing = true }
            };
        }

        private GameObject BuildNpcPrefab()
        {
            GameObject root = new GameObject("SmartNpc_Prefab");
            int aiLayer = Mathf.Max(0, LayerMask.NameToLayer("AI"));
            root.layer = aiLayer;
            root.tag = "Pedestrian";

            CapsuleCollider col = root.AddComponent<CapsuleCollider>();
            col.center = new Vector3(0f, 0.9f, 0f);
            col.height = 1.8f;
            col.radius = 0.28f;

            SmartNpcAgent agent = root.AddComponent<SmartNpcAgent>();
            Material shirt = _shirtMaterials[UnityEngine.Random.Range(0, _shirtMaterials.Length)];

            // Torso
            CreateLimb("Torso", root.transform, new Vector3(0f, 1.15f, 0f), new Vector3(0.42f, 0.62f, 0.24f), _boxMesh, shirt);

            // Head pivot
            Transform head = new GameObject("HeadPivot").transform;
            head.SetParent(root.transform, false);
            head.localPosition = new Vector3(0f, 1.52f, 0f);
            CreateLimb("Head", head, new Vector3(0f, 0.14f, 0f), new Vector3(0.24f, 0.24f, 0.24f), _capsuleMesh, _skinMaterial);
            agent.HeadPivot = head;

            // Arms
            agent.LeftArmPivot = CreatePivotLimb("LeftArm", root.transform, new Vector3(-0.29f, 1.42f, 0f), new Vector3(0f, -0.26f, 0f), new Vector3(0.14f, 0.56f, 0.14f), _boxMesh, shirt);
            agent.RightArmPivot = CreatePivotLimb("RightArm", root.transform, new Vector3(0.29f, 1.42f, 0f), new Vector3(0f, -0.26f, 0f), new Vector3(0.14f, 0.56f, 0.14f), _boxMesh, shirt);

            // Legs
            agent.LeftLegPivot = CreatePivotLimb("LeftLeg", root.transform, new Vector3(-0.12f, 0.82f, 0f), new Vector3(0f, -0.4f, 0f), new Vector3(0.17f, 0.8f, 0.17f), _boxMesh, _pantsMaterial);
            agent.RightLegPivot = CreatePivotLimb("RightLeg", root.transform, new Vector3(0.12f, 0.82f, 0f), new Vector3(0f, -0.4f, 0f), new Vector3(0.17f, 0.8f, 0.17f), _boxMesh, _pantsMaterial);

            root.SetActive(false);
            return root;
        }

        private static Transform CreatePivotLimb(string name, Transform parent, Vector3 pivotPos, Vector3 meshOffset, Vector3 scale, Mesh mesh, Material mat)
        {
            Transform pivot = new GameObject(name + "Pivot").transform;
            pivot.SetParent(parent, false);
            pivot.localPosition = pivotPos;
            CreateLimb(name, pivot, meshOffset, scale, mesh, mat);
            return pivot;
        }

        private static void CreateLimb(string name, Transform parent, Vector3 localPos, Vector3 scale, Mesh mesh, Material mat)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
        }
    }
}
