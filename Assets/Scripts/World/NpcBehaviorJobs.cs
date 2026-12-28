using ApexCity.Core;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace ApexCity.World
{
    /// <summary>
    /// Burst-compiled parallel crowd steering and smart reaction job for NPC pedestrians.
    /// Zero managed allocations. Implements:
    /// - RVO-style pedestrian-to-pedestrian separation
    /// - Dynamic vehicle obstacle avoidance
    /// - Sidewalk corridor adherence
    /// - Crosswalk traffic signal waiting
    /// - Weather-aware rain sheltering & hurrying
    /// - Hero awe/filming detection (Spider-Man / Iron Man)
    /// - Threat fleeing/cowering from explosions, gunfire, crashes, or high-speed vehicles
    /// </summary>
    [BurstCompile(FloatPrecision.Standard, FloatMode.Fast)]
    public struct NpcSteeringJob : IJobParallelFor
    {
        [ReadOnly] public float DeltaTime;
        [ReadOnly] public float BlockSpacing;
        [ReadOnly] public float RoadHalfWidth;
        [ReadOnly] public float SidewalkWidth;
        [ReadOnly] public float GridHalfSpan;
        [ReadOnly] public bool IsRaining;
        [ReadOnly] public bool HeroActive;
        [ReadOnly] public float3 HeroPosition;
        [ReadOnly] public bool HasGlobalThreat;
        [ReadOnly] public int ThreatType;
        [ReadOnly] public float3 ThreatPosition;
        [ReadOnly] public float ThreatRadius;
        [ReadOnly] public float ThreatSeverity;

        [ReadOnly] public NativeArray<float3> Positions;
        [ReadOnly] public NativeArray<float3> Velocities;
        [ReadOnly] public NativeArray<float3> TargetPoints;
        [ReadOnly] public NativeArray<float> WalkSpeeds;
        [ReadOnly] public NativeArray<float> Courage;
        [ReadOnly] public NativeArray<float> Curiosity;
        [ReadOnly] public NativeArray<float3> VehiclePositions;
        [ReadOnly] public NativeArray<float3> VehicleVelocities;
        [ReadOnly] public NativeArray<float3> ShelterPositions;
        [ReadOnly] public NativeArray<int> CrosswalkLightStates; // 1 = safe to cross, 0 = wait
        [ReadOnly] public NativeArray<float3> CrosswalkPositions;
        [ReadOnly] public NativeArray<int> ShouldEvaluate; // 1 = evaluate this frame (LOD tick), 0 = keep cached

        public NativeArray<float3> OutDesiredVelocities;
        public NativeArray<float3> OutLookDirections;
        public NativeArray<int> OutStates; // Maps to ApexCity.Core.NpcState

        public void Execute(int index)
        {
            if (ShouldEvaluate[index] == 0)
            {
                return;
            }

            float3 pos = Positions[index];
            float3 vel = Velocities[index];
            float baseSpeed = WalkSpeeds[index];
            float courage = Courage[index];
            float curiosity = Curiosity[index];

            // 1. Evaluate highest-priority threat / crime reaction (flee, cower, report crime, or confront)
            if (HasGlobalThreat && ThreatRadius > 0.5f)
            {
                float3 fromThreat = pos - ThreatPosition;
                fromThreat.y = 0f;
                float distSq = math.lengthsq(fromThreat);
                float radSq = ThreatRadius * ThreatRadius;
                if (distSq < radSq)
                {
                    float dist = math.sqrt(math.max(0.0001f, distSq));
                    float3 dirAway = fromThreat / dist;
                    bool isReportableCrime =
                        ThreatType == (int)WorldEventType.VehicleTheft ||
                        ThreatType == (int)WorldEventType.VehicleCrash ||
                        ThreatType == (int)WorldEventType.Gunfire ||
                        ThreatType == (int)WorldEventType.Explosion ||
                        ThreatType == (int)WorldEventType.HeroCombat;

                    // High-courage witnesses at medium distance confront or report crime to police
                    if (isReportableCrime && courage > 0.72f && dist > 8f && dist < ThreatRadius * 0.85f)
                    {
                        OutDesiredVelocities[index] = float3.zero;
                        OutLookDirections[index] = -dirAway;
                        OutStates[index] = courage > 0.86f && dist < 18f
                            ? (int)NpcState.Confronting
                            : (int)NpcState.ReportingCrime;
                        return;
                    }

                    float panicFactor = ThreatSeverity * (1f - dist / ThreatRadius) * (1.2f - courage * 0.6f);
                    if (panicFactor > 0.35f)
                    {
                        if (courage < 0.28f && dist < ThreatRadius * 0.38f && ThreatType == (int)WorldEventType.Gunfire)
                        {
                            OutDesiredVelocities[index] = float3.zero;
                            OutLookDirections[index] = -dirAway;
                            OutStates[index] = (int)NpcState.Cowering;
                            return;
                        }

                        float3 fleeDir = ApplySeparation(index, pos, dirAway, 2.2f);
                        OutDesiredVelocities[index] = math.normalizesafe(fleeDir) * (baseSpeed * 2.4f);
                        OutLookDirections[index] = math.normalizesafe(fleeDir);
                        OutStates[index] = (int)NpcState.Fleeing;
                        return;
                    }
                }
            }

            // 2. Hero awe / filming reaction when safe and nearby
            if (HeroActive)
            {
                float3 toHero = HeroPosition - pos;
                float3 toHeroFlat = new float3(toHero.x, 0f, toHero.z);
                float heroDistSq = math.lengthsq(toHeroFlat);
                if (heroDistSq > 9f && heroDistSq < 1225f && curiosity > 0.52f && !IsRaining)
                {
                    OutDesiredVelocities[index] = float3.zero;
                    OutLookDirections[index] = math.normalizesafe(toHeroFlat);
                    OutStates[index] = (int)NpcState.FilmingHero;
                    return;
                }
            }

            // 3. Weather-aware sheltering when raining
            int state = (int)NpcState.Walking;
            float speed = baseSpeed;
            float3 goal = TargetPoints[index];

            if (IsRaining && ShelterPositions.Length > 0)
            {
                float bestDistSq = float.MaxValue;
                float3 bestShelter = goal;
                for (int s = 0; s < ShelterPositions.Length; s++)
                {
                    float dSq = math.lengthsq(ShelterPositions[s] - pos);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestShelter = ShelterPositions[s];
                    }
                }
                goal = bestShelter;
                speed = baseSpeed * 1.45f;
                state = bestDistSq < 9f ? (int)NpcState.IdleChat : (int)NpcState.SeekingShelter;
                if (bestDistSq < 9f)
                {
                    OutDesiredVelocities[index] = float3.zero;
                    OutLookDirections[index] = math.normalizesafe(vel, new float3(0f, 0f, 1f));
                    OutStates[index] = state;
                    return;
                }
            }

            // 4. Crosswalk signal check
            for (int c = 0; c < CrosswalkPositions.Length; c++)
            {
                float3 cw = CrosswalkPositions[c];
                float dSq = math.lengthsq(new float3(cw.x - pos.x, 0f, cw.z - pos.z));
                if (dSq < 10.5f && CrosswalkLightStates[c] == 0)
                {
                    OutDesiredVelocities[index] = float3.zero;
                    OutLookDirections[index] = math.normalizesafe(goal - pos, new float3(0f, 0f, 1f));
                    OutStates[index] = (int)NpcState.WaitingCrosswalk;
                    return;
                }
            }

            // 5. Base steering toward target point
            float3 toGoal = goal - pos;
            toGoal.y = 0f;
            float3 desiredDir = math.normalizesafe(toGoal, new float3(0f, 0f, 1f));

            // 6. RVO-style pedestrian separation
            desiredDir = ApplySeparation(index, pos, desiredDir, 1.35f);

            // 7. Vehicle avoidance
            float3 vehicleAvoid = float3.zero;
            for (int v = 0; v < VehiclePositions.Length; v++)
            {
                float3 vPos = VehiclePositions[v];
                float3 diff = pos - vPos;
                diff.y = 0f;
                float dSq = math.lengthsq(diff);
                if (dSq < 49f && dSq > 0.001f)
                {
                    float d = math.sqrt(dSq);
                    float vSpeed = math.length(VehicleVelocities[v]);
                    float weight = (1f - d / 7f) * (1.8f + vSpeed * 0.12f);
                    vehicleAvoid += (diff / d) * weight;

                    if (vSpeed > 15f && d < 6f)
                    {
                        OutDesiredVelocities[index] = math.normalizesafe(diff) * (baseSpeed * 2.6f);
                        OutLookDirections[index] = math.normalizesafe(diff);
                        OutStates[index] = (int)NpcState.Fleeing;
                        return;
                    }
                }
            }
            desiredDir += vehicleAvoid;

            // 8. Soft sidewalk nudge to keep pedestrians off lane centers
            float nearestRoadX = math.round(pos.x / BlockSpacing) * BlockSpacing;
            float nearestRoadZ = math.round(pos.z / BlockSpacing) * BlockSpacing;
            float dx = pos.x - nearestRoadX;
            float dz = pos.z - nearestRoadZ;
            if (math.abs(dx) < RoadHalfWidth && math.abs(dz) < RoadHalfWidth)
            {
                // Inside intersection box: leave swiftly
            }
            else if (math.abs(dx) < RoadHalfWidth)
            {
                float pushSign = dx >= 0f ? 1f : -1f;
                desiredDir.x += pushSign * 1.4f;
            }
            else if (math.abs(dz) < RoadHalfWidth)
            {
                float pushSign = dz >= 0f ? 1f : -1f;
                desiredDir.z += pushSign * 1.4f;
            }

            // Clamp within outer grid
            if (math.abs(pos.x) > GridHalfSpan) desiredDir.x -= math.sign(pos.x) * 2f;
            if (math.abs(pos.z) > GridHalfSpan) desiredDir.z -= math.sign(pos.z) * 2f;

            float3 finalDir = math.normalizesafe(desiredDir, new float3(0f, 0f, 1f));
            OutDesiredVelocities[index] = finalDir * speed;
            OutLookDirections[index] = finalDir;
            OutStates[index] = state;
        }

        private float3 ApplySeparation(int selfIndex, float3 selfPos, float3 currentDir, float strength)
        {
            float3 separation = float3.zero;
            int count = Positions.Length;
            float minDistSq = 2.6f * 2.6f;

            for (int j = 0; j < count; j++)
            {
                if (j == selfIndex) continue;
                float3 diff = selfPos - Positions[j];
                diff.y = 0f;
                float dSq = math.lengthsq(diff);
                if (dSq < minDistSq && dSq > 0.0001f)
                {
                    float d = math.sqrt(dSq);
                    separation += (diff / d) * (1f - d / 2.6f);
                }
            }

            return currentDir + separation * strength;
        }
    }
}
