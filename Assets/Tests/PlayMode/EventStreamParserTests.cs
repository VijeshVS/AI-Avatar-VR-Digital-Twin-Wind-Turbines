using System.Collections.Generic;
using NUnit.Framework;
using Vrar.Fleet;

namespace Vrar.Tests
{
    /// <summary>
    /// The SSE parser, exercised without a socket: blank-line framing, chunk
    /// boundaries in the middle of a JSON body, and comments that must be ignored.
    /// The service sends alerts once each; a parser that turns one alert into two
    /// (or none) is the difference between a believable panel and a broken one.
    /// </summary>
    public class EventStreamParserTests
    {
        [Test]
        public void ParsesOneAlertPerDataBlock()
        {
            var parser = new SseParser();
            var alerts = new List<FleetAlert>();

            parser.Feed(": connected\n\n", alert => alerts.Add(alert));
            parser.Feed("data: {\"turbine_id\":\"T3\",\"component\":\"gearbox\",\"type\":\"step_change\",\"message\":\"Gearbox step\"}\n\n", alert => alerts.Add(alert));

            Assert.That(alerts, Has.Count.EqualTo(1));
            Assert.That(alerts[0].turbine_id, Is.EqualTo("T3"));
            Assert.That(alerts[0].component, Is.EqualTo("gearbox"));
        }

        [Test]
        public void KeepsAJsonBodySplitAcrossChunks()
        {
            var parser = new SseParser();
            var alerts = new List<FleetAlert>();

            parser.Feed("data: {\"turbine_id\":\"T8\",\"comp", alert => alerts.Add(alert));
            Assert.That(alerts, Is.Empty, "an unterminated block must not fire");

            parser.Feed("onent\":\"generator\",\"type\":\"overspeed\"}\n\n", alert => alerts.Add(alert));

            Assert.That(alerts, Has.Count.EqualTo(1));
            Assert.That(alerts[0].turbine_id, Is.EqualTo("T8"));
        }

        [Test]
        public void TwoAlertsInOneChunkStayTwoAlerts()
        {
            var parser = new SseParser();
            var alerts = new List<FleetAlert>();

            parser.Feed(
                "data: {\"turbine_id\":\"T1\"}\n\ndata: {\"turbine_id\":\"T2\"}\n\n",
                alert => alerts.Add(alert));

            Assert.That(alerts, Has.Count.EqualTo(2));
        }

        [Test]
        public void FlushReleasesWhateverWasBuffered()
        {
            var parser = new SseParser();
            var alerts = new List<FleetAlert>();

            parser.Feed("data: {\"turbine_id\":\"T4\"}\n", alert => alerts.Add(alert));
            parser.Flush(alert => alerts.Add(alert));

            Assert.That(alerts, Has.Count.EqualTo(1));
            Assert.That(alerts[0].turbine_id, Is.EqualTo("T4"));
        }

        [Test]
        public void MalformedPayloadsAreDroppedQuietly()
        {
            var parser = new SseParser();
            var alerts = new List<FleetAlert>();

            parser.Feed("data: not json at all\n\n", alert => alerts.Add(alert));

            Assert.That(alerts, Is.Empty);
        }

        [Test]
        public void SiteAndTurbineFiltersReachTheQueryString()
        {
            var parser = new SseParser();

            Assert.That(parser.Url("http://host:8000/", "site-b"),
                Is.EqualTo("http://host:8000/api/events?site=site-b"));
            Assert.That(parser.Url("http://host:8000/", null, "T7"),
                Is.EqualTo("http://host:8000/api/events?turbine_id=T7"));
            Assert.That(parser.Url("http://host:8000/"),
                Is.EqualTo("http://host:8000/api/events"));
        }

        [Test]
        public void AlertWithoutAnIdIsNotAFleetAlert()
        {
            var parser = new SseParser();
            var alerts = new List<FleetAlert>();

            // A payload with no turbine cannot be routed to a rig; dropping it is
            // better than guessing which machine it belongs to.
            parser.Feed("data: {\"component\":\"gearbox\"}\n\n", alert => alerts.Add(alert));

            Assert.That(alerts, Is.Empty);
        }
    }
}