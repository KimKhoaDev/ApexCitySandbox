# Apex City Sandbox — Ultra-Realistic Open-World Superhero & Driving Sandbox (Unity 6.3 LTS)

[![Validate Project](https://github.com/KimKhoaDev/ApexCitySandbox/actions/workflows/ci-validate.yml/badge.svg)](https://github.com/KimKhoaDev/ApexCitySandbox/actions/workflows/ci-validate.yml)
[![Build Unity 6.3 LTS](https://github.com/KimKhoaDev/ApexCitySandbox/actions/workflows/build-unity.yml/badge.svg)](https://github.com/KimKhoaDev/ApexCitySandbox/actions/workflows/build-unity.yml)

**Apex City Sandbox** is an open-source, ultra-realistic open-world sandbox game built for **Unity 6.3 LTS (`6000.3.0f1`)** with **URP**, **IL2CPP**, and the **C# Job System + Burst Compiler** — engineered to hit a **locked 60 FPS on 3GB RAM potato devices** across **Android (ARM64/ARMv7)**, **Windows x86_64**, and **macOS Intel x86_64**.

---

## Key Features

### 1. Hard 60 FPS / 3GB Potato Budget
- **Runtime RAM:** Strictly **< 900 MB** on `Potato 60FPS` (auto-detected on `<= 4GB` RAM devices), with live switching between `Potato60FPS`, `Balanced`, and `Ultra`.
- **Dynamic Resolution Scaling (0.65x–1.0x):** PID-style frame-time controller in `GraphicsBudgetManager` targeting `<= 16.2ms`.
- **Draw Calls (< 80–100):** SRP Batcher + `Graphics.DrawMeshInstanced` city props + 3-level `LODGroup` + distance-based chunk streaming + Mipmap Streaming (`256 MB` budget on Potato).
- **Zero Per-Frame GC:** Pre-allocated `NativeArray` Burst jobs, `OverlapSphereNonAlloc`, ring-buffer `WorldEventBus`, and `ObjectPoolManager`.

### 2. Potato-Friendly Photorealistic URP Shaders (`Assets/Shaders/`)
- `ApexCarClearcoat.shader` — Dual-lobe clearcoat metallic paint with procedural flake micro-variation, Fresnel rim reflections, and baked Reflection Probe sampling.
- `ApexIronManArmor.shader` — Brushed crimson titanium & gold alloy PBR with pulsing HDR Arc Reactor / repulsor emission.
- `ApexSpiderManFabric.shader` — Woven cloth micro-pattern with grazing fabric sheen.
- `ApexWetAsphalt.shader` — Dynamic rain-reactive wet asphalt with world-space puddles and smoothness/reflection boost.
- `ApexScreenRain.shader` & `ApexLiquidGlassUI.shader` — Screen-space raindrop overlay and liquid-glass HUD panels (auto-fallback to <0.3ms flat alpha on Potato).

### 3. Ultra-Realistic Burst-Compiled Vehicle Physics (`Assets/Scripts/Vehicles/`)
- Custom **4-wheel Raycast Suspension & Pacejka Magic Formula tire grip** (`RaycastSuspensionJobs.cs` + `ApexVehicleController.cs`).
- Real weight transfer, anti-roll bars, ABS/TCS modulation, handbrake drift physics, multi-gear RPM torque curve (R, N, 1–6), nitro boost, headlights/brake lights, crash mesh deformation, and procedural harmonic V8 engine + tire screech audio (`VehicleEngineAudio.cs`).

### 4. Instant Slow-Mo Playable Superheroes (`Assets/Scripts/Heroes/`)
Hold **Tab** (or **D-Pad Down** / **WHEEL** touch button) to open the slow-motion **Radial Wheel** and switch seamlessly mid-air or on the street:
- **Civilian / Street Driver:** On-foot sprint, coyote-time jump, automatic parkour vaulting, enter/hijack any vehicle (`F`/`E`), instant supercar spawner (`G`).
- **Iron Man:** 6-DOF repulsor flight (ground -> hover -> jet cruise -> Mach 1.5 supersonic boost with sonic-boom ring), dual repulsor blasts (`LMB`), charged chest Unibeam (`RMB`), multi-target homing micro-missiles (`Q`), ground-slam shockwave, and Tactical Visor HUD (`V`).
- **Spider-Man:** True geometry-attached physics web-swinging (`LMB`, zero fake sky-hooks), momentum-conserving pendulum arcs, dive-to-accelerate, jump-release launch boost, rooftop point-launch web-zip (`RMB`), vertical wall-running & wall-crawling, trick combo counter, web-shooter yank/bind (`Q`), and `WorldEventBus`-powered Spidey-Sense.

### 5. Living City, Smart NPCs, Smart Traffic & 5-Star Police (`Assets/Scripts/World/`)
- **Continuous Open World (`CityWorldGenerator.cs`):** Downtown skyscraper grid, coastal highway loop, mountain switchback drift loop, and enclosed city tunnel with chunk streaming.
- **Smart NPC Crowd AI (`SmartNpcCrowdManager.cs` + `NpcBehaviorJobs.cs`):** Burst-compiled RVO crowd steering with personality traits, sidewalk routines, crosswalk waiting, idle chatting, phone checking, rain sheltering, awe/filming superheroes, and panic fleeing/cowering from danger.
- **Smart Traffic AI (`SmartTrafficManager.cs`):** Burst-compiled lane following, traffic signal compliance, pedestrian/player braking & hazard swerving.
- **Adaptive 5-Star Wanted Police (`WantedPoliceManager.cs`):** Patrol cars -> roadblocks -> PIT-maneuver interceptors -> SWAT -> attack choppers & anti-air/rooftop counters that adapt to driving, Iron Man flight, or Spider-Man swinging.

### 6. AAA UI Toolkit HUD (`Assets/UI/HUD/` & `Assets/Scripts/UI/`)
- Liquid-glass context-aware HUD (Driving speedometer/RPM/gear/nitro/ABS/TCS, Iron Man tactical visor, Spider-Man speed/combo/Spidey-Sense), tilted minimap, 5-star wanted bar, live FPS/frame-time/RAM profiler (`F3`), and context-switching Android touch controls + gyro steering.

---

## Modular Architecture & Assembly Definitions

```
ApexCitySandbox/
├── Assets/
│   ├── Scripts/
│   │   ├── Core/         (ApexCity.Core.asmdef)     — Budget manager, Pooling, Weather, EventBus, Input, Camera, Director
│   │   ├── Vehicles/     (ApexCity.Vehicles.asmdef) — Burst Pacejka raycast cars, Engine audio, Spawner
│   │   ├── World/        (ApexCity.World.asmdef)    — Chunked city, Smart NPCs, Smart Traffic, Destructibles, 5-Star Police
│   │   ├── Heroes/       (ApexCity.Heroes.asmdef)   — Civilian, Iron Man 6-DOF flight, Spider-Man raycast web-swinging
│   │   ├── UI/           (ApexCity.UI.asmdef)       — UI Toolkit HUD controller & Android touch/gyro bindings
│   │   └── Editor/       (ApexCity.Editor.asmdef)   — Automated MainCity scene builder & Cross-platform CLI builder
│   ├── Shaders/                                     — 6 custom SRP-Batcher URP HLSL shaders
│   └── UI/HUD/                                      — ApexHUD.uxml & ApexHUD.uss
├── Packages/manifest.json                           — Unity 6.3 LTS URP, Burst, Collections, Mathematics, Input System
├── ProjectSettings/ProjectVersion.txt               — Pinned to 6000.3.0f1 (preserves macOS Intel x86_64 support)
├── Tools/
│   ├── fetch_and_optimize_assets.py                 — Automated CC0 Poly Haven fetcher & Potato texture/mask optimizer
│   └── validate_project.py                          — Zero-TODO, Unity 6 API, JSON/XML/brace static validator
└── .github/workflows/
    ├── ci-validate.yml                              — Runs static & asset-budget validation on every push
    └── build-unity.yml                              — GameCI Unity 6.3 LTS builds for Android, Windows x64, macOS Intel x64
```

---

## Quick Start & Cross-Platform Build Profiles

### 1. Open in Unity 6.3 LTS (`6000.3.0f1`)
1. Open the repository folder in **Unity Hub** using **Unity 6.3 LTS (`6000.3.0f1`)** (avoid 6.8+ to retain macOS Intel x86_64 support).
2. In the Unity menu bar, run **`ApexCity -> Build Playable MainCity Scene`** to auto-generate `Assets/Scenes/MainCity.unity` with URP lighting, Hero rig, City generator, Smart NPCs, Traffic, Police, Vehicle Spawner, and UI Toolkit HUD.
3. Optional: Download & optimize CC0 PBR textures & HDRIs:
   ```bash
   python3 Tools/fetch_and_optimize_assets.py --preset potato
   ```

### 2. Local CLI / Menu Builds
Use the **`ApexCity -> Build`** menu or run Unity in batchmode:
- **Android (IL2CPP, ARM64 + ARMv7, Vulkan/GLES3, ASTC):**
  `Unity -batchmode -quit -projectPath . -executeMethod ApexCity.Editor.BuildPipelineCLI.BuildAndroid`
- **Windows x86_64 (IL2CPP, DX11/DX12):**
  `Unity -batchmode -quit -projectPath . -executeMethod ApexCity.Editor.BuildPipelineCLI.BuildWindows64`
- **macOS Intel x86_64 (IL2CPP, Metal, Intel 64-bit):**
  `Unity -batchmode -quit -projectPath . -executeMethod ApexCity.Editor.BuildPipelineCLI.BuildMacOSIntel64`

### 3. Automated GitHub Actions Builds
- **`ci-validate.yml`** runs automatically on every push.
- **`build-unity.yml`** uses `game-ci/unity-builder@v4` to build all 3 platforms automatically once you add your free Unity Personal/Pro `UNITY_LICENSE` (or `UNITY_SERIAL`, `UNITY_EMAIL`, `UNITY_PASSWORD`) under **Settings → Secrets and variables → Actions**.

---

## License
MIT License — see [LICENSE](LICENSE).
