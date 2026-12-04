using UnityEngine;

namespace ProjectSundial
{
    // A lens flare drawn over the flight view at the moment of the flash: a hot core, horizontal and
    // diagonal streaks, and faint ghost discs strung along the line through the middle of the screen.
    // Everything is made from two small textures generated in code and drawn with OnGUI, so it needs
    // no other mod and no image files.
    //
    // It only shows in the normal flight camera. For a blast in space it fades out while a planet is
    // in the way, and it fades when the blast moves off the edge of the screen or behind the camera.
    internal sealed class SundialLensFlare
    {
        private const int GhostCount = 4;
        private static readonly float[] GhostPlace = { 0.45f, 0.80f, 1.40f, 2.00f };
        private static readonly float[] GhostSize = { 0.055f, 0.095f, 0.040f, 0.075f };
        private static readonly Color[] GhostColor =
        {
            new Color(0.55f, 0.75f, 1.00f), new Color(0.65f, 1.00f, 0.80f),
            new Color(0.85f, 0.60f, 1.00f), new Color(1.00f, 0.80f, 0.55f),
        };

        private readonly bool vacuum;
        // The two textures are the same for every flare, so they are made once and kept.
        private static Texture2D sharedGlow;
        private static Texture2D sharedRing;

        private readonly float duration;
        private Vector2 position;
        private float visible;
        private float strength;

        internal SundialLensFlare(bool vacuum)
        {
            this.vacuum = vacuum;
            duration = vacuum ? 2.2f : 2.8f;
            if (sharedGlow == null)
                sharedGlow = CreateGlow();
            if (sharedRing == null)
                sharedRing = CreateRing();
        }

        // body is only given for a blast in space; it is used to hide the flare behind the planet.
        internal void Update(Camera camera, Vector3 blast, CelestialBody body, float age, bool flightView)
        {
            // The flare is long over; nothing left to work out.
            if (age > duration + 0.2f)
            {
                strength = 0f;
                return;
            }

            float target = 0f;
            if (flightView && camera != null)
            {
                Vector3 screen = camera.WorldToScreenPoint(blast);
                if (screen.z > 0f)
                {
                    position = new Vector2(screen.x, Screen.height - screen.y);
                    float margin = 0.25f;
                    float edgeX = Mathf.Clamp01((Mathf.Min(screen.x, Screen.width - screen.x) / Screen.width + margin) / margin);
                    float edgeY = Mathf.Clamp01((Mathf.Min(screen.y, Screen.height - screen.y) / Screen.height + margin) / margin);
                    target = edgeX * edgeY;
                    if (body != null && Blocked(camera.transform.position, blast, (Vector3)body.position, (float)body.Radius - 20f))
                        target = 0f;
                }
            }

            visible = Mathf.MoveTowards(visible, target, Time.deltaTime * 6f);
            float rise = Mathf.Clamp01(age / 0.04f);
            float fall = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 0.1f) / duration));
            strength = rise * fall * visible;
        }

        // True when the straight line between the two points passes through the sphere.
        private static bool Blocked(Vector3 from, Vector3 to, Vector3 center, float radius)
        {
            Vector3 line = to - from;
            float lengthSquared = line.sqrMagnitude;
            if (lengthSquared < 1f)
                return false;

            float along = Mathf.Clamp01(Vector3.Dot(center - from, line) / lengthSquared);
            return (from + line * along - center).sqrMagnitude < radius * radius;
        }

        internal void Draw()
        {
            if (strength < 0.01f)
                return;

            Color previous = GUI.color;
            Matrix4x4 matrix = GUI.matrix;
            GUI.depth = -1001;

            float width = Screen.width;
            float height = Screen.height;
            Vector2 centre = new Vector2(width * 0.5f, height * 0.5f);
            Color core = vacuum ? new Color(0.85f, 0.92f, 1f) : new Color(1f, 0.93f, 0.78f);
            Color streak = vacuum ? new Color(0.62f, 0.75f, 1f) : new Color(1f, 0.75f, 0.45f);
            float grow = 0.75f + 0.25f * strength;

            // Hot core and wide soft bloom.
            Stretch(sharedGlow, position, height * 0.70f * grow, height * 0.70f * grow, 0f, core, 0.35f * strength);
            Stretch(sharedGlow, position, height * 0.24f * grow, height * 0.24f * grow, 0f, Color.white, 0.95f * strength);

            // Long horizontal streak, a shorter vertical one, and two diagonal spikes.
            float spread = Mathf.Sqrt(strength);
            Stretch(sharedGlow, position, width * 1.15f * spread, height * 0.016f, 0f, streak, 0.80f * strength);
            Stretch(sharedGlow, position, height * 0.55f * spread, height * 0.010f, 90f, core, 0.40f * strength);
            Stretch(sharedGlow, position, height * 0.50f * spread, height * 0.008f, 45f, streak, 0.30f * strength);
            Stretch(sharedGlow, position, height * 0.50f * spread, height * 0.008f, -45f, streak, 0.30f * strength);

            // Ghost discs along the line from the blast through the middle of the screen. They are
            // strongest when the blast is near the middle and die away toward the edges.
            Vector2 axis = centre - position;
            float centred = 1f - 0.7f * Mathf.Clamp01(axis.magnitude / (width * 0.75f));
            for (int i = 0; i < GhostCount; i++)
            {
                Vector2 at = position + axis * GhostPlace[i];
                float size = height * GhostSize[i];
                Texture2D shape = i % 2 == 1 ? sharedRing : sharedGlow;
                Stretch(shape, at, size, size, 0f, GhostColor[i], 0.22f * strength * centred);
            }

            GUI.matrix = matrix;
            GUI.color = previous;
        }

        // Draws a texture stretched to size, turned by angle degrees about its own centre.
        private static void Stretch(Texture2D texture, Vector2 center, float width, float height, float angle,
            Color color, float alpha)
        {
            if (alpha < 0.004f)
                return;

            Matrix4x4 saved = GUI.matrix;
            if (angle != 0f)
                GUIUtility.RotateAroundPivot(angle, center);
            color.a = Mathf.Clamp01(alpha);
            GUI.color = color;
            GUI.DrawTexture(new Rect(center.x - width * 0.5f, center.y - height * 0.5f,
                Mathf.Max(1f, width), Mathf.Max(1f, height)), texture);
            GUI.matrix = saved;
        }

        // A white disc whose alpha falls off smoothly from a bright centre.
        private static Texture2D CreateGlow()
        {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f - size * 0.5f) / (size * 0.5f);
                    float dy = (y + 0.5f - size * 0.5f) / (size * 0.5f);
                    float falloff = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                    float alpha = falloff * falloff * (0.35f + 0.65f * falloff);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(alpha * 255f + 0.5f));
                }
            }

            return Finish(texture, pixels);
        }

        // A thin ring with a faint filled centre, like the reflection of the lens edge.
        private static Texture2D CreateRing()
        {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f - size * 0.5f) / (size * 0.5f);
                    float dy = (y + 0.5f - size * 0.5f) / (size * 0.5f);
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float band = (d - 0.82f) / 0.09f;
                    float alpha = Mathf.Exp(-band * band) * Mathf.Clamp01((0.98f - d) / 0.04f) + (d < 0.82f ? 0.10f * d : 0f);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(alpha) * 255f + 0.5f));
                }
            }

            return Finish(texture, pixels);
        }

        private static Texture2D Finish(Texture2D texture, Color32[] pixels)
        {
            texture.SetPixels32(pixels);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.Apply(false, true);
            return texture;
        }
    }
}
