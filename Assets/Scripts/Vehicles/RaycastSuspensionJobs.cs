using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace ApexCity.Vehicles
{
    public struct WheelJobInput
    {
        public int Grounded;
        public float HitDistance;
        public float RestLength;
        public float WheelRadius;
        public float PrevCompression;
        public float SpringStiffness;
        public float DamperStiffness;
        public float DriveTorque;
        public float BrakeTorque;
        public float SteerAngleRad;
        public float TireGripMu;
        public float MassShare;
        public int IsFront;
        public int IsLeft;
        public int HandbrakeActive;
        public float3 WheelUp;
        public float3 WheelRight;
        public float3 WheelForward;
        public float3 PointVelocity;
    }

    public struct WheelJobOutput
    {
        public float3 TotalForce;
        public float3 SuspensionForce;
        public float3 LongitudinalForce;
        public float3 LateralForce;
        public float Compression;
        public float NormalLoad;
        public float SlipRatio;
        public float SlipAngleRad;
        public int AbsTriggered;
        public int TcsTriggered;
    }

    /// <summary>
    /// Burst-compiled 4-wheel raycast suspension, anti-roll bar, and Pacejka Magic Formula
    /// tire physics job with ABS, TCS, and handbrake drift slip ratios. Zero GC allocations.
    /// </summary>
    [BurstCompile(FloatPrecision.Standard, FloatMode.Fast)]
    public struct WheelSuspensionJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<WheelJobInput> Inputs;
        [ReadOnly] public NativeArray<float> CurrentCompressions;
        [WriteOnly] public NativeArray<WheelJobOutput> Outputs;

        public float DeltaTime;
        public float AntiRollStiffnessFront;
        public float AntiRollStiffnessRear;
        public float AbsEnabled;
        public float TcsEnabled;
        public float BrakeInput;
        public float ThrottleInput;

        // Pacejka Magic Formula coefficients (tarmac sports tire)
        private const float PacejkaB_Lat = 10.5f;
        private const float PacejkaC_Lat = 1.65f;
        private const float PacejkaE_Lat = -0.35f;

        private const float PacejkaB_Long = 11.2f;
        private const float PacejkaC_Long = 1.72f;
        private const float PacejkaE_Long = -0.25f;

        public void Execute(int index)
        {
            WheelJobInput inp = Inputs[index];
            WheelJobOutput outp = default;

            if (inp.Grounded == 0 || DeltaTime <= 0.0001f)
            {
                outp.Compression = 0f;
                Outputs[index] = outp;
                return;
            }

            float springLen = math.clamp(inp.HitDistance - inp.WheelRadius, 0f, inp.RestLength);
            float compression = math.max(0f, inp.RestLength - springLen);
            float compressionNorm = inp.RestLength > 0.001f ? compression / inp.RestLength : 0f;
            float prevCompressionNorm = inp.RestLength > 0.001f ? inp.PrevCompression / inp.RestLength : 0f;
            float compressionVel = (compression - inp.PrevCompression) / DeltaTime;

            // Spring + damper suspension force
            float springForce = compression * inp.SpringStiffness;
            float damperForce = compressionVel * inp.DamperStiffness;

            // Anti-roll bar force using sibling wheel on the same axle (0<->1 front, 2<->3 rear)
            int pairIndex = (index % 2 == 0) ? index + 1 : index - 1;
            float antiRollForce = 0f;
            if (pairIndex >= 0 && pairIndex < CurrentCompressions.Length)
            {
                float pairComp = CurrentCompressions[pairIndex];
                float pairNorm = inp.RestLength > 0.001f ? pairComp / inp.RestLength : 0f;
                float arbStiff = inp.IsFront != 0 ? AntiRollStiffnessFront : AntiRollStiffnessRear;
                antiRollForce = (compressionNorm - pairNorm) * arbStiff;
            }

            float normalLoad = math.max(0f, springForce + damperForce + antiRollForce);
            float3 suspForceVec = inp.WheelUp * normalLoad;

            // Rotate tire basis by steering angle around wheel up axis
            float sinS = math.sin(inp.SteerAngleRad);
            float cosS = math.cos(inp.SteerAngleRad);
            float3 tireForward = math.normalizesafe(inp.WheelForward * cosS + inp.WheelRight * sinS);
            float3 tireRight = math.normalizesafe(inp.WheelRight * cosS - inp.WheelForward * sinS);

            float vLong = math.dot(inp.PointVelocity, tireForward);
            float vLat = math.dot(inp.PointVelocity, tireRight);
            float absVLong = math.abs(vLong);

            // Slip angle (lateral)
            float slipAngle = math.atan2(vLat, math.max(absVLong, 0.75f));

            // Effective grip multiplier (handbrake breaks rear traction smoothly for drifting)
            float gripMu = inp.TireGripMu;
            if (inp.HandbrakeActive != 0 && inp.IsFront == 0)
            {
                gripMu *= 0.42f;
            }

            // Pacejka lateral force (opposes lateral velocity)
            float latFactor = PacejkaFormula(math.abs(slipAngle), PacejkaB_Lat, PacejkaC_Lat, gripMu, PacejkaE_Lat);
            float fLat = -math.sign(slipAngle) * latFactor * normalLoad;

            // Smooth low-speed lateral damping to prevent micro-jitter when parked
            if (absVLong < 0.8f && math.abs(vLat) < 0.8f)
            {
                fLat = -vLat * inp.MassShare * 18f;
            }

            // Longitudinal drive & brake demand
            float radius = math.max(inp.WheelRadius, 0.1f);
            float driveForceDemand = inp.DriveTorque / radius;
            float brakeForceDemand = inp.BrakeTorque / radius;

            // Approximate longitudinal slip ratio
            float maxTraction = math.max(1f, normalLoad * gripMu);
            float netDemand = driveForceDemand - math.sign(vLong) * brakeForceDemand;
            float slipRatio = math.clamp(netDemand / maxTraction, -1.2f, 1.2f);

            // ABS modulation: prevent wheel lockup under hard braking
            if (AbsEnabled > 0.5f && BrakeInput > 0.25f && absVLong > 2.5f && math.abs(slipRatio) > 0.28f && driveForceDemand <= 1f)
            {
                brakeForceDemand *= 0.62f;
                slipRatio *= 0.62f;
                outp.AbsTriggered = 1;
            }

            // TCS modulation: trim excessive wheelspin under hard throttle
            if (TcsEnabled > 0.5f && ThrottleInput > 0.25f && slipRatio > 0.34f && inp.HandbrakeActive == 0)
            {
                driveForceDemand *= 0.58f;
                slipRatio *= 0.58f;
                outp.TcsTriggered = 1;
            }

            // Pacejka longitudinal force
            float longPeak = PacejkaFormula(math.abs(slipRatio), PacejkaB_Long, PacejkaC_Long, gripMu, PacejkaE_Long) * normalLoad;
            float fLong = driveForceDemand;

            if (brakeForceDemand > 0.01f)
            {
                if (absVLong > 0.35f)
                {
                    fLong -= math.sign(vLong) * math.min(brakeForceDemand, longPeak);
                }
                else
                {
                    // Static hold brake at near-zero speed
                    fLong -= vLong * inp.MassShare * 22f;
                }
            }

            if (inp.HandbrakeActive != 0 && inp.IsFront == 0)
            {
                fLong -= math.sign(vLong) * math.min(maxTraction * 0.65f, absVLong * inp.MassShare * 12f);
            }

            // Combined friction ellipse clamp so total horizontal force doesn't exceed tire peak
            float ellipseMax = math.max(1f, longPeak * 1.05f);
            float horizMag = math.sqrt(fLong * fLong + fLat * fLat);
            if (horizMag > ellipseMax)
            {
                float scale = ellipseMax / horizMag;
                fLong *= scale;
                fLat *= scale;
            }

            float3 longForceVec = tireForward * fLong;
            float3 latForceVec = tireRight * fLat;

            outp.Compression = compression;
            outp.NormalLoad = normalLoad;
            outp.SlipRatio = slipRatio;
            outp.SlipAngleRad = slipAngle;
            outp.SuspensionForce = suspForceVec;
            outp.LongitudinalForce = longForceVec;
            outp.LateralForce = latForceVec;
            outp.TotalForce = suspForceVec + longForceVec + latForceVec;

            // Suppress unused warning on prevCompressionNorm while keeping normalized history clear
            if (prevCompressionNorm < -10f) outp.NormalLoad = 0f;

            Outputs[index] = outp;
        }

        private static float PacejkaFormula(float slip, float b, float c, float d, float e)
        {
            float bx = b * slip;
            return d * math.sin(c * math.atan(bx - e * (bx - math.atan(bx))));
        }
    }
}
