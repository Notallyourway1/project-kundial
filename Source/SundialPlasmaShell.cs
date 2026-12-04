using UnityEngine;
using UnityEngine.Rendering;

namespace ProjectSundial
{
    // The glowing plasma shell of the burst in space: a see-through sphere that is bright at its
    // rim and nearly clear in the middle, with slow patches of light drifting over it. It is drawn
    // with the same additive material as the rest of the burst, so it is one extra draw call.
    //
    // The rim is worked out per vertex from the actual direction to the camera, so the shell also
    // looks right from inside, and the far side shows through as a faint inner surface.
    internal sealed class SundialPlasmaShell
    {
        private const int Rings = 14;
        private const int Sectors = 20;

        private readonly Vector3[] directions;
        private readonly float[] phaseRipple;
        private readonly float[] phasePatchA;
        private readonly float[] phasePatchB;
        private readonly Vector3[] vertices;
        private readonly Color32[] colors;
        private readonly Mesh mesh;
        private readonly MeshRenderer renderer;

        // uvRegion is a part of the atlas that is fully opaque at its centre, so the shell takes its
        // colour and brightness only from the vertex colours.
        internal SundialPlasmaShell(Transform parent, Material material, Vector2 solidUv)
        {
            int count = (Rings + 1) * (Sectors + 1);
            directions = new Vector3[count];
            phaseRipple = new float[count];
            phasePatchA = new float[count];
            phasePatchB = new float[count];
            vertices = new Vector3[count];
            colors = new Color32[count];

            var uvs = new Vector2[count];
            var triangles = new int[Rings * Sectors * 6];
            int index = 0;
            for (int ring = 0; ring <= Rings; ring++)
            {
                float latitude = Mathf.PI * ring / Rings;
                float height = Mathf.Cos(latitude);
                float radius = Mathf.Sin(latitude);
                for (int sector = 0; sector <= Sectors; sector++)
                {
                    float angle = 2f * Mathf.PI * sector / Sectors;
                    int i = ring * (Sectors + 1) + sector;
                    Vector3 d = new Vector3(radius * Mathf.Cos(angle), height, radius * Mathf.Sin(angle));
                    directions[i] = d;
                    phaseRipple[i] = d.x * 7f + d.y * 5f + d.z * 3f;
                    phasePatchA[i] = d.x * 4f - d.y * 6f + d.z * 5f;
                    phasePatchB[i] = d.y * 9f + d.z * 7f - d.x * 3f;
                    uvs[i] = solidUv;
                    if (ring < Rings && sector < Sectors)
                    {
                        int next = i + Sectors + 1;
                        triangles[index++] = i;
                        triangles[index++] = i + 1;
                        triangles[index++] = next;
                        triangles[index++] = i + 1;
                        triangles[index++] = next + 1;
                        triangles[index++] = next;
                    }
                }
            }

            var node = new GameObject("Sundial plasma shell");
            node.transform.SetParent(parent, false);
            mesh = new Mesh { name = "Sundial plasma shell" };
            mesh.MarkDynamic();
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.colors32 = colors;
            mesh.triangles = triangles;
            node.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = node.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.sortingOrder = 1;
            renderer.enabled = false;
        }

        // radius and eye are in the burst's local space. body is the colour of the thin shell,
        // rim the hotter colour it takes at the edge.
        internal void Draw(float radius, float alpha, Vector3 eye, float time, Color body, Color rim)
        {
            bool visible = alpha > 0.004f && radius > 1f;
            renderer.enabled = visible;
            if (!visible)
                return;

            float ripple = time * 1.7f;
            float patchA = time * 2.3f;
            float patchB = time * 1.1f;
            for (int i = 0; i < directions.Length; i++)
            {
                Vector3 d = directions[i];
                Vector3 position = d * (radius * (1f + 0.018f * Mathf.Sin(phaseRipple[i] - ripple)));
                vertices[i] = position;

                // 0 where we look straight through the shell, 1 at its edge.
                Vector3 toEye = eye - position;
                float length = toEye.magnitude;
                float facing = length > 1e-3f ? Mathf.Abs(Vector3.Dot(d, toEye)) / length : 1f;
                float limb = 1f - facing;
                float limbSquared = limb * limb;

                // Slow patches of brighter and dimmer plasma.
                float patch = 0.62f + 0.38f * Mathf.Sin(phasePatchA[i] + patchA) * Mathf.Sin(phasePatchB[i] - patchB);
                float strength = alpha * (0.10f + 0.90f * limbSquared) * patch;

                float hot = limbSquared * limb;
                colors[i] = new Color32(
                    ToByte(Mathf.Lerp(body.r, rim.r, hot)),
                    ToByte(Mathf.Lerp(body.g, rim.g, hot)),
                    ToByte(Mathf.Lerp(body.b, rim.b, hot)),
                    ToByte(strength));
            }

            mesh.vertices = vertices;
            mesh.colors32 = colors;
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (radius * 2.4f));
        }

        private static byte ToByte(float value)
        {
            return (byte)(Mathf.Clamp01(value) * 255f + 0.5f);
        }

        internal void Release()
        {
            Object.Destroy(mesh);
        }
    }
}
