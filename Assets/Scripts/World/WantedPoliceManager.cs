using System.Collections.Generic;
using ApexCity.Core;
using UnityEngine;

namespace ApexCity.World
{
    public enum PoliceUnitType
    {
        PatrolCar = 0,
        Interceptor = 1,
        SwatVan = 2,
        AttackChopper = 3,
        PursuitDrone = 4
    }

    public sealed class PoliceUnitAgent : MonoBehaviour, IDamageable
    {
        public PoliceUnitType UnitType { get; set; }
        public bool IsDestroyed { get; private set; }
        public float FireCooldown { get; set; }
        public float PitCooldown { get; set; }
        public float OrbitAngle { get; set; }

        private float _health = 100f;
        private Rigidbody _rb;

        public void ResetUnit(PoliceUnitType type, Vector3 pos, Quaternion rot)
        {
            UnitType = type;
            IsDestroyed = false;
            FireCooldown = 1.5f;
            PitCooldown = 3.0f;
            OrbitAngle = Random.Range(0f, Mathf.PI * 2f);
            _health = type == PoliceUnitType.SwatVan ? 200f : (type == PoliceUnitType.AttackChopper ? 160f : 90f);
            transform.SetPositionAndRotation(pos, rot);
            if (_rb == null) _rb = GetComponent<Rigidbody>();
            if (_rb != null)
            {
                _rb.linearVelocity = Vector3.zero;
                _rb.angularVelocity = Vector3.zero;
            }
        }

        public void ApplyDamage(float amount, Vector3 hitPoint, Vector3 impulse)
        {
            if (IsDestroyed) return;
            _health -= amount;
            if (_rb != null && !_rb.isKinematic)
            {
                _rb.linearVelocity += Vector3.ClampMagnitude(impulse * 0.2f, 18f);
            }
            if (_health <= 0f)
            {
                IsDestroyed = true;
                if (WorldEventBus.Instance != null)
                {
                    WorldEventBus.Instance.Publish(WorldEventType.Explosion, hitPoint, 55f, 1.0f);
                }
            }
        }
    }

    public sealed class PoliceProjectile : MonoBehaviour
    {
        public Vector3 Velocity { get; set; }
        public float LifeRemaining { get; set; }
        public bool IsWebDisruptor { get; set; }
    }

    /// <summary>
    /// Escalating 5-Star Wanted System with Hero-Adaptive Tactics:
    /// - 1 Star: Patrol cars
    /// - 2 Stars: Fast pursuit + roadblocks
    /// - 3 Stars: Interceptors + PIT maneuvers
    /// - 4 Stars: SWAT vans + tactical surround
    /// - 5 Stars: Attack Choppers + full aerial/ground lockdown
    /// Adapts to player state: fast driving -> roadblocks/PIT; Iron Man flight -> choppers/anti-air;
    /// Spider-Man swinging -> rooftop pursuit drones firing web-disruptor nets.
    /// Zero GC allocations in Update.
    /// </summary>
    public sealed class WantedPoliceManager : MonoBehaviour
    {
        public static WantedPoliceManager Instance { get; private set; }

        [Header("Escalation & Decay")]
        [SerializeField] private float wantedDecaySeconds = 18f;
        [SerializeField] private float lineOfSightDistance = 95f;
        [SerializeField] private int maxActiveUnits = 16;

        public int CurrentWantedStars { get; private set; }
        public float HeatScore { get; private set; }
        public int ActiveUnitCount => _activeUnits.Count;

        private readonly List<PoliceUnitAgent> _activeUnits = new List<PoliceUnitAgent>(20);
        private readonly List<PoliceProjectile> _activeProjectiles = new List<PoliceProjectile>(32);

        private GameObject _patrolPrefab;
        private GameObject _swatPrefab;
        private GameObject _chopperPrefab;
        private GameObject _dronePrefab;
        private GameObject _projectilePrefab;
        private Transform _policeRoot;

        private float _spawnTimer;
        private float _cooldownTimer;
        private float _sirenTimer;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;

