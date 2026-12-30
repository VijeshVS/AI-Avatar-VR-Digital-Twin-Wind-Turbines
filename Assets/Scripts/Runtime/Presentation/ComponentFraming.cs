using UnityEngine;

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

        /// <summary>Fit projected bounds to the world portion of a split viewport.</summary>
        public static float ViewDistance(Bounds bounds, Vector3 outward, Camera camera, float fill, float minimum)
        {
            Quaternion view = Quaternion.Inverse(Quaternion.LookRotation(-outward, Vector3.up));
            float vertical = Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) * fill;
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
        /// Distance at which a sphere of the bounds' radius fills
        /// <paramref name="fill"/> of the frame. The horizontal field of view is
        /// solved at a conservative aspect so the framing also holds on a narrow
        /// window; the vertical and horizontal requirements are both satisfied.
        /// </summary>
        public static float Distance(
            Bounds bounds,
            float verticalFov,
            float fill,
            float minDistance,
            float maxRadius,
            float conservativeAspect)
        {
            float radius = Mathf.Min(bounds.extents.magnitude, Mathf.Max(0.1f, maxRadius));
            float halfVertical = Mathf.Clamp(verticalFov, 1f, 179f) * 0.5f * Mathf.Deg2Rad;

            float horizontalFov = 2f * Mathf.Atan(Mathf.Tan(halfVertical) * conservativeAspect);
            float byHeight = radius / Mathf.Tan(halfVertical);
            float byWidth = radius / Mathf.Tan(horizontalFov * 0.5f);

            return Mathf.Max(minDistance, Mathf.Max(byHeight, byWidth) / Mathf.Max(0.05f, fill) + radius);
        }
    }
}
