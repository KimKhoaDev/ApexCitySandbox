using ApexCity.Core;
using UnityEngine;

namespace ApexCity.Heroes
{
    /// <summary>
    /// Iron Man 6-DOF Repulsor Flight controller: hover -> jet cruise -> Mach 1.5 supersonic boost
    /// with sonic-boom ring VFX, dual hand repulsor blasts, charged chest Unibeam,
    /// multi-target homing micro-missiles, superhero landing shockwave, and Tactical Visor toggle.
    /// Zero GC allocations in Update/FixedUpdate.
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(CapsuleCollider))]
    public sealed class IronManController : MonoBehaviour
    {
        [Header("6-DOF Repulsor Flight")]
        [SerializeField] private float groundWalkSpeed = 7.5f;
        [SerializeField] private float hoverCruiseSpeed = 28f;
        [SerializeField] private float supersonicSpeed = 88f; // Scaled to Mach 1.5 telemetry feel
        [SerializeField] private float flightAcceleration = 18f;
        [SerializeField] private float verticalLiftSpeed = 22f;
        [SerializeField] private float heatBuildRate = 0.26f;
        [SerializeField] private float heatCoolRate = 0.34f;
        [SerializeField] private LayerMask worldMask = ~0;

        [Header("Repulsors & Unibeam")]
        [SerializeField] private float repulsorDamage = 65f;
        [SerializeField] private float repulsorImpulse = 26f;
        [SerializeField] private float repulsorRange = 140f;
        [SerializeField] private float repulsorCooldown = 0.22f;
        [SerializeField] private float unibeamDps = 190f;
        [SerializeField] private float unibeamRange = 120f;

        [Header("Micro-Missiles")]
        [SerializeField] private int maxLocks = 6;
        [SerializeField] private float lockRange = 95f;
        [SerializeField] private float missileSpeed = 62f;
        [SerializeField] private float missileDamage = 90f;

        [Header("Superhero Landing")]
        [SerializeField] private float slamMinFallSpeed = 20f;
        [SerializeField] private float slamRadius = 18f;
        [SerializeField] private float slamImpulse = 38f;
        [SerializeField] private float slamDamage = 135f;

        private struct ActiveMissile
        {
            public bool Active;
            public Transform Target;
            public Vector3 Position;
            public Vector3 Velocity;
            public float Life;
        }

        private Rigidbody _rb;
        private CapsuleCollider _capsule;

        private bool _isFlying;
        private bool _isSupersonic;
        private bool _wasSupersonic;
        private bool _tacticalVisorEnabled = true;
        private float _thrusterHeat;
        private float _powerReserve = 1f;
        private float _repulsorTimer;
        private float _flightEventTimer;
        private float _sonicBoomRingTimer;
        private float _repulsorBeamTimer;
        private bool _slamArmed;

        // Pre-allocated zero-GC buffers
        private readonly Collider[] _scanBuffer = new Collider[48];
        private readonly Transform[] _lockedTargets = new Transform[8];
        private int _lockedCount;
        private readonly ActiveMissile[] _missiles = new ActiveMissile[8];
        private readonly GameObject[] _missileVisuals = new GameObject[8];

        // Lightweight procedural VFX primitives (zero allocations at runtime)
        private LineRenderer _repulsorBeam;
        private LineRenderer _unibeam;
        private Transform _sonicBoomRing;

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            _capsule = GetComponent<CapsuleCollider>();
            BuildProceduralVfx();
        }

        private void OnEnable()
        {
            _slamArmed = false;
            if (SpringCameraRig.Instance != null)
            {
                SpringCameraRig.Instance.ConfigureMode(isDriving: false, isFlying: true);
            }
        }

        private void OnDisable()
        {
            _isFlying = false;
            _isSupersonic = false;
            _rb.useGravity = true;
            if (_repulsorBeam != null) _repulsorBeam.enabled = false;
            if (_unibeam != null) _unibeam.enabled = false;
            if (_sonicBoomRing != null) _sonicBoomRing.gameObject.SetActive(false);
        }

        public void PopulateTelemetry(ref HeroTelemetry t)
        {
            float speed = _rb.linearVelocity.magnitude;
            t.IsFlying = _isFlying;
            t.IsSupersonic = _isSupersonic;
            t.MachNumber = _isSupersonic ? Mathf.Max(1.02f, (speed / supersonicSpeed) * 1.5f) : speed / 58f;
            t.ThrusterHeatNormalized = _thrusterHeat;
            t.PowerReserveNormalized = _powerReserve;
            t.TacticalVisorEnabled = _tacticalVisorEnabled;
            t.LockedTargetCount = _lockedCount;
        }

        private void Update()
        {
            if (ApexInputHub.Instance == null) return;
            InputFrame input = ApexInputHub.Instance.Current;
            float dt = Time.deltaTime;

            if (input.ToggleVisorPressed)
            {
                _tacticalVisorEnabled = !_tacticalVisorEnabled;
            }

            if (_repulsorTimer > 0f) _repulsorTimer -= dt;

            // Dual hand repulsor blast
            if (input.PrimaryActionPressed && _repulsorTimer <= 0f)
            {
                FireRepulsorBlast();
                _repulsorTimer = repulsorCooldown;
            }

            // Charged chest Unibeam
            if (input.SecondaryAction && _powerReserve > 0.04f)
            {
                FireUnibeam(dt);
            }
            else
            {
                if (_unibeam != null) _unibeam.enabled = false;
                _powerReserve = Mathf.Min(1f, _powerReserve + 0.18f * dt);
            }

            // Multi-target micro-missile lock scan & volley launch
            ScanLockTargets();
            if (input.SpecialActionPressed && _lockedCount > 0)
            {
                LaunchMicroMissiles();
            }

            UpdateActiveMissiles(dt);
            UpdateVfxTimers(dt);
        }

        private void FixedUpdate()
        {
            if (ApexInputHub.Instance == null) return;
            InputFrame input = ApexInputHub.Instance.Current;
            float dt = Time.fixedDeltaTime;

            bool grounded = CheckGrounded();

            // Enter 6-DOF flight when holding Jump or pressing Jump off the ground
            if (!_isFlying && (input.JumpPressed || (!grounded && _rb.linearVelocity.y > 0.5f)))
            {
                _isFlying = true;
                _rb.useGravity = false;
                _rb.linearVelocity += Vector3.up * 8f;
            }

            if (_isFlying && grounded && input.HandbrakeOrDescend && !_slamArmed)
            {
                _isFlying = false;
                _isSupersonic = false;
                _rb.useGravity = true;
            }

            float camYaw = SpringCameraRig.Instance != null ? SpringCameraRig.Instance.Yaw : transform.eulerAngles.y;
            float camPitch = SpringCameraRig.Instance != null ? SpringCameraRig.Instance.Pitch : 0f;

            if (!_isFlying)
            {
                _rb.useGravity = true;
                Vector3 fwdFlat = Quaternion.Euler(0f, camYaw, 0f) * new Vector3(input.Move.x, 0f, input.Move.y);
                Vector3 target = fwdFlat * (input.SprintOrBoost ? groundWalkSpeed * 1.55f : groundWalkSpeed);
                Vector3 cur = _rb.linearVelocity;
                _rb.linearVelocity = new Vector3(
                    Mathf.MoveTowards(cur.x, target.x, 30f * dt),
                    cur.y,
                    Mathf.MoveTowards(cur.z, target.z, 30f * dt));
                if (fwdFlat.sqrMagnitude > 0.04f)
                {
                    transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(fwdFlat, Vector3.up), 12f * dt);
                }
                _thrusterHeat = Mathf.Max(0f, _thrusterHeat - heatCoolRate * dt);
                _isSupersonic = false;
                return;
            }

            // 6-DOF flight steering along full camera pitch + yaw
            _rb.useGravity = false;
            Quaternion aimRot = Quaternion.Euler(camPitch, camYaw, 0f);
            Vector3 moveDir = aimRot * new Vector3(input.Move.x, 0f, input.Move.y);

            if (input.Jump) moveDir += Vector3.up * 0.9f;
            if (input.HandbrakeOrDescend) moveDir += Vector3.down * 1.1f;

            if (moveDir.sqrMagnitude > 1f) moveDir.Normalize();

            bool boosting = input.SprintOrBoost && _thrusterHeat < 0.98f && moveDir.sqrMagnitude > 0.1f;
            float targetSpeed = boosting ? supersonicSpeed : hoverCruiseSpeed;
            Vector3 targetVel = moveDir * targetSpeed;

            float accel = boosting ? flightAcceleration * 1.45f : flightAcceleration;
            _rb.linearVelocity = Vector3.Lerp(_rb.linearVelocity, targetVel, 1f - Mathf.Exp(-accel * 0.25f * dt));

            // Supersonic Mach 1.5 feedback & sonic boom
            _isSupersonic = boosting && _rb.linearVelocity.magnitude > supersonicSpeed * 0.62f;
            if (_isSupersonic)
            {
                _thrusterHeat = Mathf.Min(1f, _thrusterHeat + heatBuildRate * dt);
                if (!_wasSupersonic)
                {
                    TriggerSonicBoom();
                }
            }
            else
            {
                _thrusterHeat = Mathf.Max(0f, _thrusterHeat - heatCoolRate * dt);
            }
            _wasSupersonic = _isSupersonic;

            // Arm superhero landing if diving steeply downward
            _slamArmed = input.HandbrakeOrDescend && _rb.linearVelocity.y < -slamMinFallSpeed;

            // Face travel direction with slight forward bank pitch
            Vector3 horiz = new Vector3(_rb.linearVelocity.x, 0f, _rb.linearVelocity.z);
            if (horiz.sqrMagnitude > 1f)
            {
                float bankPitch = boosting ? 58f : 22f;
                Quaternion flightRot = Quaternion.LookRotation(horiz.normalized, Vector3.up) * Quaternion.Euler(bankPitch * Mathf.Clamp01(horiz.magnitude / hoverCruiseSpeed), 0f, 0f);
                transform.rotation = Quaternion.Slerp(transform.rotation, flightRot, 10f * dt);
            }
            else
            {
                Quaternion hoverRot = Quaternion.Euler(0f, camYaw, 0f);
                transform.rotation = Quaternion.Slerp(transform.rotation, hoverRot, 8f * dt);
            }

            // Publish flight event for NPCs/police to film or react
            _flightEventTimer -= dt;
            if (_flightEventTimer <= 0f && WorldEventBus.Instance != null)
            {
                _flightEventTimer = 0.8f;
                WorldEventBus.Instance.Publish(WorldEventType.HeroFlight, transform.position, _isSupersonic ? 110f : 55f, _isSupersonic ? 0.95f : 0.45f);
            }
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (!_slamArmed) return;
            _slamArmed = false;
            _isFlying = false;
            _isSupersonic = false;
            _rb.useGravity = true;

            Vector3 epicenter = collision.GetContact(0).point;
            ExecuteRadialShockwave(epicenter, slamRadius, slamImpulse, slamDamage);
            if (SpringCameraRig.Instance != null) SpringCameraRig.Instance.AddShake(0.85f);
            if (WorldEventBus.Instance != null)
            {
                WorldEventBus.Instance.Publish(WorldEventType.Explosion, epicenter, 68f, 0.95f);
            }
        }

        private void TriggerSonicBoom()
        {
            _sonicBoomRingTimer = 0.42f;
            if (_sonicBoomRing != null)
            {
                _sonicBoomRing.gameObject.SetActive(true);
                _sonicBoomRing.SetPositionAndRotation(transform.position, Quaternion.LookRotation(_rb.linearVelocity.sqrMagnitude > 1f ? _rb.linearVelocity.normalized : transform.forward));
                _sonicBoomRing.localScale = Vector3.one * 0.8f;
            }
            if (SpringCameraRig.Instance != null) SpringCameraRig.Instance.AddShake(0.45f);
            if (WorldEventBus.Instance != null)
            {
                WorldEventBus.Instance.Publish(WorldEventType.Explosion, transform.position, 120f, 0.85f);
            }
        }

        private void FireRepulsorBlast()
        {
            GetAimRay(out Vector3 origin, out Vector3 dir);
            Vector3 end = origin + dir * repulsorRange;

            if (Physics.Raycast(origin, dir, out RaycastHit hit, repulsorRange, worldMask, QueryTriggerInteraction.Ignore))
            {
                end = hit.point;
                if (hit.collider.TryGetComponent<IDamageable>(out var dmg) || (dmg = hit.collider.GetComponentInParent<IDamageable>()) != null)
                {
                    dmg.ApplyDamage(repulsorDamage, hit.point, dir * repulsorImpulse);
                }
                else if (hit.rigidbody != null)
                {
                    hit.rigidbody.AddForceAtPosition(dir * repulsorImpulse, hit.point, ForceMode.Impulse);
                }
            }

            if (_repulsorBeam != null)
            {
                _repulsorBeam.enabled = true;
                _repulsorBeam.SetPosition(0, transform.position + Vector3.up * 1.15f + transform.right * 0.45f);
                _repulsorBeam.SetPosition(1, end);
                _repulsorBeamTimer = 0.1f;
            }

            if (SpringCameraRig.Instance != null) SpringCameraRig.Instance.AddShake(0.12f);
            if (WorldEventBus.Instance != null)
            {
                WorldEventBus.Instance.Publish(WorldEventType.HeroCombat, end, 48f, 0.6f);
            }
        }

        private void FireUnibeam(float dt)
        {
            _powerReserve = Mathf.Max(0f, _powerReserve - 0.24f * dt);
            GetAimRay(out Vector3 origin, out Vector3 dir);
            Vector3 chestStart = transform.position + Vector3.up * 1.25f + transform.forward * 0.45f;
            Vector3 end = origin + dir * unibeamRange;

            if (Physics.Raycast(origin, dir, out RaycastHit hit, unibeamRange, worldMask, QueryTriggerInteraction.Ignore))
            {
                end = hit.point;
                if (hit.collider.TryGetComponent<IDamageable>(out var dmg) || (dmg = hit.collider.GetComponentInParent<IDamageable>()) != null)
                {
                    dmg.ApplyDamage(unibeamDps * dt, hit.point, dir * (22f * dt));
                }
                else if (hit.rigidbody != null)
                {
                    hit.rigidbody.AddForceAtPosition(dir * (34f * dt), hit.point, ForceMode.Impulse);
                }
            }

            if (_unibeam != null)
            {
                _unibeam.enabled = true;
                _unibeam.SetPosition(0, chestStart);
                _unibeam.SetPosition(1, end);
            }

            if (SpringCameraRig.Instance != null) SpringCameraRig.Instance.AddShake(0.06f);
        }

        private void ScanLockTargets()
        {
            _lockedCount = 0;
            GetAimRay(out Vector3 origin, out Vector3 dir);
            int hits = Physics.OverlapSphereNonAlloc(transform.position, lockRange, _scanBuffer, worldMask, QueryTriggerInteraction.Ignore);

            for (int i = 0; i < hits && _lockedCount < maxLocks; i++)
            {
                Collider col = _scanBuffer[i];
                if (col == null || col.transform.IsChildOf(transform)) continue;

                IDamageable dmg = col.GetComponentInParent<IDamageable>();
                if (dmg == null || dmg.IsDestroyed) continue;

                Transform targetT = col.transform;
                Vector3 toTarget = (targetT.position - origin).normalized;
                if (Vector3.Dot(dir, toTarget) < 0.62f) continue;

                bool duplicate = false;
                for (int j = 0; j < _lockedCount; j++)
                {
                    if (_lockedTargets[j] == targetT)
                    {
                        duplicate = true;
                        break;
                    }
                }
                if (duplicate) continue;

                _lockedTargets[_lockedCount] = targetT;
                _lockedCount++;
            }
        }

        private void LaunchMicroMissiles()
        {
            Vector3 launchOrigin = transform.position + Vector3.up * 1.45f;
            for (int i = 0; i < _lockedCount; i++)
            {
                int slot = FindFreeMissileSlot();
                if (slot < 0) break;

                Vector3 spread = (i % 2 == 0 ? -transform.right : transform.right) * 0.6f + Vector3.up * 0.35f;
                _missiles[slot] = new ActiveMissile
                {
                    Active = true,
                    Target = _lockedTargets[i],
                    Position = launchOrigin + spread,
                    Velocity = (transform.forward + spread * 0.4f).normalized * missileSpeed,
                    Life = 4.2f
                };

                if (_missileVisuals[slot] != null)
                {
                    _missileVisuals[slot].SetActive(true);
                    _missileVisuals[slot].transform.position = _missiles[slot].Position;
                }
            }

            if (WorldEventBus.Instance != null)
            {
                WorldEventBus.Instance.Publish(WorldEventType.HeroCombat, transform.position, 65f, 0.8f);
            }
        }

        private void UpdateActiveMissiles(float dt)
        {
            for (int i = 0; i < _missiles.Length; i++)
            {
                if (!_missiles[i].Active) continue;

                _missiles[i].Life -= dt;
                if (_missiles[i].Life <= 0f || _missiles[i].Target == null)
                {
                    DeactivateMissile(i);
                    continue;
                }

                Vector3 toTarget = _missiles[i].Target.position - _missiles[i].Position;
                float dist = toTarget.magnitude;
                if (dist < 1.8f)
                {
                    ExecuteRadialShockwave(_missiles[i].Position, 6.5f, 18f, missileDamage);
                    DeactivateMissile(i);
                    continue;
                }

                Vector3 desiredVel = (toTarget / dist) * missileSpeed;
                _missiles[i].Velocity = Vector3.Lerp(_missiles[i].Velocity, desiredVel, dt * 8f);
                _missiles[i].Position += _missiles[i].Velocity * dt;

                if (_missileVisuals[i] != null)
                {
                    _missileVisuals[i].transform.SetPositionAndRotation(_missiles[i].Position, Quaternion.LookRotation(_missiles[i].Velocity));
                }
            }
        }

        private int FindFreeMissileSlot()
        {
            for (int i = 0; i < _missiles.Length; i++)
            {
                if (!_missiles[i].Active) return i;
            }
            return -1;
        }

        private void DeactivateMissile(int idx)
        {
            _missiles[idx].Active = false;
            _missiles[idx].Target = null;
            if (_missileVisuals[idx] != null) _missileVisuals[idx].SetActive(false);
        }

        private void ExecuteRadialShockwave(Vector3 center, float radius, float impulse, float damage)
        {
            int count = Physics.OverlapSphereNonAlloc(center, radius, _scanBuffer, worldMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider c = _scanBuffer[i];
                if (c == null || c.transform.IsChildOf(transform)) continue;

                Vector3 dir = (c.transform.position - center);
                float dist = dir.magnitude;
                Vector3 pushDir = dist > 0.05f ? (dir / dist) : Vector3.up;
                float falloff = 1f - Mathf.Clamp01(dist / radius);

                IDamageable dmg = c.GetComponentInParent<IDamageable>();
                if (dmg != null)
                {
                    dmg.ApplyDamage(damage * falloff, c.transform.position, pushDir * (impulse * falloff));
                }
                else if (c.attachedRigidbody != null)
                {
                    c.attachedRigidbody.AddForce(pushDir * (impulse * falloff), ForceMode.Impulse);
                }
            }
        }

        private void UpdateVfxTimers(float dt)
        {
            if (_repulsorBeamTimer > 0f)
            {
                _repulsorBeamTimer -= dt;
                if (_repulsorBeamTimer <= 0f && _repulsorBeam != null) _repulsorBeam.enabled = false;
            }

            if (_sonicBoomRingTimer > 0f && _sonicBoomRing != null)
            {
                _sonicBoomRingTimer -= dt;
                float progress = 1f - (_sonicBoomRingTimer / 0.42f);
                _sonicBoomRing.localScale = Vector3.one * Mathf.Lerp(0.8f, 11f, progress);
                if (_sonicBoomRingTimer <= 0f) _sonicBoomRing.gameObject.SetActive(false);
            }
        }

        private void GetAimRay(out Vector3 origin, out Vector3 dir)
        {
            Camera cam = SpringCameraRig.Instance != null ? SpringCameraRig.Instance.Camera : Camera.main;
            if (cam != null)
            {
                origin = cam.transform.position;
                dir = cam.transform.forward;
            }
            else
            {
                origin = transform.position + Vector3.up * 1.4f;
                dir = transform.forward;
            }
        }

        private bool CheckGrounded()
        {
            float castDist = (_capsule.height * 0.5f) - _capsule.radius + 0.22f;
            return Physics.SphereCast(transform.position + Vector3.up * (_capsule.height * 0.5f), _capsule.radius * 0.85f, Vector3.down, out _, castDist, worldMask, QueryTriggerInteraction.Ignore);
        }

        private void BuildProceduralVfx()
        {
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
            if (unlit == null) unlit = Shader.Find("Sprites/Default");

            _repulsorBeam = CreateBeamObject("RepulsorBeam", unlit, new Color(0.45f, 0.92f, 1f), 0.08f);
            _unibeam = CreateBeamObject("Unibeam", unlit, new Color(0.95f, 0.98f, 1f), 0.24f);

            GameObject ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            ring.name = "SonicBoomRing";
            ring.transform.localScale = new Vector3(1f, 0.02f, 1f);
            ring.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            if (ring.TryGetComponent<Collider>(out var col)) Destroy(col);
            if (ring.TryGetComponent<Renderer>(out var r))
            {
                Material rm = new Material(unlit);
                rm.color = new Color(1f, 1f, 1f, 0.35f);
                r.sharedMaterial = rm;
            }
            ring.SetActive(false);
            _sonicBoomRing = ring.transform;

            Material missileMat = new Material(unlit);
            missileMat.color = new Color(1f, 0.65f, 0.15f);
            for (int i = 0; i < _missileVisuals.Length; i++)
            {
                GameObject m = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                m.name = "MicroMissile_" + i;
                m.transform.localScale = Vector3.one * 0.22f;
                if (m.TryGetComponent<Collider>(out var mc)) Destroy(mc);
                if (m.TryGetComponent<Renderer>(out var mr)) mr.sharedMaterial = missileMat;
                m.SetActive(false);
                _missileVisuals[i] = m;
            }
        }

        private LineRenderer CreateBeamObject(string beamName, Shader shader, Color color, float width)
        {
            GameObject obj = new GameObject(beamName);
            obj.transform.SetParent(transform, false);
            LineRenderer lr = obj.AddComponent<LineRenderer>();
            lr.positionCount = 2;
            lr.startWidth = width;
            lr.endWidth = width * 0.6f;
            lr.useWorldSpace = true;
            Material mat = new Material(shader);
            mat.color = color;
            lr.sharedMaterial = mat;
            lr.enabled = false;
            return lr;
        }
    }
}
