using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Vrar.Bootstrap;
using Vrar.Fleet;

namespace Vrar.Tests
{
    /// <summary>
    /// The backend URL is a deployment setting, not a constant: it is validated,
    /// remembered on the device and pushed into the fleet client when it changes.
    /// </summary>
    public class BackendSettingsTests
    {
        private string _previous;

        [SetUp]
        public void SetUp()
        {
            _previous = PlayerPrefs.GetString(BackendEndpoint.PreferenceKey, string.Empty);
            BackendEndpoint.Clear();

            if (AppState.Instance != null)
            {
                Object.DestroyImmediate(AppState.Instance.gameObject);
            }
        }

        [TearDown]
        public void TearDown()
        {
            if (AppState.Instance != null)
            {
                Object.DestroyImmediate(AppState.Instance.gameObject);
            }

            if (string.IsNullOrEmpty(_previous))
            {
                BackendEndpoint.Clear();
            }
            else
            {
                BackendEndpoint.Save(_previous);
            }
        }

        [Test]
        public void EndpointAcceptsAHostAndPortWithoutAScheme()
        {
            Assert.That(
                BackendEndpoint.TryNormalize("192.168.1.20:8000", out string endpoint, out string error),
                Is.True,
                error);
            Assert.That(endpoint, Is.EqualTo("http://192.168.1.20:8000"));
        }

        [Test]
        public void EndpointKeepsAPathAndDropsTheTrailingSlash()
        {
            Assert.That(
                BackendEndpoint.TryNormalize("  https://farm.example.com/telemetry/  ", out string endpoint, out _),
                Is.True);
            Assert.That(endpoint, Is.EqualTo("https://farm.example.com/telemetry"));
        }

        [Test]
        public void EndpointRejectsWhatCannotBeABaseUrl()
        {
            Assert.That(BackendEndpoint.TryNormalize(string.Empty, out _, out _), Is.False);
            Assert.That(BackendEndpoint.TryNormalize("   ", out _, out _), Is.False);
            Assert.That(BackendEndpoint.TryNormalize("ftp://farm.example.com", out _, out _), Is.False);
            Assert.That(BackendEndpoint.TryNormalize("http://", out _, out _), Is.False);
            Assert.That(BackendEndpoint.TryNormalize("http://host:8000/?a=1", out _, out _), Is.False);
        }

        [Test]
        public void ReconfiguringTheFleetForgetsThePreviousServicesAnswer()
        {
            var host = new GameObject("FleetUnderTest");
            try
            {
                FleetClient client = host.AddComponent<FleetClient>();
                client.PublishRisk(new FleetRiskPayload { turbines = new FleetRiskRow[0] });
                Assert.That(client.RiskPayload, Is.Not.Null);
                Assert.That(client.Online, Is.True);

                client.Configure("http://new-host:9000");

                Assert.That(client.Endpoint, Is.EqualTo("http://new-host:9000"));
                Assert.That(client.RiskPayload, Is.Null, "old risk must not outlive the old URL");
                Assert.That(client.Online, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [UnityTest]
        public IEnumerator ASavedEndpointIsUsedOnTheNextStart()
        {
            BackendEndpoint.Save("http://10.1.2.3:7000");

            AppState app = AppState.EnsureExists(pollImmediately: false);
            yield return null;

            Assert.That(app.Endpoint, Is.EqualTo("http://10.1.2.3:7000"));
            Assert.That(app.Fleet.Endpoint, Is.EqualTo("http://10.1.2.3:7000"));
            Assert.That(app.EndpointSaved, Is.True);
        }

        [UnityTest]
        public IEnumerator ChangingTheEndpointReconfiguresTheFleetAndRemembersIt()
        {
            AppState app = AppState.EnsureExists(pollImmediately: false);
            yield return null;

            string announced = null;
            app.EndpointChanged += endpoint => announced = endpoint;

            Assert.That(app.SetEndpoint("10.0.0.7:9000", out string error), Is.True, error);

            Assert.That(app.Endpoint, Is.EqualTo("http://10.0.0.7:9000"));
            Assert.That(app.Fleet.Endpoint, Is.EqualTo("http://10.0.0.7:9000"));
            Assert.That(BackendEndpoint.Saved, Is.EqualTo("http://10.0.0.7:9000"));
            Assert.That(announced, Is.EqualTo("http://10.0.0.7:9000"),
                "the world must hear about a new backend so it can rebind its clients");
        }

        [UnityTest]
        public IEnumerator AnInvalidEndpointLeavesTheCurrentOneAlone()
        {
            AppState app = AppState.EnsureExists(pollImmediately: false);
            yield return null;
            string before = app.Endpoint;

            Assert.That(app.SetEndpoint("not a url", out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(app.Endpoint, Is.EqualTo(before));
            Assert.That(app.Fleet.Endpoint, Is.EqualTo(before));
        }
    }
}
