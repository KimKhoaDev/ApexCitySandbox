using ApexCity.Core;
using UnityEngine;

namespace ApexCity.Heroes
{
    /// <summary>
    /// True physics Spider-Man controller: attaches webs strictly to ACTUAL building/pole geometry
    /// (zero fake sky-hooks), conserves pendulum momentum, supports dive-to-accelerate,
    /// jump-release launch boost, rooftop point-launch web-zip, wall-crawling/vertical wall-running,
    /// mid-air trick combos, web-shooter yank/bind, and Spidey-Sense via WorldEventBus.
    /// Zero GC allocations in Update/FixedUpdate.
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(CapsuleCollider))]
    public sealed class SpiderManController : MonoBehaviour
    {
        [Header("Locomotion & Jump")]
        [SerializeField] private float runSpeed = 10.5f;
        [SerializeField] private float sprintSpeed = 16.5f;
        [SerializeField] private float jumpVelocity = 12.5f;
        [SerializeField] private float wallRunSpeed = 18f;
        [SerializeField] private float wallCheckDistance = 1.15f;

        [Header("True Physics Web-Swinging")]
        [SerializeField] private LayerMask anchorLayers = ~0;
        [SerializeField] private float maxWebRange = 68f;
        [SerializeField] private float minWebAnchorHeightOffset = 3.5f;
        [SerializeField] private float swingPumpForce = 24f;
        [SerializeField] private float diveBoostAccel = 26f;
        [SerializeField] private float releaseLaunchUp = 11.5f;
        [SerializeField] private float releaseLaunchForward = 14f;

        [Header("Rooftop Web-Zip Point Launch")]
        [SerializeField] private float zipSearchRange = 55f;
        [SerializeField] private float zipLaunchSpeed = 38f;
        [SerializeField] private float zipCooldown = 0.65f;

        [Header("Web-Shooter Combat")]
        [SerializeField] private float webShotRange = 42f;
        [SerializeField] private float webYankImpulse = 24f;
        [SerializeField] private float webDamage = 28f;

        private Rigidbody _rb;
        private CapsuleCollider _capsule;
        private LineRenderer _webLine;

        private bool _isGrounded;
        private bool _isSwinging;
        private Vector3 _webAnchor;
        private float _webLength;

        private bool _isWallRunning;
        private Vector3 _wallNormal;

        private bool _hasZipPoint;
        private Vector3 _zipPointWorldPos;
        private float _zipTimer;

        private int _trickCombo;
        private float _trickScore;
        private bool _spideySenseActive;
        private float _swingEventTimer;
        private bool _jumpPressedBuffered;

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            _capsule = GetComponent<CapsuleCollider>();
            BuildWebLine();
        }

        private void OnEnable()
        {
            _rb.useGravity = true;
            _isSwinging = false;
            _isWallRunning = false;
        }

        private void OnDisable()
        {
            ReleaseWeb();
            _isWallRunning = false;
            _rb.useGravity = true;
        }

        public void PopulateTelemetry(ref HeroTelemetry t)
        {
            t.IsWebSwinging = _isSwinging;
            t.IsWallRunning = _isWallRunning;
            t.HasZipPoint = _hasZipPoint;
            t.ZipPointWorldPos = _zipPointWorldPos;
            t.TrickComboCount = _trickCombo;
            t.TrickScore = _trickScore;
            t.SpideySenseActive = _spideySenseActive;
        }

        private void Update()
        {
            if (ApexInputHub.Instance == null) return;
            InputFrame input = ApexInputHub.Instance.Current;
            float dt = Time.deltaTime;

            if (input.JumpPressed) _jumpPressedBuffered = true;
            if (_zipTimer > 0f) _zipTimer -= dt;

            // Spidey-Sense danger detection from WorldEventBus
            if (WorldEventBus.Instance != null && WorldEventBus.Instance.TryGetStrongestEventAt(transform.position, 2.2f, out WorldEvent ev))
            {
                _spideySenseActive = ev.Type == WorldEventType.Explosion || ev.Type == WorldEventType.Gunfire || ev.Type == WorldEventType.VehicleCrash;
            }
            else
            {
                _spideySenseActive = false;
            }

            // Web-shooter yank / bind on primary click when not swinging
            if (input.PrimaryActionPressed && !_isSwinging)
            {
                FireWebShooter();
            }

            // Point-launch zip scan
            ScanForZipPoint();
            if (input.SpecialActionPressed && _hasZipPoint && _zipTimer <= 0f)
            {
                ExecuteWebZip();
            }

            // Visual trick combo builder while airborne
            if (!_isGrounded && input.SecondaryAction && _rb.linearVelocity.magnitude > 8f)
            {
                _trickScore += 120f * dt;
            }

            // Update web line visual
            if (_isSwinging && _webLine != null)
            {
                _webLine.enabled = true;
                _webLine.SetPosition(0, transform.position + Vector3.up * 1.25f + transform.right * 0.2f);
                _webLine.SetPosition(1, _webAnchor);
            }
            else if (_webLine != null)
            {
                _webLine.enabled = false;
            }
        }

        private void FixedUpdate()
        {
            if (ApexInputHub.Instance == null) return;
            InputFrame input = ApexInputHub.Instance.Current;
            float dt = Time.fixedDeltaTime;

            _isGrounded = CheckGrounded();
            if (_isGrounded && _trickCombo > 0)
            {
                _trickCombo = 0;
            }

            float camYaw = SpringCameraRig.Instance != null ? SpringCameraRig.Instance.Yaw : transform.eulerAngles.y;
            Quaternion yawRot = Quaternion.Euler(0f, camYaw, 0f);
            Vector3 moveDir = yawRot * new Vector3(input.Move.x, 0f, input.Move.y);
            if (moveDir.sqrMagnitude > 1f) moveDir.Normalize();

            // Begin / maintain / release web-swinging on SprintOrBoost (Shift) or Jump while airborne
            bool wantsSwing = input.SprintOrBoost && !_isGrounded;
            if (wantsSwing && !_isSwinging)
            {
                TryAttachWebToGeometry(yawRot * Vector3.forward);
            }
            else if (!wantsSwing && _isSwinging)
            {
                ReleaseWeb();
            }

            if (_isSwinging)
            {
                _rb.useGravity = true;
                StepWebSwingPhysics(input, moveDir, dt);
                _jumpPressedBuffered = false;
                return;
            }

            // Wall-running / wall-crawling check
            if (!_isGrounded && CheckWall(moveDir, out _wallNormal))
            {
                _isWallRunning = true;
                _rb.useGravity = false;
                Vector3 wallUp = Vector3.ProjectOnPlane(Vector3.up, _wallNormal).normalized;
                Vector3 wallRight = Vector3.Cross(wallUp, _wallNormal).normalized;
                Vector3 climbVel = wallUp * (Mathf.Max(0f, input.Move.y) * wallRunSpeed) + wallRight * (-input.Move.x * (wallRunSpeed * 0.55f));
                if (input.Move.y < -0.1f) climbVel += wallUp * (input.Move.y * wallRunSpeed * 0.6f);
                _rb.linearVelocity = climbVel - _wallNormal * 2.5f;

                Quaternion wallRot = Quaternion.LookRotation(wallUp, _wallNormal);
                transform.rotation = Quaternion.Slerp(transform.rotation, wallRot, 12f * dt);

                if (_jumpPressedBuffered)
                {
                    _isWallRunning = false;
                    _rb.useGravity = true;
                    _rb.linearVelocity = _wallNormal * 12f + Vector3.up * jumpVelocity;
                    _trickCombo++;
                    _trickScore += 150f;
                    _jumpPressedBuffered = false;
                }
                return;
            }
            else
            {
                _isWallRunning = false;
                _rb.useGravity = true;
            }

            // Dive-to-accelerate when airborne and holding descend
            if (!_isGrounded && input.HandbrakeOrDescend)
            {
                Vector3 diveFwd = yawRot * Vector3.forward;
                _rb.AddForce(Vector3.down * diveBoostAccel + diveFwd * (diveBoostAccel * 0.55f), ForceMode.Acceleration);
            }

            // Standard agile ground/air locomotion
            Vector3 vel = _rb.linearVelocity;
            float targetSpeed = input.SprintOrBoost ? sprintSpeed : runSpeed;
            Vector3 targetHoriz = moveDir * targetSpeed;
            float accel = _isGrounded ? 42f : 14f;

            Vector3 horiz = Vector3.MoveTowards(new Vector3(vel.x, 0f, vel.z), targetHoriz, accel * dt);
            float velY = vel.y;

            if (_jumpPressedBuffered && _isGrounded)
            {
                velY = jumpVelocity;
                _isGrounded = false;
            }
            _jumpPressedBuffered = false;

            _rb.linearVelocity = new Vector3(horiz.x, velY, horiz.z);

            if (moveDir.sqrMagnitude > 0.02f)
            {
                Quaternion targetRot = Quaternion.LookRotation(moveDir, Vector3.up);
                transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, 14f * dt);
            }
        }

        private void StepWebSwingPhysics(InputFrame input, Vector3 moveDir, float dt)
        {
            Vector3 toAnchor = _webAnchor - transform.position;
            float dist = toAnchor.magnitude;
            if (dist < 1.2f)
            {
                ReleaseWeb();
                return;
            }

            Vector3 dirToAnchor = toAnchor / dist;

            // Jump while swinging = exhilarating launch release boost
            if (_jumpPressedBuffered)
            {
                ReleaseWeb();
                Vector3 boostFwd = new Vector3(_rb.linearVelocity.x, 0f, _rb.linearVelocity.z).normalized;
                _rb.linearVelocity += Vector3.up * releaseLaunchUp + boostFwd * releaseLaunchForward;
                _trickCombo++;
                _trickScore += 200f * _trickCombo;
                return;
            }

            // Tangential swing drive conserving pendulum momentum
            Vector3 tangentPump = Vector3.ProjectOnPlane(moveDir, dirToAnchor);
            _rb.AddForce(tangentPump * swingPumpForce, ForceMode.Acceleration);

            if (input.HandbrakeOrDescend)
            {
                _rb.AddForce(Vector3.down * diveBoostAccel, ForceMode.Acceleration);
            }

            // Pendulum rope constraint: remove outward radial velocity when rope is taut
            if (dist >= _webLength)
            {
                float radialOut = Vector3.Dot(_rb.linearVelocity, -dirToAnchor);
                if (radialOut > 0f)
                {
                    _rb.linearVelocity += dirToAnchor * radialOut;
                }
                // Pull gently back onto arc length to avoid numeric drift
                float stretch = dist - _webLength;
                _rb.AddForce(dirToAnchor * (stretch * 35f), ForceMode.Acceleration);
            }

            Vector3 velHoriz = new Vector3(_rb.linearVelocity.x, 0f, _rb.linearVelocity.z);
            if (velHoriz.sqrMagnitude > 1f)
            {
                transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(velHoriz.normalized, Vector3.up), 10f * dt);
            }

            _swingEventTimer -= dt;
            if (_swingEventTimer <= 0f && WorldEventBus.Instance != null)
            {
                _swingEventTimer = 0.9f;
                WorldEventBus.Instance.Publish(WorldEventType.HeroWebSwing, transform.position, 48f, 0.4f);
            }
        }

        private bool TryAttachWebToGeometry(Vector3 camForward)
        {
            Vector3 origin = transform.position + Vector3.up * 1.4f;
            Vector3 forwardFlat = new Vector3(camForward.x, 0f, camForward.z);
            if (forwardFlat.sqrMagnitude < 0.01f) forwardFlat = transform.forward;
            forwardFlat.Normalize();

            Vector3 right = Vector3.Cross(Vector3.up, forwardFlat).normalized;

            // Fan of rays upward-left, upward-right, and upward-center looking strictly for real building/pole geometry
            for (int i = 0; i < 5; i++)
            {
                Vector3 dir = i switch
                {
                    0 => (forwardFlat * 0.65f + Vector3.up * 0.72f + right * 0.36f).normalized,
                    1 => (forwardFlat * 0.65f + Vector3.up * 0.72f - right * 0.36f).normalized,
                    2 => (forwardFlat * 0.52f + Vector3.up * 0.85f).normalized,
                    3 => (forwardFlat * 0.82f + Vector3.up * 0.55f + right * 0.25f).normalized,
                    _ => (forwardFlat * 0.82f + Vector3.up * 0.55f - right * 0.25f).normalized
                };

                if (Physics.SphereCast(origin, 0.65f, dir, out RaycastHit hit, maxWebRange, anchorLayers, QueryTriggerInteraction.Ignore))
                {
                    if (hit.collider.transform.IsChildOf(transform)) continue;
                    if (hit.point.y < transform.position.y + minWebAnchorHeightOffset) continue;

                    _webAnchor = hit.point;
                    _webLength = Mathf.Max(6f, Vector3.Distance(transform.position, _webAnchor) * 0.94f);
                    _isSwinging = true;
                    return true;
                }
            }

            return false;
        }

        private void ReleaseWeb()
        {
            _isSwinging = false;
            if (_webLine != null) _webLine.enabled = false;
        }

        private void ScanForZipPoint()
        {
            _hasZipPoint = false;
            Camera cam = SpringCameraRig.Instance != null ? SpringCameraRig.Instance.Camera : Camera.main;
            Vector3 origin = cam != null ? cam.transform.position : transform.position + Vector3.up * 1.4f;
            Vector3 dir = cam != null ? cam.transform.forward : transform.forward;

            if (Physics.SphereCast(origin, 1.1f, dir, out RaycastHit hit, zipSearchRange, anchorLayers, QueryTriggerInteraction.Ignore))
            {
                if (!hit.collider.transform.IsChildOf(transform) && hit.distance > 6f)
                {
                    _hasZipPoint = true;
                    _zipPointWorldPos = hit.point + Vector3.up * 0.6f;
                }
            }
        }

        private void ExecuteWebZip()
        {
            ReleaseWeb();
            _zipTimer = zipCooldown;
            Vector3 dir = (_zipPointWorldPos - transform.position).normalized;
            _rb.linearVelocity = dir * zipLaunchSpeed + Vector3.up * 6.5f;
            _trickCombo++;
            _trickScore += 180f;
            if (SpringCameraRig.Instance != null) SpringCameraRig.Instance.AddShake(0.14f);
        }

        private void FireWebShooter()
        {
            Camera cam = SpringCameraRig.Instance != null ? SpringCameraRig.Instance.Camera : Camera.main;
            Vector3 origin = cam != null ? cam.transform.position : transform.position + Vector3.up * 1.4f;
            Vector3 dir = cam != null ? cam.transform.forward : transform.forward;

            if (Physics.Raycast(origin, dir, out RaycastHit hit, webShotRange, anchorLayers, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider.transform.IsChildOf(transform)) return;
                Vector3 yankDir = (transform.position - hit.point).normalized + Vector3.up * 0.25f;

                IDamageable dmg = hit.collider.GetComponentInParent<IDamageable>();
                if (dmg != null)
                {
                    dmg.ApplyDamage(webDamage, hit.point, yankDir * (webYankImpulse * 0.65f));
                }
                else if (hit.rigidbody != null)
                {
                    hit.rigidbody.AddForceAtPosition(yankDir * webYankImpulse, hit.point, ForceMode.Impulse);
                }
            }
        }

        private bool CheckGrounded()
        {
            float castDist = (_capsule.height * 0.5f) - _capsule.radius + 0.2f;
            return Physics.SphereCast(transform.position + Vector3.up * (_capsule.height * 0.5f), _capsule.radius * 0.85f, Vector3.down, out _, castDist, anchorLayers, QueryTriggerInteraction.Ignore);
        }

        private bool CheckWall(Vector3 moveDir, out Vector3 normal)
        {
            normal = Vector3.up;
            Vector3 checkDir = moveDir.sqrMagnitude > 0.1f ? moveDir : transform.forward;
            if (Physics.Raycast(transform.position + Vector3.up * 1.0f, checkDir, out RaycastHit hit, wallCheckDistance, anchorLayers, QueryTriggerInteraction.Ignore))
            {
                if (Mathf.Abs(hit.normal.y) < 0.35f)
                {
                    normal = hit.normal;
                    return true;
                }
            }
            return false;
        }

        private void BuildWebLine()
        {
            GameObject obj = new GameObject("WebLine");
            obj.transform.SetParent(transform, false);
            _webLine = obj.AddComponent<LineRenderer>();
            _webLine.positionCount = 2;
            _webLine.startWidth = 0.045f;
            _webLine.endWidth = 0.03f;
            _webLine.useWorldSpace = true;
            Shader s = Shader.Find("Universal Render Pipeline/Unlit");
            if (s == null) s = Shader.Find("Sprites/Default");
            Material m = new Material(s);
            m.color = new Color(0.95f, 0.96f, 0.98f);
            _webLine.sharedMaterial = m;
            _webLine.enabled = false;
        }
    }
}
