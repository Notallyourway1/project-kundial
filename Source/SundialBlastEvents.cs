using System;
using UnityEngine;

namespace ProjectSundial
{
    // What an optional add-on needs to know to follow a blast wave through the air.
    public sealed class SundialBlast
    {
        public CelestialBody Body;
        public double Latitude;
        public double Longitude;
        public double Altitude;

        // The wave is a sphere about the burst: radius = Range * (age / Duration) ^ Exponent.
        public float Range;
        public float Duration;
        public float Exponent;

        // 0 for a burst on the ground, 1 for one well clear of it.
        public float Airburst;
        public double GroundAltitude;

        // Set by an add-on that draws its own mushroom cloud; the usual one then fades out. The
        // add-on clears it again if it cannot draw its cloud after all.
        public bool MushroomReplaced;
    }

    // Raised once for each burst inside an atmosphere. Nothing in this plugin listens to it.
    public static class SundialBlastEvents
    {
        public static event Action<SundialBlast> Detonated;

        internal static void Raise(SundialBlast blast)
        {
            Action<SundialBlast> handlers = Detonated;
            if (handlers == null)
                return;

            // A broken add-on must not stop the blast, or keep the others from hearing of it.
            foreach (Delegate handler in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<SundialBlast>)handler)(blast);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[ProjectSundial] An add-on failed on detonation: " + exception);
                }
            }
        }
    }
}
