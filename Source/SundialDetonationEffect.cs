using UnityEngine;

namespace ProjectSundial
{
    public sealed class SundialDetonationEffect : MonoBehaviour
    {
        private const int FirePuffs = 14;
        private const int ColumnPuffs = 120;
        private const int CapPuffs = 200;
        private const int CrownPuffs = 110;
        private const int UndersidePuffs = 110;
        private const int DustPuffs = 30;
        private const float AtmosphereDuration = 100f;
        // The cloud and smoke keep their original 80 s timeline; the longer life is for the shock front.
        private const float CloudLife = 80f;
        private const float CloudFadeStart = 62f;
        private const float CloudGrowthTime = 40f;
        private const float CapRadiusRatio = 1.25f;

        // The ground shock front travels this many times the blast radius before it fades.
        private const float ShockRangeScale = 3.0f;

        // The vacuum burst was tuned when visualRadius was 8500 m. It is now about 2.8x that, so the
        // explosion in space reads as much bigger than the one in air.
        private const float VacuumSizeScale = 2f;

        // Cloud height above the burst in stock Kerbin conditions.
        private const float KerbinCloudTop = 11000f;
        private const float EarlyCloudTop = 2800f;
        private const float EarlyCapRadius = 1350f;
        private const float FireballPeakTime = 5f;
        private const float CloudHandoffStart = 6f;
        private const float CloudHandoffEnd = 16f;

        // Detonation above the atmosphere: no fireball dome or mushroom cloud. A white flash, two
        // expanding shock rings, streaks of hot debris and a few thin wisps instead.
        private const float VacuumDuration = 30f;
        private const int VacuumStreaks = 56;
        private const int VacuumWisps = 14;
        private const int VacuumParticles = VacuumStreaks + VacuumWisps;
        private const int BurstQuadCapacity = VacuumParticles + 6 + SundialSpaceExtras.QuadsNeeded;
        private const float VacuumRingTime = 9f;
        private const float VacuumSecondRingTime = 11f;
        // How much farther the vacuum rings travel than the debris shell, and how long the burst object lives.
        private const float VacuumRingReach = 1.45f;
        private const float VacuumLife = 42f;

        private static readonly string[] AdditiveShaderNames =
        {
            "Legacy Shaders/Particles/Additive",
            "KSP/Particles/Additive",
            "Mobile/Particles/Additive"
        };

        private static readonly string[] ShaderNames =
        {
            "Sprites/Default",
            "Legacy Shaders/Particles/Alpha Blended",
            "KSP/Particles/Alpha Blended"
        };

        private CelestialBody body;
        private double latitude;
        private double longitude;
        private double altitude;
        private bool inAtmosphere;
        private float age;
        private float visualRadius;
        private float fireballRadius;
        private float cloudTopRise;
        private float veilAlpha;
        private Light waveLight;
        private SundialHeatHaze haze;
        // The one effect that is lifting the ambient light. Two doing it at once would each take
        // the other's lifted colour for the original and leave the scene brightened.
        private static SundialDetonationEffect ambientOwner;
        private Color ambientBefore;

        private Light flash;
        private Transform fireballCore;
        private Material fireballMaterial;
        private Texture2D fireballTexture;
        private Mesh fireballMesh;
        private Vector3[] fireballSphere;
        private Vector3[] fireballVertices;
        private float[] fireballMottle;
        private Color32[] fireballPixels;
        private readonly Color32[] fireballGradient = new Color32[256];
        private int fireballColorStep = -1;
        private SundialCloudMesh cloud;
        private SundialFireballGlow glow;
        private Material glowMaterial;
        private Vector4[] distribution;
        private SundialShockFront shockFront;
        private Material cloudMaterial;
        private SundialBurstQuads burst;
        private SundialPlasmaShell plasma;
        private SundialPlasmaShell condensation;
        private SundialPlasmaShell airShock;
        private SundialLensFlare flare;
        private bool showLensFlare;
        private SundialBlastSound sound;
        private SundialAirExtras airExtras;
        private SundialSpaceExtras spaceExtras;
        private Material extraDustMaterial;
        private float detail = 1f;
        private Vector3[] streakDirections;
        private Material burstMaterial;
        private float groundDrop;
        private double groundAltitude;
        private float airburst;
        private float shockRange;
        private bool groundRing;
        private bool lightsAtmosphere;
        private bool shaken;
        private SundialBlast raised;

