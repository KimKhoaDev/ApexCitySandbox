using System;
using System.Collections.Generic;
using ApexCity.Core;
using UnityEngine;

namespace ApexCity.World
{
    public enum RoadSegmentType
    {
        CityGrid = 0,
        CoastalHighway = 1,
        MountainSwitchback = 2,
        CityTunnel = 3
    }

    public struct TrafficLaneWaypoint
    {
        public Vector3 Position;
        public Vector3 Direction;
        public float SpeedLimitMs;
        public int NextIndex;
        public int IntersectionIndex; // -1 if none
        public bool IsAxisX;
        public RoadSegmentType SegmentType;
    }

    public struct CityIntersection
    {
        public Vector3 Center;
        public float HalfWidth;
        public float CycleDuration;
        public float PhaseOffset;

        /// <summary>Returns true if X-axis traffic has a green light at worldTime.</summary>
        public bool IsGreenForX(float worldTime)
        {
            float t = Mathf.Repeat(worldTime + PhaseOffset, CycleDuration) / CycleDuration;
            return t < 0.48f;
        }

        /// <summary>Returns true if Z-axis traffic has a green light at worldTime.</summary>
        public bool IsGreenForZ(float worldTime)
        {
            float t = Mathf.Repeat(worldTime + PhaseOffset, CycleDuration) / CycleDuration;
            return t >= 0.50f && t < 0.98f;
        }
    }

    public struct CrosswalkNode
    {
        public Vector3 Position;
        public Vector3 CrossingDirection;
        public int IntersectionIndex;
        public bool RequiresGreenX;
    }

    /// <summary>
    /// Runtime road, sidewalk, crosswalk, intersection, and shelter graph shared by
    /// SmartTrafficManager, SmartNpcCrowdManager, and WantedPoliceManager.
    /// Zero allocations on all query methods.
    /// </summary>
    public sealed class CityRoadGraph
    {
        public float BlockSpacing;
        public float RoadWidth;
        public float SidewalkWidth;
        public int GridHalfExtent;
        public float GridMinCoord;
        public float GridMaxCoord;

        public readonly List<TrafficLaneWaypoint> LaneWaypoints = new List<TrafficLaneWaypoint>(1024);
        public readonly List<CityIntersection> Intersections = new List<CityIntersection>(64);
        public readonly List<CrosswalkNode> Crosswalks = new List<CrosswalkNode>(256);
        public readonly List<Vector3> ShelterAlcoves = new List<Vector3>(128);
        public readonly List<Vector3> RooftopZipPoints = new List<Vector3>(256);
        public readonly List<Vector3> SidewalkSpawnPoints = new List<Vector3>(512);
        public Bounds TunnelBounds;

        public Vector3 GetNearestSidewalkPoint(Vector3 pos)
        {
            float clampedX = Mathf.Clamp(pos.x, GridMinCoord, GridMaxCoord);
            float clampedZ = Mathf.Clamp(pos.z, GridMinCoord, GridMaxCoord);

            float roadHalf = RoadWidth * 0.5f;
            float sidewalkOffset = roadHalf + SidewalkWidth * 0.5f;

            float nearestLineX = Mathf.Round(clampedX / BlockSpacing) * BlockSpacing;
            float nearestLineZ = Mathf.Round(clampedZ / BlockSpacing) * BlockSpacing;

            float dx = clampedX - nearestLineX;
            float dz = clampedZ - nearestLineZ;

            if (Mathf.Abs(dx) < Mathf.Abs(dz))
            {
                float sign = dx >= 0f ? 1f : -1f;
                return new Vector3(nearestLineX + sign * sidewalkOffset, 0f, clampedZ);
            }
            else
            {
                float sign = dz >= 0f ? 1f : -1f;
                return new Vector3(clampedX, 0f, nearestLineZ + sign * sidewalkOffset);
            }
        }

        public bool TryGetNearestShelter(Vector3 pos, out Vector3 shelter)
        {
            int count = ShelterAlcoves.Count;
            if (count == 0)
            {
                shelter = pos;
                return false;
            }

            float bestDistSq = float.MaxValue;
            int bestIdx = 0;
            for (int i = 0; i < count; i++)
            {
                float dSq = (ShelterAlcoves[i] - pos).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = i;
                }
            }

            shelter = ShelterAlcoves[bestIdx];
            return true;
        }

        public int FindNearestWaypointIndex(Vector3 pos, bool cityGridOnly = false)
        {
            int count = LaneWaypoints.Count;
            if (count == 0) return -1;

            float bestDistSq = float.MaxValue;
            int bestIdx = 0;
            for (int i = 0; i < count; i++)
            {
                TrafficLaneWaypoint wp = LaneWaypoints[i];
                if (cityGridOnly && wp.SegmentType != RoadSegmentType.CityGrid) continue;
                float dSq = (wp.Position - pos).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }
    }

    /// <summary>
    /// Procedurally generates the ApexCitySandbox open-world map divided into streamable chunks:
    /// - Downtown Skyscraper Grid with LODGroups, rooftop zip-points, sidewalks, crosswalks
    /// - Coastal Highway Loop with waterfront straightaway and ocean plane
    /// - Mountain Switchback Loop for high-speed drifting
    /// - Enclosed lit City Tunnel connecting downtown to coastal highway
    /// Uses Graphics.DrawMeshInstanced batches (<=1023 matrices) for ultra-low draw calls.
    /// </summary>
    public sealed class CityWorldGenerator : MonoBehaviour
    {
        public static CityWorldGenerator Instance { get; private set; }

