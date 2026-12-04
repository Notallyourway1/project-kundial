using System.Threading;
using UnityEngine;

namespace ProjectSundial
{
    // The sound of a blast in the air or on the ground. Nothing is loaded from disk: the two clips
    // (a ground burst and an airburst) are synthesised from filtered noise the first time they are
    // needed and then kept. A burst in space makes no sound, because there is no air to carry it.
    //
    // The sound arrives after the time it takes to cross the distance at the speed of sound, gets
    // quieter and deeper with distance, and is silent for a camera above the atmosphere.
    internal sealed class SundialBlastSound
    {
        private const int SampleRate = 22050;
        private const float SpeedOfSound = 343f;
        private const float MaxDelay = 12f;

        private static AudioClip groundClip;
        private static AudioClip airClip;

        // The samples are worked out on a background thread as soon as a blast is spawned, so the
        // frame the sound arrives on does not stall. If they are not ready in time they are made then.
        private static readonly object SampleLock = new object();
        private static float[] groundSamples;
        private static float[] airSamples;
        private static bool groundQueued;
        private static bool airQueued;

        private readonly bool airburst;
        private readonly float arrival;
        private readonly float volume;
        private readonly float pitch;
        private AudioSource source;
        private bool started;
        private bool held;

        // distance is from the camera to the burst; heightFactor is 1 for a camera in the air and
        // falls to 0 above the atmosphere; scale is how far the blast carries (its visual radius).
        internal SundialBlastSound(bool airburst, float distance, float heightFactor, float scale)
        {
            this.airburst = airburst;
            Prepare(airburst);
            arrival = Mathf.Clamp(distance / SpeedOfSound, 0.05f, MaxDelay);
            float far = Mathf.Clamp01(distance / (scale * 6f));
            volume = Mathf.Lerp(1f, 0.30f, far) * heightFactor * GameSettings.SHIP_VOLUME;
            pitch = Mathf.Lerp(1f, 0.82f, far);
        }

        internal void Update(float age, Transform parent)
        {
            // The rumble lasts several seconds, so it waits while the game is paused.
            bool paused = Time.timeScale == 0f;
            if (source != null && paused != held)
            {
                held = paused;
                if (paused)
                    source.Pause();
                else
                    source.UnPause();
            }

            if (started || age < arrival)
                return;

            started = true;
            if (volume <= 0.01f)
                return;

            var node = new GameObject("Sundial blast sound");
            node.transform.SetParent(parent, false);
            source = node.AddComponent<AudioSource>();
            source.clip = Clip(airburst);
            source.spatialBlend = 0f;
            source.volume = Mathf.Clamp01(volume);
            source.pitch = pitch;
            source.loop = false;
            source.playOnAwake = false;
            source.Play();
        }

        internal void Release()
        {
            if (source != null)
                Object.Destroy(source.gameObject);
        }

        private static float Length(bool air)
        {
            return air ? 10f : 14f;
        }

        // Starts working out the samples in the background, once.
        private static void Prepare(bool air)
        {
            if (air ? airClip != null : groundClip != null)
                return;

            lock (SampleLock)
            {
                if (air ? airQueued : groundQueued)
                    return;
                if (air)
                    airQueued = true;
                else
                    groundQueued = true;
            }

            ThreadPool.QueueUserWorkItem(state =>
            {
                try
                {
                    float[] samples = BuildSamples(Length(air), air);
                    lock (SampleLock)
                    {
                        if (air)
                            airSamples = samples;
                        else
                            groundSamples = samples;
                    }
                }
                catch (System.Exception)
                {
                    // The samples are made on the main thread when needed instead.
                }
            });
        }

        private static AudioClip Clip(bool air)
        {
            AudioClip existing = air ? airClip : groundClip;
            if (existing != null)
                return existing;

            float[] samples;
            lock (SampleLock)
                samples = air ? airSamples : groundSamples;
            if (samples == null)
                samples = BuildSamples(Length(air), air);

            var clip = AudioClip.Create(air ? "Sundial airburst" : "Sundial ground blast", samples.Length, 1, SampleRate, false);
            clip.SetData(samples, 0);
            if (air)
                airClip = clip;
            else
                groundClip = clip;
            return clip;
        }

