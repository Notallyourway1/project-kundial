using UnityEngine;
using UnityEngine.Rendering;

namespace ProjectSundial
{
    // A bright thin ring on the ground riding the front of the blast wave: where the wave reflected
    // from the ground catches up with the direct wave (the "Mach stem" of an airburst). It follows the
    // curve of the planet the same way the main shock front does.
    internal sealed class SundialGroundRing
    {
        private const int Segments = 128;
        private const int Rows = 3;

        private readonly SundialShockFront front;
        private readonly Vector2[] directions = new Vector2[Segments];
        private readonly Vector3[] vertices = new Vector3[Segments * Rows];
        private readonly Color32[] colors = new Color32[Segments * Rows];
        private readonly Mesh mesh;
        private readonly MeshRenderer renderer;
        private readonly float range;

        internal SundialGroundRing(Transform parent, Material material, SundialShockFront front, float range)
        {
            this.front = front;
            this.range = range;
            var node = new GameObject("Sundial Mach stem");
            node.transform.SetParent(parent, false);
            mesh = new Mesh { name = "Sundial Mach stem", vertices = vertices };
            mesh.MarkDynamic();
            var uv = new Vector2[vertices.Length];
            var triangles = new int[(Rows - 1) * Segments * 6];
            int index = 0;
            for (int s = 0; s < Segments; s++)
            {
                float angle = s * (2f * Mathf.PI / Segments);
                directions[s] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                int next = (s + 1) % Segments;
                for (int row = 0; row < Rows; row++)
                {
                    uv[row * Segments + s] = new Vector2(0.5f, 0.5f);
                    if (row == Rows - 1)
                        continue;
                    int a = row * Segments + s;
                    int b = row * Segments + next;
                    triangles[index++] = a;
                    triangles[index++] = b;
                    triangles[index++] = a + Segments;
                    triangles[index++] = b;
                    triangles[index++] = b + Segments;
                    triangles[index++] = a + Segments;
                }
            }
            mesh.uv = uv;
            mesh.triangles = triangles;
            node.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = node.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.sortingOrder = 2;
            renderer.enabled = false;
        }

        // strength is 0 to 1: how much of this ring to show (it fades in once the wave is wide enough
        // for the reflection to catch up, and out as the wave weakens).
        internal void Draw(float age, float strength)
        {
            float radius = front.LastFront;
            float width = front.LastWidth * 0.16f;
            renderer.enabled = strength > 0.01f && radius > 5f && width > 1f;
            if (!renderer.enabled)
                return;

            float inner = radius - width * 1.5f;
            float middle = radius - width * 0.15f;
            float outer = radius + width * 0.35f;
            float lift = width * 0.3f;
            for (int s = 0; s < Segments; s++)
            {
                Vector2 d = directions[s];
                vertices[s] = front.SurfacePoint(d, Mathf.Max(0f, inner), width * 0.05f);
                vertices[Segments + s] = front.SurfacePoint(d, middle, lift);
                vertices[2 * Segments + s] = front.SurfacePoint(d, outer, width * 0.05f);
                float shimmer = 0.82f + 0.18f * Mathf.Sin(s * 0.9f - age * 2.1f);
                byte alpha = (byte)(Mathf.Clamp01(0.62f * strength * shimmer) * 255f + 0.5f);
                colors[s] = new Color32(235, 245, 255, 0);
                colors[Segments + s] = new Color32(245, 250, 255, alpha);
                colors[2 * Segments + s] = new Color32(235, 245, 255, 0);
            }
            mesh.vertices = vertices;
            mesh.colors32 = colors;
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (range * 2.6f));
        }