        // How much of the usual mushroom cloud to show: it fades away while a replacement grows.
        private float MushroomStrength()
        {
            return raised != null && raised.MushroomReplaced
                ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 14f) / 14f))
                : 1f;
        }

        private void Awake()
        {
            // OnGUI only draws, so Unity's layout pass for it is not needed.
            useGUILayout = false;
        }

        internal static bool IsVacuum(CelestialBody body, double altitude)
        {
            return body == null || !body.atmosphere || altitude >= body.atmosphereDepth;
        }

        internal static SundialDetonationEffect Spawn(Vector3 center, CelestialBody body, float visualRadius, float fireballRadius,
            bool lensFlare = true, bool blastSound = true, float detail = 1f)
        {
            if (body == null)
                return null;

            var root = new GameObject("Project Sundial detonation");
            try
            {
                return Build(root, center, body, visualRadius, fireballRadius, lensFlare, blastSound, detail);
            }
            catch
            {
                // Do not leave a half-built effect behind to fail again every frame.
                root.SetActive(false);
                Destroy(root);
                throw;
            }
        }

        private static SundialDetonationEffect Build(GameObject root, Vector3 center, CelestialBody body,
            float visualRadius, float fireballRadius, bool lensFlare, bool blastSound, float detail)
        {
            var effect = root.AddComponent<SundialDetonationEffect>();
            effect.body = body;
            effect.latitude = body.GetLatitude(center);
            effect.longitude = body.GetLongitude(center);
            effect.altitude = body.GetAltitude(center);
            effect.inAtmosphere = !IsVacuum(body, effect.altitude);
            effect.visualRadius = Mathf.Max(100f, visualRadius);
            effect.fireballRadius = Mathf.Max(1f, fireballRadius);
            effect.showLensFlare = lensFlare;
            effect.detail = Mathf.Clamp(detail, 0.2f, 1f);
            if (effect.inAtmosphere)
            {
                effect.cloudTopRise = (float)System.Math.Min(KerbinCloudTop, 0.9d * (body.atmosphereDepth - effect.altitude));
                effect.MeasureGround();

                // A burst well clear of the ground makes no dust stem or foot, so the cloud is drawn as
                // an airburst: a round fireball, no stem, an open vortex ring, a condensation shell and the shock wave on the ground below.
                float clearance = effect.groundDrop - 0.4f * effect.fireballRadius;
                effect.airburst = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(clearance / (1.6f * effect.fireballRadius)));

                // The ring forms closer to the burst, so it stays joined to the fireball.
                effect.cloudTopRise *= 1f - 0.5f * effect.airburst;
            }
            else if (body.atmosphere ? effect.altitude < 4d * body.atmosphereDepth : effect.altitude < 1d * effect.visualRadius * VacuumSizeScale)
            {
                // The flash lights the air and ground below the burst: remember how far down that is.
                effect.MeasureGround();
                effect.lightsAtmosphere = effect.groundDrop > 0f;
            }
            effect.UpdateAnchor();
            effect.InitializeVisuals();
            if (blastSound && effect.inAtmosphere)
                effect.StartSound();
            effect.RenderFrame();
            if (effect.inAtmosphere && effect.shockRange > 0f)
            {
                var blast = new SundialBlast
                {
                    Airburst = effect.airburst,
                    GroundAltitude = effect.groundAltitude,
                    Body = body,
                    Latitude = effect.latitude,
                    Longitude = effect.longitude,
                    Altitude = effect.altitude,
                    Range = effect.shockRange,
                    Duration = SundialShockFront.Duration,
                    Exponent = SundialShockFront.Exponent
                };
                effect.raised = blast;
                SundialBlastEvents.Raise(blast);
            }
            return effect;
        }

        // Works out how far the camera is from the burst and how much air is around it, then sets up
        // the sound. Only a burst in the atmosphere has any; the sound is silent for a camera in space.
        private void StartSound()
        {
            var flightCamera = FlightCamera.fetch;
            Camera camera = flightCamera != null ? flightCamera.mainCamera : Camera.main;
            if (camera == null)
                return;

            Vector3 cameraPosition = camera.transform.position;
            float distance = Vector3.Distance(cameraPosition, transform.position);
            double cameraAltitude = body.GetAltitude(cameraPosition);
            float depth = (float)body.atmosphereDepth;
            float heightFactor = depth > 0f
                ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(((float)cameraAltitude / depth - 0.6f) / 0.4f))
                : 0f;
            sound = new SundialBlastSound(airburst > 0.5f, distance, heightFactor, visualRadius);
        }

        // How far the terrain lies below the burst, and its height above sea level.
        private void MeasureGround()
        {
            groundAltitude = System.Math.Max(0d, body.TerrainAltitude(latitude, longitude, false));
            groundDrop = (float)System.Math.Max(0d, altitude - groundAltitude);
        }

        private void UpdateAnchor()
        {
            Vector3d center = body.GetWorldSurfacePosition(latitude, longitude, altitude);
            Vector3 up = (Vector3)(center - body.position).normalized;
            transform.SetPositionAndRotation((Vector3)center, Quaternion.FromToRotation(Vector3.up, up));
        }

        private void InitializeVisuals()
        {
            flash = gameObject.AddComponent<Light>();
            flash.type = LightType.Point;
            flash.color = new Color(1f, 0.94f, 0.80f);
            flash.range = Mathf.Min(12000f, visualRadius);
            flash.shadows = LightShadows.None;

            if (showLensFlare)
                flare = new SundialLensFlare(!inAtmosphere);

            if (inAtmosphere)
                InitializeFireballCore();

            Shader shader = FindShader(ShaderNames);
            if (shader == null)
            {
                Debug.LogWarning("[ProjectSundial] No usable transparency shader found; smoke and shock fronts are unavailable.");
                return;
            }

            if (!inAtmosphere)
            {
                // Additive blending makes the flash, rings and streaks glow; fall back to plain alpha.
                Shader additive = FindShader(AdditiveShaderNames) ?? shader;
                burstMaterial = new Material(additive) { mainTexture = SundialBurstQuads.SharedAtlas() };
                burst = new SundialBurstQuads(transform, burstMaterial, BurstQuadCapacity);
                plasma = new SundialPlasmaShell(transform, burstMaterial, SundialBurstQuads.SolidUv);
                spaceExtras = new SundialSpaceExtras(detail);
                InitializeDistribution(VacuumParticles);

                // The streak directions never change, so work them out once.
                streakDirections = new Vector3[VacuumParticles];
                for (int i = 0; i < VacuumParticles; i++)
                    streakDirections[i] = SphereDirection(distribution[i]);
                return;
            }

            cloudMaterial = new Material(shader) { mainTexture = Texture2D.whiteTexture };
            haze = new SundialHeatHaze(transform, cloudMaterial);
            var waveNode = new GameObject("Sundial shock wave light");
            waveNode.transform.SetParent(transform, false);
            waveLight = waveNode.AddComponent<Light>();
            waveLight.type = LightType.Point;
            waveLight.shadows = LightShadows.None;
            waveLight.enabled = false;
            if (airburst > 0.05f)
            {
                condensation = new SundialPlasmaShell(transform, cloudMaterial, new Vector2(0.5f, 0.5f));
                airShock = new SundialPlasmaShell(transform, cloudMaterial, new Vector2(0.5f, 0.5f));
            }
            glowMaterial = new Material(shader) { mainTexture = SharedGlowTexture() };
            glow = new SundialFireballGlow(transform, glowMaterial, FirePuffs);
            InitializeCloud();
            // The blast wave is a sphere; the ring on the ground is where it meets the terrain below,
            // and is left out when the ground is beyond its reach.
            shockRange = visualRadius * ShockRangeScale;
            groundRing = groundDrop < shockRange * 0.9f;
            shockFront = new SundialShockFront(transform, cloudMaterial, body.Radius + groundAltitude, shockRange, groundDrop);

            // Extra effects: glowing crater and ejecta, dust skirt, Mach stem and the like.
            Shader extraAdditive = FindShader(AdditiveShaderNames) ?? shader;
            Texture2D atlas = SundialBurstQuads.SharedAtlas();
            burstMaterial = new Material(extraAdditive) { mainTexture = atlas };
            extraDustMaterial = new Material(shader) { mainTexture = atlas };
            airExtras = new SundialAirExtras(transform, burstMaterial, extraDustMaterial, cloudMaterial, shockFront,
                shockRange, fireballRadius, visualRadius, groundDrop, airburst, detail, body, latitude, longitude);
        }

        private void InitializeFireballCore()
        {
            Shader shader = Shader.Find("Unlit/Texture");
            if (shader == null || !shader.isSupported)
                shader = Shader.Find("KSP/Unlit");
            if (shader == null || !shader.isSupported)
                shader = Shader.Find("Unlit/Color");
            if (shader == null || !shader.isSupported)
            {
                Debug.LogWarning("[ProjectSundial] No usable unlit shader found for the fireball core.");
                return;
            }

            fireballMaterial = new Material(shader);
            if (fireballMaterial.HasProperty("_MainTex"))
            {
                fireballTexture = CreateFireballTexture();
                fireballMaterial.SetTexture("_MainTex", fireballTexture);
            }
            else if (fireballMaterial.HasProperty("_Color"))
            {
                fireballMaterial.SetColor("_Color", new Color(1f, 0.93f, 0.68f));
            }

            GameObject core = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            core.name = "Luminous fireball";
            core.transform.SetParent(transform, false);
            Collider collider = core.GetComponent<Collider>();
            if (collider != null)
            {
                collider.enabled = false;
                Destroy(collider);
            }

            MeshRenderer renderer = core.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = fireballMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            fireballCore = core.transform;
            fireballMesh = core.GetComponent<MeshFilter>().mesh;
            fireballMesh.MarkDynamic();
            fireballSphere = fireballMesh.vertices;
            fireballVertices = new Vector3[fireballSphere.Length];
        }

        private Texture2D CreateFireballTexture()
        {
            const int width = 192;
            const int height = 96;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            fireballMottle = new float[width * height];
            fireballPixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                float phi = Mathf.PI * y / (height - 1f);
                float ring = Mathf.Sin(phi);
                float sy = Mathf.Cos(phi);
                for (int x = 0; x < width; x++)
                {
                    float theta = 2f * Mathf.PI * x / (width - 1f);
                    float sx = ring * Mathf.Cos(theta);
                    float sz = ring * Mathf.Sin(theta);
                    float coarse = Mathf.PerlinNoise(5f + 3.9f * (sx + 0.4f * sy), 5f + 3.9f * sz);
                    float detail = Mathf.PerlinNoise(13f + 16f * sz, 13f + 16f * (sy + 0.3f * sx));

                    // Bright veins along the noise zero-crossings give the cellular, convecting surface.
                    float vein = 1f - Mathf.Abs(2f * coarse - 1f);
                    vein = vein * vein * vein;
                    fireballMottle[y * width + x] = Mathf.Clamp01(0.45f * coarse + 0.20f * detail + 0.45f * vein);
                }
            }
            texture.wrapModeU = TextureWrapMode.Repeat;
            texture.wrapModeV = TextureWrapMode.Clamp;
            return texture;
        }

        private void AnimateFireballSurface(float cooling, float handoff)
        {
            // Reshaped every frame so the surface moves smoothly; the colours below update less often.
            for (int i = 0; i < fireballSphere.Length; i++)
            {
                Vector3 vertex = fireballSphere[i];
                float variation = FireballSurfaceScale(vertex, age, handoff);
                fireballVertices[i] = vertex * variation;
            }
            fireballMesh.vertices = fireballVertices;
            fireballMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1.6f);

            int step = Mathf.FloorToInt(age * 12f);
            if (step == fireballColorStep)
                return;
            fireballColorStep = step;

            Color edge = Color.Lerp(new Color(1f, 0.78f, 0.40f), new Color(0.93f, 0.50f, 0.16f), cooling);
            Color hottest = Color.Lerp(new Color(1f, 0.99f, 0.93f), new Color(1f, 0.88f, 0.55f), cooling);
            if (fireballTexture == null)
            {
                if (fireballMaterial.HasProperty("_Color"))
                    fireballMaterial.SetColor("_Color", hottest);
                return;
            }

            // The colour depends only on brightness, so look it up in a 256-entry gradient.
            for (int g = 0; g < fireballGradient.Length; g++)
                fireballGradient[g] = Color.Lerp(edge, hottest, g / 255f);
            float baseBrightness = Mathf.Lerp(0.88f, 0.38f, cooling);
            float contrast = Mathf.Lerp(0.75f, 1.44f, cooling);
            for (int i = 0; i < fireballPixels.Length; i++)
            {
                float brightness = Mathf.Clamp01(baseBrightness + (fireballMottle[i] - 0.48f) * contrast);
                fireballPixels[i] = fireballGradient[(int)(brightness * 255f + 0.5f)];
            }
            fireballTexture.SetPixels32(fireballPixels);
            fireballTexture.Apply(false, false);
        }

        private static float FireballSurfaceScale(Vector3 vertex, float time, float handoff)
        {
            float phase = time * 1.35f + vertex.y * 4f;
            float broad = Mathf.Sin(vertex.x * 13f + vertex.z * 7f - phase)
                * Mathf.Cos(vertex.y * 11f - vertex.z * 9f + phase * 0.83f);
            float small = Mathf.Sin(vertex.x * 29f - vertex.y * 24f + vertex.z * 17f + phase * 1.22f);
            float swell = Mathf.Clamp01(time / 2f) * (1f - handoff * 0.31f);
            return 1f + (0.095f * broad + 0.038f * small) * swell;
        }

        private float FireballCooling()
        {
            return Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 2.5f) / (CloudHandoffEnd - 2.5f)));
        }

        private float FireballCenterHeight(float radius, float capCenter, float handoff)
        {
            float lift = Mathf.SmoothStep(0.06f, 0.30f, Mathf.Clamp01(age / FireballPeakTime));
            // In an airburst the ball stays centred on the burst instead of lifting off the ground.
            return Mathf.Lerp(radius * lift * (1f - 0.7f * airburst), capCenter, handoff);
        }

        private void RenderFireballCore()
        {
            if (fireballCore == null || !fireballCore.gameObject.activeSelf)
                return;
            if (age >= CloudHandoffEnd)
            {
                fireballCore.gameObject.SetActive(false);
                return;
            }

            float radius = FireballVisualRadius();
            float handoff = FireballToCloudBlend();
            CloudCap cap = GetCloudCap();
            float rise = FireballCenterHeight(radius, cap.CenterHeight, handoff);
            float collapse = Mathf.SmoothStep(1f, 0f, Mathf.Clamp01((age - 12f) / (CloudHandoffEnd - 12f)));
            float width = Mathf.Lerp(1.80f * radius, 1.40f * cap.Radius, handoff) * collapse;
            float height = Mathf.Lerp(1.80f * radius, 0.54f * cap.Radius, handoff) * collapse;
            fireballCore.localPosition = Vector3.up * rise;
            fireballCore.localScale = new Vector3(width, height, width);
            if (fireballTexture != null)
            {
                // Slide the texture around the ball every frame, so the colours keep moving smoothly
                // between the (less frequent) texture updates.
                fireballMaterial.mainTextureOffset = new Vector2(age * 0.012f, 0f);
            }
            // The map view does not show the ball, so its surface is left as it is there.
            if (!MapView.MapIsEnabled)
                AnimateFireballSurface(FireballCooling(), handoff);
        }

        private float FireballToCloudBlend()
        {
            return Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(
                (age - CloudHandoffStart) / (CloudHandoffEnd - CloudHandoffStart)));
        }

        private struct CloudCap
        {
            public float Top;
            public float Radius;
            public float Depth;
            public float CenterHeight => Top - Depth * 0.5f;
        }

        private CloudCap GetCloudCap()
        {
            float growth = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 7f) / CloudGrowthTime));
            float top = Mathf.Lerp(Mathf.Min(EarlyCloudTop, cloudTopRise), cloudTopRise, growth);

            // A broad, flat mushroom: the cap ends up wider than the cloud is tall.
            float radius = Mathf.Min(Mathf.Lerp(EarlyCapRadius, cloudTopRise * CapRadiusRatio, growth), top * CapRadiusRatio);
            float depth = Mathf.Min(radius * 0.55f, top * 0.5f);
            return new CloudCap { Top = top, Radius = radius, Depth = depth };
        }

        // Only a burst in the atmosphere has a fireball.
        private float FireballVisualRadius()
        {
            float expansion = 1f - Mathf.Pow(1f - Mathf.Clamp01(age / FireballPeakTime), 2.4f);
            return Mathf.Lerp(fireballRadius * 0.015f, fireballRadius, expansion);
        }

        private static Shader FindShader(string[] names)
        {
            foreach (string name in names)
            {
                Shader shader = Shader.Find(name);
                if (shader != null && shader.isSupported)
                    return shader;
            }

            return null;
        }

        private void InitializeCloud()
        {
            // Room for the ring of an airburst as well as the mushroom, so a burst between the two can show both.
            int capacity = FirePuffs + ColumnPuffs + CapPuffs + CrownPuffs + UndersidePuffs + DustPuffs + CapPuffs + CrownPuffs;
            cloud = new SundialCloudMesh(transform, cloudMaterial, capacity - FirePuffs, detail);
            InitializeDistribution(capacity);
        }

        private void InitializeDistribution(int capacity)
        {
            distribution = new Vector4[capacity];
            var random = new System.Random(1954);
            for (int i = 0; i < capacity; i++)
            {
                float angle = (float)random.NextDouble() * 2f * Mathf.PI;
                distribution[i] = new Vector4(
                    Mathf.Cos(angle), (float)random.NextDouble(),
                    Mathf.Sin(angle), (float)random.NextDouble());
            }
        }

        // The glow texture is the same for every burst, so it is made once and kept.
        private static Texture2D sharedGlowTexture;

        private static Texture2D SharedGlowTexture()
        {
            if (sharedGlowTexture == null)
                sharedGlowTexture = CreateGlowTexture();
            return sharedGlowTexture;
        }

        private static Texture2D CreateGlowTexture()
        {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var colors = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    float v = (y + 0.5f) / size;
                    float distance = 2f * Vector2.Distance(new Vector2(u, v), new Vector2(0.5f, 0.5f));
                    float noise = 0.58f * Mathf.PerlinNoise(9f * u, 9f * v)
                        + 0.42f * Mathf.PerlinNoise(21f * u + 5f, 21f * v);
                    float alpha = Mathf.Clamp01((1f - distance) * 3.2f)
                        * Mathf.Lerp(0.35f, 0.94f, 1f - distance) * (0.35f + 0.65f * noise);
                    byte shade = (byte)Mathf.Lerp(151f, 255f, noise);
                    colors[y * size + x] = new Color32(shade, shade, shade, (byte)(255f * alpha));
                }
            }

            texture.SetPixels32(colors);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.Apply(false, true);
            return texture;
        }

        private void LateUpdate()
        {
            age += Time.deltaTime;
            float duration = inAtmosphere ? AtmosphereDuration : VacuumLife;
            if (body == null || age >= duration)
            {
                Destroy(gameObject);
                return;
            }

            // Use geographic coordinates so KSP floating-origin shifts do not move the blast site.
            UpdateAnchor();
            RenderFrame();
        }

        private void RenderFrame()
        {
            if (flash == null)
                return;

            float glare = 1f - Mathf.Clamp01(age / (inAtmosphere ? 1.4f : 0.9f));
            flash.intensity = (inAtmosphere ? 9f : 14f) * glare * glare;
            flash.enabled = glare > 0f;

            RenderFireballCore();
            UpdateAmbientFlash();

            var flightCamera = FlightCamera.fetch;
            Camera camera = flightCamera != null ? flightCamera.mainCamera : Camera.main;
            Vector3 eye = camera != null ? transform.InverseTransformPoint(camera.transform.position) : Vector3.back * visualRadius;
            var manager = CameraManager.Instance;
            bool flightView = camera != null && manager != null && manager.currentCameraMode == CameraManager.CameraMode.Flight;
            UpdateFlashVeil(eye, flightView);
            if (flare != null)
                flare.Update(camera, transform.position, inAtmosphere ? null : body, age, flightView);

            Vector3 right = camera != null ? transform.InverseTransformDirection(camera.transform.right) : Vector3.right;
            Vector3 up = camera != null ? transform.InverseTransformDirection(camera.transform.up) : Vector3.up;
            if (!inAtmosphere)
            {
                if (burst != null && !MapView.MapIsEnabled)
                    RenderVacuumBurst(eye, right, up);
                // Only with the flash itself, not on coming back from the map long afterwards.
                if (flightView && !shaken && age < 1f)
                    JoltCamera(eye);
                return;
            }

            if (glow == null)
                return;

            if (sound != null)
                sound.Update(age, transform);

            // The map view does not show the effect, so none of its meshes need updating there.
            if (MapView.MapIsEnabled)
            {
                if (waveLight != null)
                    waveLight.enabled = false;
                return;
            }

            glow.Draw(RenderFireball(), eye, right, up);
            // Culling by the camera's view only makes sense in the normal flight camera (not IVA or map).
            cloud.Draw(RenderAtmosphericCloud(0), eye, LocalSunDirection(), flightView ? camera : null);
            shockFront.Draw(groundRing ? age : -1f, eye, flightView);
            UpdateHaze(eye);
            UpdateWaveLight(eye);
            UpdateCondensation(eye);
            UpdateAirShock(eye);
            if (!groundRing && flightView && !shaken)
                ShakeAsAirShockPasses(eye);
            if (airExtras != null)
            {
                CloudCap extraCap = GetCloudCap();
                airExtras.Draw(age, eye, right, up, extraCap.Top, extraCap.Radius, extraCap.Depth, MushroomStrength());
            }
        }

        // The blast wave in the air: a faint, pale sphere that races out from the burst on the same
        // timing as the wave on the ground, thinning as it spreads.
        private void UpdateAirShock(Vector3 eye)
        {
            if (airShock == null)
                return;

            float progress = Mathf.Clamp01(age / SundialShockFront.Duration);
            float radius = Mathf.Max(fireballRadius * 1.1f, shockRange * Mathf.Pow(progress, SundialShockFront.Exponent));
            float alpha = 0.34f * airburst * Mathf.Clamp01(age * 2f)
                * (1f - Mathf.SmoothStep(0.04f, 0.75f, progress));
            airShock.Draw(radius, alpha, eye, age, new Color(0.84f, 0.90f, 1f), new Color(1f, 1f, 1f));
        }

        // Normally the ground ring shakes the camera as it passes. A burst too high for the ground
        // to be within reach has no ring, so shake when the wave in the air crosses the camera.
        private void ShakeAsAirShockPasses(Vector3 eye)
        {
            float distance = eye.magnitude;
            float now = shockRange * Mathf.Pow(Mathf.Clamp01(age / SundialShockFront.Duration), SundialShockFront.Exponent);
            float before = shockRange * Mathf.Pow(
                Mathf.Clamp01((age - Time.deltaTime) / SundialShockFront.Duration), SundialShockFront.Exponent);
            if (distance <= before || distance > now)
                return;

            shaken = true;
            SundialShockShake.Play(Mathf.Lerp(0.92f, 0.38f, distance / shockRange));
        }

        // A pale shell of water vapour that swells around an airburst as the blast wave cools the air,
        // then thins out. A burst on the ground has none.
        private void UpdateCondensation(Vector3 eye)
        {
            if (condensation == null)
                return;

            float grow = 1f - Mathf.Pow(1f - Mathf.Clamp01(age / 12f), 2.2f);
            float radius = fireballRadius * Mathf.Lerp(0.9f, 2.6f, grow);
            float alpha = 0.55f * airburst * Mathf.Clamp01(age / 0.3f)
                * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 6f) / 26f)));
            condensation.Draw(radius, alpha, eye, age, new Color(0.93f, 0.95f, 1f), new Color(1f, 0.97f, 0.90f));
        }

        // A shimmering shell of hot air that follows the fireball and fades as it cools.
        private void UpdateHaze(Vector3 eye)
        {
            if (haze == null)
                return;

            if (fireballCore == null || !fireballCore.gameObject.activeSelf)
            {
                haze.Draw(Vector3.zero, 0f, 0f, eye, age);
                return;
            }

            float alpha = 0.34f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 0.3f) / 1.5f))
                * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 4f) / 9f)));
            haze.Draw(fireballCore.localPosition, fireballCore.localScale.x * 0.5f * 1.22f, alpha, eye, age);
        }

        // A warm light that rides on the crest of the shock front, nearest the viewer, so the
        // ground and parts around the wave catch the glow as it passes.
        private void UpdateWaveLight(Vector3 eye)
        {
            if (waveLight == null || shockFront == null)
                return;

            Vector3 position;
            float width;
            float strength;
            if (!shockFront.TryGetCrest(eye, out position, out width, out strength))
            {
                waveLight.enabled = false;
                return;
            }

            waveLight.transform.localPosition = position;
            waveLight.range = Mathf.Max(1500f, width * 2.8f);
            waveLight.intensity = 2.4f * strength;
            waveLight.color = Color.Lerp(new Color(1f, 0.74f, 0.46f), new Color(1f, 0.90f, 0.78f),
                Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(age / 40f)));
            waveLight.enabled = true;
        }

        // How strongly the opening flash lights the whole sky: quick to rise, slow to fade.
        private float SkyPulse()
        {
            float fall = inAtmosphere ? 3.6f : 2.2f;
            return Mathf.Clamp01(age / 0.08f)
                * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 0.15f) / fall)));
        }

        // Briefly lifts the scene's ambient light toward the flash colour, then puts it back.
        private void UpdateAmbientFlash()
        {
            float pulse = SkyPulse();
            if (pulse <= 0.01f)
            {
                RestoreAmbient();
                return;
            }

            if (RenderSettings.ambientMode != UnityEngine.Rendering.AmbientMode.Flat)
                return;

            if (ambientOwner == null)
            {
                ambientOwner = this;
                ambientBefore = RenderSettings.ambientLight;
            }
            else if (ambientOwner != this)
            {
                return;
            }

            Color flashColor = inAtmosphere ? new Color(1f, 0.90f, 0.72f) : new Color(0.80f, 0.88f, 1f);
            RenderSettings.ambientLight = Color.Lerp(ambientBefore, flashColor, 0.5f * pulse);
        }

        private void RestoreAmbient()
        {
            if (ambientOwner != this)
                return;

            RenderSettings.ambientLight = ambientBefore;
            ambientOwner = null;
        }

        // There is no air to carry a shock wave, so this is only a brief jolt from the flash,
        // strongest for a camera close to the burst.
        private void JoltCamera(Vector3 eye)
        {
            shaken = true;
            float closeness = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(eye.magnitude / (visualRadius * VacuumSizeScale * 3f)));
            SundialShockShake.Play(0.85f * closeness, 1.2f, 2.8f);
        }

        private Vector3 LocalSunDirection()
        {
            Vector3 fallback = new Vector3(0.6f, 0.65f, 0.3f).normalized;
            if (FlightGlobals.Bodies == null || FlightGlobals.Bodies.Count == 0 || FlightGlobals.Bodies[0] == null)
                return fallback;

            Vector3d toSun = FlightGlobals.Bodies[0].position - (Vector3d)transform.position;
            if (toSun.sqrMagnitude < 1d)
                return fallback;

            return transform.InverseTransformDirection((Vector3)toSun.normalized).normalized;
        }

        // The opening flash washes out the screen for a viewer close to the burst.
        private void UpdateFlashVeil(Vector3 eye, bool flightView)
        {
            if (!flightView)
            {
                veilAlpha = 0f;
                return;
            }

            float reach = Mathf.Max(1000f, fireballRadius * 1.5f);
            float proximity = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(eye.magnitude / reach));
            float rise = inAtmosphere ? 0.08f : 0.04f;
            float fall = inAtmosphere ? 1.6f : 0.5f;
            float pulse = Mathf.Clamp01(age / rise)
                * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 0.15f) / fall)));
            float close = (inAtmosphere ? 0.9f : 0.8f) * proximity * pulse;

            // Everyone in flight view sees a faint tint across the sky, however far away.
            float sky = (inAtmosphere ? 0.22f : 0.10f) * SkyPulse();
            veilAlpha = Mathf.Max(close, sky);

            // A flash in space leaves a lingering blue-white afterglow while the eye recovers.
            if (!inAtmosphere)
            {
                float wide = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(eye.magnitude / (visualRadius * VacuumSizeScale * 6f)));
                float afterglow = 0.30f * wide * Mathf.Clamp01(age / 0.1f)
                    * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 0.4f) / 7f)));
                veilAlpha = Mathf.Max(veilAlpha, afterglow);
            }
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint)
                return;

            if (veilAlpha > 0.01f)
            {
                Color previous = GUI.color;
                GUI.depth = -1000;
                GUI.color = inAtmosphere
                    ? new Color(1f, 0.97f, 0.88f, veilAlpha)
                    : new Color(0.88f, 0.93f, 1f, veilAlpha);
                GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
                GUI.color = previous;
            }

            if (flare != null)
                flare.Draw();
        }

        private static Vector3 SphereDirection(Vector4 puff)
        {
            float y = 2f * puff.y - 1f;
            float ring = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
            return new Vector3(puff.x * ring, y, puff.z * ring);
        }

        private void RenderVacuumBurst(Vector3 eye, Vector3 right, Vector3 up)
        {
            // Keep the burst readable from far away: its size never drops below a fixed
            // fraction of the view distance.
            float eyeDistance = Mathf.Max(1f, eye.magnitude);
            float burstRadius = visualRadius * VacuumSizeScale;
            float shellRadius = Mathf.Max(burstRadius * 0.55f, Mathf.Min(eyeDistance * 0.13f, burstRadius * 6f));
            float t = age;

            burst.Begin();

            // Light thrown onto the air and ground under the burst.
            if (lightsAtmosphere)
            {
                float lit = Mathf.Clamp01(t / 0.25f) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - 0.5f) / 8f)));
                Color glowOnGround = Color.Lerp(new Color(0.60f, 0.76f, 1f), new Color(0.78f, 0.62f, 1f), Mathf.Clamp01(t / 5f));
                glowOnGround.a = 0.38f * lit;
                burst.Flat(Vector3.down * groundDrop, shellRadius * 3.2f, SundialBurstQuads.GlowRegion, glowOnGround);
            }

            // Wide, soft bloom around the burst.
            float bloomFade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / 2.8f));
            Color bloom = Color.Lerp(new Color(0.80f, 0.90f, 1f), new Color(0.72f, 0.60f, 1f), Mathf.Clamp01(t / VacuumRingTime));
            bloom.a = 0.55f * bloomFade * Mathf.Clamp01(t / 0.05f);
            burst.Billboard(Vector3.zero, shellRadius * (0.9f + 0.9f * Mathf.Clamp01(t / 2.5f)),
                SundialBurstQuads.GlowRegion, bloom, right, up);

            // Hot core: a white flash that warms and shrinks as it dies.
            float coreAge = Mathf.Clamp01(t / 1.5f);
            Color core = Color.Lerp(Color.white, new Color(1f, 0.90f, 0.72f), coreAge);
            core.a = (1f - coreAge) * (1f - coreAge) * Mathf.Clamp01(t / 0.03f);
            burst.Billboard(Vector3.zero, Mathf.Max(60f, shellRadius * 0.55f * (1f - 0.5f * coreAge)),
                SundialBurstQuads.GlowRegion, core, right, up);

            // Main shock ring: blue-white at first, fading toward violet.
            float ringProgress = Mathf.Clamp01(t / VacuumRingTime);
            float ringRadius = shellRadius * VacuumRingReach * (1f - Mathf.Pow(1f - ringProgress, 2.4f));
            Color ring = Color.Lerp(new Color(0.78f, 0.88f, 1f), new Color(0.80f, 0.58f, 1f), Mathf.Clamp01(t / 14f));
            ring.a = 0.95f * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - 2f) / 30f))) * Mathf.Clamp01(t / 0.05f);
            if (plasma != null)
            {
                // The shell rides the main ring: blue-white and hot at first, cooling toward violet.
                float shellCool = Mathf.Clamp01(t / 14f);
                float shellAlpha = 0.60f * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - 1f) / 22f))) * Mathf.Clamp01(t / 0.05f);
                Color shellBody = Color.Lerp(new Color(0.55f, 0.72f, 1f), new Color(0.50f, 0.30f, 0.90f), shellCool);
                Color shellRim = Color.Lerp(new Color(1f, 0.86f, 0.62f), new Color(0.85f, 0.70f, 1f), shellCool);
                plasma.Draw(ringRadius, shellAlpha, eye, t, shellBody, shellRim);
            }

            if (ringRadius > 1f)
                burst.Billboard(Vector3.zero, ringRadius / SundialBurstQuads.RingPeak,
                    SundialBurstQuads.RingRegion, ring, right, up);

            // A fainter second ring trails the first.
            float lag = t - 0.4f;
            if (lag > 0f)
            {
                float lagProgress = Mathf.Clamp01(lag / VacuumSecondRingTime);
                float lagRadius = shellRadius * VacuumRingReach * 0.78f * (1f - Mathf.Pow(1f - lagProgress, 2.4f));
                Color second = new Color(0.82f, 0.62f, 1f);
                second.a = 0.45f * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((lag - 1f) / 26f)));
                if (lagRadius > 1f)
                    burst.Billboard(Vector3.zero, lagRadius / SundialBurstQuads.RingPeak,
                        SundialBurstQuads.RingRegion, second, right, up);
            }

            // Debris streaks: white-hot fragments flying straight out, cooling to dark red.
            float streakWidth = Mathf.Max(shellRadius * 0.012f, eyeDistance * 0.0012f);
            for (int i = 0; i < VacuumStreaks; i++)
            {
                Vector4 puff = distribution[i];
                float reach = shellRadius * (0.35f + 0.60f * puff.w);
                float life = Mathf.Clamp01(t / (10f + 4f * puff.y));
                float travel = 1f - Mathf.Pow(1f - Mathf.Clamp01(t / (12f + 6f * puff.y)), 2.4f);
                float headDistance = reach * travel;
                if (headDistance < 1f)
                    continue;

                float length = reach * (0.04f + 0.24f * Mathf.Sqrt(1f - travel));
                Vector3 direction = streakDirections[i];
                Vector3 head = direction * headDistance;
                Vector3 tail = direction * Mathf.Max(0f, headDistance - length);
                Color heat = Color.Lerp(new Color(1f, 0.97f, 0.88f), new Color(1f, 0.55f, 0.18f), Mathf.Clamp01(life * 2f));
                heat = Color.Lerp(heat, new Color(0.55f, 0.14f, 0.08f), Mathf.Clamp01(life * 2f - 1f));
                heat.a = 0.9f * (1f - Mathf.SmoothStep(0.55f, 1f, life)) * Mathf.Clamp01(t / 0.08f);
                burst.Streak(tail, head, streakWidth * (0.7f + 0.6f * puff.y), eye, heat);
            }

            // A few thin, warm wisps linger where the payload was vaporised.
            float wispFade = Mathf.Clamp01((t - 0.3f) / 1.5f)
                * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - 6f) / (VacuumDuration - 6f))));
            for (int i = 0; i < VacuumWisps; i++)
            {
                Vector4 puff = distribution[VacuumStreaks + i];
                float spread = 1f - Mathf.Pow(1f - Mathf.Clamp01(t / VacuumDuration), 2f);
                Vector3 position = streakDirections[VacuumStreaks + i] * (shellRadius * 0.24f * (0.3f + 0.7f * puff.w) * spread);
                Color wisp = Color.Lerp(new Color(1f, 0.62f, 0.30f), new Color(0.55f, 0.28f, 0.22f), Mathf.Clamp01(t / 9f));
                wisp.a = 0.13f * wispFade;
                burst.Billboard(position, shellRadius * (0.10f + 0.08f * puff.y) * (0.6f + 0.8f * spread),
                    SundialBurstQuads.GlowRegion, wisp, right, up);
            }

            if (spaceExtras != null)
                spaceExtras.Draw(burst, t, shellRadius, ringRadius, eyeDistance, eye, right, up);

            burst.End();
        }

        private int RenderFireball()
        {
            if (age >= CloudHandoffEnd)
                return 0;

            float radius = FireballVisualRadius();
            float handoff = FireballToCloudBlend();
            CloudCap cap = GetCloudCap();
            Vector3 center = Vector3.up * FireballCenterHeight(radius, cap.CenterHeight, handoff);
            float heat = FireballCooling();
            float horizontal = Mathf.Lerp(radius, cap.Radius * 0.93f, handoff);
            float vertical = Mathf.Lerp(radius, cap.Radius * 0.36f, handoff);
            float fade = 1f - handoff;

            // The halo gathers into the same volume as the growing smoke cap.
            var outerGlow = Color.Lerp(new Color(1f, 0.92f, 0.69f), new Color(0.95f, 0.60f, 0.28f), heat);
            outerGlow.a = fade * 0.92f;
            glow.SetFlare(0, center, 2f * Mathf.Sqrt(horizontal * vertical), outerGlow, 0f);

            Color color = Color.Lerp(new Color(1f, 0.99f, 0.91f), new Color(0.95f, 0.66f, 0.34f), heat);
            color.a = fade;
            for (int i = 1; i < FirePuffs; i++)
            {
                Vector4 puff = distribution[i];
                float spread = horizontal * puff.w * 0.53f;
                float rotation = age * (0.37f + 0.14f * puff.w);
                float sine = Mathf.Sin(rotation);
                float cosine = Mathf.Cos(rotation);
                float drift = 1f + 0.16f * Mathf.Sin(age * 1.15f + puff.y * Mathf.PI * 2f);
                var offset = new Vector3((puff.x * cosine - puff.z * sine) * spread * drift,
                    (puff.y - 0.5f) * vertical * 0.6f,
                    (puff.x * sine + puff.z * cosine) * spread * drift);
                glow.SetFlare(i, center + offset, vertical * (0.36f + 0.35f * puff.y), color, puff.w * 360f);
            }

            return FirePuffs;
        }

        // The cloud of an airburst: no stem and no flat cap, but a thick ring of smoke, a vortex ring,
        // that rolls (up through the middle, out across the top, down the outside) while it rises and
        // widens. It glows hot orange at first, then goes dark and dirty, then pale.
        private int RenderAirburstCloud(int count, float weight)
        {
            float density = weight * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 4f) / 8f))
                * (1f - Mathf.Clamp01((age - CloudFadeStart) / (CloudLife - CloudFadeStart)));
            if (density <= 0f)
                return count;

            CloudCap cap = GetCloudCap();
            float flowTime = Mathf.Max(0f, age - 5f);
            float spread = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - CloudHandoffEnd) / (CloudGrowthTime * 0.7f)));
            float majorRadius = cap.Radius * (0.60f + 0.22f * spread);
            float minorRadius = cap.Radius * (0.25f - 0.04f * spread);
            float centerHeight = cap.CenterHeight;
            float heat = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 6f) / 34f));
            var dark = new Color(0.40f, 0.31f, 0.28f);
            var light = new Color(0.88f, 0.78f, 0.70f);
            var pale = new Color(0.96f, 0.93f, 0.90f);

            int total = CapPuffs + CrownPuffs;
            for (int i = 0; i < total; i++)
            {
                Vector4 puff = distribution[FirePuffs + ColumnPuffs + i];
                float azimuth = Mathf.Atan2(puff.z, puff.x) + flowTime * (0.020f + 0.020f * puff.y);
                float roll = puff.y * 2f * Mathf.PI - flowTime * (0.30f + 0.10f * puff.w);
                float lobe = 1f + 0.07f * Mathf.Sin(azimuth * 5f + flowTime * 0.15f);
                float tube = minorRadius * (0.55f + 0.45f * Mathf.Sqrt(puff.w));
                float cosRoll = Mathf.Cos(roll);
                float sinRoll = Mathf.Sin(roll);
                float ring = (majorRadius + tube * cosRoll) * lobe;
                var position = new Vector3(Mathf.Cos(azimuth) * ring,
                    centerHeight + tube * sinRoll * 0.85f, Mathf.Sin(azimuth) * ring);

                // Lit and pale on top, dark on the inside and below.
                float top = Mathf.Clamp01(0.5f + 0.5f * sinRoll);
                Color color = Color.Lerp(dark, light, 0.25f + 0.55f * top);
                color = Color.Lerp(color, pale, (1f - heat) * 0.4f);
                color.a = density * (0.78f + 0.20f * puff.w);
                float size = minorRadius * (0.42f + 0.30f * puff.w);
                WritePuff(count++, position, size, color, puff.w * 360f + flowTime * 12f,
                    heat * (0.35f + 0.60f * puff.y), Mathf.Clamp01(-sinRoll) * 0.6f);
            }

            return count;
        }

        private int RenderAtmosphericCloud(int count)
        {
            // Between a ground burst and an airburst the two clouds blend: the ring fades in as the
            // mushroom fades out, so there is no sudden jump from one to the other.
            float ringBlend = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((airburst - 0.25f) / 0.5f));
            if (ringBlend > 0.01f)
                count = RenderAirburstCloud(count, ringBlend);
            if (ringBlend > 0.99f)
                return count;

            float density = (1f - ringBlend) * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - 8f) / 10f))
                * (1f - Mathf.Clamp01((age - CloudFadeStart) / (CloudLife - CloudFadeStart)));
            if (density <= 0f)
                return count;

            CloudCap cap = GetCloudCap();
            float top = cap.Top;
            float capRadius = cap.Radius;
            float capDepth = cap.Depth;
            float capBase = top - capDepth;
            float flowTime = Mathf.Max(0f, age - 5f);
            float dustDensity = density * (1f - Mathf.Clamp01((age - 20f) / 20f)) * (1f - airburst);
            float outwardSpread = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - CloudHandoffEnd) / (CloudGrowthTime * 0.7f)));
            float emberFade = Mathf.Lerp(1f, 0.55f, Mathf.Clamp01((age - 10f) / 50f));
            var stemAlbedo = new Color(0.62f, 0.40f, 0.30f);
            var stemTop = new Color(0.80f, 0.62f, 0.50f);
            var capAlbedo = new Color(1.00f, 0.98f, 0.94f);
            var undersideAlbedo = new Color(1.00f, 0.86f, 0.68f);

            // The dust on the ground (worked out above) stays; the cloud itself may be handed over.
            density *= MushroomStrength();

            // Dark reddish stem with a flared foot and a collar where it meets the cap. An airburst has
            // no column of dust from the ground, so it has no stem at all: the fireball rises on its own
            // and rolls into an open vortex ring.
            float stemStart = 0f;
            float stemStrength = 1f - airburst;
            float stemThin = 1f;
            for (int i = 0; i < ColumnPuffs && stemStrength > 0.02f; i++)
            {
                Vector4 puff = distribution[FirePuffs + i];
                float level = Mathf.Repeat((i + 0.5f) / ColumnPuffs + flowTime * (0.020f + 0.010f * puff.w), 1f);
                float angle = Mathf.Atan2(puff.z, puff.x) + level * 1.6f + flowTime * 0.10f;
                float foot = (1f - level) * (1f - level);
                foot *= foot * (1f - airburst);
                float collar = level * level * level;
                collar *= collar;
                float profile = 0.15f + 0.15f * foot + 0.07f * collar;
                float spread = capRadius * profile * stemThin * Mathf.Sqrt(puff.w);
                float shear = capRadius * 0.03f * level * (Mathf.Sin(level * 8f - flowTime * 0.30f) + 1f);
                var position = new Vector3(Mathf.Cos(angle) * spread + shear,
                    Mathf.Lerp(stemStart, capBase + capDepth * 0.12f, level), Mathf.Sin(angle) * spread);
                Color color = Color.Lerp(stemAlbedo, stemTop, level * 0.4f);
                color.a = density * stemStrength * (0.80f + 0.15f * Mathf.Sin(level * Mathf.PI));
                float size = capRadius * (0.17f + 0.11f * puff.y + 0.08f * foot);
                WritePuff(count++, position, size, color, puff.w * 360f + flowTime * 8f,
                    emberFade * (0.30f + 0.55f * puff.y), 0f);
            }

            // Rolling rim: a thick torus of cream billows with glowing hot patches between them.
            for (int i = 0; i < CapPuffs; i++)
            {
                Vector4 puff = distribution[FirePuffs + ColumnPuffs + i];
                float azimuth = Mathf.Atan2(puff.z, puff.x) + flowTime * (0.020f + 0.020f * puff.y);
                float roll = puff.y * 2f * Mathf.PI - flowTime * (0.22f + 0.08f * puff.w);
                float lobe = 0.92f + 0.08f * Mathf.Sin(azimuth * 5f + flowTime * 0.15f);
                float cosRoll = Mathf.Cos(roll);
                float sinRoll = Mathf.Sin(roll);
                float tube = 0.55f + 0.45f * puff.w;
                float ringFraction = 0.70f + 0.28f * cosRoll * tube;
                float rim = Mathf.Clamp01((ringFraction - 0.42f) / 0.56f);
                float ring = capRadius * lobe * ringFraction;
                float droop = 0.12f * outwardSpread * rim * rim;
                float size = capDepth * (0.24f + 0.30f * puff.w);
                float height = capBase + capDepth * (0.50f + 0.40f * sinRoll * (0.60f + 0.40f * puff.w) - droop);
                height = Mathf.Min(height, top - size * 0.5f);
                var position = new Vector3(Mathf.Cos(azimuth) * ring, height, Mathf.Sin(azimuth) * ring);
                Color color = capAlbedo;
                color.a = density * (0.82f + 0.15f * puff.w);
                float hot = Mathf.SmoothStep(0.55f, 0.95f, Mathf.Repeat(puff.w * 37.1f + puff.y * 11.7f, 1f));
                WritePuff(count++, position, size, color, puff.w * 360f + flowTime * 15f,
                    emberFade * (0.08f + 0.75f * hot), Mathf.Clamp01(-sinRoll) * 0.75f);
            }

            // Flat-topped crown over the rim.
            float crownDensity = density * Mathf.Clamp01((age - 10f) / 9f) * (1f - 0.9f * airburst);
            float crownRadius = capRadius * (0.62f + 0.22f * outwardSpread);
            for (int i = 0; i < CrownPuffs && crownDensity > 0f; i++)
            {
                Vector4 puff = distribution[FirePuffs + ColumnPuffs + CapPuffs + i];
                float fraction = Mathf.Sqrt(puff.w);
                float angle = Mathf.Atan2(puff.z, puff.x) + flowTime * 0.020f;
                float spread = crownRadius * fraction;
                float size = capDepth * (0.30f + 0.32f * puff.y);
                float height = top - size * 0.5f - capDepth * (0.24f * fraction * fraction + 0.06f * (1f - puff.y));
                var position = new Vector3(Mathf.Cos(angle) * spread, height, Mathf.Sin(angle) * spread);
                Color color = capAlbedo;
                color.a = crownDensity * (0.80f + 0.15f * puff.y);
                float hot = Mathf.SmoothStep(0.60f, 0.95f, Mathf.Repeat(puff.y * 29.3f + puff.w * 7.9f, 1f));
                WritePuff(count++, position, size, color, puff.y * 360f + flowTime * 6f,
                    emberFade * 0.60f * hot, 0f);
            }

            // Bright, warm-lit underside of the cap.
            float underDensity = density * Mathf.Clamp01((age - 14f) / 10f) * (1f - 0.6f * airburst);
            for (int i = 0; i < UndersidePuffs && underDensity > 0f; i++)
            {
                Vector4 puff = distribution[FirePuffs + ColumnPuffs + CapPuffs + CrownPuffs + i];
                float fraction = Mathf.Sqrt(puff.w);
                float angle = Mathf.Atan2(puff.z, puff.x) + flowTime * 0.030f;
                float spread = capRadius * (0.14f + 0.78f * fraction);
                float size = capDepth * (0.20f + 0.22f * puff.y);
                float height = capBase + capDepth * (0.10f + 0.10f * puff.y - 0.05f * fraction
                    + 0.04f * Mathf.Sin(angle * 7f + flowTime * 0.20f));
                var position = new Vector3(Mathf.Cos(angle) * spread, height, Mathf.Sin(angle) * spread);
                Color color = undersideAlbedo;
                color.a = underDensity * (0.80f + 0.15f * puff.w);
                WritePuff(count++, position, size, color, puff.y * 360f + flowTime * 9f,
                    emberFade * (0.35f + 0.25f * puff.w), 0.90f);
            }

            for (int i = 0; i < DustPuffs && dustDensity > 0f; i++)
            {
                Vector4 puff = distribution[FirePuffs + ColumnPuffs + CapPuffs + CrownPuffs + UndersidePuffs + i];
                float spread = capRadius * (0.12f + 0.30f * puff.w);
                float height = capRadius * (0.010f + 0.030f * puff.y) - groundDrop;
                var position = new Vector3(puff.x * spread, height, puff.z * spread);
                var color = new Color(0.52f, 0.42f, 0.34f, dustDensity * (0.35f + 0.30f * puff.w));
                WritePuff(count++, position, capRadius * (0.07f + 0.08f * puff.y), color, puff.y * 360f, 0f, 0f);
            }

            return count;
        }

        private void WritePuff(int index, Vector3 position, float size, Color color, float rotation,
            float glow, float underlight)
        {
            cloud.SetBillow(index, position, size, color, rotation, glow, underlight);
        }

        private void OnDestroy()
        {
            RestoreAmbient();
            if (haze != null)
                haze.Release();
            if (fireballMesh != null)
                Destroy(fireballMesh);
            if (fireballTexture != null)
                Destroy(fireballTexture);
            if (fireballMaterial != null)
                Destroy(fireballMaterial);
            if (cloud != null)
                cloud.Release();
            if (glow != null)
                glow.Release();
            if (burst != null)
                burst.Release();
            if (plasma != null)
                plasma.Release();
            if (condensation != null)
                condensation.Release();
            if (airShock != null)
                airShock.Release();
            if (sound != null)
                sound.Release();
            if (airExtras != null)
                airExtras.Release();
            if (extraDustMaterial != null)
                Destroy(extraDustMaterial);
            if (burstMaterial != null)
                Destroy(burstMaterial);
            if (glowMaterial != null)
                Destroy(glowMaterial);
            if (cloudMaterial != null)
                Destroy(cloudMaterial);
            if (shockFront != null)
                shockFront.Release();
        }
    }
}
