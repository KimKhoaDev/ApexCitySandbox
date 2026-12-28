using ApexCity.Core;
using UnityEngine;

namespace ApexCity.World
{
    public enum DestructiblePropKind
    {
        FireHydrant = 0,
        StreetLamp = 1,
        Crate = 2,
        TrafficCone = 3,
        Mailbox = 4
    }

    /// <summary>
    /// IDamageable street prop (fire hydrants, streetlamps, crates, traffic cones, mailboxes)
    /// that breaks apart with physics impulse, publishes to WorldEventBus, and auto-recycles
    /// via ObjectPoolManager (or resets cleanly if scene-placed).
    /// </summary>
    public sealed class DestructibleProp : MonoBehaviour, IDamageable
    {
        [SerializeField] private DestructiblePropKind propKind = DestructiblePropKind.Crate;
        [SerializeField] private float maxHealth = 25f;
        [SerializeField] private float recycleDelaySeconds = 12f;
        [SerializeField] private bool isPooledInstance;

        public bool IsDestroyed { get; private set; }
        public DestructiblePropKind PropKind => propKind;

        private float _health;
        private float _recycleTimer;
        private Vector3 _initialPosition;
        private Quaternion _initialRotation;
        private Rigidbody _rb;
        private GameObject _waterSprayVisual;
        private bool _initialized;

        private void Awake()
        {
            InitializeIfNeeded();
        }

        private void OnEnable()
        {
            ResetPropState();
        }

        private void Update()
        {
            if (!IsDestroyed) return;

            _recycleTimer -= Time.deltaTime;
            if (_recycleTimer <= 0f)
            {
                if (isPooledInstance && ObjectPoolManager.Instance != null)
                {
                    ObjectPoolManager.Instance.Despawn(gameObject);
                }
                else
                {
                    ResetPropState();
                }
            }
        }

        public void Configure(DestructiblePropKind kind, bool pooled = false)
        {
            propKind = kind;
            isPooledInstance = pooled;
            switch (kind)
            {
                case DestructiblePropKind.FireHydrant: maxHealth = 30f; break;
                case DestructiblePropKind.StreetLamp: maxHealth = 45f; break;
                case DestructiblePropKind.Crate: maxHealth = 20f; break;
                case DestructiblePropKind.TrafficCone: maxHealth = 5f; break;
                case DestructiblePropKind.Mailbox: maxHealth = 28f; break;
            }
            InitializeIfNeeded();
            ResetPropState();
        }

        public void ApplyDamage(float amount, Vector3 hitPoint, Vector3 impulse)
        {
            if (IsDestroyed) return;

            _health -= amount;
            if (_health <= 0f)
            {
                BreakApart(hitPoint, impulse);
            }
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (IsDestroyed) return;
            float impactSpeed = collision.relativeVelocity.magnitude;
            if (impactSpeed > 7.5f)
            {
                Vector3 impulse = collision.relativeVelocity * 1.4f;
                ApplyDamage(impactSpeed * 4f, collision.GetContact(0).point, impulse);
            }
        }

        private void BreakApart(Vector3 hitPoint, Vector3 impulse)
        {
            IsDestroyed = true;
            _recycleTimer = recycleDelaySeconds;

            if (_rb == null)
            {
                _rb = gameObject.AddComponent<Rigidbody>();
                _rb.mass = GetMassForKind();
                _rb.interpolation = RigidbodyInterpolation.Interpolate;
            }

            _rb.isKinematic = false;
            Vector3 clampedImpulse = Vector3.ClampMagnitude(impulse, 32f);
            _rb.linearVelocity = clampedImpulse / Mathf.Max(1f, _rb.mass) + Vector3.up * 3.5f;
            _rb.angularVelocity = Random.insideUnitSphere * 8f;

            if (propKind == DestructiblePropKind.FireHydrant)
            {
                EnsureWaterSprayVisual();
                if (_waterSprayVisual != null) _waterSprayVisual.SetActive(true);
            }

            if (WorldEventBus.Instance != null)
            {
                WorldEventType evType = propKind == DestructiblePropKind.StreetLamp
                    ? WorldEventType.VehicleCrash
                    : WorldEventType.Explosion;
                float severity = propKind == DestructiblePropKind.TrafficCone ? 0.15f : 0.45f;
                WorldEventBus.Instance.Publish(evType, hitPoint, 28f, severity);
            }
        }

        private void ResetPropState()
        {
            IsDestroyed = false;
            _health = maxHealth;
            _recycleTimer = 0f;

            if (_initialized && !isPooledInstance)
            {
                transform.SetPositionAndRotation(_initialPosition, _initialRotation);
            }

            if (_rb != null)
            {
                _rb.linearVelocity = Vector3.zero;
                _rb.angularVelocity = Vector3.zero;
                _rb.isKinematic = true;
            }

            if (_waterSprayVisual != null)
            {
                _waterSprayVisual.SetActive(false);
            }
        }

        private void InitializeIfNeeded()
        {
            if (_initialized) return;
            _initialPosition = transform.position;
            _initialRotation = transform.rotation;
            _rb = GetComponent<Rigidbody>();
            _health = maxHealth;
            _initialized = true;
        }

        private float GetMassForKind()
        {
            switch (propKind)
            {
                case DestructiblePropKind.FireHydrant: return 18f;
                case DestructiblePropKind.StreetLamp: return 28f;
                case DestructiblePropKind.Crate: return 8f;
                case DestructiblePropKind.TrafficCone: return 2f;
                default: return 14f;
            }
        }

        private void EnsureWaterSprayVisual()
        {
            if (_waterSprayVisual != null) return;
            _waterSprayVisual = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            _waterSprayVisual.name = "HydrantSpray";
            _waterSprayVisual.transform.SetParent(transform, false);
            _waterSprayVisual.transform.localPosition = new Vector3(0f, 3.2f, 0f);
            _waterSprayVisual.transform.localScale = new Vector3(0.45f, 3.0f, 0.45f);
            Collider col = _waterSprayVisual.GetComponent<Collider>();
            if (col != null) Destroy(col);
            Renderer r = _waterSprayVisual.GetComponent<Renderer>();
            if (r != null)
            {
                Shader sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                Material m = new Material(sh) { color = new Color(0.55f, 0.85f, 1.0f, 0.7f) };
                r.sharedMaterial = m;
            }
        }
    }
}
