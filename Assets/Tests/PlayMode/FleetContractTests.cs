using NUnit.Framework;
using UnityEngine;
using Vrar.Fleet;

namespace Vrar.Tests
{
    /// <summary>
    /// The wire contract for the fleet endpoints, plus the rules the map, the
    /// cards and the badges share.
    ///
    /// The JSON is the shape the FastAPI service really returns, written out here
    /// rather than fetched: a payload change fails these tests before anyone opens
    /// the Editor, and the suite stays offline.
    /// </summary>
    public class FleetContractTests
    {
        private const string SitesJson =
            "{\"sites\":["
            + "{\"id\":\"site-a\",\"name\":\"North Ridge\",\"lat\":55.712,\"lon\":12.618,"
            + "\"biome\":\"coastal\",\"terrain_seed\":11,\"wind_dir\":240.0,"
            + "\"turbine_count\":2,\"turbine_ids\":[\"T1\",\"T2\"]},"
            + "{\"id\":\"site-b\",\"name\":\"Harbour Flats\",\"lat\":54.903,\"lon\":10.144,"
            + "\"biome\":\"offshore\",\"terrain_seed\":23,\"wind_dir\":265.0,"
            + "\"turbine_count\":1,\"turbine_ids\":[\"T3\"]}]}";

        private const string RiskJson =
            "{\"scenario\":\"nominal\",\"t\":12.5,\"turbine_count\":3,\"turbines\":["
            + "{\"turbine_id\":\"T1\",\"site_id\":\"site-a\",\"site_name\":\"North Ridge\","
            + "\"health\":1.0,\"health_state\":\"healthy\",\"risk_score\":0.0,"
            + "\"ttf_band\":\">30 d\",\"event_count\":0,\"rank\":3,\"tick\":100,\"asset_time_h\":100.0},"
            + "{\"turbine_id\":\"T2\",\"site_id\":\"site-a\",\"site_name\":\"North Ridge\","
            + "\"health\":0.42,\"health_state\":\"critical\",\"risk_score\":0.58,"
            + "\"ttf_band\":\"<8 d\",\"event_count\":1,\"rank\":1,\"tick\":100,\"asset_time_h\":100.0},"
            + "{\"turbine_id\":\"T3\",\"site_id\":\"site-b\",\"site_name\":\"Harbour Flats\","
            + "\"health\":0.91,\"health_state\":\"healthy\",\"risk_score\":0.09,"
            + "\"ttf_band\":\">30 d\",\"event_count\":0,\"rank\":2,\"tick\":100,\"asset_time_h\":100.0}]}";

        private const string TurbinesJson =
            "{\"site\":{\"id\":\"site-b\",\"name\":\"Harbour Flats\",\"lat\":54.903,\"lon\":10.144,"
            + "\"biome\":\"offshore\",\"terrain_seed\":23,\"wind_dir\":265.0,\"turbine_count\":2,"
            + "\"turbine_ids\":[\"T3\",\"T8\"]},"
            + "\"turbines\":["
            + "{\"id\":\"T3\",\"site_id\":\"site-b\",\"position\":{\"x\":0.0,\"y\":0.0},"
            + "\"seed\":3,\"age\":5.9,\"rated_power\":4000.0,\"noise_level\":1.2},"
            + "{\"id\":\"T8\",\"site_id\":\"site-b\",\"position\":{\"x\":640.0,\"y\":-40.0},"
            + "\"seed\":8,\"age\":2.1,\"rated_power\":3600.0,\"noise_level\":0.95}]}";

        [Test]
        public void SitesPayloadCarriesIdsCountsAndCoordinates()
        {
            SiteListPayload payload = JsonUtility.FromJson<SiteListPayload>(SitesJson);

            Assert.That(payload, Is.Not.Null);
            Assert.That(payload.sites, Has.Length.EqualTo(2));
            Assert.That(payload.sites[0].id, Is.EqualTo("site-a"));
            Assert.That(payload.sites[0].DisplayName, Is.EqualTo("North Ridge"));
            Assert.That(payload.sites[1].turbine_ids, Is.EqualTo(new[] { "T3" }));
            Assert.That(payload.sites[0].terrain_seed, Is.EqualTo(11));
        }

