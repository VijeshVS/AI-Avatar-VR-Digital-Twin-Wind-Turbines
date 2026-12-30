using UnityEngine;
using Vrar.Turbine;

namespace Vrar.Presentation
{
    /// <summary>Visual model of the operator's quadcopter and spinning propellers.</summary>
    public sealed class SurveyDroneModel : MonoBehaviour
    {
        private readonly Transform[] _propellers = new Transform[4];

        public static GameObject Build(Transform parent, Color paint)
        {
            var body = new GameObject("Model");
            body.transform.SetParent(parent, false);
            body.AddComponent<SurveyDroneModel>().BuildParts(paint);
            return body;
        }

        private void BuildParts(Color paint)
        {
            Material shell = TurbineFactory.FlatMaterial(paint, 0.38f);
            Material carbon = TurbineFactory.FlatMaterial(new Color(0.075f, 0.08f, 0.092f), 0.25f);
            Material metal = TurbineFactory.FlatMaterial(new Color(0.23f, 0.26f, 0.29f), 0.33f);
            Material glass = TurbineFactory.FlatMaterial(new Color(0.025f, 0.12f, 0.17f), 0.75f);
            Material portLight = TurbineFactory.FlatMaterial(new Color(0.91f, 0.14f, 0.11f));
            Material starboardLight = TurbineFactory.FlatMaterial(new Color(0.14f, 0.84f, 0.57f));

            Part(transform, "Carbon frame", PrimitiveType.Sphere, carbon,
                new Vector3(0f, -0.035f, 0f), new Vector3(0.82f, 0.33f, 1.36f));
            Part(transform, "Survey orange shell", PrimitiveType.Sphere, shell,
                new Vector3(0f, 0.08f, -0.08f), new Vector3(0.84f, 0.34f, 1.34f));
            Part(transform, "Battery pack", PrimitiveType.Cube, carbon,
                new Vector3(0f, 0.065f, -0.26f), new Vector3(0.52f, 0.23f, 0.77f));
            Part(transform, "Gimbal", PrimitiveType.Sphere, metal,
                new Vector3(0f, -0.17f, 0.49f), new Vector3(0.37f, 0.33f, 0.37f));
            Part(transform, "Camera lens", PrimitiveType.Sphere, glass,
                new Vector3(0f, -0.18f, 0.64f), new Vector3(0.22f, 0.23f, 0.12f));

            for (int i = 0; i < _propellers.Length; i++)
            {
                float side = i % 2 == 0 ? -1f : 1f;
                float end = i < 2 ? 1f : -1f;
                var root = new Vector3(side * 0.29f, 0f, end * 0.26f);
                var motor = new Vector3(side * 0.91f, 0f, end * 0.81f);
                Vector3 arm = motor - root;
                Part(transform, "Motor arm", PrimitiveType.Cube, carbon,
                    root + arm * 0.5f, new Vector3(0.15f, 0.11f, arm.magnitude))
                    .rotation = transform.rotation * Quaternion.LookRotation(arm);
                Part(transform, "Motor housing", PrimitiveType.Cylinder, metal,
                    motor + Vector3.up * 0.05f, new Vector3(0.23f, 0.074f, 0.23f));
                Part(transform, "Landing foot", PrimitiveType.Sphere, carbon,
                    motor - Vector3.up * 0.12f, new Vector3(0.15f, 0.26f, 0.17f));

                if (end > 0f)
                {
                    Part(transform, "Position light", PrimitiveType.Cube, side < 0f ? portLight : starboardLight,
                        motor + new Vector3(0f, -0.008f, 0.117f), new Vector3(0.11f, 0.072f, 0.035f));
                }

                var rotor = new GameObject($"Propeller {i + 1}").transform;
                rotor.SetParent(transform, false);
                rotor.localPosition = motor + Vector3.up * 0.15f;
                rotor.localRotation = Quaternion.Euler(0f, i * 36f, 0f);
                Part(rotor, "Propeller hub", PrimitiveType.Cylinder, carbon, Vector3.zero,
                    new Vector3(0.16f, 0.037f, 0.16f));
                Part(rotor, "Front blade", PrimitiveType.Sphere, carbon,
                    new Vector3(0.034f, 0f, 0.25f), new Vector3(0.092f, 0.027f, 0.44f))
                    .localRotation = Quaternion.Euler(0f, 15f, 9f);
                Part(rotor, "Rear blade", PrimitiveType.Sphere, carbon,
                    new Vector3(-0.034f, 0f, -0.25f), new Vector3(0.092f, 0.027f, 0.44f))
                    .localRotation = Quaternion.Euler(0f, 195f, 9f);
                _propellers[i] = rotor;
            }
        }

        private void Update()
        {
            // An alias-safe visual spin rate keeps the propellers readable at common frame rates.
            float step = Mathf.Min(Time.deltaTime * 2140f, 49f);
            for (int i = 0; i < _propellers.Length; i++)
            {
                _propellers[i].Rotate(0f, (i == 0 || i == 3 ? step : -step), 0f);
            }
        }

        private static Transform Part(Transform parent, string name, PrimitiveType shape, Material material,
            Vector3 position, Vector3 scale)
        {
            return TurbineFactory.Primitive(parent, name, shape, material, position, scale).transform;
        }
    }
}
