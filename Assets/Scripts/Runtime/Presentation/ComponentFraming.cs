using UnityEngine;
using Vrar.Turbine;

namespace Vrar.Presentation
{
    /// <summary>
    /// The framing maths the MVP's focus flight and the site world's turbine
    /// inspection view share.
    ///
    /// Both views have to answer the same question — how far back does a camera
    /// stand for an assembly of renderers to fill a chosen part of the frame — and
    /// answering it twice is how the two drift apart when one is tuned. Bounds are
    /// measured from renderers rather than from transforms because every component
    /// is an assembly whose parts hang off the root at different offsets.
    /// </summary>
    public static class ComponentFraming
    {
        /// <summary>Union of the renderer bounds under <paramref name="root"/>, in world space.</summary>
        public static bool TryGetBounds(Transform root, out Bounds bounds)
        {
            bounds = root != null ? new Bounds(root.position, Vector3.zero) : new Bounds();
            if (root == null)
            {
                return false;
            }

            bool any = false;
            foreach (Renderer child in root.GetComponentsInChildren<Renderer>())
            {
                if (child == null)
                {
                    continue;
                }

                if (!any)
                {
                    bounds = child.bounds;
                    any = true;
                }
                else
                {
                    bounds.Encapsulate(child.bounds);
                }
            }

            return any;
        }

        public static Vector3 FrontAxis(TurbineRig rig)
        {
            Transform rotor = rig.Rotor;
            Vector3 front = rotor != null ? rotor.forward : rig.transform.forward;
            return Vector3.ProjectOnPlane(front, Vector3.up).normalized;
        }

        /// <summary>Keep the lens beyond the hub even when the part lies deep in the nacelle.</summary>
        public static float FrontClearance(Transform rotor, Vector3 aim, Vector3 front)
        {
            return rotor == null ? 0f : Vector3.Dot(rotor.position - aim, front) + 3.2f;
        }

        public static Vector3 OrbitPosition(Vector3 aim, Vector3 outward, float radius, float towerBase)
        {
            Vector3 position = aim + outward * radius;
            position.y = Mathf.Max(position.y, towerBase + 3f);
            return position;
        }

        public static float CloseupFov(Bounds bounds, Vector3 front, Camera camera,
            float distance, float fill, float maximum)
        {
            Vector3 across = Vector3.Cross(Vector3.up, front);
            Vector3 extent = bounds.extents;
            float halfWidth = Mathf.Abs(across.x) * extent.x + Mathf.Abs(across.z) * extent.z;
            float depth = Mathf.Abs(front.x) * extent.x + Mathf.Abs(front.z) * extent.z;
            float halfSize = Mathf.Max(extent.y, halfWidth / Mathf.Max(0.1f, camera.aspect));
            float nearDistance = Mathf.Max(camera.nearClipPlane, distance - depth);
            float fov = 2f * Mathf.Atan(halfSize / (fill * nearDistance)) * Mathf.Rad2Deg;
            return Mathf.Clamp(fov, 9f, maximum);
        }

        public static void LightCloseup(Transform owner, ref Light lamp, bool enabled, Vector3 center, Vector3 outward)
        {
            if (!enabled)
            {
                if (lamp != null)
                {
                    lamp.enabled = false;
                }

                return;
            }

            if (lamp == null)
            {
                var host = new GameObject("Inspection fill light");
                host.transform.SetParent(owner, false);
                lamp = host.AddComponent<Light>();
                lamp.type = LightType.Point;
                lamp.range = 11f;
                lamp.intensity = 10f;
                lamp.color = new Color(1f, 0.95f, 0.88f);
            }

            Vector3 across = Vector3.Cross(Vector3.up, outward).normalized;
            lamp.transform.position = center + outward * 3.2f + Vector3.up * 2.25f + across * 1.3f;
            lamp.enabled = true;
        }

        /// <summary>Fit projected bounds to the world portion of a split viewport.</summary>
        public static float ViewDistance(Bounds bounds, Vector3 outward, Camera camera,
            float verticalFov, float fill, float minimum)
        {
            Quaternion view = Quaternion.Inverse(Quaternion.LookRotation(-outward, Vector3.up));
            float vertical = Mathf.Tan(verticalFov * 0.5f * Mathf.Deg2Rad) * fill;
            float horizontal = vertical * Mathf.Max(0.1f, camera.aspect);
            Vector3 extent = bounds.extents;
            float distance = minimum;
            for (int corner = 0; corner < 8; corner++)
            {
                var offset = new Vector3(
                    (corner & 1) == 0 ? -extent.x : extent.x,
                    (corner & 2) == 0 ? -extent.y : extent.y,
                    (corner & 4) == 0 ? -extent.z : extent.z);
                Vector3 projected = view * offset;
                float needed = Mathf.Max(Mathf.Abs(projected.x) / horizontal, Mathf.Abs(projected.y) / vertical);
                distance = Mathf.Max(distance, needed - projected.z + camera.nearClipPlane);
            }

            return distance;
        }

        /// <summary>
        /// World bounds of the volume the rotor sweeps. The radius is measured from
        /// each part's mesh to the hub rather than from its current world box, so
        /// turning the rotor cannot change the answer; the disc is perpendicular to
        /// the spin axis, so its world box is the disc's projection plus the parts'
        /// axial thickness.
        /// </summary>
        public static Bounds RotorSweep(Transform rotor)
        {
            Vector3 hub = rotor.position;
            Vector3 axis = rotor.forward.normalized;

            float radius = 0f;
            float halfWidth = 0f;

            foreach (Renderer renderer in rotor.GetComponentsInChildren<Renderer>())
            {
                if (renderer == null)
                {
                    continue;
                }

                Bounds local = renderer.localBounds;
                for (int corner = 0; corner < 8; corner++)
                {
                    var vertex = new Vector3(
                        (corner & 1) == 0 ? local.min.x : local.max.x,
                        (corner & 2) == 0 ? local.min.y : local.max.y,
                        (corner & 4) == 0 ? local.min.z : local.max.z);
                    Vector3 offset = renderer.transform.TransformPoint(vertex) - hub;
                    float axial = Vector3.Dot(offset, axis);
                    radius = Mathf.Max(radius, (offset - axis * axial).magnitude);
                    halfWidth = Mathf.Max(halfWidth, Mathf.Abs(axial));
                }
            }

            Vector3 disc = new Vector3(
                radius * Mathf.Sqrt(Mathf.Max(0f, 1f - axis.x * axis.x)),
                radius * Mathf.Sqrt(Mathf.Max(0f, 1f - axis.y * axis.y)),
                radius * Mathf.Sqrt(Mathf.Max(0f, 1f - axis.z * axis.z)));

            disc += new Vector3(Mathf.Abs(axis.x), Mathf.Abs(axis.y), Mathf.Abs(axis.z)) * halfWidth;

            return new Bounds(hub, disc * 2f);
        }

    }
}