        [Test]
        public void SiteTurbinesCarryTheFleetConfiguration()
        {
            SiteTurbinesPayload payload = JsonUtility.FromJson<SiteTurbinesPayload>(TurbinesJson);

            Assert.That(payload.turbines, Has.Length.EqualTo(2));
            Assert.That(payload.turbines[0].id, Is.EqualTo("T3"));
            Assert.That(payload.turbines[0].site_id, Is.EqualTo("site-b"));
            Assert.That(payload.turbines[1].GroundPosition.x, Is.EqualTo(640f));
            Assert.That(payload.turbines[1].noise_level, Is.EqualTo(0.95f).Within(1e-4f));
        }

        [Test]
        public void RiskRowsResolveById()
        {
            FleetRiskPayload fleet = JsonUtility.FromJson<FleetRiskPayload>(RiskJson);

            Assert.That(fleet.Row("T2").health, Is.EqualTo(0.42f).Within(1e-4f));
            Assert.That(fleet.Row("T99"), Is.Null);
        }

        [Test]
        public void AtRiskCountsOnlyTheMachinesThatNeedAttention()
        {
            FleetRiskPayload fleet = JsonUtility.FromJson<FleetRiskPayload>(RiskJson);

            Assert.That(FleetRisk.AtRiskCount(fleet, "site-a"), Is.EqualTo(1));
            Assert.That(FleetRisk.AtRiskCount(fleet, "site-b"), Is.EqualTo(0));
            Assert.That(FleetRisk.AtRiskCount(fleet, "site-z"), Is.EqualTo(0));
        }

        [Test]
        public void WorstHealthIgnoresOtherSites()
        {
            FleetRiskPayload fleet = JsonUtility.FromJson<FleetRiskPayload>(RiskJson);

            Assert.That(FleetRisk.WorstHealth(fleet, "site-b"), Is.EqualTo(0.91f).Within(1e-4f));
            Assert.That(FleetRisk.WorstHealth(fleet, "site-a"), Is.EqualTo(0.42f).Within(1e-4f));
        }

        [Test]
        public void ColourEscalatesFromHealthyToCritical()
        {
            var healthy = new FleetRiskRow { health = 1f, health_state = "healthy" };
            var warning = new FleetRiskRow { health = 0.7f, health_state = "warning" };
            var critical = new FleetRiskRow { health = 0.3f, health_state = "critical" };

            // How red it reads: green loses, red wins, critical is the most alarming of all.
            Assert.That(Alertness(FleetRisk.ColorFor(healthy)),
                Is.LessThan(Alertness(FleetRisk.ColorFor(warning))));
            Assert.That(Alertness(FleetRisk.ColorFor(warning)),
                Is.LessThan(Alertness(FleetRisk.ColorFor(critical))));
            Assert.That(FleetRisk.ColorFor(healthy).g,
                Is.GreaterThan(FleetRisk.ColorFor(critical).g));
            Assert.That(FleetRisk.IsAtRisk(healthy), Is.False);
            Assert.That(FleetRisk.IsAtRisk(warning), Is.True);
            Assert.That(FleetRisk.IsAtRisk(critical), Is.True);
        }

        [Test]
        public void MissingHealthStateFallsBackToTheHealthValue()
        {
            // An older service without the state field: the health score is richer
            // than nothing, and the badge must not silently go green.
            var row = new FleetRiskRow { health = 0.5f, health_state = string.Empty };

            Assert.That(FleetRisk.IsAtRisk(row), Is.True);
            Assert.That(FleetRisk.ColorFor(row).r, Is.GreaterThan(0.8f));
        }

        /// <summary>How red a badge reads: green loses, red wins.</summary>
        private static float Alertness(Color color)
        {
            return 1f - color.g;
        }
    }
}