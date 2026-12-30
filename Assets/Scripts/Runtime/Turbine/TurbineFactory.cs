using System;
using System.Collections.Generic;
using UnityEngine;

namespace Vrar.Turbine
{
    /// <summary>
    /// Builds a geared utility-scale turbine with shared meshes and telemetry-driven assemblies.
    ///
    /// Everything is procedural on purpose: the pilot is zero-paid-asset, and a
    /// procedural rig also means the PlayMode tests can assert the structure
    /// without loading a scene or an imported FBX.
    /// </summary>
    public static class TurbineFactory
    {
        public const float HubHeight = 80f;
        public const float RotorRadius = 60f;
        public const float NacelleLength = 12f;
        public const float NacelleWidth = 4f;
        public const float NacelleHeight = 3f;
        public const int BladeCount = 3;

        private static readonly Dictionary<Color, Material> MaterialCache = new Dictionary<Color, Material>();

        /// <summary>
        /// Shared URP material for a flat colour. Cached so tests can assert identity.
        /// </summary>
        /// <param name="color">Base colour.</param>
        /// <param name="smoothness">
        /// Painted steel, not chrome. URP/Lit defaults to 0.5 smoothness, which is a
        /// half-mirror: any face turned away from the sun then shows only a dark
        /// ambient reflection and reads as black, so the tower and nacelle vanish
        /// against the landscape. Structure is matte.
        /// </param>
        public static Material FlatMaterial(Color color, float smoothness = 0.18f)
        {
            if (MaterialCache.TryGetValue(color, out Material cached) && cached != null)
            {
                return cached;
            }

            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                            ?? Shader.Find("Standard")
                            ?? Shader.Find("Sprites/Default");

            Material material = new Material(shader) { name = $"Avatar_{ColorUtility.ToHtmlStringRGB(color)}" };
            SetColor(material, color);
            if (material.HasProperty("_Smoothness"))
            {
                material.SetFloat("_Smoothness", smoothness);
            }

            if (material.HasProperty("_Metallic"))
            {
                material.SetFloat("_Metallic", 0f);
            }
            MaterialCache[color] = material;
            return material;
        }

        public static void SetColor(Material material, Color color)
        {
            if (material == null)
            {
                return;
            }

            if (material.HasProperty("_BaseColor"))
            {
                material.SetColor("_BaseColor", color);
            }

            if (material.HasProperty("_Color"))
            {
                material.SetColor("_Color", color);
            }
        }

        /// <summary>Root object with the turbine rig and every avatar attached.</summary>
        public static TurbineRig Build(string name = "WindTurbineRig")
        {
            return Build(null, Vector3.zero, 0f, null, name);
        }

