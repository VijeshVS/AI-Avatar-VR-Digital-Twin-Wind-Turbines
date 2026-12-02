using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace Vrar.Fleet
{
    /// <summary>
    /// Polls the fleet endpoints: the site list once and the whole-fleet risk
    /// ranking every two seconds.
    ///
    /// That split is deliberate. The site list is static content, and loading it
    /// every tick would spend the request budget on nothing; the ranking changes
    /// as the scenario ramps, so it is the one thing the map and the badges need
    /// fresh. Both are plain HTTP so the service stays a read-only dependency and
    /// the PlayMode tests can run with no server at all.
    /// </summary>
    public sealed class FleetClient : MonoBehaviour
    {
        [SerializeField, Min(0.25f)] private float _riskIntervalSeconds = 2f;
        [SerializeField, Min(1f)] private float _sitesIntervalSeconds = 60f;
        [SerializeField] private int _timeoutSeconds = 3;

        private string _endpoint = "http://127.0.0.1:8000";
        private Coroutine _pump;
        private bool _polling;

        public event Action SitesUpdated;
        public event Action RiskUpdated;

        public string Endpoint => _endpoint;
        public bool IsPolling => _polling;
        public SiteListPayload SitesPayload { get; private set; }
        public FleetRiskPayload RiskPayload { get; private set; }
        public bool Online { get; private set; }
        public string LastError { get; private set; }

        public IReadOnlyList<SiteInfo> Sites =>
            SitesPayload?.sites ?? Array.Empty<SiteInfo>();

        public FleetRiskRow Row(string turbineId) => RiskPayload?.Row(turbineId);

        public void Configure(string endpoint)
        {
            string next = string.IsNullOrWhiteSpace(endpoint) ? _endpoint : endpoint.TrimEnd('/');
            if (string.Equals(next, _endpoint, StringComparison.Ordinal))
            {
                return;
            }

            // The old service's answer must not outlive the URL it came from:
            // the map would keep showing the previous farm while the new one
            // connects, and a stale risk row would colour the new list.
            _endpoint = next;
            SitesPayload = null;
            RiskPayload = null;
            Online = false;
            LastError = null;
        }

        /// <summary>Restart the poller so both payloads come from the new service now.</summary>
        public void Reconnect()
        {
            StopPolling();
            StartPolling();
        }

        public string SitesUrl => $"{_endpoint}/api/sites";

        public string RiskUrl(string siteId = null)
        {
            return string.IsNullOrEmpty(siteId)
                ? $"{_endpoint}/api/fleet/risk"
                : $"{_endpoint}/api/fleet/risk?site={UnityWebRequest.EscapeURL(siteId)}";
        }

        public string SiteTurbinesUrl(string siteId)
        {
            return $"{_endpoint}/api/sites/{UnityWebRequest.EscapeURL(siteId)}/turbines";
        }

        public void StartPolling()
        {
            if (_polling)
            {
                return;
            }

            _pump = StartCoroutine(Pump());
        }

        public void StopPolling()
        {
            if (_pump != null)
            {
                StopCoroutine(_pump);
            }

            _pump = null;
            _polling = false;
        }

        /// <summary>Ask for both payloads again without waiting out the intervals.</summary>
        public void Refresh()
        {
            if (_polling)
            {
                return;
            }

            _pump = StartCoroutine(Pump(once: true));
        }

        private void OnDestroy()
        {
            StopPolling();
        }

        private IEnumerator Pump(bool once = false)
        {
            _polling = true;
            float sitesTimer = float.NegativeInfinity;

            while (_polling)
            {
                if (Time.unscaledTime - sitesTimer > _sitesIntervalSeconds)
                {
                    sitesTimer = Time.unscaledTime;
                    yield return FetchSites(done => { });
                }

                yield return FetchRisk(RiskUpdated);

                if (once)
                {
                    break;
                }

                yield return new WaitForSecondsRealtime(_riskIntervalSeconds);
            }

            if (once)
            {
                _polling = false;
                _pump = null;
            }
        }

        public IEnumerator FetchSites(Action<bool> done)
        {
            string endpoint = _endpoint;
            using (UnityWebRequest request = UnityWebRequest.Get(SitesUrl))
            {
                request.timeout = _timeoutSeconds;
                yield return request.SendWebRequest();

                if (!string.Equals(endpoint, _endpoint, StringComparison.Ordinal))
                {
                    // The operator changed the backend while this was in flight.
                    done?.Invoke(false);
                    yield break;
                }

                if (request.result == UnityWebRequest.Result.Success)
                {
                    SiteListPayload payload;
                    try
                    {
                        payload = JsonUtility.FromJson<SiteListPayload>(request.downloadHandler.text);
                    }
                    catch (Exception exception)
                    {
                        SetOffline($"invalid site payload: {exception.Message}");
                        done?.Invoke(false);
                        yield break;
                    }

                    if (payload != null && payload.sites != null)
                    {
                        SitesPayload = payload;
                        Online = true;
                        LastError = null;
                        SitesUpdated?.Invoke();
                        done?.Invoke(true);
                        yield break;
                    }

                    SetOffline("site payload contained no sites");
                }
                else
                {
                    SetOffline(request.error ?? "request failed");
                }

                done?.Invoke(false);
            }
        }

        /// <summary>
        /// Push a ranking into the listeners as if the poller had received it.
        /// Used by the offline demo path and by the tests that drive the world
        /// with a fixture instead of a service.
        /// </summary>
        public void PublishRisk(FleetRiskPayload payload)
        {
            if (payload == null || payload.turbines == null)
            {
                return;
            }

            RiskPayload = payload;
            Online = true;
            RiskUpdated?.Invoke();
        }

        public IEnumerator FetchRisk(Action published = null)
        {
            string endpoint = _endpoint;
            using (UnityWebRequest request = UnityWebRequest.Get(RiskUrl()))
            {
                request.timeout = _timeoutSeconds;
                yield return request.SendWebRequest();

                if (!string.Equals(endpoint, _endpoint, StringComparison.Ordinal))
                {
                    yield break;
                }

                if (request.result != UnityWebRequest.Result.Success)
                {
                    SetOffline(request.error ?? "request failed");
                    yield break;
                }

                FleetRiskPayload payload;
                try
                {
                    payload = JsonUtility.FromJson<FleetRiskPayload>(request.downloadHandler.text);
                }
                catch (Exception exception)
                {
                    SetOffline($"invalid risk payload: {exception.Message}");
                    yield break;
                }

                if (payload != null && payload.turbines != null)
                {
                    RiskPayload = payload;
                    Online = true;
                    LastError = null;
                    published?.Invoke();
                }
                else
                {
                    SetOffline("risk payload contained no turbines");
                }
            }
        }

        public IEnumerator FetchSiteTurbines(string siteId, Action<SiteTurbinesPayload, bool> done)
        {
            using (UnityWebRequest request = UnityWebRequest.Get(SiteTurbinesUrl(siteId)))
            {
                request.timeout = _timeoutSeconds;
                yield return request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    SiteTurbinesPayload payload;
                    try
                    {
                        payload = JsonUtility.FromJson<SiteTurbinesPayload>(request.downloadHandler.text);
                    }
                    catch (Exception)
                    {
                        done?.Invoke(null, false);
                        yield break;
                    }

                    done?.Invoke(payload, payload != null && payload.turbines != null);
                    yield break;
                }

                done?.Invoke(null, false);
            }
        }

        private void SetOffline(string reason)
        {
            Online = false;
            LastError = reason;
        }
    }
}