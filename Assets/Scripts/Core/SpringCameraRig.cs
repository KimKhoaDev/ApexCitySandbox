using UnityEngine;

namespace ApexCity.Core
{
    /// <summary>
    /// Spring-damped cinematic third-person camera with speed-based FOV,
    /// dynamic pullback for supersonic flight/driving, camera shake, and wall anti-clip.
    /// </summary>
    public sealed class SpringCameraRig : MonoBehaviour
    {
        public static SpringCameraRig Instance { get; private set; }

        [Header("Target & Framing")]
        [SerializeField] private Transform target;
        [SerializeField] private Vector3 pivotOffset = new Vector3(0f, 1.7f, 0f);
        [SerializeField] private float baseDistance = 5.5f;
        [SerializeField] private float drivingDistance = 6.8f;
        [SerializeField] private float flightDistance = 8.2f;
        [SerializeField] private float positionSmoothTime = 0.08f;

        [Header("FOV & Speed Feel")]
        [SerializeField] private Camera targetCamera;
        [SerializeField] private float baseFov = 62f;
        [SerializeField] private float maxSpeedFov = 92f;
        [SerializeField] private float maxSpeedReference = 95f;

        [Header("Collision")]
        [SerializeField] private LayerMask collisionMask = ~0;
        [SerializeField] private float cameraRadius = 0.35f;

        private float _yaw;
        private float _pitch = 14f;
        private Vector3 _pivotVelocity;
        private Vector3 _smoothedPivot;
        private float _shakeAmplitude;
        private float _shakeDecay = 3.5f;
        private float _desiredDistance;
        private float _currentDistance;

        public float Yaw => _yaw;
        public float Pitch => _pitch;
        public Camera Camera => targetCamera;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            if (targetCamera == null) targetCamera = Camera.main;
            _desiredDistance = baseDistance;
            _currentDistance = baseDistance;
        }

        public void SetTarget(Transform newTarget, float distanceOverride = -1f)
        {
            target = newTarget;
            if (target != null)
            {
                _smoothedPivot = target.position + pivotOffset;
            }
            if (distanceOverride > 0f)
            {
                _desiredDistance = distanceOverride;
            }
        }

        public void ConfigureMode(bool isDriving, bool isFlying)
        {
            if (isDriving) _desiredDistance = drivingDistance;
            else if (isFlying) _desiredDistance = flightDistance;
            else _desiredDistance = baseDistance;
        }

        public void AddShake(float amplitude)
        {
            _shakeAmplitude = Mathf.Clamp(_shakeAmplitude + amplitude, 0f, 1.5f);
        }

        private void LateUpdate()
        {
            if (target == null) return;

            var input = ApexInputHub.Instance != null ? ApexInputHub.Instance.Current : default;
            _yaw += input.Look.x;
            _pitch = Mathf.Clamp(_pitch - input.Look.y, -45f, 75f);

            Vector3 desiredPivot = target.position + pivotOffset;
            float dt = Time.unscaledDeltaTime;
            _smoothedPivot = Vector3.SmoothDamp(_smoothedPivot, desiredPivot, ref _pivotVelocity, positionSmoothTime, Mathf.Infinity, dt);

            float speed = 0f;
            if (target.TryGetComponent<Rigidbody>(out var rb))
            {
                speed = rb.linearVelocity.magnitude;
            }

            float speedT = Mathf.Clamp01(speed / maxSpeedReference);
            float targetDist = _desiredDistance + speedT * 2.5f;
            _currentDistance = Mathf.Lerp(_currentDistance, targetDist, dt * 6f);

            Quaternion rot = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 desiredPos = _smoothedPivot - (rot * Vector3.forward) * _currentDistance;

            Vector3 dir = desiredPos - _smoothedPivot;
            float dist = dir.magnitude;
            if (dist > 0.01f && Physics.SphereCast(_smoothedPivot, cameraRadius, dir / dist, out RaycastHit hit, dist, collisionMask, QueryTriggerInteraction.Ignore))
            {
                desiredPos = _smoothedPivot + (dir / dist) * Mathf.Max(0.8f, hit.distance - 0.1f);
            }

            if (_shakeAmplitude > 0.001f)
            {
                Vector3 shakeOffset = new Vector3(
                    (Mathf.PerlinNoise(Time.time * 42f, 0f) - 0.5f) * 2f,
                    (Mathf.PerlinNoise(0f, Time.time * 42f) - 0.5f) * 2f,
                    0f) * _shakeAmplitude;
                desiredPos += rot * shakeOffset;
                _shakeAmplitude = Mathf.MoveTowards(_shakeAmplitude, 0f, dt * _shakeDecay);
            }

            transform.SetPositionAndRotation(desiredPos, rot);

            if (targetCamera != null)
            {
                float targetFov = Mathf.Lerp(baseFov, maxSpeedFov, speedT);
                targetCamera.fieldOfView = Mathf.Lerp(targetCamera.fieldOfView, targetFov, dt * 7f);
            }
        }
    }
}