        /// <summary>
        /// One machine of a fleet: its own id, standing at a position in the site.
        ///
        /// Phase 7 swaps the primitive meshes for imported ones in here and
        /// nowhere else — the call only promises an id, a place to stand and a
        /// yaw, and everything downstream (rig, avatars, beacon, telemetry client)
        /// reads the id back off the returned rig.
        /// </summary>
        /// <param name="turbineId">Machine id used by the service, e.g. "T7".</param>
        /// <param name="position">World position of the tower foot.</param>
        /// <param name="yawDegrees">Yaw of the whole machine, from the site wind direction.</param>
        /// <param name="parent">Site container; null for a scene-root machine.</param>
        /// <param name="name">Root object name, defaulting to the machine id.</param>
        public static TurbineRig Build(
            string turbineId, Vector3 position, float yawDegrees = 0f, Transform parent = null,
            string name = null)
        {
            GameObject root = new GameObject(
                string.IsNullOrEmpty(name) ? (turbineId ?? "WindTurbineRig") : name);

            if (parent != null)
            {
                root.transform.SetParent(parent, false);
            }

            root.transform.position = position;
            root.transform.rotation = Quaternion.Euler(0f, yawDegrees, 0f);

            if (!string.IsNullOrEmpty(turbineId))
            {
                root.AddComponent<TurbineIdentity>().Configure(turbineId);
            }

            Material structure = FlatMaterial(new Color32(230, 235, 235, 255), 0.37f);
            Material dark = FlatMaterial(new Color32(58, 71, 81, 255), 0.28f);
            Material steel = FlatMaterial(new Color32(159, 172, 179, 255), 0.45f);
            Material gearboxPaint = FlatMaterial(new Color32(49, 99, 127, 255), 0.29f);
            Material generatorPaint = FlatMaterial(new Color32(52, 104, 102, 255), 0.31f);
            Material actuatorPaint = FlatMaterial(new Color32(210, 154, 66, 255), 0.38f);

            // --- tower ---------------------------------------------------------
            MeshPart(root.transform, "Tower", TurbineGeometry.Tower, TurbineLivery.Tower, Vector3.zero);
            Material concrete = FlatMaterial(new Color(0.48f, 0.46f, 0.42f), 0.08f);
            Primitive(root.transform, "Foundation collar", PrimitiveType.Cylinder, concrete,
                new Vector3(0f, 0.18f, 0f), new Vector3(8f, 0.18f, 8f));
            Primitive(root.transform, "Service hatch", PrimitiveType.Cube, dark,
                new Vector3(0f, 1.72f, -2.96f), new Vector3(1.05f, 2.35f, 0.12f));
            Primitive(root.transform, "Entry step", PrimitiveType.Cube, concrete,
                new Vector3(0f, 0.24f, -3.25f), new Vector3(1.35f, 0.45f, 0.78f));

            // The tower is solid. A dedicated proxy with no renderer, so the
            // avatar host's vibration cannot shake the thing the player is
            // walking into: the collider stands still while the machine tremors
            // around it. Sized to the tower mesh — radius 3, full hub height.
            var towerCollider = new GameObject("TowerCollider");
            towerCollider.transform.SetParent(root.transform, false);
            towerCollider.transform.localPosition = new Vector3(0f, HubHeight / 2f, 0f);
            var towerCapsule = towerCollider.AddComponent<CapsuleCollider>();
            towerCapsule.direction = 1;
            towerCapsule.radius = 3f;
            towerCapsule.height = HubHeight;

            // A capsule's ends are hemispherical, so a centred one is much
            // narrower than the tower for the first few metres above the ground —
            // exactly where the operator walks. Drop the centre by the radius so
            // the straight section reaches the pad; the extra three metres below
            // it are buried.
            towerCapsule.center = new Vector3(0f, -towerCapsule.radius, 0f);

            // --- nacelle -------------------------------------------------------
            MeshPart(root.transform, "Nacelle", TurbineGeometry.Nacelle, TurbineLivery.Nacelle, Vector3.up * HubHeight);

            var driveTrain = new GameObject("DriveTrain");
            driveTrain.transform.SetParent(root.transform, false);
            driveTrain.transform.localPosition = new Vector3(0f, HubHeight, 0f);
            Transform train = driveTrain.transform;

            // Gearbox and generator sit behind the main bearing, inside the service housing.
            GameObject bearing = Assembly(train, "MainBearing", new Vector3(0f, 0.04f, 3.35f));
            AxialCylinder(bearing.transform, "Bearing housing", dark, 0f, 2.05f, 0.95f);
            AxialCylinder(bearing.transform, "Front flange", steel, 0.48f, 2.35f, 0.16f);
            AxialCylinder(bearing.transform, "Main shaft", steel, 0.52f, 0.96f, 1.85f);
            AddFlangeBolts(bearing.transform, dark, 0.57f, 0.91f);

            GameObject gearbox = Assembly(train, "Gearbox", new Vector3(0f, 0f, 0.55f));
            Primitive(gearbox.transform, "Gear casing", PrimitiveType.Cube, gearboxPaint,
                Vector3.zero, new Vector3(2.75f, 2f, 2.25f));
            AxialCylinder(gearbox.transform, "Input flange", steel, 1.12f, 2.0f, 0.35f);
            AxialCylinder(gearbox.transform, "Output flange", steel, -1.18f, 1.3f, 0.46f);
            AddRibs(gearbox.transform, gearboxPaint, 4, 2.85f, 2.18f, 0.18f, 0.43f);
            AxialCylinder(gearbox.transform, "Input coupling", dark, 1.34f, 0.80f, 0.25f);
            AddFlangeBolts(gearbox.transform, dark, 1.30f, 0.77f);

            GameObject generator = Assembly(train, "Generator", new Vector3(0f, 0f, -3.25f));
            AxialCylinder(generator.transform, "Stator casing", generatorPaint, 0f, 2.24f, 2.45f);
            AxialCylinder(generator.transform, "Front bearing cover", steel, 1.23f, 2.10f, 0.16f);
            AxialCylinder(generator.transform, "Drive coupling", dark, 1.38f, 1.03f, 0.65f);
            AxialCylinder(generator.transform, "Fan cover", steel, -1.29f, 2.38f, 0.40f);
            Primitive(generator.transform, "Terminal box", PrimitiveType.Cube, dark,
                new Vector3(0f, 1.12f, -0.28f), new Vector3(1.12f, 0.43f, 0.84f));
            AddRibs(generator.transform, generatorPaint, 6, 2.38f, 1.52f, 0.12f, 0.31f);
            AddFlangeBolts(generator.transform, dark, 1.32f, 0.89f);

            GameObject pitch = Assembly(train, "PitchSystem", new Vector3(0f, 0f, NacelleLength / 2f + 1.2f));
            AxialCylinder(pitch.transform, "Actuator carrier", dark, 0f, 1.68f, 1.02f);
            for (int i = 0; i < BladeCount; i++)
            {
                float angle = i * (360f / BladeCount);
                Quaternion radial = Quaternion.Euler(0f, 0f, angle);
                GameObject actuator = Primitive(pitch.transform, "Pitch actuator", PrimitiveType.Cylinder, actuatorPaint,
                    radial * new Vector3(0f, 1.03f, 0f), new Vector3(0.57f, 0.42f, 0.57f));
                actuator.transform.localRotation = radial;
            }

            // --- rotor ---------------------------------------------------------
            GameObject rotorObject = new GameObject("Rotor");
            rotorObject.transform.SetParent(train, false);
            rotorObject.transform.localPosition = new Vector3(0f, 0f, NacelleLength / 2f + 1.2f);

            Transform rotor = rotorObject.transform;
            Primitive(rotor, "Hub", PrimitiveType.Sphere, structure,
                Vector3.zero, new Vector3(4.45f, 4.45f, 4.90f));

            // The blade set is its own avatar host so its expression colours the
            // blades only, never the whole machine.
            var bladeSet = new GameObject("BladeSet");
            bladeSet.transform.SetParent(rotor, false);

            var blades = new List<Transform>();
            for (int i = 0; i < BladeCount; i++)
            {
                GameObject blade = MeshPart(bladeSet.transform, $"Blade_{i + 1}", TurbineGeometry.Blade,
                    TurbineLivery.Blade, Vector3.zero);
                blade.transform.localRotation = Quaternion.Euler(0f, 0f, i * (360f / BladeCount));
                blades.Add(blade.transform);
            }

            var avatars = new List<Avatar.ComponentAvatar>
            {
                AvatarFor(bladeSet, "blade_set", "Blade Set"),
                AvatarFor(bearing, "main_bearing", "Main Bearing"),
                AvatarFor(gearbox, "gearbox", "Gearbox"),
                AvatarFor(generator, "generator", "Generator"),
                AvatarFor(pitch, "pitch_system", "Pitch System"),
            };

            if (!string.IsNullOrEmpty(turbineId))
            {
                foreach (Avatar.ComponentAvatar avatar in avatars)
                {
                    avatar.UseFactoryFinish();
                }
            }

            TurbineRig rig = root.AddComponent<TurbineRig>();
            rig.Assign(avatars, rotor, bladeSet.transform, blades);
            return rig;
        }

