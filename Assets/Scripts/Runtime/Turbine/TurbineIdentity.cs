using UnityEngine;

namespace Vrar.Turbine
{
    /// <summary>
    /// Which machine this GameObject is. A field rather than a scene name: the
    /// service ids the turbines, and a rig named "T7" that is actually standing at
    /// T9's position is exactly the bug this makes impossible.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class TurbineIdentity : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("Service id, e.g. T7.")]
        private string _turbineId;

        public string TurbineId
        {
            get => _turbineId;
            private set => _turbineId = value;
        }

        public void Configure(string turbineId)
        {
            _turbineId = (turbineId ?? string.Empty).Trim();
        }
    }
}