            _policeRoot = new GameObject("[WantedPolice]").transform;
            _policeRoot.SetParent(transform, false);
            BuildPrefabs();
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            Vector3 playerPos = GetPlayerPosition();
            HeroMode heroMode = GameDirector.Instance != null ? GameDirector.Instance.ActiveHeroMode : HeroMode.Civilian;
            bool isDrivingFast = GameDirector.Instance != null &&
                                 GameDirector.Instance.ActiveVehicle != null &&
                                 GameDirector.Instance.LatestVehicleTelemetry.SpeedKmh > 95f;

            // Sense severe crimes/events near the player to escalate heat automatically
            if (WorldEventBus.Instance != null && WorldEventBus.Instance.TryGetStrongestEventAt(playerPos, 1.5f, out WorldEvent ev))
            {
                if (ev.Type == WorldEventType.Explosion ||
                    ev.Type == WorldEventType.Gunfire ||
                    ev.Type == WorldEventType.VehicleTheft ||
                    ev.Type == WorldEventType.VehicleCrash)
                {
                    AddWantedHeat(ev.Severity * 0.42f * dt);
                }
            }

            if (CurrentWantedStars <= 0)
            {
                if (_activeUnits.Count > 0) DespawnAllUnits();
                UpdateProjectiles(dt, playerPos);
                return;
            }

            // Publish sirens periodically for NPC/traffic reactions
            _sirenTimer -= dt;
            if (_sirenTimer <= 0f)
            {
                _sirenTimer = 2.0f;
                if (WorldEventBus.Instance != null)
                {
                    WorldEventBus.Instance.Publish(WorldEventType.PoliceSiren, playerPos, 65f, 0.5f);
                }
            }

            // Line-of-sight cooldown decay
            bool anySeesPlayer = CheckAnyUnitSeesPlayer(playerPos);
            if (!anySeesPlayer && _activeUnits.Count > 0)
            {
                _cooldownTimer += dt;
                if (_cooldownTimer >= wantedDecaySeconds)
                {
                    _cooldownTimer = 0f;
                    SetWantedStars(CurrentWantedStars - 1);
                }
            }
            else
            {
                _cooldownTimer = 0f;
            }

            // Maintain target unit count for current star level
            int desiredUnits = GetDesiredUnitCount(CurrentWantedStars);
            _spawnTimer -= dt;
            if (_spawnTimer <= 0f && _activeUnits.Count < desiredUnits && _activeUnits.Count < maxActiveUnits)
            {
                _spawnTimer = Mathf.Lerp(4.2f, 1.4f, CurrentWantedStars / 5f);
                SpawnAdaptiveUnit(playerPos, heroMode, isDrivingFast);
            }

            UpdateUnits(dt, playerPos, heroMode, isDrivingFast);
            UpdateProjectiles(dt, playerPos);
        }

        public void AddWantedHeat(float amount)
        {
            HeatScore = Mathf.Clamp(HeatScore + amount, 0f, 5f);
            int stars = Mathf.Clamp(Mathf.CeilToInt(HeatScore), 0, 5);
            if (stars != CurrentWantedStars)
            {
                SetWantedStars(stars);
            }
        }

        public void SetWantedStars(int stars)
        {
            CurrentWantedStars = Mathf.Clamp(stars, 0, 5);
            HeatScore = CurrentWantedStars;
            _cooldownTimer = 0f;
            if (GameDirector.Instance != null)
            {
                GameDirector.Instance.CurrentWantedStars = CurrentWantedStars;
            }
        }

        public void ClearWantedLevel()
        {
            SetWantedStars(0);
            DespawnAllUnits();
        }

        private int GetDesiredUnitCount(int stars)
        {
            switch (stars)
            {
                case 1: return 2;
                case 2: return 4;
                case 3: return 6;
                case 4: return 9;
                case 5: return 12;
                default: return 0;
            }
        }

