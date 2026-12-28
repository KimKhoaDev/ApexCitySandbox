using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using ApexCity.Core;
using ApexCity.Vehicles;
using ApexCity.Heroes;
using ApexCity.World;
using ApexCity.UI;

namespace ApexCity.Editor
{
    /// <summary>
    /// One-click & CLI automated scene builder that assembles the complete playable
    /// Assets/Scenes/MainCity.unity scene with URP lighting, Hero rig, Open-World City,
    /// Smart NPCs, Smart Traffic, 5-Star Police, Vehicle Spawner, and AAA UI Toolkit HUD.
    /// </summary>
    public static class ApexCitySceneBuilder
    {
        private const string ScenePath = "Assets/Scenes/MainCity.unity";

        [MenuItem("ApexCity/Build Playable MainCity Scene")]
        public static void BuildPlayableMainCityScene()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // 1. Core Systems Root
            GameObject systems = new GameObject("[ApexCitySystems]");
            systems.AddComponent<GraphicsBudgetManager>();
            systems.AddComponent<ObjectPoolManager>();
            systems.AddComponent<WorldEventBus>();
            systems.AddComponent<ApexInputHub>();
            systems.AddComponent<GameDirector>();
            systems.AddComponent<DayNightWeatherManager>();

            // 2. Directional Sun Light
            GameObject sunGo = new GameObject("SunLight");
            Light sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.shadows = LightShadows.Soft;
            sun.intensity = 1.3f;
            sunGo.transform.rotation = Quaternion.Euler(42f, 38f, 0f);

            // 3. Spring Camera Rig + Main Camera
            GameObject camRigGo = new GameObject("SpringCameraRig");
            camRigGo.tag = "MainCamera";
            Camera cam = camRigGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.2f;
            cam.farClipPlane = 650f;
            camRigGo.AddComponent<AudioListener>();
            camRigGo.AddComponent<SpringCameraRig>();

            // 4. Open World City, Smart NPCs, Smart Traffic, 5-Star Police, Vehicle Spawner
            GameObject worldGo = new GameObject("[OpenWorld]");
            worldGo.AddComponent<CityWorldGenerator>();
            worldGo.AddComponent<SmartTrafficManager>();
            worldGo.AddComponent<SmartNpcCrowdManager>();
            worldGo.AddComponent<WantedPoliceManager>();
            worldGo.AddComponent<VehicleSpawner>();

            // 5. Playable Hero Root (Civilian / Iron Man / Spider-Man)
            GameObject player = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            player.name = "ApexPlayer";
            player.tag = "Player";
            player.transform.position = new Vector3(0f, 1.5f, 0f);
            Rigidbody rb = player.AddComponent<Rigidbody>();
            rb.mass = 80f;
            rb.constraints = RigidbodyConstraints.FreezeRotation;
            rb.interpolation = RigidbodyInterpolation.Interpolate;

            player.AddComponent<CivilianController>();
            player.AddComponent<IronManController>();
            player.AddComponent<SpiderManController>();
            player.AddComponent<HeroControllerHub>();

            // 6. AAA UI Toolkit HUD
            GameObject hudGo = new GameObject("[ApexHUD]");
            UIDocument uiDoc = hudGo.AddComponent<UIDocument>();
            VisualTreeAsset uxml = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/UI/HUD/ApexHUD.uxml");
            if (uxml != null) uiDoc.visualTreeAsset = uxml;
            hudGo.AddComponent<ApexHUDController>();

            // Save scene and register in EditorBuildSettings
            string dir = Path.GetDirectoryName(ScenePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            EditorSceneManager.SaveScene(scene, ScenePath);

            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(ScenePath, true)
            };

            AssetDatabase.SaveAssets();
            Debug.Log($"[ApexCity] Successfully built playable scene at {ScenePath}");
        }
    }
}