        [Header("City Grid Layout")]
        [SerializeField] private int gridHalfBlocks = 4; // 8x8 blocks downtown
        [SerializeField] private float blockSpacing = 64f;
        [SerializeField] private float roadWidth = 14f;
        [SerializeField] private float sidewalkWidth = 4.5f;
        [SerializeField] private float chunkStreamRadius = 260f;
        [SerializeField] private float chunkCheckInterval = 0.5f;
        [SerializeField] private int seed = 2026;

        [Header("Landmark Dimensions")]
        [SerializeField] private float oceanLevel = -6f;
        [SerializeField] private float mountainMaxHeight = 52f;
        [SerializeField] private float tunnelLength = 120f;
        [SerializeField] private float tunnelHeight = 11f;

        [Header("Optional Shared Materials (auto-created if null)")]
        [SerializeField] private Material asphaltMaterial;
        [SerializeField] private Material sidewalkMaterial;
        [SerializeField] private Material buildingMaterial;
        [SerializeField] private Material glassTowerMaterial;
        [SerializeField] private Material oceanMaterial;
        [SerializeField] private Material terrainMaterial;
        [SerializeField] private Material propMetalMaterial;
        [SerializeField] private Material foliageMaterial;
        [SerializeField] private Material woodMaterial;
        [SerializeField] private Material crosswalkMaterial;
        [SerializeField] private Material tunnelLightMaterial;

        public CityRoadGraph RoadGraph { get; private set; }
        public int ActiveChunkCount { get; private set; }
        public int TotalChunkCount => _chunks.Count;

        private sealed class WorldChunk
        {
            public Vector2Int Coord;
            public Vector3 Center;
            public GameObject Root;
            public bool IsActive;
        }

        private const int MaxInstancesPerBatch = 1023;
        private readonly List<WorldChunk> _chunks = new List<WorldChunk>(128);
        private readonly Dictionary<Vector2Int, WorldChunk> _chunkLookup = new Dictionary<Vector2Int, WorldChunk>(128);

        // Pre-packed GPU instancing batches (zero GC per frame)
        private readonly List<Matrix4x4[]> _lampBatches = new List<Matrix4x4[]>(4);
        private readonly List<int> _lampCounts = new List<int>(4);
        private readonly List<Matrix4x4[]> _treeTrunkBatches = new List<Matrix4x4[]>(4);
        private readonly List<int> _treeTrunkCounts = new List<int>(4);
        private readonly List<Matrix4x4[]> _treeCanopyBatches = new List<Matrix4x4[]>(4);
        private readonly List<int> _treeCanopyCounts = new List<int>(4);
        private readonly List<Matrix4x4[]> _bollardBatches = new List<Matrix4x4[]>(4);
        private readonly List<int> _bollardCounts = new List<int>(4);
        private readonly List<Matrix4x4[]> _benchBatches = new List<Matrix4x4[]>(4);
        private readonly List<int> _benchCounts = new List<int>(4);

        private Mesh _cubeMesh;
        private Mesh _cylinderMesh;
        private Mesh _sphereMesh;
        private float _streamTimer;
        private bool _isGenerated;
        private Transform _worldRoot;
        private int _groundLayer;
        private int _buildingLayer;
        private int _webAnchorLayer;
        private int _zipPointLayer;
        private int _destructibleLayer;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;

            _groundLayer = Mathf.Max(0, LayerMask.NameToLayer("Ground"));
            _buildingLayer = Mathf.Max(0, LayerMask.NameToLayer("Building"));
            _webAnchorLayer = Mathf.Max(0, LayerMask.NameToLayer("WebAnchor"));
            _zipPointLayer = Mathf.Max(0, LayerMask.NameToLayer("ZipPoint"));
            _destructibleLayer = Mathf.Max(0, LayerMask.NameToLayer("Destructible"));

            EnsurePrimitiveMeshes();
            EnsureSharedMaterials();
            GenerateWorld();
        }

        private void Update()
        {
            if (!_isGenerated) return;

            _streamTimer += Time.deltaTime;
            if (_streamTimer >= chunkCheckInterval)
            {
                _streamTimer = 0f;
                UpdateChunkStreaming();
            }

            RenderInstancedProps();
        }

        public void GenerateWorld()
        {
            if (_isGenerated) return;

            _worldRoot = new GameObject("[ApexCity_World]").transform;
            _worldRoot.SetParent(transform, false);

            var rng = new System.Random(seed);
            RoadGraph = new CityRoadGraph
            {
                BlockSpacing = blockSpacing,
                RoadWidth = roadWidth,
                SidewalkWidth = sidewalkWidth,
                GridHalfExtent = gridHalfBlocks,
                GridMinCoord = -gridHalfBlocks * blockSpacing,
                GridMaxCoord = gridHalfBlocks * blockSpacing
            };

            List<Matrix4x4> lamps = new List<Matrix4x4>(1024);
            List<Matrix4x4> trunks = new List<Matrix4x4>(1024);
            List<Matrix4x4> canopies = new List<Matrix4x4>(1024);
            List<Matrix4x4> bollards = new List<Matrix4x4>(1024);
            List<Matrix4x4> benches = new List<Matrix4x4>(1024);

            BuildDowntownGrid(rng, lamps, trunks, canopies, bollards, benches);
            BuildRoadGraph();
            BuildCityTunnel(lamps);
            BuildCoastalHighwayAndOcean(lamps);
            BuildMountainSwitchbackLoop(trunks, canopies);
            BuildDestructibleStreetProps(rng);

            PackBatches(lamps, _lampBatches, _lampCounts);
            PackBatches(trunks, _treeTrunkBatches, _treeTrunkCounts);
            PackBatches(canopies, _treeCanopyBatches, _treeCanopyCounts);
            PackBatches(bollards, _bollardBatches, _bollardCounts);
            PackBatches(benches, _benchBatches, _benchCounts);

            _isGenerated = true;
            UpdateChunkStreaming();
        }

