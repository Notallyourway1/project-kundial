using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace ProjectSundial
{
    internal sealed class SundialShockFront
    {
        private const int Segments = 192;
        // How long the wave takes to reach its full range, and how fast it slows (a lower exponent
        // means a faster start).
        internal const float Duration = 35f;
        internal const float Exponent = 0.55f;

        // Cross-section of the front, from the tail of the dust wake (0) to the leading edge (1):
        // a main condensation crest near 0.87 and a weaker secondary crest trailing near 0.43.
        private const float SecondaryCrest = 0.43f;
        private static readonly float[] Across = { 0f, 0.08f, 0.18f, 0.28f, 0.36f, 0.43f, 0.50f, 0.60f, 0.72f, 0.80f, 0.87f, 0.93f, 1f };
        private static readonly float[] Opacity = { 0f, 0.10f, 0.20f, 0.26f, 0.42f, 0.52f, 0.32f, 0.30f, 0.46f, 0.72f, 0.98f, 0.46f, 0f };
        private static readonly float[] Lift = { 0.08f, 0.12f, 0.17f, 0.22f, 0.40f, 0.52f, 0.30f, 0.30f, 0.52f, 0.82f, 1f, 0.58f, 0.13f };

        // Per-row blend factors depend only on the cross-section, so they are worked out once.
        private static readonly float[] ToneBlend = BuildToneBlend();
        private static readonly float[] CrestAmount = BuildCrestAmount();

        private static float[] BuildCrestAmount()
        {
            var result = new float[Across.Length];
            for (int row = 0; row < result.Length; row++)
                result[row] = Mathf.SmoothStep(0f, 1f, (Across[row] - 0.61f) / 0.27f);
            return result;
        }

        private static float[] BuildToneBlend()
        {
            var result = new float[Across.Length];
            for (int row = 0; row < result.Length; row++)
            {
                float crest = Mathf.SmoothStep(0f, 1f, (Across[row] - 0.61f) / 0.27f);
                float secondary = Mathf.Clamp01(1f - Mathf.Abs(Across[row] - SecondaryCrest) / 0.10f);
                result[row] = Mathf.Max(crest, 0.55f * secondary);
            }
            return result;
        }

        private static readonly float[] rowSin = BuildRowTrig(false);
        private static readonly float[] rowCos = BuildRowTrig(true);

        private static float[] BuildRowTrig(bool cosine)
        {
            var result = new float[Across.Length];
            for (int row = 0; row < result.Length; row++)
                result[row] = cosine ? Mathf.Cos(Across[row] * 12f) : Mathf.Sin(Across[row] * 12f);
            return result;
        }

        private static byte ToByte(float value)
        {
            return (byte)(Mathf.Clamp01(value) * 255f + 0.5f);
        }

        private readonly float[] rowRed = new float[Across.Length];
        private readonly float[] rowGreen = new float[Across.Length];
        private readonly float[] rowBlue = new float[Across.Length];
        private readonly Vector2[] directions = new Vector2[Segments];
        private readonly float[] angles = new float[Segments];
        private readonly Vector3[] vertices = new Vector3[Segments * Across.Length];
        private readonly Color32[] colors = new Color32[Segments * Across.Length];
        private readonly Mesh mesh;
        private readonly MeshRenderer renderer;
        private readonly double surfaceRadius;
        private readonly float range;
        private readonly Vector3 offset;
        private readonly float drop;
        private bool observedCamera;
        private bool passedCamera;
        private float previousOffset;
        private float previousFront;
        private float lastElapsed;
        private float lastProgress;
        private float lastFront;
        private float lastWidth;

        // Where the front is now, and how wide its band is, for effects that ride along with it.
        internal float LastFront { get { return lastFront; } }
        internal float LastWidth { get { return lastWidth; } }

        // A point on the ground a distance radial from the burst along direction (x, z), lifted by lift,
        // following the curve of the planet. Local to the burst.
        internal Vector3 SurfacePoint(Vector2 direction, float radial, float lift)
        {
            double arc = radial / surfaceRadius;
            float horizontal = (float)(Math.Sin(arc) * surfaceRadius);
            float height = (float)((Math.Cos(arc) - 1d) * surfaceRadius) + lift;
            return new Vector3(direction.x * horizontal, height, direction.y * horizontal) + offset;
        }

        // drop is how far below the burst the ground lies; the front is drawn at that depth.
        internal SundialShockFront(Transform parent, Material material, double surfaceRadius, float range, float drop)
        {
            this.drop = Mathf.Max(0f, drop);
            offset = Vector3.down * this.drop;
            this.surfaceRadius = Math.Max(1d, surfaceRadius);
            this.range = range;
            Transform node = new GameObject("Sundial curved shock front").transform;
            node.SetParent(parent, false);
            node.localPosition = offset;
            mesh = new Mesh { name = "Sundial condensation crest and dust wake", vertices = vertices };
            mesh.MarkDynamic();
            node.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = node.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.sortingOrder = -1;
            renderer.enabled = false;

            var uv = new Vector2[vertices.Length];
            var indices = new int[(Across.Length - 1) * Segments * 6];
            int index = 0;
            for (int segment = 0; segment < Segments; segment++)
            {
                float angle = segment * (2f * Mathf.PI / Segments);
                angles[segment] = angle;
                directions[segment] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                int next = (segment + 1) % Segments;
                for (int row = 0; row < Across.Length; row++)
                {
                    int a = row * Segments + segment;
                    uv[a] = new Vector2(Across[row], (float)segment / Segments);
                    if (row == Across.Length - 1)
                        continue;

                    int b = row * Segments + next;
                    indices[index++] = a;
                    indices[index++] = b;
                    indices[index++] = a + Segments;
                    indices[index++] = b;
                    indices[index++] = b + Segments;
                    indices[index++] = a + Segments;
                }
            }
            mesh.uv = uv;
            mesh.triangles = indices;
        }

        internal void Draw(float elapsed, Vector3 eye, bool observeCamera)
        {
            eye -= offset;
            float progress = Mathf.Clamp01(elapsed / Duration);
            // The blast wave is a sphere about the burst. Where it meets the ground below it makes a ring
            // that starts as a point under the burst and widens quickly at first.
            float sphere = range * Mathf.Pow(progress, Exponent);
            float front = drop > 0f ? (sphere > drop ? Mathf.Sqrt(sphere * sphere - drop * drop) : 0f) : sphere;
            float spread = Mathf.Sqrt(progress);
            float width = Mathf.Min(front * 0.78f, range * Mathf.Lerp(0.020f, 0.20f, spread));

            // A jump in time means nothing was drawn for a while (the map view). A wave that went
            // past the camera meanwhile must not shake it late.
            if (elapsed - lastElapsed > 1f)
            {
                observedCamera = false;
                previousFront = front;
            }

            lastElapsed = elapsed;
            lastProgress = progress;
            lastFront = front;
            lastWidth = width;
            if (front > previousFront)
            {
                CheckCameraCrossing(front, eye, observeCamera);
                previousFront = front;
            }

            renderer.enabled = elapsed > 0f && elapsed < Duration && front > 1f;
            if (!renderer.enabled)
                return;

            // Stays strong for most of its life and only fades toward the end.
            float opacity = Mathf.Clamp01(elapsed * 2f) * (1f - Mathf.SmoothStep(0.30f, 1f, progress)) * 0.82f;
            float rise = range * Mathf.Lerp(0.0007f, 0.018f, spread);

            // Just after the blast the dust wall is lit orange by the fireball, then cools to tan.
            float scorch = 0.85f * (1f - Mathf.SmoothStep(0f, 14f, elapsed));
            Color dust = Color.Lerp(new Color(0.69f, 0.59f, 0.46f), new Color(0.98f, 0.66f, 0.38f), scorch);
            Color condensation = Color.Lerp(new Color(0.92f, 0.92f, 0.88f), new Color(1f, 0.90f, 0.74f), scorch * 0.7f);

            // Per-row values do not depend on the segment, so they are worked out once per frame.
            int rows = Across.Length;
            for (int row = 0; row < rows; row++)
            {
                Color tone = Color.Lerp(dust, condensation, ToneBlend[row]);
                rowRed[row] = tone.r;
                rowGreen[row] = tone.g;
                rowBlue[row] = tone.b;
            }

            double invSurface = 1d / surfaceRadius;
            float timeA = elapsed * 0.35f;
            for (int segment = 0; segment < Segments; segment++)
            {
                Vector2 direction = directions[segment];
                float angle = angles[segment];
                float swell = Mathf.Sin(angle * 7f + elapsed * 0.24f);
                float chop = Mathf.Sin(angle * 19f - elapsed * 0.31f);
                float leadingEdge = front + width * (0.060f * swell + 0.034f * chop);
                float wakeWidth = width * (0.92f + 0.12f * swell);
                float crestWake = 0.83f + 0.17f * swell;
                float phase = angle * 13f - timeA;
                float sinPhase = Mathf.Sin(phase);
                float cosPhase = Mathf.Cos(phase);
                float lift = rise * (0.90f + 0.18f * swell + 0.10f * chop);
                for (int row = 0; row < rows; row++)
                {
                    float fraction = Across[row];
                    double arc = (leadingEdge - wakeWidth * (1f - fraction)) * invSurface;
                    double sine;
                    double cosineMinusOne;
                    if (arc < 0.4d && arc > -0.4d)
                    {
                        // A short series is exact enough for small arcs and much cheaper than Sin and Cos.
                        double x2 = arc * arc;
                        sine = arc * (1d - x2 / 6d * (1d - x2 / 20d * (1d - x2 / 42d)));
                        cosineMinusOne = -x2 * 0.5d * (1d - x2 / 12d * (1d - x2 / 30d * (1d - x2 / 56d)));
                    }
                    else
                    {
                        sine = Math.Sin(arc);
                        cosineMinusOne = Math.Cos(arc) - 1d;
                    }

                    float horizontal = (float)(sine * surfaceRadius);
                    float height = (float)(cosineMinusOne * surfaceRadius) + lift * Lift[row];
                    int index = row * Segments + segment;
                    vertices[index] = new Vector3(direction.x * horizontal, height, direction.y * horizontal);

                    // sin(phase + fraction * 12) from the segment's and the row's own sines and cosines.
                    float wake = 0.66f + 0.25f * (sinPhase * rowCos[row] + cosPhase * rowSin[row]) + 0.09f * chop;
                    float alpha = opacity * Opacity[row] * Mathf.Lerp(wake, crestWake, CrestAmount[row]);
                    colors[index] = new Color32(ToByte(rowRed[row]), ToByte(rowGreen[row]), ToByte(rowBlue[row]), ToByte(alpha));
                }
            }
            mesh.SetVertices(vertices, 0, vertices.Length);
            mesh.colors32 = colors;
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(range * 2.6f, range * 2.6f, range * 2.6f));
        }

        // Where the crest is, on the bearing toward the viewer, so a light can ride along with it.
        // strength fades from full to nothing over the front's life.
        internal bool TryGetCrest(Vector3 eye, out Vector3 position, out float width, out float strength)
        {
            position = Vector3.zero;
            width = 0f;
            strength = 0f;
            if (lastElapsed <= 0f || lastElapsed >= Duration)
                return false;

            width = lastWidth;
            strength = Mathf.Clamp01(lastElapsed * 2f) * (1f - Mathf.SmoothStep(0.25f, 1f, lastProgress));

            Vector2 bearing = new Vector2(eye.x, eye.z);
            bearing = bearing.sqrMagnitude < 1f ? Vector2.right : bearing.normalized;
            double arc = (lastFront - width * 0.13f) / surfaceRadius;
            float horizontal = (float)(Math.Sin(arc) * surfaceRadius);
            float height = (float)((Math.Cos(arc) - 1d) * surfaceRadius) + Mathf.Max(200f, width * 0.15f);
            position = new Vector3(bearing.x * horizontal, height, bearing.y * horizontal) + offset;
            // The light has a range of kilometres and costs an extra pass on everything inside it,
            // so it is dropped once it is too faint to see.
            return strength > 0.04f;
        }

        private void CheckCameraCrossing(float front, Vector3 eye, bool observeCamera)
        {
            if (passedCamera)
                return;
            if (!observeCamera)
            {
                observedCamera = false;
                return;
            }

            double horizontal = Math.Sqrt((double)eye.x * eye.x + (double)eye.z * eye.z);
            double radiusAtEye = surfaceRadius + eye.y;
            float cameraArc = (float)(surfaceRadius * Math.Atan2(horizontal, radiusAtEye));
            float offset = cameraArc - front;
            // With no earlier camera sample, compare the current position to the last
            // radius so a crossing can still register on the first rendered frame.
            float offsetBefore = observedCamera ? previousOffset : cameraArc - previousFront;
            if (offset <= 0f && offsetBefore >= 0f)
            {
                passedCamera = true;
                float height = (float)(Math.Sqrt(horizontal * horizontal + radiusAtEye * radiusAtEye) - surfaceRadius);
                float heightFactor = Mathf.SmoothStep(1f, 0f, Mathf.Clamp01(Mathf.Abs(height) / (range * 0.40f)));
                float distanceFactor = Mathf.Lerp(0.92f, 0.38f, cameraArc / range);
                SundialShockShake.Play(heightFactor * distanceFactor);
            }

            observedCamera = true;
            previousOffset = offset;
        }

        internal void Release()
        {
            UnityEngine.Object.Destroy(mesh);
        }
    }
}
