using System.Collections.Generic;
using RTXMnesia.Dynamics;
using RTXMnesia.Props;
using RTXMnesia.ScriptApi;
using UnityEngine;
using Point = RTXMnesia.Dev.HplDebugWorld.Point;

namespace RTXMnesia.Dev
{
    /// <summary>One paused scene. Sample upward-facing floors once, including surfaces under bridges.</summary>
    public sealed class HplDebugPlan
    {
        public readonly struct Marker
        {
            public readonly Point Point;
            public readonly Vector3 Position;
            public readonly int Floor, Kind;
            public Marker(Point point, Vector3 position, int floor, int kind)
            {
                Point = point; Position = position; Floor = floor; Kind = kind;
            }
        }

        static readonly string[] Labels = { "Ключевые", "Записки и дневники", "Расходники", "Механизмы", "Выходы" };
        static readonly Color[] Colors = { new(1, .73f, .22f), new(.72f, .59f, 1), new(.44f, .93f, .54f),
                                           new(1, .46f, .35f), new(.35f, .86f, 1) };
        readonly bool[] _enabled;
        readonly List<float> _levels = new();
        readonly List<Marker> _markers = new();
        readonly List<(int pixel, float height)> _samples = new();
        readonly Vector2 _origin;
        readonly float _step;
        readonly int _width, _height;
        int _rendered = -1;
        Texture2D _image;
        Vector2 _pan, _scroll;
        float _zoom = 1;
        Point _selected;
        public IReadOnlyList<float> Levels => _levels;
        public IReadOnlyList<Marker> Markers => _markers;
        public int Floor { get; set; }
        public bool OnFloor(float y) => Mathf.Abs(y - _levels[Floor]) < 1.9f && Nearest(y) == Floor;
        // Leave clearance for the collision correction during the first character step.
        public bool AcceptLanding(float y) => OnFloor(y - .12f) && OnFloor(y + .12f);
        public bool Visible(Marker marker) => marker.Floor == Floor && _enabled[marker.Kind];
        public void SetFilter(int kind, bool enabled) => _enabled[kind] = enabled;

