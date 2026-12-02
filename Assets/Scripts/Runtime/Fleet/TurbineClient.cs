using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;
using Vrar.Telemetry;
using Vrar.Turbine;

namespace Vrar.Fleet
{
    /// <summary>
    /// One turbine's own telemetry stream: <c>GET /api/turbines/{id}/state</c>.
    ///
    /// Every turbine in the world carries one of these, but only a handful are
    /// ever asking: the world marks the selected turbine and its neighbours as
    /// active and sleeps the rest. Twenty machines polling full frames at 4 Hz is
    /// 80 requests a second for a scene where nineteen of them are barely
    /// readable, and the fleet ranking already carries their headline.
    /// </summary>
    public sealed class TurbineClient : MonoBehaviour
    {
        [Tooltip("Full frame rate, used for the selected turbine.")]
        [SerializeField, Min(0.05f)] private float _selectedIntervalSeconds = 0.25f;
        [Tooltip("Distant-but-visible still refreshes, just slower.")]
        [SerializeField, Min(0.05f)] private float _nearbyIntervalSeconds = 1f;
        [SerializeField] private int _timeoutSeconds = 3;

        private readonly List<Coroutine> _requests = new List<Coroutine>();

        public string Endpoint { get; private set; }
        public string TurbineId { get; private set; }
        public TurbineRig Rig { get; private set; }

        /// <summary>None, Selected or Nearby: who this client currently serves.</summary>
        public TurbineAttention Attention { get; private set; } = TurbineAttention.None;

        public bool Connected { get; private set; }
        public TelemetryFrame LastFrame { get; private set; }
        public event Action<TelemetryFrame> FrameReceived;

        public void Bind(string endpoint, string turbineId, TurbineRig rig)
        {
            Endpoint = string.IsNullOrEmpty(endpoint) ? Endpoint : (endpoint ?? string.Empty).TrimEnd('/');
            TurbineId = turbineId;
            Rig = rig;

            if (rig != null)
            {
                // Live frames arrive four times a second for the selected machine.
                // Snapping the blades to each frame's phase is what the operator
                // sees as a stutter in the close-up inspection view; the rig eases
                // the residual out instead.
                rig.SmoothRotor = true;
            }
        }

        public string StateUrl()
        {
            return string.IsNullOrEmpty(Endpoint) || string.IsNullOrEmpty(TurbineId)
                ? null
                : $"{Endpoint}/api/turbines/{UnityWebRequest.EscapeURL(TurbineId)}/state";
        }

        /// <summary>Start (or stop) polling at the rate this turbine deserves.</summary>
        public void SetAttention(TurbineAttention attention)
        {
            if (Attention == attention)
            {
                return;
            }

            Attention = attention;
            Cancel();

            if (attention == TurbineAttention.None)
            {
                Connected = false;
                return;
            }

            StartCoroutine(Pump());
        }

        public void RefreshNow()
        {
            if (Attention == TurbineAttention.None)
            {
                return;
            }

            StartCoroutine(Fetch());
        }

        public void Cancel()
        {
            foreach (Coroutine routine in _requests)
            {
                if (routine != null)
                {
                    StopCoroutine(routine);
                }
            }

            _requests.Clear();
        }

        private void OnDestroy()
        {
            Cancel();
        }

        private IEnumerator Pump()
        {
            while (Attention != TurbineAttention.None)
            {
                yield return Fetch();

                float wait = Attention == TurbineAttention.Selected
                    ? _selectedIntervalSeconds
                    : _nearbyIntervalSeconds;
                yield return new WaitForSecondsRealtime(wait);
            }
        }

        private IEnumerator Fetch()
        {
            string url = StateUrl();
            if (url == null)
            {
                yield break;
            }

            var routine = StartCoroutine(Request(url));
            _requests.Add(routine);
        }

        private IEnumerator Request(string url)
        {
            using (UnityWebRequest request = UnityWebRequest.Get(url))
            {
                request.timeout = _timeoutSeconds;
                yield return request.SendWebRequest();

                if (request.result != UnityWebRequest.Result.Success)
                {
                    Connected = false;
                    yield break;
                }

                ApplyPayload(request.downloadHandler.text);
            }
        }

        /// <summary>Parse one payload and push it into the rig. Exposed for tests.</summary>
        public bool ApplyPayload(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return false;
            }

            TurbineStatePayload payload;
            try
            {
                payload = JsonUtility.FromJson<TurbineStatePayload>(json);
            }
            catch (Exception)
            {
                Connected = false;
                return false;
            }

            TelemetryFrame frame = payload?.frame;
            if (frame == null || frame.components == null)
            {
                Connected = false;
                return false;
            }

            if (!string.IsNullOrEmpty(frame.turbine_id) &&
                !string.IsNullOrEmpty(TurbineId) &&
                frame.turbine_id != TurbineId)
            {
                // The service returns a default turbine for a malformed id; never
                // wire another machine's health into this rig.
                Debug.LogWarning($"[VRAR] {TurbineId} received a frame for {frame.turbine_id}; ignored");
                return false;
            }

            Connected = true;
            LastFrame = frame;
            Rig?.Apply(frame);
            FrameReceived?.Invoke(frame);
            return true;
        }
    }

    [Serializable]
    public class TurbineStatePayload
    {
        public SessionSnapshotPayload session;
        public TelemetryFrame frame;
    }

    /// <summary>Only the session fields the console mirrors; kept in one class so
    /// JsonUtility has no nested-array problem.</summary>
    [Serializable]
    public class SessionSnapshotPayload
    {
        public string scenario;
        public float t;
        public bool playing;
        public float speed;
    }

    public enum TurbineAttention
    {
        None,
        Selected,
        Nearby
    }
}