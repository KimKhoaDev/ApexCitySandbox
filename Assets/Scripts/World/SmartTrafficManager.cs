using ApexCity.Core;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace ApexCity.World
{
    /// <summary>
    /// Burst-compiled parallel traffic steering job obeying lane waypoints,
    /// intersection traffic lights, forward obstacle braking, and lateral swerve.
    /// Zero GC allocations.
    /// </summary>
    [BurstCompile(FloatPrecision.Standard, FloatMode.Fast)]
    public struct TrafficSteeringJob : IJobParallelFor
    {
        [ReadOnly] public float DeltaTime;
        [ReadOnly] public float3 PlayerPosition;
        [ReadOnly] public bool HasPlayerVehicle;
        [ReadOnly] public float3 PlayerVehiclePos;

        [ReadOnly] public NativeArray<float3> Positions;
        [ReadOnly] public NativeArray<float3> Forwards;
        [ReadOnly] public NativeArray<float> Speeds;
        [ReadOnly] public NativeArray<float3> TargetPositions;
        [ReadOnly] public NativeArray<float> SpeedLimits;
        [ReadOnly] public NativeArray<int> TargetLightGreen; // 1 = green, 0 = red

        public NativeArray<float> OutTargetSpeeds;
        public NativeArray<float3> OutSteerDirections;
        public NativeArray<int> OutShouldHonk;

        public void Execute(int index)
        {
            float3 pos = Positions[index];
            float3 fwd = Forwards[index];
            float3 target = TargetPositions[index];
            float limit = SpeedLimits[index];

            float3 toTarget = target - pos;
            toTarget.y = 0f;
            float distToTarget = math.length(toTarget);
            float3 desiredDir = distToTarget > 0.1f ? (toTarget / distToTarget) : fwd;

            float desiredSpeed = limit;
            int honk = 0;

            // Stop at red light when approaching intersection waypoint
            if (TargetLightGreen[index] == 0 && distToTarget < 14f && distToTarget > 3f)
            {
                desiredSpeed = 0f;
            }

            // Check player vehicle / obstacle directly ahead
            if (HasPlayerVehicle)
            {
                float3 toPlayer = PlayerVehiclePos - pos;
                toPlayer.y = 0f;
                float pDist = math.length(toPlayer);
                if (pDist < 16f && pDist > 0.5f)
                {
                    float dot = math.dot(fwd, toPlayer / pDist);
                    if (dot > 0.65f)
                    {
                        desiredSpeed = math.min(desiredSpeed, pDist < 8f ? 0f : limit * 0.35f);
                        honk = 1;
                        // Slight lateral swerve around stopped hazard
                        float3 right = new float3(fwd.z, 0f, -fwd.x);
                        float side = math.dot(right, toPlayer) >= 0f ? -1f : 1f;
                        desiredDir = math.normalizesafe(desiredDir + right * side * 0.55f);
                    }
                }
            }

            // Check other AI vehicles ahead to avoid pile-ups
            int count = Positions.Length;
            for (int j = 0; j < count; j++)
            {
                if (j == index) continue;
                float3 toOther = Positions[j] - pos;
                toOther.y = 0f;
                float dSq = math.lengthsq(toOther);
                if (dSq > 256f || dSq < 0.01f) continue;

                float d = math.sqrt(dSq);
                float dot = math.dot(fwd, toOther / d);
                if (dot > 0.72f)
                {
                    if (d < 8.5f)
                    {
                        desiredSpeed = 0f;
                    }
                    else
                    {
                        desiredSpeed = math.min(desiredSpeed, math.max(2f, limit * ((d - 6f) / 10f)));
                    }
                }
            }

            OutTargetSpeeds[index] = desiredSpeed;
            OutSteerDirections[index] = math.normalizesafe(desiredDir, fwd);
            OutShouldHonk[index] = honk;
        }
    }

    /// <summary>
    /// Pooled, Burst-compiled AI traffic manager following CityRoadGraph lanes,
    /// obeying traffic signals, braking/honking for hazards, and displaying cheap
    /// blob shadows when running on Potato60FPS mode.
    /// </summary>
    public sealed class SmartTrafficManager : MonoBehaviour
    {
        public static SmartTrafficManager Instance { get; private set; }

        [Header("Traffic Density by Preset")]
        [SerializeField] private int potatoTrafficCount = 18;
        [SerializeField] private int balancedTrafficCount = 32;
        [SerializeField] private int ultraTrafficCount = 48;

        [Header("Ring Streaming")]
        [SerializeField] private float despawnRadius = 190f;

        private const int MaxCapacity = 48;
        private int _activeCount;

        private Transform[] _carTransforms;
        private GameObject[] _blobShadows;
        private int[] _waypointIndices;
        private float[] _honkCooldowns;
        private GameObject _carPrefab;
        private Transform _trafficRoot;

        private NativeArray<float3> _positions;
        private NativeArray<float3> _forwards;
        private NativeArray<float> _speeds;
        private NativeArray<float3> _targetPositions;
        private NativeArray<float> _speedLimits;
        private NativeArray<int> _targetLightGreen;
        private NativeArray<float> _outTargetSpeeds;
        private NativeArray<float3> _outSteerDirections;
        private NativeArray<int> _outShouldHonk;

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
            InitializeTraffic();
        }

        private void OnDestroy()
        {
            if (_positions.IsCreated) _positions.Dispose();
            if (_forwards.IsCreated) _forwards.Dispose();
            if (_speeds.IsCreated) _speeds.Dispose();
            if (_targetPositions.IsCreated) _targetPositions.Dispose();
            if (_speedLimits.IsCreated) _speedLimits.Dispose();
            if (_targetLightGreen.IsCreated) _targetLightGreen.Dispose();
            if (_outTargetSpeeds.IsCreated) _outTargetSpeeds.Dispose();
            if (_outSteerDirections.IsCreated) _outSteerDirections.Dispose();
            if (_outShouldHonk.IsCreated) _outShouldHonk.Dispose();

            if (GraphicsBudgetManager.Instance != null)
            {
                GraphicsBudgetManager.Instance.OnPresetChanged -= OnPresetChanged;
            }
        }

        /// <summary>Copies active AI vehicle positions & velocities into caller-owned NativeArrays (zero GC).</summary>
        public int CopyVehicleStates(NativeArray<float3> outPos, NativeArray<float3> outVel, int maxCount)
        {
            if (!_initialized) return 0;
            int n = Mathf.Min(_activeCount, maxCount);
            for (int i = 0; i < n; i++)
            {
                outPos[i] = _positions[i];
                outVel[i] = _forwards[i] * _speeds[i];
            }
            return n;
        }

        private void OnPresetChanged(GraphicsPreset preset)
        {
            ApplyTrafficCount(GetTargetCount(preset));
            UpdateBlobShadows(preset == GraphicsPreset.Potato60FPS);
        }

        private int GetTargetCount(GraphicsPreset preset)
        {
            switch (preset)
            {
                case GraphicsPreset.Potato60FPS: return Mathf.Min(potatoTrafficCount, MaxCapacity);
                case GraphicsPreset.Balanced: return Mathf.Min(balancedTrafficCount, MaxCapacity);
                default: return Mathf.Min(ultraTrafficCount, MaxCapacity);
            }
        }

        private void InitializeTraffic()
        {
            if (_initialized) return;

            _trafficRoot = new GameObject("[SmartTraffic]").transform;
            _trafficRoot.SetParent(transform, false);

            _carPrefab = BuildTrafficCarPrefab();
            _carTransforms = new Transform[MaxCapacity];
            _blobShadows = new GameObject[MaxCapacity];
            _waypointIndices = new int[MaxCapacity];
            _honkCooldowns = new float[MaxCapacity];

            _positions = new NativeArray<float3>(MaxCapacity, Allocator.Persistent);
            _forwards = new NativeArray<float3>(MaxCapacity, Allocator.Persistent);
            _speeds = new NativeArray<float>(MaxCapacity, Allocator.Persistent);
            _targetPositions = new NativeArray<float3>(MaxCapacity, Allocator.Persistent);
            _speedLimits = new NativeArray<float>(MaxCapacity, Allocator.Persistent);
            _targetLightGreen = new NativeArray<int>(MaxCapacity, Allocator.Persistent);
            _outTargetSpeeds = new NativeArray<float>(MaxCapacity, Allocator.Persistent);
            _outSteerDirections = new NativeArray<float3>(MaxCapacity, Allocator.Persistent);
            _outShouldHonk = new NativeArray<int>(MaxCapacity, Allocator.Persistent);

            if (ObjectPoolManager.Instance != null)
            {
                ObjectPoolManager.Instance.Prewarm(_carPrefab, MaxCapacity);
            }

            for (int i = 0; i < MaxCapacity; i++)
            {
                GameObject go = ObjectPoolManager.Instance != null
                    ? ObjectPoolManager.Instance.Spawn(_carPrefab, Vector3.zero, Quaternion.identity, _trafficRoot)
                    : Instantiate(_carPrefab, _trafficRoot);
                _carTransforms[i] = go.transform;
                Transform shadow = go.transform.Find("BlobShadow");
                _blobShadows[i] = shadow != null ? shadow.gameObject : null;
                go.SetActive(false);
            }

            GraphicsPreset preset = GraphicsBudgetManager.Instance != null
                ? GraphicsBudgetManager.Instance.ActivePreset
                : GraphicsPreset.Potato60FPS;
            ApplyTrafficCount(GetTargetCount(preset));
            UpdateBlobShadows(preset == GraphicsPreset.Potato60FPS);

            if (GraphicsBudgetManager.Instance != null)
            {
                GraphicsBudgetManager.Instance.OnPresetChanged += OnPresetChanged;
            }

            _initialized = true;
        }

        private void ApplyTrafficCount(int count)
        {
            Vector3 center = GetPlayerPosition();
            for (int i = 0; i < MaxCapacity; i++)
            {
                bool active = i < count;
                GameObject go = _carTransforms[i].gameObject;
                if (active && !go.activeSelf)
                {
                    go.SetActive(true);
                    RespawnVehicle(i, center);
                }
                else if (!active && go.activeSelf)
                {
                    go.SetActive(false);
                }
            }
            _activeCount = count;
        }

        private void UpdateBlobShadows(bool enabled)
        {
            for (int i = 0; i < MaxCapacity; i++)
            {
                if (_blobShadows[i] != null)
                {
                    _blobShadows[i].SetActive(enabled);
                }
            }
        }

        private void Update()
        {
            if (!_initialized || _activeCount == 0) return;

            CityRoadGraph graph = CityWorldGenerator.Instance != null ? CityWorldGenerator.Instance.RoadGraph : null;
            if (graph == null || graph.LaneWaypoints.Count == 0) return;

            float dt = Time.deltaTime;
            float worldTime = Time.time;
            Vector3 playerPos = GetPlayerPosition();
            float despawnDistSq = despawnRadius * despawnRadius;

            bool hasPlayerVeh = GameDirector.Instance != null && GameDirector.Instance.ActiveVehicle != null;
            float3 playerVehPos = hasPlayerVeh
                ? new float3(GameDirector.Instance.ActiveVehicle.Transform.position.x, 0f, GameDirector.Instance.ActiveVehicle.Transform.position.z)
                : new float3(playerPos.x, 0f, playerPos.z);

            for (int i = 0; i < _activeCount; i++)
            {
                Transform t = _carTransforms[i];
                Vector3 p = t.position;
                Vector3 delta = p - playerPos;
                delta.y = 0f;
                if (delta.sqrMagnitude > despawnDistSq)
                {
                    RespawnVehicle(i, playerPos);
                    p = t.position;
                }

                int wpIdx = _waypointIndices[i];
                TrafficLaneWaypoint wp = graph.LaneWaypoints[wpIdx];
                if ((wp.Position - p).sqrMagnitude < 25f)
                {
                    wpIdx = wp.NextIndex;
                    _waypointIndices[i] = wpIdx;
                    wp = graph.LaneWaypoints[wpIdx];
                }

                int isGreen = 1;
                if (wp.IntersectionIndex >= 0 && wp.IntersectionIndex < graph.Intersections.Count)
                {
                    CityIntersection inter = graph.Intersections[wp.IntersectionIndex];
                    bool green = wp.IsAxisX ? inter.IsGreenForX(worldTime) : inter.IsGreenForZ(worldTime);
                    isGreen = green ? 1 : 0;
                }

                _positions[i] = new float3(p.x, p.y, p.z);
                _forwards[i] = new float3(t.forward.x, 0f, t.forward.z);
                _targetPositions[i] = new float3(wp.Position.x, wp.Position.y, wp.Position.z);
                _speedLimits[i] = wp.SpeedLimitMs;
                _targetLightGreen[i] = isGreen;
            }

            TrafficSteeringJob job = new TrafficSteeringJob
            {
                DeltaTime = dt,
                PlayerPosition = new float3(playerPos.x, playerPos.y, playerPos.z),
                HasPlayerVehicle = hasPlayerVeh,
                PlayerVehiclePos = playerVehPos,
                Positions = _positions,
                Forwards = _forwards,
                Speeds = _speeds,
                TargetPositions = _targetPositions,
                SpeedLimits = _speedLimits,
                TargetLightGreen = _targetLightGreen,
                OutTargetSpeeds = _outTargetSpeeds,
                OutSteerDirections = _outSteerDirections,
                OutShouldHonk = _outShouldHonk
            };

            JobHandle handle = job.Schedule(_activeCount, 8);
            handle.Complete();

            for (int i = 0; i < _activeCount; i++)
            {
                float targetSpeed = _outTargetSpeeds[i];
                float accelRate = targetSpeed < _speeds[i] ? 10f : 4.2f;
                float speed = Mathf.MoveTowards(_speeds[i], targetSpeed, accelRate * dt);
                _speeds[i] = speed;

                float3 steer = _outSteerDirections[i];
                Vector3 steerDir = new Vector3(steer.x, 0f, steer.z);
                Transform t = _carTransforms[i];

                if (steerDir.sqrMagnitude > 0.01f && speed > 0.1f)
                {
                    Quaternion targetRot = Quaternion.LookRotation(steerDir, Vector3.up);
                    t.rotation = Quaternion.Slerp(t.rotation, targetRot, dt * 4.5f);
                }

                Vector3 nextPos = t.position + t.forward * (speed * dt);
                nextPos.y = _targetPositions[i].y + 0.65f;
                t.position = nextPos;

                if (_honkCooldowns[i] > 0f)
                {
                    _honkCooldowns[i] -= dt;
                }
                else if (_outShouldHonk[i] == 1 && WorldEventBus.Instance != null)
                {
                    WorldEventBus.Instance.Publish(WorldEventType.HighSpeedVehicle, nextPos, 18f, 0.3f);
                    _honkCooldowns[i] = 3.5f;
                }
            }
        }

        private void RespawnVehicle(int index, Vector3 center)
        {
            CityRoadGraph graph = CityWorldGenerator.Instance != null ? CityWorldGenerator.Instance.RoadGraph : null;
            if (graph == null || graph.LaneWaypoints.Count == 0) return;

            int wpIdx = UnityEngine.Random.Range(0, graph.LaneWaypoints.Count);
            for (int attempt = 0; attempt < 8; attempt++)
            {
                int candidate = UnityEngine.Random.Range(0, graph.LaneWaypoints.Count);
                if ((graph.LaneWaypoints[candidate].Position - center).sqrMagnitude <= (despawnRadius * 0.85f) * (despawnRadius * 0.85f))
                {
                    wpIdx = candidate;
                    break;
                }
            }

            TrafficLaneWaypoint wp = graph.LaneWaypoints[wpIdx];
            _waypointIndices[index] = wp.NextIndex;
            _speeds[index] = wp.SpeedLimitMs * 0.6f;

            Transform t = _carTransforms[index];
            Vector3 spawnPos = wp.Position + Vector3.up * 0.65f;
            Quaternion rot = Quaternion.LookRotation(wp.Direction.sqrMagnitude > 0.01f ? wp.Direction : Vector3.forward, Vector3.up);
            t.SetPositionAndRotation(spawnPos, rot);
        }

        private Vector3 GetPlayerPosition()
        {
            if (GameDirector.Instance != null && GameDirector.Instance.ActivePlayerTransform != null)
            {
                return GameDirector.Instance.ActivePlayerTransform.position;
            }
            return Vector3.zero;
        }

        private GameObject BuildTrafficCarPrefab()
        {
            GameObject root = new GameObject("TrafficCar_Prefab");
            int vehLayer = Mathf.Max(0, LayerMask.NameToLayer("Vehicle"));
            root.layer = vehLayer;
            root.tag = "TrafficAI";

            BoxCollider col = root.AddComponent<BoxCollider>();
            col.size = new Vector3(1.9f, 1.35f, 4.2f);

            Shader sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material bodyMat = new Material(sh) { color = new Color(0.68f, 0.72f, 0.78f), enableInstancing = true };
            Material glassMat = new Material(sh) { color = new Color(0.12f, 0.16f, 0.22f), enableInstancing = true };
            Material shadowMat = new Material(sh) { color = new Color(0.02f, 0.02f, 0.02f, 0.65f) };

            GameObject chassis = GameObject.CreatePrimitive(PrimitiveType.Cube);
            chassis.name = "Chassis";
            chassis.transform.SetParent(root.transform, false);
            chassis.transform.localScale = new Vector3(1.88f, 0.75f, 4.15f);
            chassis.transform.localPosition = new Vector3(0f, -0.1f, 0f);
            Destroy(chassis.GetComponent<Collider>());
            chassis.GetComponent<Renderer>().sharedMaterial = bodyMat;

            GameObject cabin = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cabin.name = "Cabin";
            cabin.transform.SetParent(root.transform, false);
            cabin.transform.localScale = new Vector3(1.6f, 0.62f, 2.15f);
            cabin.transform.localPosition = new Vector3(0f, 0.48f, -0.2f);
            Destroy(cabin.GetComponent<Collider>());
            cabin.GetComponent<Renderer>().sharedMaterial = glassMat;

            GameObject blobShadow = GameObject.CreatePrimitive(PrimitiveType.Quad);
            blobShadow.name = "BlobShadow";
            blobShadow.transform.SetParent(root.transform, false);
            blobShadow.transform.localPosition = new Vector3(0f, -0.6f, 0f);
            blobShadow.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            blobShadow.transform.localScale = new Vector3(2.3f, 4.6f, 1f);
            Destroy(blobShadow.GetComponent<Collider>());
            blobShadow.GetComponent<Renderer>().sharedMaterial = shadowMat;

            root.SetActive(false);
            return root;
        }
    }
}
