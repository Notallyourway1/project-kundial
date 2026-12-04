// What the installed volumetric clouds can do.
//
// The painted cloud push needs a volumetric cloud mod with a cloud painter, of any version. The
// mushroom cloud needs Blackrack's True Volumetric Clouds V5. Without them those parts remove
// themselves and the mushroom layer is not loaded. Particle-style clouds are pushed separately
// (SundialParticlePush.cs), which needs no painter.
using System.Collections.Generic;
using UnityEngine;

namespace ProjectSundialClouds
{
    public static class TrueVolumetrics
    {
        // The name SundialMushroom.cfg asks ModuleManager for.
        private const string Tag = "SundialTrueVolumetrics";

        private static bool checkedOnce;
        private static bool painter;
        private static bool mushroom;

        internal static bool CanPush
        {
            get
            {
                Check();
                return painter;
            }
        }

        internal static bool CanGrowMushroom
        {
            get
            {
                Check();
                return mushroom;
            }
        }

        private static void Check()
        {
            if (checkedOnce)
                return;

            checkedOnce = true;
            CloudPainterBridge bridge = CloudPainterBridge.Create();
            painter = bridge != null;
            mushroom = painter && bridge.SupportsMushroom;
            Debug.Log("[ProjectSundialClouds] " + (!painter
                ? "No volumetric clouds with a cloud painter found; the painted push and mushroom are disabled."
                : mushroom
                    ? "True Volumetric Clouds V5 found: cloud push and mushroom cloud enabled."
                    : "Volumetric clouds found (not V5): cloud push enabled, mushroom cloud disabled."));
        }

        // ModuleManager calls this by name while loading, so configs can require the tag with NEEDS.
        public static IEnumerable<string> ModuleManagerAddToModList()
        {
            return CanGrowMushroom ? new[] { Tag } : new string[0];
        }
    }
}
