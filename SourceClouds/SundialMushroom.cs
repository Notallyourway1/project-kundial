// Prototype: draws the mushroom cloud of a ground burst on Kerbin with Blackrack's volumetric cloud
// renderer. The layer is defined in SundialMushroom.cfg; it is empty and switched off until a blast,
// when the cloud is painted into its maps with the cloud mod's own painter and grown over a minute.
//
// The height of the cloud comes from the cloud type map: moving the painted value along the layer's
// list of types raises the stem and the cap.
using System;
using System.Collections.Generic;
using ProjectSundial;
using UnityEngine;

namespace ProjectSundialClouds
{
    // The space center scene draws Kerbin's clouds too, so the empty layer is hidden there as well.
    [KSPAddon(KSPAddon.Startup.FlightAndKSC, false)]
    public sealed class SundialVolumetricMushroom : MonoBehaviour
    {
        internal const string LayerName = "Sundial-mushroom";
        private const string BodyName = "Kerbin";

        // Seconds after the burst.
        private const float Appear = 9f;
        private const float GrowTime = 45f;
        private const float FadeStart = 150f;
        private const float End = 240f;
        private const float Interval = 0.2f;
        // Full size is reached at Appear + GrowTime; a few more repaints settle the soft edges.
        private const float Settled = Appear + GrowTime + 6f;
        // How long a grown cloud is repainted after another has faded or been cleared beside it.
        private const float Repair = 6f;

        // The cloud types in SundialMushroom.cfg, as values of the type map (four types, evenly spaced).
        private const float StemShort = 0f;
        private const float StemTall = 1f / 3f;
        private const float CapHigh = 2f / 3f;
        private const float CapLow = 1f;

        // Highest ground the stem can stand on, since the layer's heights start at sea level.
        private const double HighestGround = 1500d;

        private sealed class Mushroom
        {
            internal SundialBlast Blast;
            internal float Age;
            internal float NextPaint;
            internal float SincePaint;
            internal float RepaintUntil;
        }

        private readonly List<Mushroom> mushrooms = new List<Mushroom>();
        private CloudPainterBridge bridge;
        private object layer;
        private Renderer layerRenderer;
        private object painter;
        private double sphereRadius;
        private float nextSearch;

        private void Start()
        {
            bool wanted = true;
            foreach (ConfigNode node in GameDatabase.Instance.GetConfigNodes("SUNDIAL_CLOUDS"))
            {
                node.TryGetValue("enabled", ref wanted);
                if (wanted)
                    node.TryGetValue("volumetricMushroom", ref wanted);
            }

            // Without V5 the layer is not loaded at all, so there is nothing to do.
            if (!TrueVolumetrics.CanGrowMushroom)
            {
                Destroy(gameObject);
                return;
            }

            bridge = CloudPainterBridge.Create();

            // Switched off in the settings, or at the space center: no blasts to draw, but this
            // still stays to keep the empty layer hidden (LateUpdate).
            if (bridge == null || !wanted || !HighLogic.LoadedSceneIsFlight)
                return;

            SundialBlastEvents.Detonated += OnDetonated;
            GameEvents.onGameSceneLoadRequested.Add(OnSceneChange);
        }

        private bool FindLayer()
        {
            if (layerRenderer != null)
                return true;

            layer = null;
            foreach (object candidate in bridge.LayersOf(BodyName))
            {
                if (bridge.NameOf(candidate) != LayerName)
                    continue;

                layer = candidate;
                layerRenderer = bridge.RendererOf(candidate);
                break;
            }
            return layerRenderer != null;
        }

        private void OnDetonated(SundialBlast blast)
        {
            if (blast.Body.name != BodyName || blast.Airburst >= 0.25f || blast.GroundAltitude > HighestGround)
                return;

            if (!FindLayer())
            {
                Debug.Log("[ProjectSundialClouds] The mushroom cloud layer is not loaded; using the usual cloud.");
                return;
            }

            if (painter == null)
            {
                double outer;
                if (!bridge.TryGetShell(layer, out sphereRadius, out outer))
                    return;

                painter = bridge.Open(BodyName, layer);
                if (painter == null)
                    return;
                if (!bridge.HasTypeMap(painter))
                {
                    bridge.Close(painter);
                    painter = null;
                    return;
                }
            }

            mushrooms.Add(new Mushroom { Blast = blast });
            blast.MushroomReplaced = true;
            Debug.Log("[ProjectSundialClouds] Growing a volumetric mushroom cloud.");
        }