        // Builds the blast from filtered noise: a sharp crack, a deep boom, and a long rolling rumble
        // with echoes off the terrain. The airburst has a double bang (the direct wave and the wave
        // reflected from the ground) and a higher, shorter rumble.
        private static float[] BuildSamples(float seconds, bool air)
        {
            int count = (int)(seconds * SampleRate);
            var samples = new float[count];
            var random = new System.Random(air ? 1954 : 1945);

            float lowCut = 1f - Mathf.Exp(-2f * Mathf.PI * (air ? 170f : 110f) / SampleRate);
            float rumbleCut = 1f - Mathf.Exp(-2f * Mathf.PI * (air ? 120f : 70f) / SampleRate);
            float slowCut = 1f - Mathf.Exp(-2f * Mathf.PI * 2.5f / SampleRate);
            float boomLow = 0f;
            float rumbleLow = 0f;
            float rollNoise = 0f;
            float lastWhite = 0f;

            // Echo bursts: delay (s), strength.
            float[] echoTime = air ? new[] { 0.31f, 1.4f, 2.6f } : new[] { 0.7f, 1.6f, 3.0f, 4.8f };
            float[] echoGain = air ? new[] { 0.55f, 0.25f, 0.14f } : new[] { 0.35f, 0.28f, 0.20f, 0.12f };

            for (int i = 0; i < count; i++)
            {
                float t = (float)i / SampleRate;
                float white = (float)(random.NextDouble() * 2d - 1d);
                float sample = 0f;

                // Crack: noise with the low end taken out, gone within a fraction of a second.
                float sharp = white - lastWhite;
                lastWhite = white;
                float crackLength = air ? 0.07f : 0.05f;
                sample += sharp * 0.55f * Mathf.Exp(-t / crackLength) * Mathf.Clamp01(t / 0.0015f);

                // Double bang of an airburst, 0.28 s after the first.
                if (air && t > 0.28f)
                    sample += sharp * 0.40f * Mathf.Exp(-(t - 0.28f) / 0.09f) * Mathf.Clamp01((t - 0.28f) / 0.0015f);

                // Boom: low-passed noise plus a falling tone.
                boomLow += lowCut * (white - boomLow);
                float boomEnvelope = Mathf.Exp(-t / (air ? 1.1f : 1.9f)) * Mathf.Clamp01(t / 0.015f);
                float sweepFrequency = Mathf.Lerp(air ? 70f : 52f, air ? 38f : 24f, 1f - Mathf.Exp(-t / 2f));
                float tone = Mathf.Sin(2f * Mathf.PI * sweepFrequency * t);
                sample += (boomLow * 4.2f + tone * 0.55f) * boomEnvelope * (air ? 0.85f : 1f);

                // Rumble: slowly swelling low noise that rolls and crackles as it dies away.
                rumbleLow += rumbleCut * (white - rumbleLow);
                rollNoise += slowCut * (white - rollNoise);
                float roll = 0.65f + 0.9f * Mathf.Clamp(rollNoise * 6f, -0.5f, 0.5f);
                float rise = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / (air ? 0.25f : 0.5f)));
                float rumbleEnvelope = rise * Mathf.Exp(-t / (air ? 2.6f : 4.6f));
                sample += rumbleLow * 7.5f * rumbleEnvelope * roll * (air ? 0.7f : 1f);

                // Echoes off the terrain.
                for (int e = 0; e < echoTime.Length; e++)
                {
                    float since = t - echoTime[e];
                    if (since > 0f)
                        sample += sharp * 0.30f * echoGain[e] * Mathf.Exp(-since / 0.12f) * Mathf.Clamp01(since / 0.004f);
                }

                samples[i] = sample;
            }

            // Fade out the very end, then bring the loudest point to a fixed level with a soft clip.
            int fade = SampleRate / 2;
            float peak = 0.0001f;
            for (int i = 0; i < count; i++)
            {
                if (i > count - fade)
                    samples[i] *= (float)(count - i) / fade;
                peak = Mathf.Max(peak, Mathf.Abs(samples[i]));
            }

            float gain = 1.6f / peak;
            for (int i = 0; i < count; i++)
                samples[i] = (float)System.Math.Tanh(samples[i] * gain) * 0.95f;

            return samples;
        }
    }
}