        public HplDebugPlan(HplMap map, List<Point> points, bool[] filters = null)
        {
            _enabled = filters ?? new[] { true, true, true, true, true };
            var feet = map.player.Body.FeetPosition;
            var bounds = new Bounds(feet, Vector3.zero);
            var anchors = new List<(Point point, Vector3 pos, int kind)>();
            foreach (var point in points)
            {
                if (point.Entity != null && !point.Entity.Active) continue;
                // Justine uses this off-stage wheel to drive the opening lock via a rope.
                if (map.MapName == "01_cells" && point.Name == "valve_iron_1") continue;
                int kind = point.Entity switch
                {
                    PropItem => point.Group == HplDebugWorld.Groups[0] ? 1 : point.Group == HplDebugWorld.Groups[1] ? 0 : 2,
                    PropWheel or PropLever or PropMultiSlider => 3,
                    PropLevelDoor => 4,
                    _ => -1
                };
                if (kind < 0 && point.Start == null && point.Entity is not PropSwingDoor) continue;
                var pos = HplDebugWorld.Bounds(point).center;
                bounds.Encapsulate(pos);
                if (kind == 3 && map.MapName == "18_cistern")
                    foreach (var valve in HplDebugPanel.CisternValves)
                        if (valve.Name == point.Name) point.Title = valve.Label;
                if (kind >= 0) anchors.Add((point, pos, kind));
            }
            // Include empty rooms beyond the pickups. Ignore distant scenery with no collision.
            float low = bounds.min.y - 4, high = bounds.max.y + .35f;
            foreach (string group in new[] { "StaticObjects", "Primitives" })
            {
                var root = map.transform.Find(group);
                if (root == null) continue;
                foreach (var c in root.GetComponentsInChildren<Collider>())
                    if (c.enabled && !c.isTrigger && c.bounds.max.y >= low && c.bounds.min.y <= high &&
                        c.gameObject.layer != HplPhysicsWorld.NoCollideLayer) bounds.Encapsulate(c.bounds);
            }
            bounds.Expand(4);
            _step = Mathf.Max(.16f, Mathf.Max(bounds.size.x, bounds.size.z) / 360);
            _origin = new Vector2(bounds.min.x, bounds.min.z);
            _width = Mathf.CeilToInt(bounds.size.x / _step);
            _height = Mathf.CeilToInt(bounds.size.z / _step);
            var hits = new RaycastHit[32];
            var histogram = new Dictionary<int, int>();
            int mask = Physics.DefaultRaycastLayers & ~(1 << HplPhysicsWorld.NoCollideLayer);
            for (int z = 0; z < _height; z++)
            for (int x = 0; x < _width; x++)
            {
                var from = new Vector3(_origin.x + (x + .5f) * _step, high + 1, _origin.y + (z + .5f) * _step);
                int count = Physics.RaycastNonAlloc(from, Vector3.down, hits, high + 1 - low, mask, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                {
                    var hit = hits[i];
                    if (hit.normal.y < .65f || hit.point.y > high || (hit.rigidbody != null && !hit.rigidbody.isKinematic)) continue;
                    // Floors often continue through solid walls. Leave those cuts dark on the plan.
                    if (Physics.CheckSphere(hit.point + Vector3.up, .18f, mask, QueryTriggerInteraction.Ignore)) continue;
                    _samples.Add((z * _width + x, hit.point.y));
                    int bin = Mathf.RoundToInt(hit.point.y * 4);
                    histogram.TryGetValue(bin, out int n);
                    histogram[bin] = n + 1;
                }
            }

            // Prefer broad floors over stair treads. Always keep the player's elevation.
            var peaks = new List<int>(histogram.Keys);
            peaks.Sort((a, b) => histogram[b].CompareTo(histogram[a]));
            foreach (int bin in peaks)
            {
                if (histogram[bin] * _step * _step < 50) break;
                AddLevel(bin * .25f);
            }
            AddLevel(feet.y);
            var floors = new List<float>();
            foreach (var anchor in anchors)
            {
                float y = LocalFloor(anchor.pos, anchor.kind);
                // A shelf can also be wide enough to look like a landing. Verify that
                // there is room for the character nearby before creating a tier for it.
                var boundsAtPoint = HplDebugWorld.Bounds(anchor.point);
                var root = anchor.point.Entity.GameObject.transform;
                if (HplDebugTeleport.Find(map, boundsAtPoint, root, out _, y - .9f, h => h <= y + .9f) == HplDebugTeleport.Result.Failed &&
                    HplDebugTeleport.Find(map, boundsAtPoint, root, out var spot) != HplDebugTeleport.Result.Failed)
                    y = spot.y - .05f;
                floors.Add(y);
                AddLevel(y);
            }
            _levels.Sort();
            Floor = Nearest(feet.y);
            for (int i = 0; i < anchors.Count; i++)
            {
                var (point, pos, kind) = anchors[i];
                _markers.Add(new Marker(point, pos, Nearest(floors[i]), kind));
            }
        }

        // Prefer a broad surface around a shelf to the narrow board supporting the item.
        float LocalFloor(Vector3 pos, int kind)
        {
            var scores = new Dictionary<int, float>();
            float best = 0, floor = _levels[Nearest(pos.y - (kind >= 3 ? 1.25f : .65f))];
            foreach (var (pixel, y) in _samples)
            {
                float drop = pos.y - y;
                if (drop < -.25f || drop > 3.5f) continue;
                float dx = _origin.x + (pixel % _width + .5f) * _step - pos.x;
                float dz = _origin.y + (pixel / _width + .5f) * _step - pos.z;
                float r2 = dx * dx + dz * dz;
                if (r2 > 6.25f) continue;
                int bin = Mathf.RoundToInt(y * 4);
                scores.TryGetValue(bin, out float score);
                score += 1 / ((1 + r2) * (1 + .6f * drop * drop));
                scores[bin] = score;
                if (score > best) { best = score; floor = bin * .25f; }
            }
            return floor;
        }

        void AddLevel(float y)
        {
            if (_levels.Count == 0 || Mathf.Abs(_levels[Nearest(y)] - y) >= 1.9f) _levels.Add(y);
        }

        public int Nearest(float y)
        {
            int best = 0;
            for (int i = 1; i < _levels.Count; i++)
                if (Mathf.Abs(y - _levels[i]) < Mathf.Abs(y - _levels[best])) best = i;
            return best;
        }

        public void Destroy()
        {
            if (_image != null) Object.Destroy(_image);
        }

        public Texture2D Image()
        {
            if (_rendered == Floor) return _image;
            if (_image == null)
                _image = new Texture2D(_width, _height, TextureFormat.RGBA32, false)
                    { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[_width * _height];
            foreach (var (pixel, y) in _samples)
                if (OnFloor(y))
                    pixels[pixel] = new Color32(54, 80, 92, 255);
            for (int i = _width + 1; i < pixels.Length - _width - 1; i++)
                if (pixels[i].a > 0 && (pixels[i-1].a == 0 || pixels[i+1].a == 0 ||
                    pixels[i-_width].a == 0 || pixels[i+_width].a == 0))
                    pixels[i] = new Color32(133, 163, 169, 255);
            _image.SetPixels32(pixels);
            _image.Apply();
            _rendered = Floor;
            return _image;
        }

        public Point Draw(HplMap map, float width, float height)
        {
            var player = map.player;
            var feet = player.Body.FeetPosition;
            int here = Nearest(feet.y);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Ниже")) Floor = Mathf.Max(0, Floor - 1);
            GUILayout.Label($"Ярус {Floor + 1} из {_levels.Count}   ({_levels[Floor]:0.0} м)", GUILayout.Width(170));
            if (GUILayout.Button("Выше")) Floor = Mathf.Min(_levels.Count - 1, Floor + 1);
            if (GUILayout.Button($"Игрок ({here + 1})"))
            {
                Floor = here;
                _pan = default;
                _zoom = 1;
            }
            for (int i = 0; i < Labels.Length; i++)
            {
                var old = GUI.contentColor;
                GUI.contentColor = Colors[i];
                SetFilter(i, GUILayout.Toggle(_enabled[i], Labels[i]));
                GUI.contentColor = old;
            }
            GUILayout.EndHorizontal();

            var area = GUILayoutUtility.GetRect(width, height);
            if (Event.current.type is EventType.Layout or EventType.Used) return null;
            var view = new Rect(area.x, area.y, area.width - 255, area.height);
            GUI.BeginGroup(view);
            var box = new Rect(0, 0, view.width, view.height);
            Paint(box, new Color(.035f, .065f, .085f));
            var e = Event.current;
            if (box.Contains(e.mousePosition))
            {
                if (e.type == EventType.ScrollWheel)
                {
                    float next = Mathf.Clamp(_zoom * Mathf.Pow(1.12f, -e.delta.y), 1, 10);
                    _pan += (e.mousePosition - box.center - _pan) * (1 - next / _zoom);
                    _zoom = next;
                    e.Use();
                }
                if (e.type == EventType.MouseDrag)
                {
                    _pan += e.delta;
                    e.Use();
                }
            }
            var size = new Vector2(_width, _height) * (_zoom * Mathf.Min(box.width / _width, box.height / _height));
            _pan = Vector2.Max(-size / 2, Vector2.Min(size / 2, _pan));
            var rect = new Rect(box.center + _pan - size / 2, size);
            GUI.DrawTexture(rect, Image());
            Vector2 ScreenPoint(Vector3 p) => new(rect.x + (p.x - _origin.x) / _step * size.x / _width,
                rect.yMax - (p.z - _origin.y) / _step * size.y / _height);
            if (here == Floor)
            {
                var p = ScreenPoint(feet);
                var dir = new Vector2(Mathf.Sin(player.Yaw), -Mathf.Cos(player.Yaw));
                for (int j = 0; j < 17; j++) Dot(p + dir * j, 3, Color.white);
                Dot(p, 8, Color.white);
                Dot(p, 5, Color.black);
            }
            Marker? hover = null, selected = null;
            float distance = 12;
            foreach (var m in _markers)
            {
                if (!Visible(m)) continue;
                var pos = ScreenPoint(m.Position);
                float d = Vector2.Distance(pos, e.mousePosition);
                if (d < distance && box.Contains(e.mousePosition)) { hover = m; distance = d; }
                if (m.Point == _selected) selected = m;
                Dot(pos, 7, Color.black);
                Dot(pos, 5, Colors[m.Kind]);
            }
            if (hover.HasValue && e.type == EventType.MouseDown && e.button == 0)
            {
                selected = hover;
                _selected = hover.Value.Point;
                e.Use();
            }
            if (selected.HasValue) Dot(ScreenPoint(selected.Value.Position), 3, Color.white);
            if (hover.HasValue)
            {
                var hint = new Rect(Mathf.Clamp(e.mousePosition.x + 12, 0, box.width - 244),
                                    Mathf.Max(0, e.mousePosition.y - 28), 244, 24);
                Paint(hint, Color.black);
                GUI.Label(hint, hover.Value.Point.Title);
            }
            GUI.EndGroup();

            GUI.BeginGroup(new Rect(view.xMax + 8, area.y, 247, height));
            GUI.Label(new Rect(0, 0, 247, 24), "Метки на ярусе");
            int count = 0;
            foreach (var m in _markers) if (Visible(m)) count++;
            _scroll = GUI.BeginScrollView(new Rect(0, 25, 247, height - 122), _scroll, new Rect(0, 0, 225, count * 26));
            int row = 0;
            foreach (var m in _markers)
            {
                if (!Visible(m)) continue;
                float y = row++ * 26;
                Dot(new Vector2(7, y + 12), 5, Colors[m.Kind]);
                if (GUI.Toggle(new Rect(17, y, 208, 24), m.Point == _selected, m.Point.Title, GUI.skin.button)
                    && m.Point != _selected)
                {
                    selected = m;
                    _selected = m.Point;
                    _pan += box.center - ScreenPoint(m.Position);
                }
            }
            GUI.EndScrollView();
            GUI.Label(new Rect(0, height - 95, 247, 45), selected.HasValue
                ? selected.Value.Point.Title + "\n" + selected.Value.Point.Name : "Выберите метку на плане или в списке");
            bool go = selected.HasValue && GUI.Button(new Rect(0, height - 46, 247, 30), "К точке");
            GUI.EndGroup();
            return go ? selected.Value.Point : null;
        }

        static void Paint(Rect r, Color color) =>
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, color, 0, 0);

        static void Dot(Vector2 p, float r, Color color) =>
            GUI.DrawTexture(new Rect(p.x - r, p.y - r, r * 2, r * 2), Texture2D.whiteTexture,
                            ScaleMode.StretchToFill, true, 0, color, 0, r);
    }
}
