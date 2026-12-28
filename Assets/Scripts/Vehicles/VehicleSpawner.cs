using ApexCity.Core;
using UnityEngine;

namespace ApexCity.Vehicles
{
    /// <summary>
    /// Spawns sleek procedural supercars on GameDirector.OnSpawnVehicleRequested
    /// and provides factory methods for AI traffic and police vehicles.
    /// </summary>
    public sealed class VehicleSpawner : MonoBehaviour
    {
        [Header("Optional Prefab Overrides")]
        [SerializeField] private GameObject supercarPrefab;
        [SerializeField] private GameObject policePrefab;

        [Header("Spawn Placement")]
        [SerializeField] private float spawnForwardDistance = 6.5f;
        [SerializeField] private float spawnHeightOffset = 1.2f;

        private static readonly Color[] SupercarPalette =
        {
            new Color(0.86f, 0.12f, 0.14f), // Crimson
            new Color(0.08f, 0.42f, 0.92f), // Cobalt
            new Color(0.95f, 0.62f, 0.08f), // Solar Orange
            new Color(0.12f, 0.14f, 0.18f), // Stealth Carbon
            new Color(0.92f, 0.94f, 0.97f), // Pearl White
            new Color(0.11f, 0.76f, 0.56f)  // Emerald
        };

        private int _spawnCount;
        private Shader _cachedLitShader;

        private void OnEnable()
        {
            if (GameDirector.Instance != null)
            {
                GameDirector.Instance.OnSpawnVehicleRequested += HandleSpawnRequested;
            }
        }

        private void Start()
        {
            // Retry subscription in case GameDirector Awake ran after OnEnable
            if (GameDirector.Instance != null)
            {
                GameDirector.Instance.OnSpawnVehicleRequested -= HandleSpawnRequested;
                GameDirector.Instance.OnSpawnVehicleRequested += HandleSpawnRequested;
            }
        }

        private void OnDisable()
        {
            if (GameDirector.Instance != null)
            {
                GameDirector.Instance.OnSpawnVehicleRequested -= HandleSpawnRequested;
            }
        }

        private void HandleSpawnRequested()
        {
            Vector3 spawnPos = transform.position + transform.forward * spawnForwardDistance + Vector3.up * spawnHeightOffset;
            Quaternion spawnRot = transform.rotation;

            if (GameDirector.Instance != null && GameDirector.Instance.ActivePlayerTransform != null)
            {
                Transform pt = GameDirector.Instance.ActivePlayerTransform;
                Vector3 fwd = pt.forward;
                fwd.y = 0f;
                if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
                fwd.Normalize();
                spawnPos = pt.position + fwd * spawnForwardDistance + Vector3.up * spawnHeightOffset;
                spawnRot = Quaternion.LookRotation(fwd, Vector3.up);
            }

            Color paint = SupercarPalette[_spawnCount % SupercarPalette.Length];
            _spawnCount++;
            SpawnSupercar(spawnPos, spawnRot, paint);
        }

        public ApexVehicleController SpawnSupercar(Vector3 position, Quaternion rotation, Color paintColor)
        {
            if (supercarPrefab != null)
            {
                GameObject obj = Instantiate(supercarPrefab, position, rotation);
                if (obj.TryGetComponent<ApexVehicleController>(out var existing)) return existing;
                return obj.AddComponent<ApexVehicleController>();
            }

            return BuildProceduralVehicle("ApexSupercar_" + _spawnCount, position, rotation, paintColor, isPolice: false);
        }

        public ApexVehicleController SpawnTrafficVehicle(Vector3 position, Quaternion rotation, Color paintColor, bool isPolice = false)
        {
            if (isPolice && policePrefab != null)
            {
                GameObject obj = Instantiate(policePrefab, position, rotation);
                if (obj.TryGetComponent<ApexVehicleController>(out var existing)) return existing;
                return obj.AddComponent<ApexVehicleController>();
            }

            return BuildProceduralVehicle(isPolice ? "PoliceCruiser" : "TrafficCar", position, rotation, paintColor, isPolice);
        }

        private ApexVehicleController BuildProceduralVehicle(string objName, Vector3 position, Quaternion rotation, Color paintColor, bool isPolice)
        {
            GameObject root = new GameObject(objName);
            root.transform.SetPositionAndRotation(position, rotation);

            Rigidbody rb = root.AddComponent<Rigidbody>();
            rb.mass = isPolice ? 1680f : 1480f;
            rb.linearDamping = 0.06f;
            rb.angularDamping = 0.8f;

            BoxCollider col = root.AddComponent<BoxCollider>();
            col.center = new Vector3(0f, 0.55f, 0f);
            col.size = new Vector3(1.92f, 1.1f, 4.35f);

            Material bodyMat = CreateUrpMaterial(paintColor, metallic: 0.78f, smoothness: 0.92f);
            Material glassMat = CreateUrpMaterial(new Color(0.06f, 0.09f, 0.14f), metallic: 0.25f, smoothness: 0.96f);
            Material wheelMat = CreateUrpMaterial(new Color(0.08f, 0.08f, 0.09f), metallic: 0.2f, smoothness: 0.45f);
            Material rimMat = CreateUrpMaterial(new Color(0.75f, 0.78f, 0.82f), metallic: 0.9f, smoothness: 0.85f);

            // Lower sculpted chassis
            GameObject chassis = CreatePrimitivePart("Chassis", root.transform, PrimitiveType.Cube, new Vector3(0f, 0.48f, 0f), new Vector3(1.9f, 0.54f, 4.3f), bodyMat, removeCollider: true);
            MeshFilter bodyFilter = chassis.GetComponent<MeshFilter>();

            // Aerodynamic cabin canopy
            CreatePrimitivePart("Cabin", root.transform, PrimitiveType.Cube, new Vector3(0f, 0.94f, -0.22f), new Vector3(1.56f, 0.44f, 2.05f), glassMat, removeCollider: true);

            // Rear wing spoiler
            CreatePrimitivePart("Spoiler", root.transform, PrimitiveType.Cube, new Vector3(0f, 0.92f, -1.98f), new Vector3(1.78f, 0.06f, 0.34f), bodyMat, removeCollider: true);

            // 4 wheel visuals
            Vector3[] wheelOffsets =
            {
                new Vector3(-0.92f, 0.36f,  1.42f),
                new Vector3( 0.92f, 0.36f,  1.42f),
                new Vector3(-0.92f, 0.36f, -1.38f),
                new Vector3( 0.92f, 0.36f, -1.38f)
            };

            Transform[] wheels = new Transform[4];
            for (int i = 0; i < 4; i++)
            {
                GameObject pivot = new GameObject("Wheel_" + i);
                pivot.transform.SetParent(root.transform, false);
                pivot.transform.localPosition = wheelOffsets[i];

                GameObject tire = CreatePrimitivePart("Tire", pivot.transform, PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.72f, 0.16f, 0.72f), wheelMat, removeCollider: true);
                tire.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);