        private void BuildDowntownGrid(
            System.Random rng,
            List<Matrix4x4> lamps,
            List<Matrix4x4> trunks,
            List<Matrix4x4> canopies,
            List<Matrix4x4> bollards,
            List<Matrix4x4> benches)
        {
            float halfSpan = gridHalfBlocks * blockSpacing;

            // Continuous base road plane so wheels never catch seams
            GameObject baseRoad = CreateBox(
                "Downtown_BaseAsphalt",
                new Vector3(0f, -0.25f, 0f),
                new Vector3(halfSpan * 2f + roadWidth * 2f, 0.5f, halfSpan * 2f + roadWidth * 2f),
                asphaltMaterial,
                _groundLayer,
                "Road",
                _worldRoot);
            baseRoad.isStatic = true;

            // Intersections & crosswalks
            for (int gx = -gridHalfBlocks; gx <= gridHalfBlocks; gx++)
            {
                for (int gz = -gridHalfBlocks; gz <= gridHalfBlocks; gz++)
                {
                    Vector3 center = new Vector3(gx * blockSpacing, 0f, gz * blockSpacing);
                    int intersectionIdx = RoadGraph.Intersections.Count;
                    RoadGraph.Intersections.Add(new CityIntersection
                    {
                        Center = center,
                        HalfWidth = roadWidth * 0.5f,
                        CycleDuration = 18f,
                        PhaseOffset = ((gx + gz) & 1) * 9f
                    });

                    float cwOffset = roadWidth * 0.5f + 1.1f;
                    RoadGraph.Crosswalks.Add(new CrosswalkNode { Position = center + new Vector3(cwOffset, 0.02f, 0f), CrossingDirection = Vector3.forward, IntersectionIndex = intersectionIdx, RequiresGreenX = false });
                    RoadGraph.Crosswalks.Add(new CrosswalkNode { Position = center + new Vector3(-cwOffset, 0.02f, 0f), CrossingDirection = Vector3.forward, IntersectionIndex = intersectionIdx, RequiresGreenX = false });
                    RoadGraph.Crosswalks.Add(new CrosswalkNode { Position = center + new Vector3(0f, 0.02f, cwOffset), CrossingDirection = Vector3.right, IntersectionIndex = intersectionIdx, RequiresGreenX = true });
                    RoadGraph.Crosswalks.Add(new CrosswalkNode { Position = center + new Vector3(0f, 0.02f, -cwOffset), CrossingDirection = Vector3.right, IntersectionIndex = intersectionIdx, RequiresGreenX = true });

                    WorldChunk chunk = GetOrCreateChunk(new Vector2Int(gx, gz), center);
                    // Crosswalk strips (cheap static visual slabs)
                    CreateBox("CW_E", center + new Vector3(cwOffset, 0.015f, 0f), new Vector3(2.2f, 0.03f, roadWidth - 1.5f), crosswalkMaterial, _groundLayer, "Road", chunk.Root.transform, addCollider: false);
                    CreateBox("CW_W", center + new Vector3(-cwOffset, 0.015f, 0f), new Vector3(2.2f, 0.03f, roadWidth - 1.5f), crosswalkMaterial, _groundLayer, "Road", chunk.Root.transform, addCollider: false);
                    CreateBox("CW_N", center + new Vector3(0f, 0.015f, cwOffset), new Vector3(roadWidth - 1.5f, 0.03f, 2.2f), crosswalkMaterial, _groundLayer, "Road", chunk.Root.transform, addCollider: false);
                    CreateBox("CW_S", center + new Vector3(0f, 0.015f, -cwOffset), new Vector3(roadWidth - 1.5f, 0.03f, 2.2f), crosswalkMaterial, _groundLayer, "Road", chunk.Root.transform, addCollider: false);

                    // Corner bollards & streetlamps via GPU instancing
                    float cornerOff = roadWidth * 0.5f + 0.85f;
                    AddCornerInstancedProps(center, cornerOff, lamps, bollards);
                }
            }

            // City blocks (sidewalks + procedural skyscrapers with LODGroups + rooftop zip points)
            float plotSize = blockSpacing - roadWidth;
            for (int bx = -gridHalfBlocks; bx < gridHalfBlocks; bx++)
            {
                for (int bz = -gridHalfBlocks; bz < gridHalfBlocks; bz++)
                {
                    Vector3 blockCenter = new Vector3((bx + 0.5f) * blockSpacing, 0f, (bz + 0.5f) * blockSpacing);
                    WorldChunk chunk = GetOrCreateChunk(new Vector2Int(bx, bz), blockCenter);

                    // Sidewalk pad
                    CreateBox("Sidewalk", blockCenter + new Vector3(0f, 0.09f, 0f), new Vector3(plotSize, 0.18f, plotSize), sidewalkMaterial, _groundLayer, "Untagged", chunk.Root.transform);

                    // Record sidewalk spawn points along block perimeter
                    float edge = plotSize * 0.5f - 1.6f;
                    RoadGraph.SidewalkSpawnPoints.Add(blockCenter + new Vector3(edge, 0.2f, 0f));
                    RoadGraph.SidewalkSpawnPoints.Add(blockCenter + new Vector3(-edge, 0.2f, 0f));
                    RoadGraph.SidewalkSpawnPoints.Add(blockCenter + new Vector3(0f, 0.2f, edge));
                    RoadGraph.SidewalkSpawnPoints.Add(blockCenter + new Vector3(0f, 0.2f, -edge));

                    // Record shelter alcoves near building entries
                    RoadGraph.ShelterAlcoves.Add(blockCenter + new Vector3(edge - 2.2f, 0.2f, edge - 2.2f));
                    RoadGraph.ShelterAlcoves.Add(blockCenter + new Vector3(-edge + 2.2f, 0.2f, -edge + 2.2f));

                    // Trees & benches along sidewalk edges (instanced)
                    for (int t = -1; t <= 1; t += 2)
                    {
                        Vector3 treePos = blockCenter + new Vector3(t * (edge - 0.5f), 0.18f, -edge + 1.5f);
                        trunks.Add(Matrix4x4.TRS(treePos + new Vector3(0f, 1.8f, 0f), Quaternion.identity, new Vector3(0.45f, 3.6f, 0.45f)));
                        canopies.Add(Matrix4x4.TRS(treePos + new Vector3(0f, 4.4f, 0f), Quaternion.identity, new Vector3(3.4f, 3.0f, 3.4f)));

                        Vector3 benchPos = blockCenter + new Vector3(t * (edge - 1.1f), 0.48f, edge - 1.8f);
                        benches.Add(Matrix4x4.TRS(benchPos, Quaternion.identity, new Vector3(2.1f, 0.5f, 0.7f)));
                    }

                    // Skyline height curve: tallest in downtown center
                    float distFromCenter = new Vector2(bx + 0.5f, bz + 0.5f).magnitude;
                    float downtownFactor = Mathf.Clamp01(1f - distFromCenter / (gridHalfBlocks * 1.45f));

                    int subTowers = (rng.NextDouble() < 0.45) ? 2 : 1;
                    float usable = plotSize - sidewalkWidth * 2f;

                    if (subTowers == 1)
                    {
                        float w = usable * Mathf.Lerp(0.65f, 0.92f, (float)rng.NextDouble());
                        float d = usable * Mathf.Lerp(0.65f, 0.92f, (float)rng.NextDouble());
                        float h = Mathf.Lerp(26f, 65f, (float)rng.NextDouble()) + downtownFactor * Mathf.Lerp(35f, 115f, (float)rng.NextDouble());
                        CreateSkyscraper(chunk.Root.transform, blockCenter + new Vector3(0f, 0.18f, 0f), new Vector3(w, h, d), rng);
                    }
                    else
                    {
                        float halfW = usable * 0.44f;
                        for (int s = 0; s < 2; s++)
                        {
                            float offsetX = (s == 0 ? -1f : 1f) * (usable * 0.25f);
                            float d = usable * Mathf.Lerp(0.60f, 0.88f, (float)rng.NextDouble());
                            float h = Mathf.Lerp(22f, 58f, (float)rng.NextDouble()) + downtownFactor * Mathf.Lerp(28f, 95f, (float)rng.NextDouble());
                            CreateSkyscraper(chunk.Root.transform, blockCenter + new Vector3(offsetX, 0.18f, 0f), new Vector3(halfW, h, d), rng);
                        }
                    }
                }
            }
        }