        internal void Release()
        {
            Object.Destroy(mesh);
        }
    }

    // Marks on the ground under a burst that follow the real terrain: the bright thermal flash, a
    // glowing crater that cools, and the dark scorch around it. The mesh is a polar grid laid over
    // the terrain once, when the burst happens (the height of the ground is sampled at each point),
    // so it hugs hills and follows the curve of the planet instead of being a flat disc.
    // Each frame only the colours change, in two meshes: a glowing one and a dark one.
    internal sealed class SundialGroundDecals
    {
        private const int Rings = 20;
        private const int Segments = 36;
        private const int VertexTotal = 1 + Rings * Segments;

        private readonly Vector3[] vertices = new Vector3[VertexTotal];
        private readonly float[] radial = new float[VertexTotal];
        private readonly Color32[] glowColors = new Color32[VertexTotal];
        private readonly Color32[] darkColors = new Color32[VertexTotal];
        private readonly Mesh glowMesh;
        private readonly Mesh darkMesh;
        private readonly MeshRenderer glowRenderer;
        private readonly MeshRenderer darkRenderer;
        private readonly float fireballRadius;
        private readonly float visualRadius;
        private readonly float airburst;
        private readonly float surfaceFactor;
        private bool glowShown;
        private bool darkShown;
        private int darkState = -1;

        internal SundialGroundDecals(Transform parent, Material glowMaterial, Material darkMaterial, CelestialBody body,
            double latitude, double longitude, float fireballRadius, float visualRadius, float airburst)
        {
            this.fireballRadius = fireballRadius;
            this.visualRadius = visualRadius;
            this.airburst = airburst;

            float maxRadius = Mathf.Max(visualRadius * 1.1f, fireballRadius * 2.7f);
            SampleTerrain(parent, body, latitude, longitude, maxRadius, out surfaceFactor);

            var uvs = new Vector2[VertexTotal];
            for (int i = 0; i < VertexTotal; i++)
                uvs[i] = SundialBurstQuads.SolidUv;
            var triangles = new int[(Segments + (Rings - 1) * Segments * 2) * 3];
            int index = 0;
            for (int s = 0; s < Segments; s++)
            {
                int next = (s + 1) % Segments;
                triangles[index++] = 0;
                triangles[index++] = 1 + next;
                triangles[index++] = 1 + s;
            }
            for (int ring = 0; ring < Rings - 1; ring++)
            {
                int inner = 1 + ring * Segments;
                int outer = inner + Segments;
                for (int s = 0; s < Segments; s++)
                {
                    int next = (s + 1) % Segments;
                    triangles[index++] = inner + s;
                    triangles[index++] = inner + next;
                    triangles[index++] = outer + s;
                    triangles[index++] = inner + next;
                    triangles[index++] = outer + next;
                    triangles[index++] = outer + s;
                }
            }

            glowMesh = BuildMesh("Sundial ground glow", uvs, triangles, glowColors, glowMaterial, out glowRenderer, parent);
            darkMesh = BuildMesh("Sundial ground scorch", uvs, triangles, darkColors, darkMaterial, out darkRenderer, parent);
        }

        private Mesh BuildMesh(string name, Vector2[] uvs, int[] triangles, Color32[] colors, Material material,
            out MeshRenderer meshRenderer, Transform parent)
        {
            var node = new GameObject(name);
            node.transform.SetParent(parent, false);
            var mesh = new Mesh { name = name, vertices = vertices };
            mesh.MarkDynamic();
            mesh.uv = uvs;
            mesh.colors32 = colors;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            node.AddComponent<MeshFilter>().sharedMesh = mesh;
            meshRenderer = node.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
            meshRenderer.enabled = false;
            return mesh;
        }

        // Lays the grid over the ground. Each point is found on the planet, its terrain height is read,
        // and the point is placed just above it, in the burst's local space.
        private void SampleTerrain(Transform parent, CelestialBody body, double latitude, double longitude,
            float maxRadius, out float surface)
        {
            Vector3d bodyPosition = body.position;
            Vector3d up = (Vector3d)parent.TransformDirection(Vector3.up);
            Vector3d right = (Vector3d)parent.TransformDirection(Vector3.right);
            Vector3d forward = (Vector3d)parent.TransformDirection(Vector3.forward);

            double centerHeight = System.Math.Max(0d, body.TerrainAltitude(latitude, longitude, false));
            surface = centerHeight > 1d ? 1f : 0.25f;

            for (int v = 0; v < VertexTotal; v++)
            {
                double r = 0d;
                double angle = 0d;
                if (v > 0)
                {
                    int ring = (v - 1) / Segments + 1;
                    int side = (v - 1) % Segments;
                    r = maxRadius * System.Math.Pow((double)ring / Rings, 1.7d);
                    angle = 2d * System.Math.PI * side / Segments;
                }
                radial[v] = (float)r;

                Vector3d direction = (up * body.Radius + (right * System.Math.Cos(angle) + forward * System.Math.Sin(angle)) * r).normalized;
                Vector3d point = bodyPosition + direction * body.Radius;
                double lat = body.GetLatitude(point);
                double lon = body.GetLongitude(point);
                double height = v == 0 ? centerHeight : System.Math.Max(0d, body.TerrainAltitude(lat, lon, false));

                // A little above the ground, more with distance, so the terrain mesh does not poke through.
                double lift = 3d + 0.0006d * r;
                Vector3d world = body.GetWorldSurfacePosition(lat, lon, height + lift);
                vertices[v] = parent.InverseTransformPoint((Vector3)world);
            }
        }

        // How strongly a soft-edged disc of the given radius shows at distance r from its centre.
        private static float Profile(float r, float radius)
        {
            float f = Mathf.Clamp01(1f - r / radius);
            return f * f * (0.45f + 0.55f * f);
        }

        private static byte ToByte(float value)
        {
            return (byte)(Mathf.Clamp01(value) * 255f + 0.5f);
        }

        internal void Draw(float age)
        {
            float ground = 1f - airburst;

            // Glowing layer: the thermal flash (any burst) and the molten crater (ground burst).
            float flash = Mathf.Clamp01(age / 0.08f) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 0.3f) / 7f)));
            float flashAlpha = 0.55f * flash;
            Color flashColor = Color.Lerp(new Color(1f, 0.86f, 0.60f), new Color(1f, 0.52f, 0.22f), Mathf.Clamp01(age / 5f));
            float heat = Mathf.Clamp01(age / 0.4f) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 3f) / 42f)));
            float craterAlpha = 0.85f * ground * heat * (0.85f + 0.15f * Mathf.Sin(age * 7f)) * surfaceFactor;
            Color craterColor = Color.Lerp(new Color(1f, 0.62f, 0.25f), new Color(0.70f, 0.12f, 0.04f), Mathf.Clamp01(age / 30f));
            float flashRadius = visualRadius * 1.1f;
            float craterRadius = fireballRadius * 0.62f;

            bool showGlow = flashAlpha + craterAlpha > 0.004f;
            if (showGlow)
            {
                for (int v = 0; v < VertexTotal; v++)
                {
                    float r = radial[v];
                    float a1 = flashAlpha * Profile(r, flashRadius);
                    float a2 = craterAlpha * Profile(r, craterRadius);
                    float sum = a1 + a2;
                    if (sum < 0.002f)
                    {
                        glowColors[v] = new Color32(0, 0, 0, 0);
                        continue;
                    }
                    glowColors[v] = new Color32(ToByte((flashColor.r * a1 + craterColor.r * a2) / sum),
                        ToByte((flashColor.g * a1 + craterColor.g * a2) / sum),
                        ToByte((flashColor.b * a1 + craterColor.b * a2) / sum), ToByte(sum));
                }
                glowMesh.colors32 = glowColors;
            }
            if (showGlow != glowShown)
            {
                glowShown = showGlow;
                glowRenderer.enabled = showGlow;
            }

            // Dark layer: the scorched ground, which stays for the whole effect.
            float scorch = Mathf.Clamp01((age - 0.5f) / 3f) * (1f - Mathf.SmoothStep(70f, 100f, age));
            float inner = 0.80f * ground * scorch * surfaceFactor;
            float wide = 0.28f * ground * scorch * surfaceFactor;
            float air = 0.20f * airburst * scorch * surfaceFactor;
            bool showDark = inner + wide + air > 0.004f;
            // The scorch holds still for most of the effect: only repaint it when it changes.
            int state = (ToByte(inner) << 16) | (ToByte(wide) << 8) | ToByte(air);
            if (showDark && state != darkState)
            {
                darkState = state;
                float innerRadius = fireballRadius * 1.35f;
                float wideRadius = fireballRadius * 2.7f;
                float airRadius = visualRadius * 0.8f;
                for (int v = 0; v < VertexTotal; v++)
                {
                    float r = radial[v];
                    float clear = (1f - inner * Profile(r, innerRadius)) * (1f - wide * Profile(r, wideRadius))
                        * (1f - air * Profile(r, airRadius));
                    darkColors[v] = new Color32(16, 14, 12, ToByte(1f - clear));
                }
                darkMesh.colors32 = darkColors;
            }
            if (showDark != darkShown)
            {
                darkShown = showDark;
                darkRenderer.enabled = showDark;
            }
        }

        internal void Release()
        {
            Object.Destroy(glowMesh);
            Object.Destroy(darkMesh);
        }
    }

    // The extra effects of a burst in the air or on the ground, drawn with two small billboard
    // batches (one additive for glowing things, one alpha-blended for dark ones):
    //   ground burst: glowing crater and scorch, ballistic glowing ejecta that land in puffs of dust,
    //                 pale collars on the rising stem and a dark fallout skirt under the cap
    //   airburst:     a Mach stem ring on the ground and a low skirt of dust thrown up by the wave
    //   both:         a bright thermal flash on the terrain under the burst
    internal sealed class SundialAirExtras
    {
        private const int Skirt = 96;
        private const int Collars = 24;
        private const int Fallout = 14;
        private const int FalloutPuffs = 8;

        private readonly SundialBurstQuads glow;
        private readonly SundialBurstQuads dust;
        private readonly SundialGroundRing machRing;
        private readonly SundialGroundDecals decals;
        private readonly SundialShockFront front;
        private readonly float fireballRadius;
        private readonly float drop;
        private readonly float airburst;
        private readonly int chunks;
        private readonly int skirt;
        private readonly Vector3[] chunkDirection;
        private readonly float[] chunkReach;
        private readonly float[] chunkApex;
        private readonly float[] chunkFlight;
        private readonly float[] chunkDelay;
        private readonly Vector3[] skirtParams;
        private readonly Vector4[] fallParams;

        internal SundialAirExtras(Transform parent, Material glowMaterial, Material dustMaterial, Material ringMaterial,
            SundialShockFront front, float shockRange, float fireballRadius, float visualRadius, float drop,
            float airburst, float detail, CelestialBody body, double latitude, double longitude)
        {
            this.front = front;
            this.fireballRadius = fireballRadius;
            this.drop = drop;
            this.airburst = airburst;
            chunks = Mathf.RoundToInt(48f * detail);
            skirt = Mathf.RoundToInt(Skirt * detail);

            chunkDirection = new Vector3[chunks];
            chunkReach = new float[chunks];
            chunkApex = new float[chunks];
            chunkFlight = new float[chunks];
            chunkDelay = new float[chunks];
            var random = new System.Random(1945);
            for (int i = 0; i < chunks; i++)
            {
                float angle = (float)random.NextDouble() * 2f * Mathf.PI;
                chunkDirection[i] = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                chunkReach[i] = fireballRadius * (1.0f + 3.2f * (float)random.NextDouble());
                chunkApex[i] = fireballRadius * (0.9f + 2.0f * (float)random.NextDouble());
                chunkFlight[i] = 5f + 7f * (float)random.NextDouble();
                chunkDelay[i] = 0.25f * (float)random.NextDouble();
            }

            skirtParams = new Vector3[Skirt];
            for (int i = 0; i < Skirt; i++)
                skirtParams[i] = new Vector3((float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble());
            fallParams = new Vector4[Fallout];
            for (int i = 0; i < Fallout; i++)
                fallParams[i] = new Vector4((float)random.NextDouble(), (float)random.NextDouble(),
                    (float)random.NextDouble(), (float)random.NextDouble());

            decals = new SundialGroundDecals(parent, glowMaterial, dustMaterial, body, latitude, longitude,
                fireballRadius, visualRadius, airburst);
            glow = new SundialBurstQuads(parent, glowMaterial, 2 * chunks + 2);
            dust = new SundialBurstQuads(parent, dustMaterial, 4 + skirt + chunks + Collars + Fallout * FalloutPuffs);
            if (airburst > 0.05f && front != null)
                machRing = new SundialGroundRing(parent, ringMaterial, front, shockRange);
        }

        private float Level(float radius)
        {
            return -drop + Mathf.Max(4f, radius * 0.004f);
        }

        // capTop, capRadius and capDepth describe the ground-burst cloud cap (its top height above the
        // burst, its radius and its thickness).
        // mushroom is how much of the usual cloud is showing, for the parts that belong to it.
        internal void Draw(float age, Vector3 eye, Vector3 right, Vector3 up, float capTop, float capRadius, float capDepth,
            float mushroom)
        {
            float ground = 1f - airburst;
            glow.Begin();
            dust.Begin();

            decals.Draw(age);
            if (ground > 0.05f)
            {
                DrawEjecta(age, ground, eye, right, up);
                DrawCollars(age, ground * mushroom, capTop, capRadius, right, up);
                DrawFallout(age, ground * mushroom, capTop, capRadius, capDepth, right, up);
            }
            DrawSkirt(age, right, up);

            glow.End();
            dust.End();

            if (machRing != null)
            {
                // The Mach stem appears once the wave has spread past the point where the reflection
                // catches up with it (about 40 degrees from straight down), and fades with the wave.
                float progress = Mathf.Clamp01(age / SundialShockFront.Duration);
                float catchUp = drop > 1f ? Mathf.SmoothStep(0f, 1f, (front.LastFront - 0.8f * drop) / (0.9f * drop)) : 1f;
                float fade = Mathf.Clamp01(age * 2f) * (1f - Mathf.SmoothStep(0.25f, 1f, progress));
                machRing.Draw(age, airburst * catchUp * fade);
            }
        }

        private Vector3 ChunkPosition(int i, float u)
        {
            float height = 4f * chunkApex[i] * u * (1f - u);
            Vector3 flat = chunkDirection[i] * (chunkReach[i] * u);
            return new Vector3(flat.x, Level(fireballRadius) + height, flat.z);
        }

        // Glowing chunks thrown out on arcs, with a streak behind each; when one lands it kicks up a
        // small puff of dust.
        private void DrawEjecta(float age, float ground, Vector3 eye, Vector3 right, Vector3 up)
        {
            float width = Mathf.Max(3f, fireballRadius * 0.010f);
            for (int i = 0; i < chunks; i++)
            {
                float t = age - chunkDelay[i];
                if (t <= 0f)
                    continue;

                float flight = chunkFlight[i];
                float u = t / flight;
                if (u < 1f)
                {
                    Vector3 head = ChunkPosition(i, u);
                    Vector3 tail = ChunkPosition(i, Mathf.Max(0f, u - 0.05f));
                    Color heat = Color.Lerp(new Color(1f, 0.95f, 0.80f), new Color(1f, 0.45f, 0.12f), Mathf.Clamp01(u * 2f));
                    heat = Color.Lerp(heat, new Color(0.45f, 0.10f, 0.05f), Mathf.Clamp01(u * 2f - 1f));
                    heat.a = 0.9f * ground * (1f - Mathf.SmoothStep(0.75f, 1f, u));
                    glow.Streak(tail, head, width, eye, heat);
                    heat.a *= 0.7f;
                    glow.Billboard(head, width * 2.4f, SundialBurstQuads.GlowRegion, heat, right, up);
                }
                else
                {
                    float s = (t - flight) / 7f;
                    if (s >= 1f)
                        continue;
                    Vector3 landing = ChunkPosition(i, 1f);
                    float puffRadius = fireballRadius * (0.05f + 0.12f * s);
                    landing.y += puffRadius * 0.5f;
                    dust.Billboard(landing, puffRadius, SundialBurstQuads.GlowRegion,
                        new Color(0.45f, 0.38f, 0.30f, 0.38f * ground * (1f - s)), right, up);
                }
            }
        }

        // Pale collars of condensation that form on the rising stem and then dissolve.
        private void DrawCollars(float age, float ground, float capTop, float capRadius, Vector3 right, Vector3 up)
        {
            float amount = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 12f) / 14f))
                * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 40f) / 24f)));
            if (amount < 0.01f || capTop < 100f)
                return;

            int index = 0;
            for (int level = 0; level < 3; level++)
            {
                float height = capTop * (0.32f + 0.17f * level);
                float radius = capRadius * (0.20f + 0.03f * level);
                for (int k = 0; k < 8; k++, index++)
                {
                    float angle = (k + 0.4f * level) * (Mathf.PI * 2f / 8f) + age * 0.03f;
                    Vector3 position = new Vector3(Mathf.Cos(angle) * radius, height, Mathf.Sin(angle) * radius);
                    dust.Billboard(position, capRadius * 0.10f, SundialBurstQuads.GlowRegion,
                        new Color(0.93f, 0.91f, 0.87f, 0.42f * ground * amount), right, up);
                }
            }
        }

        // Fallout trailing down from the underside of the cap, longer as time passes. Each wisp is a short
        // column of soft puffs that leans with the wind, wobbles, widens and fades as it falls, so it
        // blends into the cloud instead of hanging like a string.
        private void DrawFallout(float age, float ground, float capTop, float capRadius, float capDepth, Vector3 right, Vector3 up)
        {
            float amount = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 18f) / 16f))
                * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 62f) / 18f)));
            if (amount < 0.01f || capTop < 100f)
                return;

            float grow = Mathf.Clamp01((age - 18f) / 50f);
            float baseHeight = capTop - capDepth * 0.9f;
            for (int i = 0; i < Fallout; i++)
            {
                Vector4 p = fallParams[i];
                float angle = p.x * Mathf.PI * 2f + age * 0.02f;
                float radius = capRadius * (0.30f + 0.70f * p.y);
                Vector3 head = new Vector3(Mathf.Cos(angle) * radius, baseHeight, Mathf.Sin(angle) * radius);
                float length = capDepth * (0.6f + 1.8f * grow * (0.4f + 0.6f * p.z));
                float lean = length * 0.55f * (p.w - 0.35f);
                float puffRadius = capRadius * (0.06f + 0.035f * p.z);
                float phase = p.x * 23f + age * 0.04f;
                for (int k = 0; k < FalloutPuffs; k++)
                {
                    float t = (k + 0.5f) / FalloutPuffs;
                    Vector3 position = head + new Vector3(lean * t * t, -length * t, 0.2f * lean * t * t);
                    float wobble = puffRadius * 0.9f * t;
                    position.x += wobble * Mathf.Sin(phase + 4.3f * t);
                    position.z += wobble * Mathf.Cos(phase + 3.1f * t);
                    float alpha = 0.20f * ground * amount * (1f - t) * Mathf.Clamp01(t * 5f + 0.4f);
                    dust.Billboard(position, puffRadius * (0.8f + 1.5f * t), SundialBurstQuads.GlowRegion,
                        new Color(0.40f, 0.34f, 0.31f, alpha), right, up);
                }
            }
        }

        // Dust thrown up by the blast wave: a low, rolling skirt just behind the front.
        private void DrawSkirt(float age, Vector3 right, Vector3 up)
        {
            if (front == null || skirt == 0 || age >= SundialShockFront.Duration)
                return;

            float radius = front.LastFront;
            float width = front.LastWidth;
            if (radius < 5f || width < 2f)
                return;

            float progress = Mathf.Clamp01(age / SundialShockFront.Duration);
            float fade = Mathf.Clamp01(age * 2f) * (1f - Mathf.SmoothStep(0.30f, 1f, progress)) * (0.55f + 0.45f * airburst);
            float scorch = 1f - Mathf.SmoothStep(0f, 14f, age);
            Color tone = Color.Lerp(new Color(0.60f, 0.51f, 0.40f), new Color(0.90f, 0.62f, 0.36f), 0.7f * scorch);
            tone.a = 0.22f * fade;
            for (int i = 0; i < skirt; i++)
            {
                Vector3 p = skirtParams[i];
                float angle = (i + 0.5f) * (Mathf.PI * 2f / skirt) + 0.4f * (p.x - 0.5f);
                Vector2 direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                float distance = radius - width * (0.05f + 0.55f * p.x);
                Vector3 position = front.SurfacePoint(direction, Mathf.Max(0f, distance), width * (0.10f + 0.16f * p.y));
                dust.Billboard(position, width * (0.22f + 0.22f * p.z), SundialBurstQuads.GlowRegion, tone, right, up);
            }
        }

        internal void Release()
        {
            glow.Release();
            dust.Release();
            decals.Release();
            if (machRing != null)
                machRing.Release();
        }
    }

    // The extra effects of a burst in space, added to the burst's additive quad batch:
    // glowing sparks that cool as they fly, faint ion trails, bright filaments in the shell,
    // and two thin extra rings inside it.
    internal sealed class SundialSpaceExtras
    {
        internal const int MaxSparks = 90;
        internal const int MaxTrails = 18;
        internal const int MaxFilaments = 30;
        internal const int QuadsNeeded = MaxSparks + MaxTrails + MaxFilaments + 2;

        private readonly int sparks;
        private readonly int trails;
        private readonly int filaments;
        private readonly Vector3[] directions;
        private readonly Vector3[] tangents;
        private readonly Vector4[] parameters;

        internal SundialSpaceExtras(float detail)
        {
            sparks = Mathf.RoundToInt(MaxSparks * detail);
            trails = Mathf.RoundToInt(MaxTrails * detail);
            filaments = Mathf.RoundToInt(MaxFilaments * detail);
            int total = MaxSparks + MaxTrails + MaxFilaments;
            directions = new Vector3[total];
            tangents = new Vector3[total];
            parameters = new Vector4[total];
            var random = new System.Random(77);
            for (int i = 0; i < total; i++)
            {
                float z = 2f * (float)random.NextDouble() - 1f;
                float angle = (float)random.NextDouble() * 2f * Mathf.PI;
                float ring = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
                Vector3 d = new Vector3(ring * Mathf.Cos(angle), z, ring * Mathf.Sin(angle));
                directions[i] = d;
                Vector3 t = Vector3.Cross(d, new Vector3((float)random.NextDouble() - 0.5f,
                    (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f));
                tangents[i] = t.sqrMagnitude < 1e-6f ? Vector3.Cross(d, Vector3.up).normalized : t.normalized;
                parameters[i] = new Vector4((float)random.NextDouble(), (float)random.NextDouble(),
                    (float)random.NextDouble(), (float)random.NextDouble());
            }
        }

        internal void Draw(SundialBurstQuads burst, float t, float shellRadius, float ringRadius, float eyeDistance,
            Vector3 eye, Vector3 right, Vector3 up)
        {
            float shellCool = Mathf.Clamp01(t / 14f);
            float shellFade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - 1f) / 22f));
            float appear = Mathf.Clamp01(t / 0.05f);

            // Two thin rings inside the main one.
            if (ringRadius > 1f)
            {
                Color violet = Color.Lerp(new Color(0.70f, 0.82f, 1f), new Color(0.72f, 0.52f, 1f), shellCool);
                violet.a = 0.26f * shellFade * appear;
                burst.Billboard(Vector3.zero, ringRadius * 0.88f / SundialBurstQuads.RingPeak,
                    SundialBurstQuads.RingRegion, violet, right, up);
                violet.a *= 0.75f;
                burst.Billboard(Vector3.zero, ringRadius * 0.78f / SundialBurstQuads.RingPeak,
                    SundialBurstQuads.RingRegion, violet, right, up);
            }

            // Sparks: tiny bright points flying out, white-hot then orange then dull red.
            float sparkSize = Mathf.Max(shellRadius * 0.006f, eyeDistance * 0.0007f);
            for (int i = 0; i < sparks; i++)
            {
                Vector4 p = parameters[i];
                float reach = shellRadius * (0.30f + 0.90f * p.x);
                float travel = 1f - Mathf.Pow(1f - Mathf.Clamp01(t / (14f + 8f * p.y)), 2.2f);
                float life = Mathf.Clamp01(t / (18f + 10f * p.z));
                Color heat = Color.Lerp(new Color(1f, 0.97f, 0.90f), new Color(1f, 0.62f, 0.25f), Mathf.Clamp01(life * 2f));
                heat = Color.Lerp(heat, new Color(0.55f, 0.15f, 0.08f), Mathf.Clamp01(life * 2f - 1f));
                float flicker = 0.7f + 0.3f * Mathf.Sin(t * 9f + i * 7f);
                heat.a = 0.85f * flicker * (1f - Mathf.SmoothStep(0.5f, 1f, life)) * Mathf.Clamp01(t / 0.06f);
                if (heat.a < 0.01f)
                    continue;
                burst.Billboard(directions[i] * (reach * travel), sparkSize * (0.8f + 0.6f * p.w),
                    SundialBurstQuads.GlowRegion, heat, right, up);
            }

            // Ion trails: faint blue streaks from near the middle out to the shell, brightest at the shell.
            float trailWidth = Mathf.Max(shellRadius * 0.004f, eyeDistance * 0.0005f);
            float trailFade = (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - 1f) / 25f))) * Mathf.Clamp01(t / 0.4f);
            for (int j = 0; j < trails; j++)
            {
                int i = MaxSparks + j;
                Vector4 p = parameters[i];
                float shimmer = 0.7f + 0.3f * Mathf.Sin(t * 1.7f + j);
                Vector3 head = directions[i] * (ringRadius * 0.97f);
                Vector3 tail = directions[i] * (ringRadius * (0.30f + 0.25f * p.x));
                Color blue = new Color(0.45f, 0.62f, 1f, 0.20f * trailFade * shimmer);
                if (blue.a >= 0.005f && ringRadius > 1f)
                    burst.Streak(tail, head, trailWidth * (0.8f + 0.5f * p.y), eye, blue);
            }

            // Filaments: short bright strands along the surface of the shell, flickering.
            float filamentWidth = Mathf.Max(shellRadius * 0.005f, eyeDistance * 0.0009f);
            for (int k = 0; k < filaments; k++)
            {
                int i = MaxSparks + MaxTrails + k;
                Vector4 p = parameters[i];
                Vector3 d = directions[i];
                Vector3 s = tangents[i];
                float span = 0.08f + 0.10f * p.x;
                Vector3 a = (d + s * span).normalized * ringRadius;
                Vector3 b = (d - s * span).normalized * ringRadius;
                Color color = Color.Lerp(new Color(0.78f, 0.88f, 1f), new Color(0.82f, 0.62f, 1f), shellCool);
                color.a = 0.38f * shellFade * appear * (0.55f + 0.45f * Mathf.Sin(t * 2.3f + p.y * 20f));
                if (color.a >= 0.01f && ringRadius > 1f)
                    burst.Streak(a, b, filamentWidth * (0.7f + 0.6f * p.z), eye, color);
            }
        }
    }
}