        private static GameObject Assembly(Transform parent, string name, Vector3 localPosition)
        {
            var part = new GameObject(name);
            part.transform.SetParent(parent, false);
            part.transform.localPosition = localPosition;
            return part;
        }

        private static GameObject MeshPart(Transform parent, string name, Mesh mesh, Material material, Vector3 position)
        {
            GameObject part = Assembly(parent, name, position);
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            part.AddComponent<MeshRenderer>().sharedMaterial = material;
            return part;
        }

        private static void AxialCylinder(Transform parent, string name, Material material,
            float offset, float diameter, float length)
        {
            GameObject part = Primitive(parent, name, PrimitiveType.Cylinder, material,
                Vector3.forward * offset, new Vector3(diameter, length * 0.5f, diameter));
            part.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        }

        private static void AddFlangeBolts(Transform parent, Material material, float front, float radius)
        {
            const int count = 6;
            for (int i = 0; i < count; i++)
            {
                float angle = i * (2f * Mathf.PI / count);
                var position = new Vector3(radius * Mathf.Cos(angle), radius * Mathf.Sin(angle), front);
                GameObject bolt = Primitive(parent, "Flange bolt", PrimitiveType.Cylinder, material,
                    position, new Vector3(0.135f, 0.04f, 0.135f));
                bolt.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            }
        }

