using UnityEngine;

namespace ApexCity.Core
{
    /// <summary>
    /// Zero-GC ring buffer of recent world events (explosions, gunfire, hero flight,
    /// vehicle crashes, police sirens) consumed by Smart NPCs, Traffic AI, and Police AI.
    /// </summary>
    public sealed class WorldEventBus : MonoBehaviour
    {
        public static WorldEventBus Instance { get; private set; }

        private const int BufferCapacity = 64;
        private readonly WorldEvent[] _events = new WorldEvent[BufferCapacity];
        private int _writeIndex;
        private int _count;

        public int Count => _count;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
        }

        public void Publish(WorldEventType type, Vector3 position, float radius, float severity)
        {
            _events[_writeIndex] = new WorldEvent
            {
                Type = type,
                Position = position,
                Radius = radius,
                Severity = Mathf.Clamp01(severity),
                Timestamp = Time.time
            };
            _writeIndex = (_writeIndex + 1) % BufferCapacity;
            if (_count < BufferCapacity) _count++;
        }

        /// <summary>
        /// Finds the strongest recent event affecting a world position within maxAgeSeconds.
        /// Zero GC allocations.
        /// </summary>
        public bool TryGetStrongestEventAt(Vector3 position, float maxAgeSeconds, out WorldEvent strongest)
        {
            strongest = default;
            float bestScore = 0f;
            float now = Time.time;

            for (int i = 0; i < _count; i++)
            {
                WorldEvent ev = _events[i];
                float age = now - ev.Timestamp;
                if (age < 0f || age > maxAgeSeconds) continue;

                float distSq = (ev.Position - position).sqrMagnitude;
                float radSq = ev.Radius * ev.Radius;
                if (distSq > radSq || radSq <= 0.001f) continue;

                float falloff = 1f - Mathf.Sqrt(distSq) / ev.Radius;
                float recency = 1f - (age / maxAgeSeconds);
                float score = ev.Severity * falloff * recency;
                if (score > bestScore)
                {
                    bestScore = score;
                    strongest = ev;
                }
            }

            return bestScore > 0.01f;
        }
    }
}