        private void SpawnAdaptiveUnit(Vector3 playerPos, HeroMode heroMode, bool isDrivingFast)
        {
            PoliceUnitType type;
            if (heroMode == HeroMode.IronMan && CurrentWantedStars >= 3)
            {
                type = PoliceUnitType.AttackChopper;
            }
            else if (heroMode == HeroMode.SpiderMan && CurrentWantedStars >= 2)
            {
                type = Random.value < 0.65f ? PoliceUnitType.PursuitDrone : PoliceUnitType.AttackChopper;
            }
            else if (CurrentWantedStars >= 5)
            {
                type = Random.value < 0.45f ? PoliceUnitType.AttackChopper : PoliceUnitType.SwatVan;
            }
            else if (CurrentWantedStars == 4)
            {
                type = Random.value < 0.55f ? PoliceUnitType.SwatVan : PoliceUnitType.Interceptor;
            }
            else if (CurrentWantedStars == 3 || (CurrentWantedStars == 2 && isDrivingFast))
            {
                type = PoliceUnitType.Interceptor;
            }
            else
            {
                type = PoliceUnitType.PatrolCar;
            }

            float angle = Random.Range(0f, Mathf.PI * 2f);
            float dist = (type == PoliceUnitType.AttackChopper || type == PoliceUnitType.PursuitDrone) ? 68f : 58f;
            Vector3 offset = new Vector3(Mathf.Cos(angle) * dist, 0f, Mathf.Sin(angle) * dist);
            float spawnY = type == PoliceUnitType.AttackChopper ? Mathf.Max(28f, playerPos.y + 16f)
                         : type == PoliceUnitType.PursuitDrone ? Mathf.Max(14f, playerPos.y + 6f)
                         : 0.75f;
            Vector3 spawnPos = new Vector3(playerPos.x + offset.x, spawnY, playerPos.z + offset.z);
            Quaternion rot = Quaternion.LookRotation((playerPos - spawnPos).normalized, Vector3.up);

            GameObject prefab = GetPrefabForType(type);
            GameObject go = ObjectPoolManager.Instance != null
                ? ObjectPoolManager.Instance.Spawn(prefab, spawnPos, rot, _policeRoot)
                : Instantiate(prefab, spawnPos, rot, _policeRoot);

            PoliceUnitAgent agent = go.GetComponent<PoliceUnitAgent>();
            agent.ResetUnit(type, spawnPos, rot);
            _activeUnits.Add(agent);
        }

        private void UpdateUnits(float dt, Vector3 playerPos, HeroMode heroMode, bool isDrivingFast)
        {
            for (int i = _activeUnits.Count - 1; i >= 0; i--)
            {
                PoliceUnitAgent u = _activeUnits[i];
                if (u == null || u.IsDestroyed)
                {
                    if (u != null) DespawnUnit(u);
                    _activeUnits.RemoveAt(i);
                    continue;
                }

                Transform t = u.transform;
                Vector3 toPlayer = playerPos - t.position;
                float dist = toPlayer.magnitude;

                if (dist > 260f)
                {
                    DespawnUnit(u);
                    _activeUnits.RemoveAt(i);
                    continue;
                }

                bool isAerial = u.UnitType == PoliceUnitType.AttackChopper || u.UnitType == PoliceUnitType.PursuitDrone;
                if (isAerial)
                {
                    u.OrbitAngle += dt * (u.UnitType == PoliceUnitType.PursuitDrone ? 0.95f : 0.45f);
                    float orbitRad = u.UnitType == PoliceUnitType.PursuitDrone ? 20f : 34f;
                    float hoverHeight = u.UnitType == PoliceUnitType.PursuitDrone ? 6f : 16f;
                    Vector3 desiredPos = playerPos + new Vector3(Mathf.Cos(u.OrbitAngle) * orbitRad, hoverHeight, Mathf.Sin(u.OrbitAngle) * orbitRad);
                    float speed = u.UnitType == PoliceUnitType.PursuitDrone ? 34f : 28f;
                    t.position = Vector3.MoveTowards(t.position, desiredPos, speed * dt);
                    t.rotation = Quaternion.Slerp(t.rotation, Quaternion.LookRotation(toPlayer.normalized, Vector3.up), dt * 6f);

                    // Fire anti-air flak (Iron Man) or web-disruptor net (Spider-Man)
                    u.FireCooldown -= dt;
                    if (u.FireCooldown <= 0f && dist < 85f)
                    {
                        bool webDisruptor = heroMode == HeroMode.SpiderMan;
                        u.FireCooldown = webDisruptor ? 2.8f : 2.1f;
                        FireProjectile(t.position + t.forward * 2.2f, toPlayer.normalized * 48f, webDisruptor);
                    }
                }
                else
                {
                    Vector3 flatDir = new Vector3(toPlayer.x, 0f, toPlayer.z).normalized;
                    float speed = u.UnitType == PoliceUnitType.Interceptor ? 32f
                                : u.UnitType == PoliceUnitType.SwatVan ? 20f
                                : 25f;

                    // Tactical PIT maneuver / roadblock offset when player drives fast
                    Vector3 targetOffset = Vector3.zero;
                    if (u.UnitType == PoliceUnitType.Interceptor && isDrivingFast && dist < 24f)
                    {
                        Vector3 side = Vector3.Cross(flatDir, Vector3.up);
                        targetOffset = side * 2.6f;
                        u.PitCooldown -= dt;
                        if (dist < 6.5f && u.PitCooldown <= 0f)
                        {
                            u.PitCooldown = 4f;
                            if (WorldEventBus.Instance != null)
                            {
                                WorldEventBus.Instance.Publish(WorldEventType.VehicleCrash, playerPos, 28f, 0.7f);
                            }
                        }
                    }

                    Vector3 steerTarget = playerPos + targetOffset;
                    steerTarget.y = 0.75f;
                    Vector3 moveDir = (steerTarget - t.position).normalized;
                    moveDir.y = 0f;
                    if (moveDir.sqrMagnitude > 0.01f)
                    {
                        t.rotation = Quaternion.Slerp(t.rotation, Quaternion.LookRotation(moveDir, Vector3.up), dt * 6f);
                    }
                    float desiredDist = u.UnitType == PoliceUnitType.SwatVan ? 14f : 8f;
                    if (dist > desiredDist)
                    {
                        Vector3 nextPos = t.position + t.forward * (speed * dt);
                        nextPos.y = 0.75f;
                        t.position = nextPos;
                    }
                }
            }
        }