                GameObject rim = CreatePrimitivePart("Rim", pivot.transform, PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.46f, 0.18f, 0.46f), rimMat, removeCollider: true);
                rim.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);

                wheels[i] = pivot.transform;
            }

            // Headlights
            Light[] frontLights = new Light[2];
            for (int i = 0; i < 2; i++)
            {
                float x = i == 0 ? -0.66f : 0.66f;
                GameObject hlObj = new GameObject("Headlight_" + i);
                hlObj.transform.SetParent(root.transform, false);
                hlObj.transform.localPosition = new Vector3(x, 0.56f, 2.18f);
                Light l = hlObj.AddComponent<Light>();
                l.type = LightType.Spot;
                l.range = 28f;
                l.spotAngle = 55f;
                l.intensity = 4.5f;
                l.color = new Color(0.95f, 0.97f, 1f);
                frontLights[i] = l;
            }

            // Brake lights
            Light[] rearLights = new Light[2];
            for (int i = 0; i < 2; i++)
            {
                float x = i == 0 ? -0.64f : 0.64f;
                GameObject blObj = new GameObject("BrakeLight_" + i);
                blObj.transform.SetParent(root.transform, false);
                blObj.transform.localPosition = new Vector3(x, 0.56f, -2.18f);
                Light l = blObj.AddComponent<Light>();
                l.type = LightType.Point;
                l.range = 4.5f;
                l.intensity = 2.4f;
                l.color = new Color(1f, 0.08f, 0.08f);
                l.enabled = false;
                rearLights[i] = l;
            }

            // Police lightbar
            if (isPolice)
            {
                Material redBar = CreateUrpMaterial(new Color(1f, 0.1f, 0.1f), 0.1f, 0.8f, emissive: new Color(2.5f, 0.1f, 0.1f));
                Material blueBar = CreateUrpMaterial(new Color(0.1f, 0.35f, 1f), 0.1f, 0.8f, emissive: new Color(0.1f, 0.5f, 2.8f));
                CreatePrimitivePart("LightbarRed", root.transform, PrimitiveType.Cube, new Vector3(-0.34f, 1.22f, -0.15f), new Vector3(0.55f, 0.12f, 0.2f), redBar, removeCollider: true);
                CreatePrimitivePart("LightbarBlue", root.transform, PrimitiveType.Cube, new Vector3(0.34f, 1.22f, -0.15f), new Vector3(0.55f, 0.12f, 0.2f), blueBar, removeCollider: true);
            }

            Transform seat = new GameObject("DriverSeat").transform;
            seat.SetParent(root.transform, false);
            seat.localPosition = new Vector3(-0.42f, 0.72f, 0.05f);

            Transform exit = new GameObject("ExitPoint").transform;
            exit.SetParent(root.transform, false);
            exit.localPosition = new Vector3(-1.65f, 0.2f, 0.05f);

            ApexVehicleController controller = root.AddComponent<ApexVehicleController>();
            controller.ConfigureProceduralRig(wheels, seat, exit, frontLights, rearLights, bodyFilter);
            root.AddComponent<VehicleEngineAudio>();

            return controller;
        }

        private static GameObject CreatePrimitivePart(string partName, Transform parent, PrimitiveType type, Vector3 localPos, Vector3 localScale, Material mat, bool removeCollider)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = partName;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            if (removeCollider && go.TryGetComponent<Collider>(out var c))
            {
                Destroy(c);
            }
            if (go.TryGetComponent<Renderer>(out var r) && mat != null)
            {
                r.sharedMaterial = mat;
            }
            return go;
        }

        private Material CreateUrpMaterial(Color baseColor, float metallic, float smoothness, Color? emissive = null)
        {
            if (_cachedLitShader == null)
            {
                _cachedLitShader = Shader.Find("Universal Render Pipeline/Lit");
                if (_cachedLitShader == null) _cachedLitShader = Shader.Find("Standard");
            }

            Material m = new Material(_cachedLitShader);
            m.SetColor("_BaseColor", baseColor);
            m.color = baseColor;
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (emissive.HasValue && m.HasProperty("_EmissionColor"))
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", emissive.Value);
            }
            return m;
        }
    }
}