        private void AddCornerInstancedProps(Vector3 center, float cornerOff, List<Matrix4x4> lamps, List<Matrix4x4> bollards)
        {
            Vector3 c0 = center + new Vector3(cornerOff, 0f, cornerOff);
            Vector3 c1 = center + new Vector3(-cornerOff, 0f, cornerOff);
            Vector3 c2 = center + new Vector3(cornerOff, 0f, -cornerOff);
            Vector3 c3 = center + new Vector3(-cornerOff, 0f, -cornerOff);

            lamps.Add(Matrix4x4.TRS(c0 + new Vector3(0f, 3.6f, 0f), Quaternion.identity, new Vector3(0.24f, 7.2f, 0.24f)));
            lamps.Add(Matrix4x4.TRS(c3 + new Vector3(0f, 3.6f, 0f), Quaternion.identity, new Vector3(0.24f, 7.2f, 0.24f)));

            bollards.Add(Matrix4x4.TRS(c1 + new Vector3(0f, 0.5f, 0f), Quaternion.identity, new Vector3(0.26f, 1.0f, 0.26f)));
            bollards.Add(Matrix4x4.TRS(c2 + new Vector3(0f, 0.5f, 0f), Quaternion.identity, new Vector3(0.26f, 1.0f, 0.26f)));
        }