        private void FireProjectile(Vector3 origin, Vector3 velocity, bool isWebDisruptor)
        {
            GameObject go = ObjectPoolManager.Instance != null
                ? ObjectPoolManager.Instance.Spawn(_projectilePrefab, origin, Quaternion.LookRotation(velocity.normalized), _policeRoot)
                : Instantiate(_projectilePrefab, origin, Quaternion.LookRotation(velocity.normalized), _policeRoot);

            PoliceProjectile proj = go.GetComponent<PoliceProjectile>();
            proj.Velocity = velocity;
            proj.LifeRemaining = 2.8f;
            proj.IsWebDisruptor = isWebDisruptor;
            _activeProjectiles.Add(proj);
        }

        private void UpdateProjectiles(float dt, Vector3 playerPos)
        {
            for (int i = _activeProjectiles.Count - 1; i >= 0; i--)
            {
                PoliceProjectile p = _activeProjectiles[i];
                if (p == null)
                {
                    _activeProjectiles.RemoveAt(i);
                    continue;
                }

                p.LifeRemaining -= dt;
                p.transform.position += p.Velocity * dt;

                bool hitPlayer = (p.transform.position - playerPos).sqrMagnitude < 4.5f;
                if (hitPlayer || p.LifeRemaining <= 0f)
                {
                    if (hitPlayer && WorldEventBus.Instance != null)
                    {
                        WorldEventBus.Instance.Publish(
                            p.IsWebDisruptor ? WorldEventType.HeroWebSwing : WorldEventType.Gunfire,
                            p.transform.position,
                            24f,
                            0.6f);
                    }

                    if (ObjectPoolManager.Instance != null) ObjectPoolManager.Instance.Despawn(p.gameObject);
                    else Destroy(p.gameObject);
                    _activeProjectiles.RemoveAt(i);
                }
            }
        }

        private bool CheckAnyUnitSeesPlayer(Vector3 playerPos)
        {
            float maxDistSq = lineOfSightDistance * lineOfSightDistance;
            for (int i = 0; i < _activeUnits.Count; i++)
            {
                if ((_activeUnits[i].transform.position - playerPos).sqrMagnitude <= maxDistSq)
                {
                    return true;
                }
            }
            return false;
        }

        private void DespawnAllUnits()
        {
            for (int i = _activeUnits.Count - 1; i >= 0; i--)
            {
                if (_activeUnits[i] != null) DespawnUnit(_activeUnits[i]);
            }
            _activeUnits.Clear();
        }

