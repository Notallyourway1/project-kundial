// Optional add-on: the Sundial blast wave pushes Blackrack's volumetric clouds aside.
//
// Where the wave sphere crosses a cloud layer, this clears a growing hole in that layer's coverage
// map and heaps a little cloud just ahead of it. The map is edited with the cloud mod's own painter,
// reached by reflection, so this builds and loads without the cloud mod. The painter works on copies:
// the original clouds return when the flight scene is left (revert, quickload, space center).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ProjectSundial;
using UnityEngine;

[assembly: AssemblyVersion("0.9.0.0")]
[assembly: KSPAssembly("ProjectSundialClouds", 0, 1)]
[assembly: KSPAssemblyDependency("ProjectSundial", 0, 9)]

namespace ProjectSundialClouds
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public sealed class SundialCloudPush : MonoBehaviour
    {
        // One cloud layer that has been opened for painting.
        private sealed class Layer
        {
            internal object Painter;
            internal double Inner;
            internal double Outer;
        }

        // One blast working on one layer.
        private sealed class Job
        {
            internal SundialBlast Blast;
            internal Layer Layer;
            internal float Age;
            internal float NextPaint;
            internal float SincePaint;
            internal bool Done;
        }

        private readonly Dictionary<object, Layer> layers = new Dictionary<object, Layer>();
        private readonly List<Job> jobs = new List<Job>();
        private CloudPainterBridge bridge;

        // The renderer setting is shared with the cloud mod's own painter, so it is only cleared
        // after this add-on has set it.
        private bool maskSet;

        // The strengths in the settings are for one repaint every this many seconds.
        private const float StrengthInterval = 0.2f;

        private float clearRadiusFraction = 0.65f;
        private float clearStrength = 0.55f;
        private float rimStrength = 0.04f;
        private float updateInterval = 0.2f;

        private void Start()
        {
            if (!TrueVolumetrics.CanPush || !LoadSettings())
            {
                Destroy(gameObject);
                return;
            }

            bridge = CloudPainterBridge.Create();
            if (bridge == null)
                return;

            SundialBlastEvents.Detonated += OnDetonated;
            GameEvents.onGameSceneLoadRequested.Add(OnSceneChange);
        }

        private bool LoadSettings()
        {
            bool enabledSetting = true;
            foreach (ConfigNode node in GameDatabase.Instance.GetConfigNodes("SUNDIAL_CLOUDS"))
            {
                node.TryGetValue("enabled", ref enabledSetting);
                node.TryGetValue("clearRadiusFraction", ref clearRadiusFraction);
                node.TryGetValue("clearStrength", ref clearStrength);
                node.TryGetValue("rimStrength", ref rimStrength);
                node.TryGetValue("updateInterval", ref updateInterval);
            }

            clearRadiusFraction = Mathf.Clamp(clearRadiusFraction, 0.05f, 1f);
            clearStrength = Mathf.Clamp01(clearStrength);
            rimStrength = Mathf.Clamp01(rimStrength);
            updateInterval = Mathf.Clamp(updateInterval, 0.05f, 2f);
            return enabledSetting;
        }

        private void OnDetonated(SundialBlast blast)
        {
            float maxRadius = blast.Range * clearRadiusFraction;
            int before = jobs.Count;
            foreach (object cloudsObject in bridge.LayersOf(blast.Body.name))
            {
                // The wave must not blow away the mushroom cloud it came with.
                if (bridge.NameOf(cloudsObject) == SundialVolumetricMushroom.LayerName)
                    continue;

                double inner;
                double outer;
                if (!bridge.TryGetShell(cloudsObject, out inner, out outer))
                    continue;

                // Leave alone any layer the wave cannot reach.
                double height = 0.5d * (inner + outer) - blast.Body.Radius;
                if (Math.Abs(height - blast.Altitude) >= maxRadius)
                    continue;

                Layer layer;
                if (!layers.TryGetValue(cloudsObject, out layer))
                {
                    object painter = bridge.Open(blast.Body.name, cloudsObject);
                    if (painter == null)
                        continue;
                    layer = new Layer { Painter = painter, Inner = inner, Outer = outer };
                    layers.Add(cloudsObject, layer);
                }

                jobs.Add(new Job { Blast = blast, Layer = layer });
            }

            Debug.Log("[ProjectSundialClouds] Blast wave will reach " + (jobs.Count - before) + " cloud layer(s).");
        }

        private void Update()
        {
            if (bridge == null)
                return;

            ClearMask();

            // Painting redraws whole maps, so no more than one layer is painted each frame:
            // the one that has waited longest.
            Job next = null;
            for (int i = jobs.Count - 1; i >= 0; i--)
            {
                Job job = jobs[i];
                if (job.Done)
                {
                    jobs.RemoveAt(i);
                    continue;
                }

                job.Age += Time.deltaTime;
                job.NextPaint -= Time.deltaTime;
                job.SincePaint += Time.deltaTime;
                if (job.NextPaint <= 0f && Time.deltaTime > 0f && (next == null || job.NextPaint < next.NextPaint))
                    next = job;
            }

            if (next == null)
                return;

            try
            {
                Paint(next);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ProjectSundialClouds] Could not paint the clouds: " + exception);
                next.Done = true;
            }
        }

        private void Paint(Job job)
        {
            SundialBlast blast = job.Blast;
            Layer layer = job.Layer;
            job.NextPaint = updateInterval;

            // How many standard repaints this one stands for, so that slow frames or a longer
            // updateInterval do not leave a weaker hole.
            float repaints = Mathf.Clamp(job.SincePaint / StrengthInterval, 0.05f, 10f);
            job.SincePaint = 0f;

            float progress = Mathf.Clamp01(job.Age / blast.Duration);
            double sphere = blast.Range * Mathf.Pow(progress, blast.Exponent);
            double offset = 0.5d * (layer.Inner + layer.Outer) - blast.Body.Radius - blast.Altitude;
            if (sphere <= Math.Abs(offset))
            {
                job.Done = progress >= 1f;
                return;
            }

            // The wave sphere cuts the layer in a circle.
            float radius = (float)Math.Sqrt(sphere * sphere - offset * offset);
            float maxRadius = blast.Range * clearRadiusFraction;
            if (radius >= maxRadius || progress >= 1f)
            {
                radius = Mathf.Min(radius, maxRadius);
                job.Done = true;
            }

            // Strong near the burst, weak by the time the wave has spread out.
            float strength = Compound(Mathf.Lerp(clearStrength, 0.08f, radius / maxRadius), repaints);
            float rimRadius = radius * 1.15f + 500f;

            Vector3d point = blast.Body.GetWorldSurfacePosition(blast.Latitude, blast.Longitude,
                layer.Inner - blast.Body.Radius);

            // First heap cloud over a slightly wider circle, then clear the inside of it.
            if (rimStrength > 0f)
                bridge.Paint(layer.Painter, point, layer.Inner, rimRadius, 1f, Compound(rimStrength, repaints));
            bridge.Paint(layer.Painter, point, layer.Inner, radius, 0f, strength);
            bridge.Show(layer.Painter);

            // Tell the cloud renderer not to reuse old pixels around the part that just changed.
            Vector3d up = (point - blast.Body.position).normalized;
            Vector3d middle = point + up * (0.5d * (layer.Outer - layer.Inner));
            float half = (float)(0.5d * (layer.Outer - layer.Inner));
            bridge.SetUnstableMask(new Vector4((float)middle.x, (float)middle.y, (float)middle.z,
                Mathf.Sqrt(rimRadius * rimRadius + half * half)));
            maskSet = true;
        }

        // The strength of one paint that does the work of several.
        private static float Compound(float strength, float repaints)
        {
            return 1f - Mathf.Pow(1f - Mathf.Clamp01(strength), repaints);
        }

        private void ClearMask()
        {
            if (!maskSet)
                return;

            bridge.SetUnstableMask(Vector4.zero);
            maskSet = false;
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

        // Puts the original clouds back and frees the painting textures.
        private void Restore()
        {
            if (bridge == null)
                return;

            jobs.Clear();
            ClearMask();
            foreach (Layer layer in layers.Values)
                bridge.Close(layer.Painter);
            layers.Clear();
        }
    }

    // Everything that touches the cloud mod's types lives here.
    internal sealed class CloudPainterBridge
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const int CoverageMode = 1;
        private const int CloudTypeMode = 2;

        private Type painterType;
        private MethodInfo listLayers;
        private MethodInfo init;
        private MethodInfo paint;
        private MethodInfo unload;
        private FieldInfo editingMode;
        private FieldInfo brushSize;
        private FieldInfo hardness;
        private FieldInfo opacity;
        private FieldInfo coverageValue;
        private FieldInfo coverage;
        private FieldInfo cursor;
        private FieldInfo unstableMask;
        private PropertyInfo layerBody;
        private PropertyInfo layerVolume;
        private PropertyInfo inner;
        private PropertyInfo outer;
        private PropertyInfo planetRadius;
        private PropertyInfo layerName;
        private FieldInfo typeValue;
        private FieldInfo typeMap;
        private FieldInfo volumeRenderer;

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

        // Returns null unless every member this needs is present, so a changed cloud mod does no harm.
        internal static CloudPainterBridge Create()
        {
            try
            {
                Type painter = Find("Atmosphere.CloudsPainter");
                Type manager = Find("Atmosphere.CloudsManager");
                Type cloudsObject = Find("Atmosphere.CloudsObject");
                Type volume = Find("Atmosphere.CloudsRaymarchedVolume");
                if (painter == null || manager == null || cloudsObject == null || volume == null)
                    return null;

                var bridge = new CloudPainterBridge
                {
                    painterType = painter,
                    listLayers = manager.GetMethod("GetObjectList",
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy),
                    init = painter.GetMethod("Init", Any),
                    paint = painter.GetMethod("PaintCurrentMode", Any),
                    unload = painter.GetMethod("Unload", Any),
                    editingMode = painter.GetField("editingMode", Any),
                    brushSize = painter.GetField("brushSize", Any),
                    hardness = painter.GetField("hardness", Any),
                    opacity = painter.GetField("opacity", Any),
                    coverageValue = painter.GetField("coverageValue", Any),
                    coverage = painter.GetField("cloudCoverage", Any),
                    cursor = painter.GetField("paintCursor", Any),
                    unstableMask = painter.GetField("UnstableMaskPosition", BindingFlags.Static | BindingFlags.Public),
                    layerBody = cloudsObject.GetProperty("Body"),
                    layerVolume = cloudsObject.GetProperty("LayerRaymarchedVolume"),
                    inner = volume.GetProperty("InnerSphereRadius"),
                    outer = volume.GetProperty("OuterSphereRadius"),
                    planetRadius = volume.GetProperty("PlanetRadius"),
                    layerName = cloudsObject.GetProperty("Name"),
                    typeValue = painter.GetField("selectedCloudTypeValue", Any),
                    typeMap = painter.GetField("cloudType", Any),
                    volumeRenderer = volume.GetField("volumeMeshrenderer", Any)
                };

                object[] needed =
                {
                    bridge.listLayers, bridge.init, bridge.paint, bridge.unload, bridge.editingMode,
                    bridge.brushSize, bridge.hardness, bridge.opacity, bridge.coverageValue, bridge.coverage,
                    bridge.cursor, bridge.unstableMask, bridge.layerBody, bridge.layerVolume, bridge.inner,
                    bridge.outer, bridge.planetRadius
                };
                foreach (object member in needed)
                {
                    if (member == null)
                        return null;
                }

                ParameterInfo[] arguments = bridge.paint.GetParameters();
                if (arguments.Length != 3 || arguments[0].ParameterType != typeof(Vector3d)
                    || arguments[1].ParameterType != typeof(double) || arguments[2].ParameterType != typeof(bool)
                    || bridge.init.GetParameters().Length != 2)
                    return null;

                // The mushroom cloud needs more than the push does: its layer is written for V5, the
                // only builds with the layerRaymarchedVolumeV5 field.
                bridge.SupportsMushroom = bridge.layerName != null && bridge.typeValue != null
                    && bridge.typeMap != null && bridge.volumeRenderer != null
                    && cloudsObject.GetField("layerRaymarchedVolumeV5", Any) != null;

                return bridge;
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ProjectSundialClouds] Could not read the cloud mod: " + exception);
                return null;
            }
        }

        internal List<object> LayersOf(string body)
        {
            var result = new List<object>();
            var all = listLayers.Invoke(null, null) as IEnumerable;
            if (all == null)
                return result;

            foreach (object cloudsObject in all)
            {
                if (cloudsObject != null && (string)layerBody.GetValue(cloudsObject, null) == body
                    && layerVolume.GetValue(cloudsObject, null) != null)
                    result.Add(cloudsObject);
            }
            return result;
        }

        // The layer's inner and outer radius, measured from the planet's centre.
        internal bool TryGetShell(object cloudsObject, out double innerRadius, out double outerRadius)
        {
            object volume = layerVolume.GetValue(cloudsObject, null);
            double planet = (float)planetRadius.GetValue(volume, null);
            innerRadius = Math.Max(planet, (float)inner.GetValue(volume, null));
            outerRadius = Math.Max(planet, (float)outer.GetValue(volume, null));
            return outerRadius > innerRadius && innerRadius > 0d;
        }

        internal object Open(string body, object cloudsObject)
        {
            object painter = null;
            try
            {
                painter = Activator.CreateInstance(painterType);
                init.Invoke(painter, new[] { body, cloudsObject });

                // The painter makes a mouse cursor for its editor window; it is not wanted here.
                object paintCursor = cursor.GetValue(painter);
                if (paintCursor != null)
                {
                    paintCursor.GetType().GetMethod("Cleanup", Any).Invoke(paintCursor, null);
                    cursor.SetValue(painter, null);
                }

                object map = coverage.GetValue(painter);
                if (map == null || !(bool)map.GetType().GetProperty("IsCreated").GetValue(map, null))
                {
                    Close(painter);
                    return null;
                }

                hardness.SetValue(painter, 0.35f);
                return painter;
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ProjectSundialClouds] Could not open a cloud layer: " + exception);
                if (painter != null)
                    Close(painter);
                return null;
            }
        }

        internal bool SupportsMushroom { get; private set; }

        internal string NameOf(object cloudsObject)
        {
            return layerName == null ? null : (string)layerName.GetValue(cloudsObject, null);
        }

        // The renderer that makes the layer be drawn at all.
        internal Renderer RendererOf(object cloudsObject)
        {
            object volume = layerVolume.GetValue(cloudsObject, null);
            return volume == null ? null : volumeRenderer.GetValue(volume) as Renderer;
        }

        internal bool HasTypeMap(object painter)
        {
            object map = typeMap.GetValue(painter);
            return map != null && (bool)map.GetType().GetProperty("IsCreated").GetValue(map, null);
        }

        // Paints which cloud type is found where, replacing what was there.
        internal void PaintType(object painter, Vector3d point, double sphereRadius, float radius, float value)
        {
            editingMode.SetValue(painter, Enum.ToObject(editingMode.FieldType, CloudTypeMode));
            brushSize.SetValue(painter, radius);
            typeValue.SetValue(painter, value);
            opacity.SetValue(painter, 1f);
            paint.Invoke(painter, new object[] { point, sphereRadius, false });
        }

        internal void ShowType(object painter)
        {
            object map = typeMap.GetValue(painter);
            map.GetType().GetMethod("CopyCommittedToPreview").Invoke(map, null);
        }

        internal void Paint(object painter, Vector3d point, double sphereRadius, float radius, float value, float strength)
        {
            editingMode.SetValue(painter, Enum.ToObject(editingMode.FieldType, CoverageMode));
            brushSize.SetValue(painter, radius);
            coverageValue.SetValue(painter, value);
            opacity.SetValue(painter, strength);
            paint.Invoke(painter, new object[] { point, sphereRadius, false });
        }

        // Painting goes into the working copy; this copies it to the map the clouds are drawn from.
        internal void Show(object painter)
        {
            object map = coverage.GetValue(painter);
            map.GetType().GetMethod("CopyCommittedToPreview").Invoke(map, null);
        }

        internal void SetUnstableMask(Vector4 mask)
        {
            unstableMask.SetValue(null, mask);
        }

        internal void Close(object painter)
        {
            try
            {
                unload.Invoke(painter, null);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ProjectSundialClouds] Could not close a cloud layer: " + exception);
            }
        }
    }
}