        private void CreateSkyscraper(Transform parent, Vector3 basePos, Vector3 size, System.Random rng)
        {
            GameObject tower = new GameObject("Tower");
            tower.transform.SetParent(parent, false);
            tower.transform.position = basePos + new Vector3(0f, size.y * 0.5f, 0f);
            tower.layer = _buildingLayer;
            tower.isStatic = true;

            Material mat = rng.NextDouble() < 0.5 ? glassTowerMaterial : buildingMaterial;

            // LOD 0: Main tower + rooftop penthouse
            GameObject lod0 = CreateBox("LOD0_Body", Vector3.zero, size, mat, _buildingLayer, "WebAnchor", tower.transform, addCollider: false);
            GameObject lod0Cap = CreateBox("LOD0_Crown", new Vector3(0f, size.y * 0.5f + 2.2f, 0f), new Vector3(size.x * 0.62f, 4.4f, size.z * 0.62f), buildingMaterial, _buildingLayer, "WebAnchor", tower.transform, addCollider: false);

            // LOD 1: Simplified single prism (visible far away)
            GameObject lod1 = CreateBox("LOD1_Simple", Vector3.zero, size, buildingMaterial, _buildingLayer, "WebAnchor", tower.transform, addCollider: false);

            // Shared single box collider on root (fast physics & raycasts)
            BoxCollider col = tower.AddComponent<BoxCollider>();
            col.size = size;
            tower.tag = "WebAnchor";

            // Configure LODGroup for draw call and vertex culling
            LODGroup lodGroup = tower.AddComponent<LODGroup>();
            Renderer r0a = lod0.GetComponent<Renderer>();
            Renderer r0b = lod0Cap.GetComponent<Renderer>();
            Renderer r1 = lod1.GetComponent<Renderer>();
            lodGroup.SetLODs(new LOD[]
            {
                new LOD(0.22f, new Renderer[] { r0a, r0b }),
                new LOD(0.04f, new Renderer[] { r1 })
            });
            lodGroup.RecalculateBounds();

            // Attach rooftop ZipPoint for Spider-Man / Iron Man targeting
            Vector3 zipPos = basePos + new Vector3(0f, size.y + 4.8f, 0f);
            GameObject zipObj = new GameObject("ZipPoint");
            zipObj.transform.SetParent(tower.transform, false);
            zipObj.transform.position = zipPos;
            zipObj.layer = _zipPointLayer;
            zipObj.tag = "ZipPoint";
            RoadGraph.RooftopZipPoints.Add(zipPos);

            // Keep an anchor reference layer check for web raycasts
            if (_webAnchorLayer > 0)
            {
                lod0.layer = _webAnchorLayer;
            }
        }

        private void BuildRoadGraph()
        {
            float laneOffset = roadWidth * 0.24f;
            float speedLimit = 16f; // ~58 km/h downtown

            // North/South lanes along each X grid line
            for (int gx = -gridHalfBlocks; gx <= gridHalfBlocks; gx++)
            {
                float x = gx * blockSpacing;
                AddLinearLane(
                    new Vector3(x + laneOffset, 0.05f, -gridHalfBlocks * blockSpacing),
                    new Vector3(x + laneOffset, 0.05f, gridHalfBlocks * blockSpacing),
                    speedLimit,
                    isAxisX: false,
                    RoadSegmentType.CityGrid);

                AddLinearLane(
                    new Vector3(x - laneOffset, 0.05f, gridHalfBlocks * blockSpacing),
                    new Vector3(x - laneOffset, 0.05f, -gridHalfBlocks * blockSpacing),
                    speedLimit,
                    isAxisX: false,
                    RoadSegmentType.CityGrid);
            }

            // East/West lanes along each Z grid line
            for (int gz = -gridHalfBlocks; gz <= gridHalfBlocks; gz++)
            {
                float z = gz * blockSpacing;
                AddLinearLane(
                    new Vector3(-gridHalfBlocks * blockSpacing, 0.05f, z - laneOffset),
                    new Vector3(gridHalfBlocks * blockSpacing, 0.05f, z - laneOffset),
                    speedLimit,
                    isAxisX: true,
                    RoadSegmentType.CityGrid);

                AddLinearLane(
                    new Vector3(gridHalfBlocks * blockSpacing, 0.05f, z + laneOffset),
                    new Vector3(-gridHalfBlocks * blockSpacing, 0.05f, z + laneOffset),
                    speedLimit,
                    isAxisX: true,
                    RoadSegmentType.CityGrid);
            }
        }

        private void AddLinearLane(Vector3 start, Vector3 end, float speedLimit, bool isAxisX, RoadSegmentType type)
        {
            Vector3 dir = (end - start).normalized;
            float totalLen = Vector3.Distance(start, end);
            int steps = Mathf.Max(2, Mathf.RoundToInt(totalLen / 32f));
            int firstIndex = RoadGraph.LaneWaypoints.Count;

            for (int i = 0; i < steps; i++)
            {
                float t = (float)i / (steps - 1);
                Vector3 pos = Vector3.Lerp(start, end, t);
                int intersectionIdx = FindClosestIntersectionIndex(pos, roadWidth * 0.85f);

                int next = (i < steps - 1) ? (firstIndex + i + 1) : firstIndex;
                RoadGraph.LaneWaypoints.Add(new TrafficLaneWaypoint
                {
                    Position = pos,
                    Direction = dir,
                    SpeedLimitMs = speedLimit,
                    NextIndex = next,
                    IntersectionIndex = intersectionIdx,
                    IsAxisX = isAxisX,
                    SegmentType = type
                });
            }
        }

        private int FindClosestIntersectionIndex(Vector3 pos, float maxDist)
        {
            float maxDistSq = maxDist * maxDist;
            for (int i = 0; i < RoadGraph.Intersections.Count; i++)
            {
                if ((RoadGraph.Intersections[i].Center - pos).sqrMagnitude <= maxDistSq)
                {
                    return i;
                }
            }
            return -1;
        }

