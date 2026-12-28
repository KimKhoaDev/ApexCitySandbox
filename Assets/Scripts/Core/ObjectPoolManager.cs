using System.Collections.Generic;
using UnityEngine;

namespace ApexCity.Core
{
    /// <summary>
    /// Zero-GC object pool for traffic, NPCs, police, projectiles, skidmarks, and VFX.
    /// Pre-warms instances at startup to prevent runtime Instantiate/Destroy spikes.
    /// </summary>
    public sealed class ObjectPoolManager : MonoBehaviour
    {
        public static ObjectPoolManager Instance { get; private set; }

        private readonly Dictionary<int, Queue<GameObject>> _pools = new Dictionary<int, Queue<GameObject>>(32);
        private readonly Dictionary<int, int> _instanceToPrefabKey = new Dictionary<int, int>(512);
        private Transform _poolRoot;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            _poolRoot = new GameObject("[ObjectPools]").transform;
            _poolRoot.SetParent(transform, false);
        }

        public void Prewarm(GameObject prefab, int count)
        {
            if (prefab == null || count <= 0) return;
            int key = prefab.GetInstanceID();
            if (!_pools.TryGetValue(key, out var queue))
            {
                queue = new Queue<GameObject>(count);
                _pools[key] = queue;
            }

            for (int i = 0; i < count; i++)
            {
                GameObject obj = Instantiate(prefab, _poolRoot);
                obj.SetActive(false);
                _instanceToPrefabKey[obj.GetInstanceID()] = key;
                queue.Enqueue(obj);
            }
        }

        public GameObject Spawn(GameObject prefab, Vector3 position, Quaternion rotation, Transform parent = null)
        {
            if (prefab == null) return null;
            int key = prefab.GetInstanceID();
            if (!_pools.TryGetValue(key, out var queue))
            {
                queue = new Queue<GameObject>(16);
                _pools[key] = queue;
            }

            GameObject obj = null;
            while (queue.Count > 0 && obj == null)
            {
                obj = queue.Dequeue();
            }

            if (obj == null)
            {
                obj = Instantiate(prefab, position, rotation, parent);
                _instanceToPrefabKey[obj.GetInstanceID()] = key;
            }
            else
            {
                Transform t = obj.transform;
                t.SetParent(parent, false);
                t.SetPositionAndRotation(position, rotation);
                obj.SetActive(true);
            }

            return obj;
        }

        public void Despawn(GameObject instance)
        {
            if (instance == null) return;
            int id = instance.GetInstanceID();
            if (_instanceToPrefabKey.TryGetValue(id, out int key) && _pools.TryGetValue(key, out var queue))
            {
                instance.SetActive(false);
                instance.transform.SetParent(_poolRoot, false);
                queue.Enqueue(instance);
            }
            else
            {
                instance.SetActive(false);
            }
        }
    }
}
