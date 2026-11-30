using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace Vrar.Fleet
{
    /// <summary>
    /// Server-Sent Events parser for the telemetry service's alert stream.
    ///
    /// Deliberately transport-free: <see cref="Feed"/> takes whatever bytes the
    /// network layer delivered and yields one <see cref="FleetAlert"/> per
    /// <c>data:</c> block, so the parsing rules (blank-line framing, UTF-8 across
    /// chunk boundaries, ignored <c>:&nbsp;keepalive</c> comments) are testable
    /// without a socket.
    /// </summary>
    public sealed class SseParser
    {
        private readonly StringBuilder _line = new StringBuilder();
        private readonly StringBuilder _data = new StringBuilder();
        private bool _inEvent;

        public string Url(string endpoint, string siteId = null, string turbineId = null)
        {
            string root = (endpoint ?? string.Empty).TrimEnd('/');
            if (!string.IsNullOrEmpty(siteId))
            {
                return $"{root}/api/events?site={UnityWebRequest.EscapeURL(siteId)}";
            }

            if (!string.IsNullOrEmpty(turbineId))
            {
                return $"{root}/api/events?turbine_id={UnityWebRequest.EscapeURL(turbineId)}";
            }

            return $"{root}/api/events";
        }

        /// <summary>Feed one decoded chunk. Returns the alerts it completed.</summary>
        public void Feed(string chunk, Action<FleetAlert> onAlert)
        {
            if (string.IsNullOrEmpty(chunk) || onAlert == null)
            {
                return;
            }

            foreach (char character in chunk)
            {
                if (character != '\n')
                {
                    if (character != '\r')
                    {
                        _line.Append(character);
                    }

                    continue;
                }

                if (_line.Length == 0)
                {
                    Complete(onAlert);
                    continue;
                }

                string text = _line.ToString();
                _line.Length = 0;

                if (text.StartsWith("data:", StringComparison.Ordinal))
                {
                    _inEvent = true;
                    _data.Append(text.Substring(5).TrimStart());
                    _data.Append('\n');
                }
            }
        }

        /// <summary>Flush whatever is buffered; used when the connection closes.</summary>
        public void Flush(Action<FleetAlert> onAlert)
        {
            if (_line.Length > 0)
            {
                string text = _line.ToString();
                _line.Length = 0;
                if (text.StartsWith("data:", StringComparison.Ordinal))
                {
                    _data.Append(text.Substring(5).TrimStart());
                    _data.Append('\n');
                }
            }

            Complete(onAlert);
        }

        private void Complete(Action<FleetAlert> onAlert)
        {
            if (!_inEvent)
            {
                _data.Length = 0;
                return;
            }

            string json = _data.ToString().TrimEnd('\n');
            _data.Length = 0;
            _inEvent = false;

            if (string.IsNullOrEmpty(json))
            {
                return;
            }

            FleetAlert alert;
            try
            {
                alert = JsonUtility.FromJson<FleetAlert>(json);
            }
            catch (Exception)
            {
                // The stream also carries keepalives and, after a service change,
                // payloads this build does not model. Never take the world down.
                return;
            }

            if (alert != null && !string.IsNullOrEmpty(alert.turbine_id))
            {
                onAlert(alert);
            }
        }
    }

    /// <summary>
    /// Streams <c>GET /api/events</c> and hands alerts to the world.
    ///
    /// UnityWebRequest delivers a streaming response through a custom
    /// <see cref="DownloadHandlerScript"/>, so the body can be parsed as it
    /// arrives. The request is restarted with a backoff when it drops, which is
    /// what a laptop sleeping mid-forecast does.
    /// </summary>
    public sealed class EventStreamClient : MonoBehaviour
    {
        [SerializeField, Min(0.5f)] private float _retrySeconds = 3f;

        private SseParser _parser = new SseParser();
        private string _endpoint = string.Empty;
        private string _siteId;
        private string _turbineId;
        private Coroutine _pump;
        private bool _running;

        public event Action<FleetAlert> AlertReceived;

        /// <summary>Subscribes to a site, or to every turbine when both are null.</summary>
        public void Connect(string endpoint, string siteId = null, string turbineId = null)
        {
            _endpoint = endpoint ?? string.Empty;
            _siteId = siteId;
            _turbineId = turbineId;

            if (_running)
            {
                if (_pump != null)
                {
                    StopCoroutine(_pump);
                }

                _pump = null;
                _running = false;
            }

            _pump = StartCoroutine(Pump());
        }

        public void Disconnect()
        {
            if (_pump != null)
            {
                StopCoroutine(_pump);
            }

            _pump = null;
            _running = false;
        }

        private void OnDestroy()
        {
            Disconnect();
        }

        private IEnumerator Pump()
        {
            _running = true;
            while (_running)
            {
                using (UnityWebRequest request = UnityWebRequest.Get(UrlFor()))
                {
                    request.timeout = 0;
                    request.downloadHandler = new SseHandler(_parser, HandleAlert);
                    request.SendWebRequest();
                    while (!request.isDone)
                    {
                        yield return null;
                    }

                    request.Abort();
                }

                // Closed by the server, by a scenario change, or by sleep. Poll
                // state endpoints keep working; this stream is just re-armed.
                yield return new WaitForSecondsRealtime(Mathf.Max(0.5f, _retrySeconds));
            }
        }

        private string UrlFor()
        {
            return _parser.Url(_endpoint, string.IsNullOrEmpty(_siteId) ? null : _siteId,
                string.IsNullOrEmpty(_turbineId) ? null : _turbineId);
        }

        private void HandleAlert(FleetAlert alert)
        {
            try
            {
                AlertReceived?.Invoke(alert);
            }
            catch (Exception)
            {
                Debug.LogWarning("[VRAR] an alert subscriber threw; the stream continues");
            }
        }

        /// <summary>Decodes the stream into the parser on the main thread.</summary>
        private sealed class SseHandler : DownloadHandlerScript
        {
            // A network chunk can split a UTF-8 sequence in half, and dropping
            // the broken byte would drop the alert with it. Bytes are buffered
            // until a whole sequence is available.
            private readonly List<byte> _pending = new List<byte>();
            private readonly SseParser _parser;
            private readonly Action<FleetAlert> _onAlert;

            public SseHandler(SseParser parser, Action<FleetAlert> onAlert)
            {
                _parser = parser;
                _onAlert = onAlert;
            }

            protected override bool ReceiveData(byte[] data, int dataLength)
            {
                for (int i = 0; i < dataLength; i++)
                {
                    _pending.Add(data[i]);
                }

                string text = _Drain();
                if (!string.IsNullOrEmpty(text))
                {
                    _parser.Feed(text, _onAlert);
                }

                return true;
            }

            protected override void CompleteContent()
            {
                if (_pending.Count > 0)
                {
                    string text = _Drain();
                    if (!string.IsNullOrEmpty(text))
                    {
                        _parser.Feed(text, _onAlert);
                    }
                }

                _parser.Flush(_onAlert);
            }

            private string _Drain()
            {
                int complete = _pending.Count - TrailingIncompleteSpan(_pending);
                if (complete <= 0)
                {
                    return null;
                }

                string text = Encoding.UTF8.GetString(_pending.ToArray(), 0, complete);
                _pending.RemoveRange(0, complete);
                return text;
            }

            /// <summary>Bytes at the end that belong to an unfinished sequence.</summary>
            private static int TrailingIncompleteSpan(List<byte> buffer)
            {
                for (int i = buffer.Count - 1; i >= 0 && i >= buffer.Count - 4; i--)
                {
                    byte current = buffer[i];
                    if ((current & 0x80) == 0)
                    {
                        return 0;
                    }

                    if ((current & 0xC0) == 0x80)
                    {
                        // Continuation byte: keep looking back for the lead.
                        continue;
                    }

                    int expected = current >= 0xF0 ? 4 : current >= 0xE0 ? 3 : 2;
                    int available = buffer.Count - i;
                    return available >= expected ? 0 : available;
                }

                return 0;
            }
        }
    }
}