        private void Update()
        {
            if (mushrooms.Count == 0 || Time.deltaTime <= 0f)
                return;

            // One mushroom is painted per frame: the one that has waited longest.
            Mushroom next = null;
            foreach (Mushroom mushroom in mushrooms)
            {
                mushroom.Age += Time.deltaTime;
                mushroom.NextPaint -= Time.deltaTime;
                mushroom.SincePaint += Time.deltaTime;

                // A fully grown cloud no longer changes, so it is left alone until it starts to fade,
                // unless another cloud's fading has just painted over the maps.
                if (mushroom.Age > Settled && mushroom.Age < FadeStart && mushroom.Age > mushroom.RepaintUntil)
                {
                    mushroom.SincePaint = 0f;
                    continue;
                }

                if (mushroom.Age >= Appear && mushroom.NextPaint <= 0f
                    && (next == null || mushroom.NextPaint < next.NextPaint))
                    next = mushroom;
            }

            if (next == null)
                return;

            try
            {
                Paint(next);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ProjectSundialClouds] Could not paint the mushroom cloud: " + exception);
                // Let the usual cloud show after all.
                next.Blast.MushroomReplaced = false;
                mushrooms.Remove(next);
            }

            // With the last cloud gone, close the painter: this frees its large painting textures
            // and starts the next blast from empty maps, with nothing left over from this one.
            if (mushrooms.Count == 0)
                Restore();
        }

        private void Paint(Mushroom mushroom)
        {
            SundialBlast blast = mushroom.Blast;
            float age = mushroom.Age;
            float since = Mathf.Min(mushroom.SincePaint, 2f);
            mushroom.NextPaint = Interval;
            mushroom.SincePaint = 0f;

            float grow = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - Appear) / GrowTime));
            float capRadius = Mathf.Lerp(1800f, 12000f, grow);
            float stemRadius = Mathf.Lerp(1100f, 2600f, grow);
            Vector3d point = blast.Body.GetWorldSurfacePosition(blast.Latitude, blast.Longitude,
                sphereRadius - blast.Body.Radius);

            // Thinning or clearing this cloud also takes from any that overlaps it.
            if (age >= FadeStart)
            {
                foreach (Mushroom other in mushrooms)
                {
                    if (other != mushroom)
                        other.RepaintUntil = other.Age + Repair;
                }
            }

            if (age >= End)
            {
                bridge.Paint(painter, point, sphereRadius, capRadius * 1.6f, 0f, 1f);
                mushrooms.Remove(mushroom);
            }
            else if (age >= FadeStart)
            {
                // Thin the cloud away a little with every repaint.
                bridge.Paint(painter, point, sphereRadius, capRadius * 1.4f, 0f,
                    1f - Mathf.Exp(-since * 3f / (End - FadeStart)));
            }
            else
            {
                float thickness = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - Appear) / 10f));

                // The type map is painted wider than the cloud, so that its soft edge falls where
                // there is no cloud: first the cap's type, then the stem's inside it.
                bridge.PaintType(painter, point, sphereRadius, capRadius * 1.5f, Mathf.Lerp(CapLow, CapHigh, grow));
                bridge.PaintType(painter, point, sphereRadius, stemRadius * 1.3f, Mathf.Lerp(StemShort, StemTall, grow));

                bridge.Paint(painter, point, sphereRadius, capRadius, 0.9f * thickness, 1f);
                bridge.Paint(painter, point, sphereRadius, stemRadius, thickness, 1f);
                // Copying a map is costly, so the type map is copied only when it was painted.
                bridge.ShowType(painter);
            }

            bridge.Show(painter);
        }

        // With no mushroom to draw, the layer's renderer is switched off so it is not raymarched. The
        // cloud mod switches it back on in its update, so this has to be repeated after that.
        private void LateUpdate()
        {
            if (bridge == null || mushrooms.Count > 0)
                return;

            if (layerRenderer == null)
            {
                nextSearch -= Time.unscaledDeltaTime;
                if (nextSearch > 0f)
                    return;
                nextSearch = 2f;
                if (!FindLayer())
                    return;
            }

            layerRenderer.enabled = false;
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

        // Puts the empty maps back and frees the painting textures.
        private void Restore()
        {
            mushrooms.Clear();
            if (painter == null)
                return;

            bridge.Close(painter);
            painter = null;
        }
    }
}
