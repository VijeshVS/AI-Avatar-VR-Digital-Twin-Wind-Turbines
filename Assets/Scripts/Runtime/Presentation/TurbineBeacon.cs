using UnityEngine;
using Vrar.Fleet;

namespace Vrar.Presentation
{
    /// <summary>
    /// The small lamp on top of a machine: the fleet summary, visible from
    /// anywhere in the site without spending a request on that turbine.
    ///
    /// This is the whole point of splitting the data policy — nineteen of twenty
    /// turbines can be exactly this much information, and only the one the
    /// operator walks up to needs its own frames.
    /// </summary>
    public sealed class TurbineBeacon : MonoBehaviour
    {
        private Renderer _lamp;
        private Material _material;
        private Color _color = Color.green;

        public string TurbineId { get; private set; }
        public Color Color => _color;

        /// <summary>
        /// Put a lamp at <paramref name="anchor"/>, <paramref name="height"/> above
        /// it, in the colour that machine's fleet row earned.
        /// </summary>
        public static TurbineBeacon Attach(Transform anchor, string turbineId, Color color, float height = 7f)
        {
            var lampObject = new GameObject("Beacon");
            lampObject.transform.SetParent(anchor, false);
            lampObject.transform.localPosition = Vector3.zero;

            var beacon = lampObject.AddComponent<TurbineBeacon>();
            beacon.Build(turbineId, color, height);
            return beacon;
        }

        private void Build(string turbineId, Color color, float height)
        {
            TurbineId = turbineId;
            SetColor(color);

            try
            {
                var lamp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                lamp.name = "Lamp";
                lamp.transform.SetParent(transform, false);
                lamp.transform.localPosition = new Vector3(0f, height, 0f);
                lamp.transform.localScale = Vector3.one * 1.6f;

                // A metal mast, so the lamp reads as a lamp and not a ball
                // floating between the towers.
                var mast = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                mast.name = "Mast";
                mast.transform.SetParent(transform, false);
                mast.transform.localPosition = new Vector3(0f, height / 2f, 0f);
                mast.transform.localScale = new Vector3(0.18f, height / 2f, 0.18f);

                foreach (GameObject part in new[] { lamp, mast })
                {
                    RemoveCollider(part);
                    Renderer renderer = part.GetComponent<Renderer>();
                    if (renderer == null)
                    {
                        continue;
                    }

                    Material source = renderer.sharedMaterial;
                    if (source == null)
                    {
                        continue;
                    }

                    var material = new Material(source) { name = part.name == "Lamp" ? "BeaconLamp" : "BeaconMast" };
                    renderer.sharedMaterial = material;
                    if (part == lamp)
                    {
                        _lamp = renderer;
                        _material = material;
                    }
                }

                SetColor(_color);
            }
            catch (UnityException)
            {
                // No primitives in the player: the beacon stays a data object.
            }
        }

        public void SetRow(FleetRiskRow row)
        {
            if (row != null && !string.IsNullOrEmpty(row.turbine_id))
            {
                TurbineId = row.turbine_id;
            }

            SetColor(FleetRisk.ColorFor(row));
        }

        public void SetColor(Color color)
        {
            _color = color;
            if (_material == null)
            {
                return;
            }

            if (_material.HasProperty("_BaseColor"))
            {
                _material.SetColor("_BaseColor", color);
            }

            if (_material.HasProperty("_Color"))
            {
                _material.SetColor("_Color", color);
            }
        }

        private static void RemoveCollider(GameObject target)
        {
            Collider collider = target.GetComponent<Collider>();
            if (collider == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Destroy(collider);
            }
            else
            {
                DestroyImmediate(collider);
            }
        }
    }
}