        private void DespawnUnit(PoliceUnitAgent u)
        {
            if (ObjectPoolManager.Instance != null) ObjectPoolManager.Instance.Despawn(u.gameObject);
            else Destroy(u.gameObject);
        }

        private GameObject GetPrefabForType(PoliceUnitType type)
        {
            switch (type)
            {
                case PoliceUnitType.SwatVan: return _swatPrefab;
                case PoliceUnitType.AttackChopper: return _chopperPrefab;
                case PoliceUnitType.PursuitDrone: return _dronePrefab;
                default: return _patrolPrefab;
            }
        }

        private Vector3 GetPlayerPosition()
        {
            if (GameDirector.Instance != null && GameDirector.Instance.ActivePlayerTransform != null)
            {
                return GameDirector.Instance.ActivePlayerTransform.position;
            }
            return Vector3.zero;
        }

        private void BuildPrefabs()
        {
            Shader sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material blackMat = new Material(sh) { color = new Color(0.08f, 0.09f, 0.12f), enableInstancing = true };
            Material whiteMat = new Material(sh) { color = new Color(0.92f, 0.94f, 0.96f), enableInstancing = true };
            Material redBlueMat = new Material(sh) { color = new Color(0.95f, 0.18f, 0.22f), enableInstancing = true };
            Material projMat = new Material(sh) { color = new Color(1.0f, 0.72f, 0.18f), enableInstancing = true };

            _patrolPrefab = CreateUnitPrefab("Police_Patrol", new Vector3(1.95f, 1.35f, 4.3f), whiteMat, redBlueMat, isAerial: false);
            _swatPrefab = CreateUnitPrefab("Police_SWAT", new Vector3(2.45f, 2.35f, 6.2f), blackMat, redBlueMat, isAerial: false);
            _chopperPrefab = CreateUnitPrefab("Police_Chopper", new Vector3(2.8f, 2.2f, 7.6f), blackMat, redBlueMat, isAerial: true);
            _dronePrefab = CreateUnitPrefab("Police_Drone", new Vector3(1.4f, 0.55f, 1.4f), blackMat, redBlueMat, isAerial: true);

            _projectilePrefab = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _projectilePrefab.name = "Police_Projectile";
            _projectilePrefab.transform.localScale = Vector3.one * 0.4f;
            Destroy(_projectilePrefab.GetComponent<Collider>());
            _projectilePrefab.GetComponent<Renderer>().sharedMaterial = projMat;
            _projectilePrefab.AddComponent<PoliceProjectile>();
            _projectilePrefab.SetActive(false);

            if (ObjectPoolManager.Instance != null)
            {
                ObjectPoolManager.Instance.Prewarm(_patrolPrefab, 8);
                ObjectPoolManager.Instance.Prewarm(_swatPrefab, 4);
                ObjectPoolManager.Instance.Prewarm(_chopperPrefab, 4);
                ObjectPoolManager.Instance.Prewarm(_dronePrefab, 6);
                ObjectPoolManager.Instance.Prewarm(_projectilePrefab, 24);
            }
        }

        private GameObject CreateUnitPrefab(string name, Vector3 size, Material bodyMat, Material lightBarMat, bool isAerial)
        {
            GameObject root = new GameObject(name);
            root.layer = Mathf.Max(0, LayerMask.NameToLayer("AI"));
            root.tag = "PoliceAI";

            BoxCollider col = root.AddComponent<BoxCollider>();
            col.size = size;

            Rigidbody rb = root.AddComponent<Rigidbody>();
            rb.isKinematic = isAerial;
            rb.useGravity = !isAerial;
            rb.mass = isAerial ? 500f : 1800f;

            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.transform.SetParent(root.transform, false);
            body.transform.localScale = size;
            Destroy(body.GetComponent<Collider>());
            body.GetComponent<Renderer>().sharedMaterial = bodyMat;

            GameObject bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
            bar.transform.SetParent(root.transform, false);
            bar.transform.localPosition = new Vector3(0f, size.y * 0.56f, 0f);
            bar.transform.localScale = new Vector3(size.x * 0.55f, 0.22f, 0.42f);
            Destroy(bar.GetComponent<Collider>());
            bar.GetComponent<Renderer>().sharedMaterial = lightBarMat;

            root.AddComponent<PoliceUnitAgent>();
            root.SetActive(false);
            return root;
        }
    }
}
