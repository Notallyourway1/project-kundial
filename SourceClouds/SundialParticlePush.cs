// Experimental: the blast wave pushes the older particle-style volumetric clouds aside.
//
// These clouds are patches of points around the camera, each drawn as a puff. Where the wave has
// passed, the points within twice the hole radius are moved outward into the ring between one and
// two radii, which leaves a hole with crowded clouds around it. The original points are kept, are
// used afresh each time, and are put back when the flight scene is left.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ProjectSundial;
using UnityEngine;

namespace ProjectSundialClouds
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public sealed class SundialParticlePush : MonoBehaviour
    {
        private sealed class Wave
        {
            internal SundialBlast Blast;
            internal float Age;
        }

        private sealed class Layer
        {
            internal object CloudsObject;
            internal CelestialBody Body;
            internal double Altitude;
        }

        // What is remembered about one patch of points.
        private sealed class Patch
        {
            internal Vector3[] Original;
            internal Vector3[] Moved;
            internal Vector3 Center;
            internal Vector3 FirstBlast;
            internal float TotalRadius = -1f;
            internal int Waves;
            // The middle and size of the unmoved points, for skipping patches far from every hole.
            internal Vector3 Middle;
            internal float Size;
            internal bool Pushed;
        }

        private readonly List<Wave> waves = new List<Wave>();
        private readonly List<Layer> layers = new List<Layer>();
        private readonly Dictionary<Mesh, Patch> patches = new Dictionary<Mesh, Patch>();
        private ParticleCloudBridge bridge;
        // Reused every frame.
        private readonly List<Mesh> meshes = new List<Mesh>();
        private readonly List<Transform> places = new List<Transform>();
        private readonly List<KeyValuePair<Vector3, float>> holes = new List<KeyValuePair<Vector3, float>>();
        private float clearRadiusFraction = 0.65f;
        private bool reported;

        private void Start()
        {
            bool wanted = true;
            foreach (ConfigNode node in GameDatabase.Instance.GetConfigNodes("SUNDIAL_CLOUDS"))
            {
                node.TryGetValue("enabled", ref wanted);
                if (wanted)
                    node.TryGetValue("particlePush", ref wanted);
                node.TryGetValue("clearRadiusFraction", ref clearRadiusFraction);
            }
            clearRadiusFraction = Mathf.Clamp(clearRadiusFraction, 0.05f, 1f);

            if (wanted)
                bridge = ParticleCloudBridge.Create();
            if (bridge == null)
            {
                Destroy(gameObject);
                return;
            }

            SundialBlastEvents.Detonated += OnDetonated;
            GameEvents.onGameSceneLoadRequested.Add(OnSceneChange);
        }

        private void OnDetonated(SundialBlast blast)
        {
            int before = layers.Count;
            int reached = 0;
            foreach (object cloudsObject in bridge.ParticleLayersOf(blast.Body.name))
            {
                // Leave alone any layer the wave cannot reach, as the painted push does.
                double altitude = bridge.AltitudeOf(cloudsObject);
                if (Math.Abs(altitude - blast.Altitude) >= blast.Range * clearRadiusFraction)
                    continue;

                reached++;
                if (layers.Exists(l => ReferenceEquals(l.CloudsObject, cloudsObject)))
                    continue;

                layers.Add(new Layer { CloudsObject = cloudsObject, Body = blast.Body, Altitude = altitude });
            }

            if (reached == 0)
                return;

            waves.Add(new Wave { Blast = blast });
            reported = false;
            Debug.Log("[ProjectSundialClouds] Blast wave can push " + reached + " particle cloud layer(s), "
                + (layers.Count - before) + " new.");
        }

        // After the cloud mod's own update, which moves the patches around with the camera.
        private void LateUpdate()
        {
            if (waves.Count == 0)
                return;

            foreach (Wave wave in waves)
                wave.Age += Time.deltaTime;

            try
            {
                foreach (Layer layer in layers)
                {
                    bridge.PatchesOf(layer.CloudsObject, meshes, places);
                    for (int i = 0; i < meshes.Count; i++)
                        Push(layer, meshes[i], places[i]);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ProjectSundialClouds] Could not push the particle clouds: " + exception);
                Restore();
            }
        }

        // How wide the hole in this layer has become.
        private float HoleRadius(Wave wave, double altitude)
        {
            SundialBlast blast = wave.Blast;
            float progress = Mathf.Clamp01(wave.Age / blast.Duration);
            double sphere = blast.Range * Mathf.Pow(progress, blast.Exponent);
            double offset = altitude - blast.Altitude;
            if (sphere <= Math.Abs(offset) || Math.Abs(offset) >= blast.Range * clearRadiusFraction)
                return 0f;
            return Mathf.Min((float)Math.Sqrt(sphere * sphere - offset * offset), blast.Range * clearRadiusFraction);
        }

        private void Push(Layer layer, Mesh mesh, Transform place)
        {
            Patch patch;
            if (!patches.TryGetValue(mesh, out patch))
            {
                Vector3[] original = mesh.vertices;
                Bounds bounds = mesh.bounds;
                patch = new Patch
                {
                    Original = original,
                    Moved = new Vector3[original.Length],
                    Middle = bounds.center,
                    Size = bounds.extents.magnitude
                };
                patches.Add(mesh, patch);
            }

            // Everything is worked out in the patch's own space, which is unaffected by the game
            // shifting the world around the camera.
            Vector3 center = place.InverseTransformPoint((Vector3)layer.Body.position);
            holes.Clear();
            float total = 0f;
            foreach (Wave wave in waves)
            {
                if (wave.Blast.Body != layer.Body)
                    continue;

                float radius = HoleRadius(wave, layer.Altitude);
                if (radius <= 0f)
                    continue;

                Vector3d surface = layer.Body.GetWorldSurfacePosition(wave.Blast.Latitude, wave.Blast.Longitude,
                    layer.Altitude);
                Vector3 local = place.InverseTransformPoint((Vector3)surface);

                // Points move only within 2R of the burst. A patch wholly beyond that is left out
                // (its size is allowed for twice, to cover differences of height as well).
                if ((patch.Middle - local).magnitude - 2f * patch.Size > 2f * radius)
                    continue;

                holes.Add(new KeyValuePair<Vector3, float>(local, radius));
                total += radius;
            }

            if (holes.Count == 0)
            {
                if (patch.Pushed)
                {
                    mesh.vertices = patch.Original;
                    mesh.RecalculateBounds();
                    patch.Pushed = false;
                    patch.Waves = 0;
                }
                return;
            }

            // Nothing to do if neither the patch nor the holes have moved to speak of.
            if (holes.Count == patch.Waves && Mathf.Abs(total - patch.TotalRadius) < 25f
                && (center - patch.Center).sqrMagnitude < 100f && (holes[0].Key - patch.FirstBlast).sqrMagnitude < 100f)
                return;

            patch.Waves = holes.Count;
            patch.TotalRadius = total;
            patch.Center = center;
            patch.FirstBlast = holes[0].Key;

            Vector3d middle = center;
            bool changed = false;
            for (int i = 0; i < patch.Original.Length; i++)
            {
                Vector3d point = (Vector3d)patch.Original[i] - middle;
                double distanceFromCenter = point.magnitude;
                Vector3d direction = point / distanceFromCenter;

                foreach (KeyValuePair<Vector3, float> hole in holes)
                {
                    Vector3d toward = ((Vector3d)hole.Key - middle).normalized;
                    double cosine = Vector3d.Dot(direction, toward);
                    Vector3d across = direction - toward * cosine;
                    double sine = across.magnitude;
                    double along = Math.Atan2(sine, cosine) * distanceFromCenter;
                    double radius = hole.Value;
                    if (along >= 2d * radius)
                        continue;

                    // 0..2R is squeezed into R..2R, so points at 2R stay where they are.
                    double angle = (radius + 0.5d * along) / distanceFromCenter;
                    Vector3d side = sine > 1e-9 ? across / sine
                        : Vector3d.Cross(toward, Math.Abs(toward.x) < 0.9 ? new Vector3d(1, 0, 0) : new Vector3d(0, 1, 0)).normalized;
                    direction = toward * Math.Cos(angle) + side * Math.Sin(angle);
                    changed = true;
                }

                patch.Moved[i] = (Vector3)(middle + direction * distanceFromCenter);
            }

            // An untouched patch is not uploaded again.
            if (changed || patch.Pushed)
            {
                mesh.vertices = changed ? patch.Moved : patch.Original;
                mesh.RecalculateBounds();
                patch.Pushed = changed;
            }

            if (changed && !reported)
            {
                reported = true;
                Debug.Log("[ProjectSundialClouds] Pushing particle clouds.");
            }
        }

        private void OnSceneChange(GameScenes scene)
        {
            Restore();
        }

        private void OnDestroy()
        {
            SundialBlastEvents.Detonated -= OnDetonated;
            GameEvents.onGameSceneLoadRequested.Remove(OnSceneChange);
            Restore();
        }

        private void Restore()
        {
            waves.Clear();
            layers.Clear();
            foreach (KeyValuePair<Mesh, Patch> entry in patches)
            {
                if (entry.Key == null)
                    continue;

                entry.Key.vertices = entry.Value.Original;
                entry.Key.RecalculateBounds();
            }
            patches.Clear();
        }
    }

    // Everything that touches the cloud mod's particle cloud types lives here.
    internal sealed class ParticleCloudBridge
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private MethodInfo listLayers;
        private PropertyInfo layerBody;
        private FieldInfo layerVolume;
        private FieldInfo layerAltitude;
        private FieldInfo volumeManager;
        private FieldInfo sections;
        private FieldInfo sectionMesh;
        private FieldInfo meshObject;

        private static Type Find(string name)
        {
            foreach (AssemblyLoader.LoadedAssembly loaded in AssemblyLoader.loadedAssemblies)
            {
                Type type = loaded.assembly.GetType(name, false);
                if (type != null)
                    return type;
            }
            return null;
        }

        // Returns null unless every member this needs is present.
        internal static ParticleCloudBridge Create()
        {
            try
            {
                Type manager = Find("Atmosphere.CloudsManager");
                Type cloudsObject = Find("Atmosphere.CloudsObject");
                Type volume = Find("Atmosphere.CloudsVolume");
                Type volumes = Find("Atmosphere.VolumeManager");
                Type section = Find("Atmosphere.VolumeSection");
                Type mesh = Find("Atmosphere.CloudMesh");
                if (manager == null || cloudsObject == null || volume == null || volumes == null
                    || section == null || mesh == null)
                    return null;

                var bridge = new ParticleCloudBridge
                {
                    listLayers = manager.GetMethod("GetObjectList",
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy),
                    layerBody = cloudsObject.GetProperty("Body"),
                    layerVolume = cloudsObject.GetField("layerVolume", Any),
                    layerAltitude = cloudsObject.GetField("altitude", Any),
                    volumeManager = volume.GetField("volumeManager", Any),
                    sections = volumes.GetField("VolumeList", Any),
                    sectionMesh = section.GetField("cloudMesh", Any),
                    meshObject = mesh.GetField("cloudMesh", Any)
                };

                object[] needed =
                {
                    bridge.listLayers, bridge.layerBody, bridge.layerVolume, bridge.layerAltitude,
                    bridge.volumeManager, bridge.sections, bridge.sectionMesh, bridge.meshObject
                };
                foreach (object member in needed)
                {
                    if (member == null)
                        return null;
                }

                return bridge;
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ProjectSundialClouds] Could not read the particle clouds: " + exception);
                return null;
            }
        }

        internal List<object> ParticleLayersOf(string body)
        {
            var result = new List<object>();
            var all = listLayers.Invoke(null, null) as IEnumerable;
            if (all == null)
                return result;

            foreach (object cloudsObject in all)
            {
                if (cloudsObject != null && (string)layerBody.GetValue(cloudsObject, null) == body
                    && layerVolume.GetValue(cloudsObject) != null)
                    result.Add(cloudsObject);
            }
            return result;
        }

        internal double AltitudeOf(object cloudsObject)
        {
            return (float)layerAltitude.GetValue(cloudsObject);
        }

        // The point meshes of a layer that exist right now, with the transform each one sits on.
        // A layer that is not being drawn has none.
        internal void PatchesOf(object cloudsObject, List<Mesh> meshes, List<Transform> transforms)
        {
            meshes.Clear();
            transforms.Clear();

            object volume = layerVolume.GetValue(cloudsObject);
            object manager = volume == null ? null : volumeManager.GetValue(volume);
            var list = manager == null ? null : sections.GetValue(manager) as IEnumerable;
            if (list != null)
            {
                foreach (object section in list)
                {
                    object cloudMesh = section == null ? null : sectionMesh.GetValue(section);
                    var holder = cloudMesh == null ? null : meshObject.GetValue(cloudMesh) as GameObject;
                    MeshFilter filter = holder == null ? null : holder.GetComponent<MeshFilter>();
                    if (filter == null || filter.sharedMesh == null)
                        continue;

                    meshes.Add(filter.sharedMesh);
                    transforms.Add(holder.transform);
                }
            }
        }
    }
}
