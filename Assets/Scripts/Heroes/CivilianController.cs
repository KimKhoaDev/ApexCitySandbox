using ApexCity.Core;
using UnityEngine;

namespace ApexCity.Heroes
{
    /// <summary>
    /// Responsive on-foot Civilian controller with camera-relative walk/sprint,
    /// jumping, coyote time, and automatic chest/head-clearance parkour vaulting.
    /// Zero GC allocations in Update/FixedUpdate.
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(CapsuleCollider))]
    public sealed class CivilianController : MonoBehaviour
    {
        [Header("Locomotion")]
        [SerializeField] private float walkSpeed = 6.2f;
        [SerializeField] private float sprintSpeed = 10.8f;
        [SerializeField] private float groundAcceleration = 38f;
        [SerializeField] private float airControlFactor = 0.35f;
        [SerializeField] private float turnSpeed = 14f;

        [Header("Jump & Vaulting")]
        [SerializeField] private float jumpVelocity = 7.8f;
        [SerializeField] private float coyoteTime = 0.14f;
        [SerializeField] private float vaultCheckDistance = 1.25f;
        [SerializeField] private float vaultUpVelocity = 7.4f;
        [SerializeField] private float vaultForwardBoost = 6.5f;
        [SerializeField] private float vaultCooldown = 0.55f;
        [SerializeField] private LayerMask groundMask = ~0;

        private Rigidbody _rb;
        private CapsuleCollider _capsule;
        private bool _isGrounded;
        private float _coyoteTimer;
        private bool _jumpQueued;
        private float _vaultTimer;

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            _capsule = GetComponent<CapsuleCollider>();
        }

        private void OnEnable()
        {
            _rb.useGravity = true;
            _jumpQueued = false;
        }

        private void Update()
        {
            if (ApexInputHub.Instance == null) return;
            if (ApexInputHub.Instance.Current.JumpPressed)
            {
                _jumpQueued = true;
            }
            if (_vaultTimer > 0f) _vaultTimer -= Time.deltaTime;
        }

        private void FixedUpdate()
        {
            if (ApexInputHub.Instance == null) return;
            InputFrame input = ApexInputHub.Instance.Current;
            float dt = Time.fixedDeltaTime;

            UpdateGroundedState(dt);

            float camYaw = SpringCameraRig.Instance != null ? SpringCameraRig.Instance.Yaw : transform.eulerAngles.y;
            Quaternion yawRot = Quaternion.Euler(0f, camYaw, 0f);
            Vector3 moveDir = yawRot * new Vector3(input.Move.x, 0f, input.Move.y);
            if (moveDir.sqrMagnitude > 1f) moveDir.Normalize();

            float targetSpeed = input.SprintOrBoost ? sprintSpeed : walkSpeed;
            Vector3 currentVel = _rb.linearVelocity;
            Vector3 horizVel = new Vector3(currentVel.x, 0f, currentVel.z);
            Vector3 targetHoriz = moveDir * targetSpeed;

            float accel = _isGrounded ? groundAcceleration : groundAcceleration * airControlFactor;
            horizVel = Vector3.MoveTowards(horizVel, targetHoriz, accel * dt);

            float velY = currentVel.y;
            if (_jumpQueued && _coyoteTimer > 0f)
            {
                velY = jumpVelocity;
                _coyoteTimer = 0f;
                _isGrounded = false;
            }
            _jumpQueued = false;

            // Automatic parkour vault check when sprinting/moving into waist-high obstacles
            if (moveDir.sqrMagnitude > 0.25f && _vaultTimer <= 0f && TryParkourVault(moveDir, ref horizVel, ref velY))
            {
                _vaultTimer = vaultCooldown;
            }

            _rb.linearVelocity = new Vector3(horizVel.x, velY, horizVel.z);

            if (moveDir.sqrMagnitude > 0.02f)
            {
                Quaternion targetRot = Quaternion.LookRotation(moveDir, Vector3.up);
                transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, turnSpeed * dt);
            }
        }

        private void UpdateGroundedState(float dt)
        {
            float castDist = (_capsule.height * 0.5f) - _capsule.radius + 0.18f;
            Vector3 origin = transform.position + Vector3.up * (_capsule.height * 0.5f);
            _isGrounded = Physics.SphereCast(origin, _capsule.radius * 0.86f, Vector3.down, out _, castDist, groundMask, QueryTriggerInteraction.Ignore);

            if (_isGrounded) _coyoteTimer = coyoteTime;
            else _coyoteTimer = Mathf.Max(0f, _coyoteTimer - dt);
        }

        private bool TryParkourVault(Vector3 moveDir, ref Vector3 horizVel, ref float velY)
        {
            Vector3 chestOrigin = transform.position + Vector3.up * 0.95f;
            Vector3 headOrigin = transform.position + Vector3.up * 1.95f;

            bool chestBlocked = Physics.Raycast(chestOrigin, moveDir, out RaycastHit chestHit, vaultCheckDistance, groundMask, QueryTriggerInteraction.Ignore);
            if (!chestBlocked || chestHit.normal.y > 0.6f) return false;

            bool headClear = !Physics.Raycast(headOrigin, moveDir, vaultCheckDistance + 0.25f, groundMask, QueryTriggerInteraction.Ignore);
            if (!headClear) return false;

            velY = Mathf.Max(velY, vaultUpVelocity);
            horizVel = moveDir * Mathf.Max(horizVel.magnitude, vaultForwardBoost);
            return true;
        }
    }
}