        private void BuildCityTunnel(List<Matrix4x4> lamps)
        {
            float eastEdge = gridHalfBlocks * blockSpacing + roadWidth * 0.5f;
            Vector3 tunnelCenter = new Vector3(eastEdge + tunnelLength * 0.5f, 0f, 0f);
            WorldChunk chunk = GetOrCreateChunk(new Vector2Int(gridHalfBlocks + 2, 0), tunnelCenter);

            // Road deck
            CreateBox("Tunnel_Road", tunnelCenter + new Vector3(0f, -0.25f, 0f), new Vector3(tunnelLength, 0.5f, roadWidth + 2f), asphaltMaterial, _groundLayer, "Road", chunk.Root.transform);
            // Side walls & roof
            CreateBox("Tunnel_WallN", tunnelCenter + new Vector3(0f, tunnelHeight * 0.5f, (roadWidth + 2f) * 0.5f), new Vector3(tunnelLength, tunnelHeight, 1.5f), buildingMaterial, _buildingLayer, "WebAnchor", chunk.Root.transform);
            CreateBox("Tunnel_WallS", tunnelCenter + new Vector3(0f, tunnelHeight * 0.5f, -(roadWidth + 2f) * 0.5f), new Vector3(tunnelLength, tunnelHeight, 1.5f), buildingMaterial, _buildingLayer, "WebAnchor", chunk.Root.transform);
            CreateBox("Tunnel_Roof", tunnelCenter + new Vector3(0f, tunnelHeight, 0f), new Vector3(tunnelLength, 1.6f, roadWidth + 5f), buildingMaterial, _buildingLayer, "WebAnchor", chunk.Root.transform);

            // Overhead warm tunnel light strips (emissive shared material, zero real-time shadow cost)
            int stripCount = 6;
            for (int i = 0; i < stripCount; i++)
            {
                float x = Mathf.Lerp(-tunnelLength * 0.42f, tunnelLength * 0.42f, i / (float)(stripCount - 1));
                CreateBox("Tunnel_Light", tunnelCenter + new Vector3(x, tunnelHeight - 0.9f, 0f), new Vector3(8f, 0.25f, 1.2f), tunnelLightMaterial, _groundLayer, "Untagged", chunk.Root.transform, addCollider: false);
            }

            RoadGraph.TunnelBounds = new Bounds(tunnelCenter + new Vector3(0f, tunnelHeight * 0.5f, 0f), new Vector3(tunnelLength, tunnelHeight, roadWidth + 3f));

            // Tunnel traffic lane through east edge to coastal highway
            AddLinearLane(
                new Vector3(eastEdge, 0.05f, -3.2f),
                new Vector3(eastEdge + tunnelLength, 0.05f, -3.2f),
                28f,
                isAxisX: true,
                RoadSegmentType.CityTunnel);
            AddLinearLane(
                new Vector3(eastEdge + tunnelLength, 0.05f, 3.2f),
                new Vector3(eastEdge, 0.05f, 3.2f),
                28f,
                isAxisX: true,
                RoadSegmentType.CityTunnel);

            lamps.Add(Matrix4x4.TRS(new Vector3(eastEdge + 4f, 3.6f, 8.5f), Quaternion.identity, new Vector3(0.25f, 7.2f, 0.25f)));
        }

        private void BuildCoastalHighwayAndOcean(List<Matrix4x4> lamps)
        {
            float coastX = gridHalfBlocks * blockSpacing + roadWidth * 0.5f + tunnelLength + 24f;
            float highwayLen = 560f;
            WorldChunk oceanChunk = GetOrCreateChunk(new Vector2Int(gridHalfBlocks + 4, 0), new Vector3(coastX + 120f, oceanLevel, 0f));

            // Ocean plane
            GameObject ocean = CreateBox(
                "Ocean_WaterPlane",
                new Vector3(coastX + 260f, oceanLevel, 0f),
                new Vector3(520f, 0.5f, 1100f),
                oceanMaterial,
                Mathf.Max(0, LayerMask.NameToLayer("Water")),
                "Untagged",
                oceanChunk.Root.transform,
                addCollider: false);
            ocean.isStatic = true;

            // Coastal highway straightaway + guardrails
            CreateBox("Coastal_HighwayDeck", new Vector3(coastX, 0.2f, 0f), new Vector3(22f, 0.8f, highwayLen), asphaltMaterial, _groundLayer, "Road", oceanChunk.Root.transform);
            CreateBox("Coastal_Guardrail_E", new Vector3(coastX + 10.6f, 1.0f, 0f), new Vector3(0.7f, 1.1f, highwayLen), propMetalMaterial, _buildingLayer, "Untagged", oceanChunk.Root.transform);
            CreateBox("Coastal_Guardrail_W", new Vector3(coastX - 10.6f, 1.0f, 0f), new Vector3(0.7f, 1.1f, highwayLen), propMetalMaterial, _buildingLayer, "Untagged", oceanChunk.Root.transform);

            // Coastal loop lanes
            int count = 16;
            int startIdx = RoadGraph.LaneWaypoints.Count;
            for (int i = 0; i < count; i++)
            {
                float z = Mathf.Lerp(-highwayLen * 0.45f, highwayLen * 0.45f, i / (float)(count - 1));
                RoadGraph.LaneWaypoints.Add(new TrafficLaneWaypoint
                {
                    Position = new Vector3(coastX + 4.5f, 0.65f, z),
                    Direction = Vector3.forward,
                    SpeedLimitMs = 36f, // high-speed highway
                    NextIndex = startIdx + ((i + 1) % count),
                    IntersectionIndex = -1,
                    IsAxisX = false,
                    SegmentType = RoadSegmentType.CoastalHighway
                });

                if (i % 2 == 0)
                {
                    lamps.Add(Matrix4x4.TRS(new Vector3(coastX + 10.2f, 4.2f, z), Quaternion.identity, new Vector3(0.24f, 7.6f, 0.24f)));
                }
            }
        }

