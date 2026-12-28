using ApexCity.Core;
using UnityEngine;

namespace ApexCity.Heroes
{
    /// <summary>
    /// Root player hub coordinating seamless switching between Civilian, Iron Man,
    /// and Spider-Man controllers (mid-air or grounded), vehicle enter/hijack/exit,
    /// player health, and GameDirector HeroTelemetry updates. Zero GC in Update.
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(CapsuleCollider))]
    public sealed class HeroControllerHub : MonoBehaviour, IDamageable
    {
        [Header("Health")]
        [SerializeField] private float maxHealth = 200f;

        [Header("Vehicle Interaction")]
        [SerializeField] private float interactRadius = 4.2f;
        [SerializeField] private LayerMask interactMask = ~0;

        [Header("Mode Visual Tint (Optional)")]
        [SerializeField] private Renderer[] suitRenderers;
        [SerializeField] private Color civilianTint = new Color(0.24f, 0.34f, 0.52f);
        [SerializeField] private Color ironManTint = new Color(0.84f, 0.12f, 0.14f);
        [SerializeField] private Color spiderManTint = new Color(0.14f, 0.28f, 0.88f);

        public HeroMode ActiveMode { get; private set; } = HeroMode.Civilian;
        public bool IsDestroyed => _health <= 0f;
        public float HealthNormalized => maxHealth > 0f ? _health / maxHealth : 0f;

        private Rigidbody _rb;
        private CapsuleCollider _capsule;
        private CivilianController _civilian;
        private IronManController _ironMan;
        private SpiderManController _spiderMan;

        private IInteractableVehicle _currentVehicle;
        private float _health;

        private readonly Collider[] _overlapBuffer = new Collider[24];
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private MaterialPropertyBlock _tintMpb;

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            _capsule = GetComponent<CapsuleCollider>();
            _rb.freezeRotation = true;
            _rb.interpolation = RigidbodyInterpolation.Interpolate;
            _rb.collisionDetectionMode = CollisionDetectionMode.Continuous;

            _civilian = GetComponent<CivilianController>();
            if (_civilian == null) _civilian = gameObject.AddComponent<CivilianController>();

            _ironMan = GetComponent<IronManController>();
            if (_ironMan == null) _ironMan = gameObject.AddComponent<IronManController>();

            _spiderMan = GetComponent<SpiderManController>();
            if (_spiderMan == null) _spiderMan = gameObject.AddComponent<SpiderManController>();

            _health = maxHealth;
            _tintMpb = new MaterialPropertyBlock();

            if (suitRenderers == null || suitRenderers.Length == 0)
            {
                suitRenderers = GetComponentsInChildren<Renderer>(true);
            }
        }

        private void Start()
        {
            if (GameDirector.Instance != null)
            {
                GameDirector.Instance.RegisterPlayerTransform(transform);
                GameDirector.Instance.OnHeroModeChanged -= HandleHeroModeChanged;
                GameDirector.Instance.OnHeroModeChanged += HandleHeroModeChanged;
                ApplyHeroMode(GameDirector.Instance.ActiveHeroMode);
            }
            else
            {
                ApplyHeroMode(HeroMode.Civilian);
            }
        }

        private void OnDestroy()
        {
            if (GameDirector.Instance != null)
            {
                GameDirector.Instance.OnHeroModeChanged -= HandleHeroModeChanged;
            }
        }

        private void Update()
        {
            if (ApexInputHub.Instance != null && ApexInputHub.Instance.Current.InteractPressed)
            {
                if (_currentVehicle != null)
                {
                    ExitCurrentVehicle();
                }
                else
                {
                    TryEnterNearestVehicle();
                }
            }

            if (_currentVehicle != null)
            {
                transform.position = _currentVehicle.DriverSeat.position;
            }

            PublishTelemetry();
        }

        private void HandleHeroModeChanged(HeroMode mode)
        {
            ApplyHeroMode(mode);
        }

        public void ApplyHeroMode(HeroMode mode)
        {
            ActiveMode = mode;

            // Preserve momentum seamlessly across mid-air switches
            bool inVehicle = _currentVehicle != null;
            _civilian.enabled = !inVehicle && mode == HeroMode.Civilian;
            _ironMan.enabled = !inVehicle && mode == HeroMode.IronMan;
            _spiderMan.enabled = !inVehicle && mode == HeroMode.SpiderMan;

            if (!inVehicle && mode != HeroMode.IronMan)
            {
                _rb.useGravity = true;
            }

            Color tint = civilianTint;
            if (mode == HeroMode.IronMan) tint = ironManTint;
            else if (mode == HeroMode.SpiderMan) tint = spiderManTint;
            ApplySuitTint(tint);

            if (!inVehicle && SpringCameraRig.Instance != null)
            {
                SpringCameraRig.Instance.ConfigureMode(isDriving: false, isFlying: mode == HeroMode.IronMan);
            }
        }

        private void ApplySuitTint(Color color)
        {
            if (suitRenderers == null || _tintMpb == null) return;
            _tintMpb.SetColor(BaseColorId, color);
            for (int i = 0; i < suitRenderers.Length; i++)
            {
                Renderer r = suitRenderers[i];
                if (r == null) continue;
                r.SetPropertyBlock(_tintMpb);
            }
        }

        private void TryEnterNearestVehicle()
        {
            int count = Physics.OverlapSphereNonAlloc(transform.position, interactRadius, _overlapBuffer, interactMask, QueryTriggerInteraction.Ignore);
            IInteractableVehicle best = null;
            float bestDistSq = float.MaxValue;

            for (int i = 0; i < count; i++)
            {
                Collider c = _overlapBuffer[i];
                if (c == null) continue;

                IInteractableVehicle vehicle = c.GetComponentInParent<IInteractableVehicle>();
                if (vehicle == null || vehicle.IsOccupied) continue;

                float dSq = (vehicle.Transform.position - transform.position).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = vehicle;
                }
            }

            if (best == null) return;

            _currentVehicle = best;
            _civilian.enabled = false;
            _ironMan.enabled = false;
            _spiderMan.enabled = false;

            _capsule.enabled = false;
            _rb.isKinematic = true;
            _rb.useGravity = false;
            transform.position = best.DriverSeat.position;

            SetSuitVisible(false);
            best.EnterVehicle(gameObject);
        }

        private void ExitCurrentVehicle()
        {
            if (_currentVehicle == null) return;

            Vector3 exitPos = _currentVehicle.ExitPoint.position + Vector3.up * 0.6f;
            Quaternion exitRot = Quaternion.Euler(0f, _currentVehicle.Transform.eulerAngles.y, 0f);
            _currentVehicle.ExitVehicle();
            _currentVehicle = null;

            transform.SetPositionAndRotation(exitPos, exitRot);
            _rb.isKinematic = false;
            _rb.linearVelocity = Vector3.zero;
            _capsule.enabled = true;

            SetSuitVisible(true);
            ApplyHeroMode(ActiveMode);
        }

        private void SetSuitVisible(bool visible)
        {
            if (suitRenderers == null) return;
            for (int i = 0; i < suitRenderers.Length; i++)
            {
                if (suitRenderers[i] != null) suitRenderers[i].enabled = visible;
            }
        }

        private void PublishTelemetry()
        {
            if (GameDirector.Instance == null) return;

            HeroTelemetry telemetry = default;
            telemetry.Mode = ActiveMode;
            telemetry.SpeedMs = _rb.linearVelocity.magnitude;
            telemetry.AltitudeMeters = Mathf.Max(0f, transform.position.y);
            telemetry.HealthNormalized = HealthNormalized;

            if (ActiveMode == HeroMode.IronMan && _ironMan != null)
            {
                _ironMan.PopulateTelemetry(ref telemetry);
            }
            else if (ActiveMode == HeroMode.SpiderMan && _spiderMan != null)
            {
                _spiderMan.PopulateTelemetry(ref telemetry);
            }

            GameDirector.Instance.LatestHeroTelemetry = telemetry;
        }

        public void ApplyDamage(float amount, Vector3 hitPoint, Vector3 impulse)
        {
            if (amount <= 0f || IsDestroyed) return;
            float mitigation = ActiveMode == HeroMode.IronMan ? 0.55f : (ActiveMode == HeroMode.SpiderMan ? 0.8f : 1f);
            _health = Mathf.Max(0f, _health - amount * mitigation);
            if (!_rb.isKinematic)
            {
                _rb.AddForce(impulse, ForceMode.Impulse);
            }
            if (SpringCameraRig.Instance != null)
            {
                SpringCameraRig.Instance.AddShake(0.2f);
            }
        }
    }
}