        private static void AddRibs(Transform parent, Material material, int count, float width, float height,
            float thickness, float spacing)
        {
            for (int i = 0; i < count; i++)
            {
                float z = (i - (count - 1) * 0.5f) * spacing;
                Primitive(parent, "Cooling rib", PrimitiveType.Cube, material, Vector3.forward * z,
                    new Vector3(width, height, thickness));
            }
        }

        private static Avatar.ComponentAvatar AvatarFor(GameObject host, string id, string label)
        {
            Renderer[] renderers = host.GetComponentsInChildren<Renderer>();
            foreach (Renderer renderer in renderers)
            {
                GiveAvatarMaterial(renderer, id);
            }

            Avatar.ComponentAvatar avatar = host.AddComponent<Avatar.ComponentAvatar>();
            avatar.Configure(id, label, renderers);
            return avatar;
        }

        /// <summary>
        /// Give an avatar renderer its own material with emission enabled.
        ///
        /// Both steps must happen at build time on a private copy. Avatars colour
        /// themselves through a MaterialPropertyBlock, but URP ignores
        /// <c>_EmissionColor</c> while the <c>_EMISSION</c> keyword is off — and
        /// toggling that keyword on a material shared with the rest of the rig
        /// mutates the shared material's shader state for every other user.
        /// </summary>
        private static void GiveAvatarMaterial(Renderer renderer, string componentId)
        {
            Material source = renderer.sharedMaterial;
            if (source == null)
            {
                return;
            }

            var material = new Material(source) { name = $"{componentId}_avatar" };
            material.EnableKeyword("_EMISSION");
            renderer.sharedMaterial = material;
        }

        public static GameObject Primitive(
            Transform parent, string name, PrimitiveType type, Material material, Vector3 localPosition, Vector3 localScale)
        {
            GameObject gameObject = GameObject.CreatePrimitive(type);
            gameObject.name = name;
            gameObject.transform.SetParent(parent, false);
            gameObject.transform.localPosition = localPosition;
            gameObject.transform.localScale = localScale;

            Collider collider = gameObject.GetComponent<Collider>();
            if (collider != null)
            {
                // Tremor animates transforms; a collider would turn that into
                // physics jitter and wasted broadphase work.
                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(collider);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(collider);
                }
            }

            MeshRenderer meshRenderer = gameObject.GetComponent<MeshRenderer>();
            if (material != null)
            {
                meshRenderer.sharedMaterial = material;
            }

            return gameObject;
        }

        /// <summary>A neutral ground disc so scale and depth read correctly.</summary>
        public static GameObject BuildGround(float radius = 260f)
        {
            GameObject holder = new GameObject("Ground");
            // Unity's cylinder is 1 unit across and 2 units tall.
            Primitive(holder.transform, "Ground", PrimitiveType.Cylinder,
                FlatMaterial(new Color(0.19f, 0.23f, 0.20f)),
                new Vector3(0f, -0.25f, 0f), new Vector3(radius * 2f, 0.25f, radius * 2f));
            return holder;
        }
    }
}