        private void BuildMountainSwitchbackLoop(List<Matrix4x4> trunks, List<Matrix4x4> canopies)
        {
            float baseWestX = -gridHalfBlocks * blockSpacing - 110f;
            Vector3 mountainCenter = new Vector3(baseWestX, 0f, 0f);
            WorldChunk chunk = GetOrCreateChunk(new Vector2Int(-gridHalfBlocks - 2, 0), mountainCenter);

            // Stepped terrain mountain mass
            CreateBox("Mountain_Base", mountainCenter + new Vector3(0f, mountainMaxHeight * 0.25f, 0f), new Vector3(140f, mountainMaxHeight * 0.5f, 220f), terrainMaterial, _groundLayer, "Untagged", chunk.Root.transform);
            CreateBox("Mountain_Peak", mountainCenter + new Vector3(-28f, mountainMaxHeight * 0.6f, 0f), new Vector3(84f, mountainMaxHeight * 0.8f, 120f), terrainMaterial, _groundLayer, "Untagged", chunk.Root.transform);

            // Switchback ramp loop segments for high-speed drifting
            int segments = 12;
            Vector3 prev = mountainCenter + new Vector3(58f, 0.4f, -85f);
            int firstWp = RoadGraph.LaneWaypoints.Count;
            for (int i = 1; i <= segments; i++)
            {
                float t = i / (float)segments;
                float angle = t * Mathf.PI * 1.6f;
                float radius = Mathf.Lerp(62f, 38f, t);
                float y = Mathf.Sin(t * Mathf.PI) * (mountainMaxHeight * 0.55f) + 0.4f;
                Vector3 next = mountainCenter + new Vector3(Mathf.Cos(angle) * radius, y, Mathf.Sin(angle) * 85f);

                Vector3 delta = next - prev;
                float len = delta.magnitude;
                Vector3 mid = (prev + next) * 0.5f;
                Quaternion rot = Quaternion.LookRotation(delta.normalized, Vector3.up);

                GameObject ramp = CreateBox($"Switchback_{i}", mid, new Vector3(13f, 0.8f, len + 2.5f), asphaltMaterial, _groundLayer, "Road", chunk.Root.transform);
                ramp.transform.rotation = rot;

                RoadGraph.LaneWaypoints.Add(new TrafficLaneWaypoint
                {
                    Position = mid + Vector3.up * 0.5f,
                    Direction = delta.normalized,
                    SpeedLimitMs = 24f,
                    NextIndex = firstWp + (i % segments),
                    IntersectionIndex = -1,
                    IsAxisX = Mathf.Abs(delta.x) > Mathf.Abs(delta.z),
                    SegmentType = RoadSegmentType.MountainSwitchback
                });

                // Mountain pines (instanced)
                Vector3 treePos = mid + Vector3.Cross(delta.normalized, Vector3.up) * 11f;
                trunks.Add(Matrix4x4.TRS(treePos + Vector3.up * 2.1f, Quaternion.identity, new Vector3(0.5f, 4.2f, 0.5f)));
                canopies.Add(Matrix4x4.TRS(treePos + Vector3.up * 5.2f, Quaternion.identity, new Vector3(3.8f, 4.8f, 3.8f)));

                prev = next;
            }
        }

        private void BuildDestructibleStreetProps(System.Random rng)
        {
            int count = Mathf.Min(64, RoadGraph.SidewalkSpawnPoints.Count);
            for (int i = 0; i < count; i++)
            {
                Vector3 pos = RoadGraph.SidewalkSpawnPoints[i] + new Vector3(
                    Mathf.Lerp(-1.2f, 1.2f, (float)rng.NextDouble()),
                    0.5f,
                    Mathf.Lerp(-1.2f, 1.2f, (float)rng.NextDouble()));

                DestructiblePropKind kind = (DestructiblePropKind)(i % 5);
                Vector3 scale;
                switch (kind)
                {
                    case DestructiblePropKind.FireHydrant:
                        scale = new Vector3(0.45f, 0.9f, 0.45f);
                        break;
                    case DestructiblePropKind.StreetLamp:
                        scale = new Vector3(0.28f, 4.6f, 0.28f);
                        break;
                    case DestructiblePropKind.Crate:
                        scale = new Vector3(1.1f, 1.1f, 1.1f);
                        break;
                    case DestructiblePropKind.TrafficCone:
                        scale = new Vector3(0.45f, 0.75f, 0.45f);
                        break;
                    default:
                        scale = new Vector3(0.65f, 1.15f, 0.5f);
                        break;
                }

                GameObject propObj = CreateBox($"Prop_{kind}_{i}", pos, scale, kind == DestructiblePropKind.Crate ? woodMaterial : propMetalMaterial, _destructibleLayer, "Destructible", _worldRoot, addCollider: true);
                DestructibleProp prop = propObj.AddComponent<DestructibleProp>();
                prop.Configure(kind);
            }
        }

        private WorldChunk GetOrCreateChunk(Vector2Int coord, Vector3 center)
        {
            if (_chunkLookup.TryGetValue(coord, out WorldChunk existing))
            {
                return existing;
            }

            GameObject root = new GameObject($"Chunk_{coord.x}_{coord.y}");
            root.transform.SetParent(_worldRoot, false);
            WorldChunk chunk = new WorldChunk
            {
                Coord = coord,
                Center = center,
                Root = root,
                IsActive = true
            };
            _chunkLookup[coord] = chunk;
            _chunks.Add(chunk);
            return chunk;
        }

