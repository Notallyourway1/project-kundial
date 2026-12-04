using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ProjectSundial
{
    // The billowing smoke of the cloud: many soft, lumpy blobs drawn as one mesh.
    //
    // Smoothness: each blob is a finer sphere than before (so its outline is rounder), the order the
    // blobs are drawn in is kept up to date every frame with an insertion sort (cheap, because the order
    // barely changes from one frame to the next, and it never pops like an occasional full re-sort did),
    // and the shading is worked out in each blob's own frame with plain floats.
    //
    // Culling: blobs that are invisible or entirely outside the sides of the camera's view are not
    // shaded at all; their slots in the mesh are collapsed to nothing instead.
    internal sealed class SundialCloudMesh
    {
        // How finely each blob is divided; lower effect detail uses coarser blobs.
        private readonly int sides;
        private readonly int bands;

        private struct Billow
        {
            public Vector3 Center;
            public float Diameter;
            public Color Color;
            public float Rotation;
            public float Glow;
            public float Underlight;
        }

        private static readonly Color ShadowTone = new Color(0.40f, 0.42f, 0.55f);
        private static readonly Color LitTone = new Color(1.00f, 0.95f, 0.84f);
        private static readonly Color EmberTone = new Color(1.00f, 0.45f, 0.14f);

        // The cloud always stays within a few tens of kilometres of the burst, so a fixed generous
        // box saves recomputing the bounds of tens of thousands of vertices every frame.
        private static readonly Bounds FixedBounds = new Bounds(Vector3.zero, new Vector3(300000f, 300000f, 300000f));

        private readonly Billow[] billows;
        private readonly float[] depth;
        private readonly float[] sortKeys;
        private readonly int[] order;
        private readonly List<Vector3> shape = new List<Vector3>();
        private readonly List<float> shapeRipples = new List<float>();
        private readonly List<Vector2> shapeUv = new List<Vector2>();
        private readonly List<int> faces = new List<int>();
        private readonly Vector3[] vertices;
        private readonly Vector2[] uvs;
        private readonly Color32[] colors;
        private readonly int[] triangles;
        private readonly Plane[] planes = new Plane[6];
        private readonly Transform node;
        private readonly Vector3[] shapeDirections;
        private readonly float[] shapeRippleValues;
        private readonly int shapeCount;
        private int vertexCount;
        private int drawnBillows = -1;
        private int orderedCount = -1;
        private int previousVisible;
        private readonly Mesh mesh;
        private readonly MeshRenderer renderer;

        // detail is 1 for High; High, Medium and Low draw 100, 74 and 52 vertices per blob.
        internal SundialCloudMesh(Transform parent, Material material, int capacity, float detail)
        {
            sides = detail > 0.8f ? 14 : detail > 0.5f ? 12 : 10;
            bands = detail > 0.8f ? 8 : detail > 0.5f ? 7 : 6;
            var go = new GameObject("Sundial animated cloud");
            node = go.transform;
            node.SetParent(parent, false);
            // A full cloud has more vertices than Unity's default 16-bit indices can address (65,535).
            mesh = new Mesh { name = "Sundial cloud billows", indexFormat = IndexFormat.UInt32 };
            mesh.MarkDynamic();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;

            renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            BuildShape();
            shapeDirections = shape.ToArray();
            shapeRippleValues = shapeRipples.ToArray();
            shapeCount = shapeDirections.Length;
            billows = new Billow[capacity];
            depth = new float[capacity];
            sortKeys = new float[capacity];
            order = new int[capacity];
            vertices = new Vector3[capacity * shapeCount];
            uvs = new Vector2[capacity * shapeCount];
            colors = new Color32[capacity * shapeCount];

            // Triangle and UV layout depend only on the slot, never on which billow fills it.
            triangles = new int[capacity * faces.Count];
            for (int slot = 0; slot < capacity; slot++)
            {
                int first = slot * shapeCount;
                for (int i = 0; i < faces.Count; i++)
                    triangles[slot * faces.Count + i] = first + faces[i];
                for (int i = 0; i < shapeCount; i++)
                    uvs[first + i] = shapeUv[i];
            }
        }

        internal void SetBillow(int index, Vector3 position, float diameter, Color color, float rotation,
            float glow = 0f, float underlight = 0f)
        {
            billows[index] = new Billow
            {
                Center = position, Diameter = diameter, Color = color, Rotation = rotation,
                Glow = glow, Underlight = underlight
            };
        }

        // viewer and sun are in the cloud's local space. camera is used only to skip blobs that are
        // outside the sides of the view; pass null to draw them all.
        internal void Draw(int count, Vector3 viewer, Vector3 sun, Camera camera)
        {
            renderer.enabled = count > 0;
            if (count == 0)
                return;

            for (int i = 0; i < count; i++)
                depth[i] = -(billows[i].Center - viewer).sqrMagnitude;

            // Farthest first, so the translucent blobs layer correctly. A full sort when the set of
            // blobs changes, then a cheap insertion sort that keeps the order right every frame.
            if (count != orderedCount)
            {
                for (int i = 0; i < count; i++)
                {
                    order[i] = i;
                    sortKeys[i] = depth[i];
                }
                Array.Sort(sortKeys, order, 0, count);
            }
            else
            {
                for (int i = 1; i < count; i++)
                {
                    int item = order[i];
                    float key = depth[item];
                    int j = i - 1;
                    while (j >= 0 && depth[order[j]] > key)
                    {
                        order[j + 1] = order[j];
                        j--;
                    }
                    order[j + 1] = item;
                }
            }

            bool cull = camera != null;
            Matrix4x4 toWorld = node.localToWorldMatrix;
            if (cull)
                GeometryUtility.CalculateFrustumPlanes(camera, planes);

            int slot = 0;
            for (int n = 0; n < count; n++)
            {
                int index = order[n];
                if (billows[index].Color.a < 0.004f)
                    continue;

                // Only the four side planes are used: the near and far planes differ between the cameras
                // KSP renders the scene with. The margin allows for the camera shake.
                if (cull)
                {
                    float margin = billows[index].Diameter * 0.65f + Mathf.Sqrt(-depth[index]) * 0.12f;
                    Vector3 world = toWorld.MultiplyPoint3x4(billows[index].Center);
                    if (planes[0].GetDistanceToPoint(world) < -margin || planes[1].GetDistanceToPoint(world) < -margin
                        || planes[2].GetDistanceToPoint(world) < -margin || planes[3].GetDistanceToPoint(world) < -margin)
                        continue;
                }

                AppendBillow(slot++, ref billows[index], viewer, sun);
            }

            // Collapse the slots that held a blob last frame and hold none now; slots beyond those
            // are already empty. When the blob count changes the whole tail is cleared.
            int clearTo = count != drawnBillows ? count : previousVisible;
            for (int s = slot; s < clearTo; s++)
            {
                int first = s * shapeCount;
                Array.Clear(vertices, first, shapeCount);
                Array.Clear(colors, first, shapeCount);
            }
            previousVisible = slot;
            orderedCount = count;

            if (count != drawnBillows)
            {
                mesh.Clear();
                mesh.indexFormat = IndexFormat.UInt32;
                drawnBillows = count;
                vertexCount = count * shapeCount;
                mesh.SetVertices(vertices, 0, vertexCount);
                mesh.SetUVs(0, uvs, 0, vertexCount);
                mesh.SetColors(colors, 0, vertexCount);
                mesh.SetTriangles(triangles, 0, count * faces.Count, 0, false);
                mesh.bounds = FixedBounds;
                return;
            }

            mesh.SetVertices(vertices, 0, vertexCount);
            mesh.SetColors(colors, 0, vertexCount);
        }

        private static byte ToByte(float value)
        {
            return (byte)(Mathf.Clamp01(value) * 255f + 0.5f);
        }

        private void AppendBillow(int slot, ref Billow billow, Vector3 viewer, Vector3 sun)
        {
            int first = slot * shapeCount;
            float radius = billow.Diameter * 0.5f;
            Vector3 center = billow.Center;
            Quaternion rotation = Quaternion.Euler(billow.Rotation * 0.29f, billow.Rotation, 0f);
            Vector3 axisX = rotation * Vector3.right;
            Vector3 axisY = rotation * Vector3.up;
            Vector3 axisZ = rotation * Vector3.forward;

            // Light and view directions in the blob's own frame, so each vertex needs only two dot
            // products against its fixed direction.
            Vector3 view = (viewer - center).normalized;
            Vector3 viewLocal = new Vector3(Vector3.Dot(axisX, view), Vector3.Dot(axisY, view), Vector3.Dot(axisZ, view));
            Vector3 sunLocal = new Vector3(Vector3.Dot(axisX, sun), Vector3.Dot(axisY, sun), Vector3.Dot(axisZ, sun));

            float baseR = billow.Color.r, baseG = billow.Color.g, baseB = billow.Color.b, baseA = billow.Color.a;
            float glow = billow.Glow;
            float underlight = billow.Underlight;
            float rangeR = LitTone.r - ShadowTone.r;
            float rangeG = LitTone.g - ShadowTone.g;
            float rangeB = LitTone.b - ShadowTone.b;

            for (int i = 0; i < shapeCount; i++)
            {
                Vector3 local = shapeDirections[i];
                float ripple = shapeRippleValues[i];
                float scale = radius * ripple;

                float dx = axisX.x * local.x + axisY.x * local.y + axisZ.x * local.z;
                float dy = axisX.y * local.x + axisY.y * local.y + axisZ.y * local.z;
                float dz = axisX.z * local.x + axisY.z * local.y + axisZ.z * local.z;
                vertices[first + i] = new Vector3(center.x + dx * scale, center.y + dy * scale, center.z + dz * scale);

                float facing = Mathf.Clamp01(local.x * viewLocal.x + local.y * viewLocal.y + local.z * viewLocal.z);

                // Sunlit cream on the sun side, cool blue-grey in shade, lumpy relief from the ripple.
                float diffuse = Mathf.Clamp01((local.x * sunLocal.x + local.y * sunLocal.y + local.z * sunLocal.z) * 0.5f + 0.5f);
                float lit = Mathf.Clamp01(diffuse * Mathf.Sqrt(diffuse) + (ripple - 1f) * 1.6f);
                if (underlight > 0f)
                    lit = Mathf.Max(lit, underlight * Mathf.Clamp01(0.35f - dy));

                float ember = glow * (1f - 0.65f * lit);
                float red = baseR * (ShadowTone.r + rangeR * lit) + EmberTone.r * ember;
                float green = baseG * (ShadowTone.g + rangeG * lit) + EmberTone.g * ember;
                float blue = baseB * (ShadowTone.b + rangeB * lit) + EmberTone.b * ember;
                float alpha = baseA * (facing * facing * (3f - 2f * facing));
                colors[first + i] = new Color32(ToByte(red), ToByte(green), ToByte(blue), ToByte(alpha));
            }
        }

        private void BuildShape()
        {
            shape.Add(Vector3.up);
            shapeUv.Add(new Vector2(0.5f, 1f));
            for (int ring = 1; ring < bands; ring++)
            {
                float fraction = (float)ring / bands;
                float latitude = Mathf.PI * fraction;
                float height = Mathf.Cos(latitude);
                float radius = Mathf.Sin(latitude);
                for (int side = 0; side < sides; side++)
                {
                    float turn = (float)side / sides;
                    float angle = 2f * Mathf.PI * turn;
                    shape.Add(new Vector3(radius * Mathf.Cos(angle), height, radius * Mathf.Sin(angle)));
                    shapeUv.Add(new Vector2(turn, 1f - fraction));
                }
            }
            int bottom = shape.Count;
            shape.Add(Vector3.down);
            shapeUv.Add(new Vector2(0.5f, 0f));

            foreach (Vector3 sample in shape)
                shapeRipples.Add(1f + 0.15f * Mathf.Sin(8f * sample.x + 4f * sample.y)
                    + 0.10f * Mathf.Cos(8f * sample.z - 5f * sample.y));

            for (int side = 0; side < sides; side++)
            {
                int next = (side + 1) % sides;
                AddFace(0, 1 + next, 1 + side);
                for (int ring = 0; ring < bands - 2; ring++)
                {
                    int upper = 1 + ring * sides;
                    int lower = upper + sides;
                    AddFace(upper + side, upper + next, lower + side);
                    AddFace(upper + next, lower + next, lower + side);
                }
                int last = 1 + (bands - 2) * sides;
                AddFace(bottom, last + side, last + next);
            }
        }

        private void AddFace(int a, int b, int c)
        {
            faces.Add(a);
            faces.Add(b);
            faces.Add(c);
        }

        internal void Release()
        {
            UnityEngine.Object.Destroy(mesh);
        }
    }
}
