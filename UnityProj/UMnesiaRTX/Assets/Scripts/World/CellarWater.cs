using RTXMnesia.Enemies;
using RTXMnesia.Hpl;
using RTXMnesia.ScriptApi;
using UnityEngine;

namespace RTXMnesia.World
{
    // Cosmetic impulses only. The liquid simulation and original sound/particle events remain authoritative.
    public sealed class CellarWater
    {
        const int Capacity = 32; // _CellarImpulses in HplWater.shader
        readonly Vector4[] _events = new Vector4[Capacity];
        int _count;
        float _time;
        Vector3? _player;
        static readonly int State = Shader.PropertyToID("_CellarState");
        static readonly int Impulses = Shader.PropertyToID("_CellarImpulses");

        public void Splash(Vector3 p, float strength)
        {
            if (!HplGraphics.EnhancedWater) return;
            if (_count == Capacity)
            {
                System.Array.Copy(_events, 1, _events, 0, Capacity - 1);
                _count--;
            }
            _events[_count++] = new Vector4(p.x, p.z, _time, strength);
        }

        internal void Step(HplMap map, float dt)
        {
            if (!HplGraphics.EnhancedWater) return;
            _time += dt;
            int expired = 0;
            while (expired < _count && _time - _events[expired].z > 2.6f) expired++;
            if (expired > 0)
            {
                _count -= expired;
                System.Array.Copy(_events, expired, _events, 0, _count);
            }

            var player = map.player;
            if (player != null && player.IsInWater && player.Body != null)
                Trail(ref _player, player.Body.FeetPosition, 0.34f, 0.55f);
            else _player = null;

            for (int i = 0; i < map.Enemies.Count; i++)
                if (map.Enemies[i] is EnemyWaterLurker lurker)
                {
                    if (lurker.Active && lurker.Body != null)
                        Trail(ref lurker.WakeOrigin, lurker.Body.FeetPosition, 0.22f, 0.72f);
                    else lurker.WakeOrigin = null;
                }
        }

        // Overlapping expanding fronts form a wake. Skip teleports.
        void Trail(ref Vector3? origin, Vector3 p, float spacing, float strength)
        {
            Vector3 delta = p - (origin ?? p);
            delta.y = 0;
            if (origin.HasValue && delta.sqrMagnitude < spacing * spacing) return;
            if (origin.HasValue && delta.sqrMagnitude < 4f) Splash(p, strength);
            origin = p;
        }

        public void Publish(bool lantern)
        {
            if (!HplGraphics.EnhancedWater)
            {
                _count = 0;
                _player = null;
                ClearGlobals();
                return;
            }
            if (_count > 0) Shader.SetGlobalVectorArray(Impulses, _events);
            Shader.SetGlobalVector(State, new Vector4(1, _time, _count, lantern ? 1 : 0));
        }

        internal static void ClearGlobals() => Shader.SetGlobalVector(State, Vector4.zero);
    }
}