        private void UpdateChunkStreaming()
        {
            Vector3 playerPos = Vector3.zero;
            if (GameDirector.Instance != null && GameDirector.Instance.ActivePlayerTransform != null)
            {
                playerPos = GameDirector.Instance.ActivePlayerTransform.position;
            }

            float radiusScale = 1f;
            if (GraphicsBudgetManager.Instance != null)
            {
                switch (GraphicsBudgetManager.Instance.ActivePreset)
                {
                    case GraphicsPreset.Potato60FPS: radiusScale = 0.85f; break;
                    case GraphicsPreset.Balanced: radiusScale = 1.15f; break;
                    case GraphicsPreset.Ultra: radiusScale = 1.6f; break;
                }
            }

            float maxDistSq = (chunkStreamRadius * radiusScale) * (chunkStreamRadius * radiusScale);
            int activeCount = 0;

            for (int i = 0; i < _chunks.Count; i++)
            {
                WorldChunk c = _chunks[i];
                Vector3 delta = c.Center - playerPos;
                delta.y = 0f;
                bool shouldBeActive = delta.sqrMagnitude <= maxDistSq;
                if (c.IsActive != shouldBeActive)
                {
                    c.IsActive = shouldBeActive;
                    c.Root.SetActive(shouldBeActive);
                }
                if (shouldBeActive) activeCount++;
            }

            ActiveChunkCount = activeCount;
        }

        private void RenderInstancedProps()
        {
            DrawBatches(_cylinderMesh, propMetalMaterial, _lampBatches, _lampCounts);
            DrawBatches(_cylinderMesh, woodMaterial, _treeTrunkBatches, _treeTrunkCounts);
            DrawBatches(_sphereMesh, foliageMaterial, _treeCanopyBatches, _treeCanopyCounts);
            DrawBatches(_cylinderMesh, propMetalMaterial, _bollardBatches, _bollardCounts);
            DrawBatches(_cubeMesh, woodMaterial, _benchBatches, _benchCounts);
        }

        private static void DrawBatches(Mesh mesh, Material mat, List<Matrix4x4[]> batches, List<int> counts)
        {
            if (mesh == null || mat == null) return;
            for (int i = 0; i < batches.Count; i++)
            {
                int count = counts[i];
                if (count > 0)
                {
                    Graphics.DrawMeshInstanced(mesh, 0, mat, batches[i], count);
                }
            }
        }

        private static void PackBatches(List<Matrix4x4> source, List<Matrix4x4[]> targetBatches, List<int> targetCounts)
        {
            targetBatches.Clear();
            targetCounts.Clear();
            int index = 0;
            while (index < source.Count)
            {
                int batchSize = Mathf.Min(MaxInstancesPerBatch, source.Count - index);
                Matrix4x4[] arr = new Matrix4x4[batchSize];
                source.CopyTo(index, arr, 0, batchSize);
                targetBatches.Add(arr);
                targetCounts.Add(batchSize);
                index += batchSize;
            }
        }

        private GameObject CreateBox(
            string name,
            Vector3 position,
            Vector3 scale,
            Material material,
            int layer,
            string tagName,
            Transform parent,
            bool addCollider = true)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = position;
            go.transform.localScale = scale;
            go.layer = layer;
            if (!string.IsNullOrEmpty(tagName) && tagName != "Untagged")
            {
                go.tag = tagName;
            }

            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = _cubeMesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;

            if (addCollider)
            {
                go.AddComponent<BoxCollider>();
            }
            return go;
        }

        private void EnsurePrimitiveMeshes()
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _cubeMesh = cube.GetComponent<MeshFilter>().sharedMesh;
            Destroy(cube);

            GameObject cyl = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            _cylinderMesh = cyl.GetComponent<MeshFilter>().sharedMesh;
            Destroy(cyl);

            GameObject sph = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _sphereMesh = sph.GetComponent<MeshFilter>().sharedMesh;
            Destroy(sph);
        }

        private void EnsureSharedMaterials()
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (asphaltMaterial == null) asphaltMaterial = MakeMat(urpLit, new Color(0.14f, 0.15f, 0.17f), 0.25f, 0.1f);
            if (sidewalkMaterial == null) sidewalkMaterial = MakeMat(urpLit, new Color(0.56f, 0.56f, 0.54f), 0.12f, 0.05f);
            if (buildingMaterial == null) buildingMaterial = MakeMat(urpLit, new Color(0.45f, 0.48f, 0.52f), 0.28f, 0.15f);
            if (glassTowerMaterial == null) glassTowerMaterial = MakeMat(urpLit, new Color(0.18f, 0.28f, 0.42f), 0.85f, 0.72f);
            if (oceanMaterial == null) oceanMaterial = MakeMat(urpLit, new Color(0.06f, 0.30f, 0.48f), 0.92f, 0.2f);
            if (terrainMaterial == null) terrainMaterial = MakeMat(urpLit, new Color(0.28f, 0.36f, 0.24f), 0.08f, 0.0f);
            if (propMetalMaterial == null) propMetalMaterial = MakeMat(urpLit, new Color(0.32f, 0.34f, 0.36f), 0.55f, 0.7f);
            if (foliageMaterial == null) foliageMaterial = MakeMat(urpLit, new Color(0.16f, 0.42f, 0.18f), 0.1f, 0.0f);
            if (woodMaterial == null) woodMaterial = MakeMat(urpLit, new Color(0.46f, 0.30f, 0.18f), 0.15f, 0.0f);
            if (crosswalkMaterial == null) crosswalkMaterial = MakeMat(urpLit, new Color(0.88f, 0.88f, 0.84f), 0.15f, 0.0f);
            if (tunnelLightMaterial == null) tunnelLightMaterial = MakeMat(urpLit, new Color(1.0f, 0.86f, 0.56f), 0.4f, 0.0f, emissive: true);
        }

        private static Material MakeMat(Shader shader, Color color, float smoothness, float metallic, bool emissive = false)
        {
            Material m = new Material(shader)
            {
                color = color,
                enableInstancing = true
            };
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (emissive && m.HasProperty("_EmissionColor"))
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", color * 2.2f);
            }
            return m;
        }
    }
}
