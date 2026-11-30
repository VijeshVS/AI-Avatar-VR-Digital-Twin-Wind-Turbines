using System;
using UnityEngine;

namespace Vrar.Fleet
{
    /// <summary>
    /// Wire models for the Phase-4 fleet service. Field names match the Python
    /// payloads exactly so <see cref="JsonUtility"/> can deserialize them without
    /// a converter, and every model is plain data so the tests can build fixtures
    /// without a server.
    /// </summary>
    [Serializable]
    public class SiteListPayload
    {
        public SiteInfo[] sites;
    }

    [Serializable]
    public class SiteInfo
    {
        public string id;
        public string name;
        public float lat;
        public float lon;
        public string biome;
        public int terrain_seed;
        public float wind_dir;
        public int turbine_count;
        public string[] turbine_ids;

        public string DisplayName => string.IsNullOrEmpty(name) ? id : name;
    }

    [Serializable]
    public class SiteTurbinesPayload
    {
        public SiteInfo site;
        public TurbineInfo[] turbines;
    }

    [Serializable]
    public class TurbinePosition
    {
        public float x;
        public float y;
    }

    [Serializable]
    public class TurbineInfo
    {
        public string id;
        public string site_id;
        public TurbinePosition position;
        public int seed;
        public float age;
        public float rated_power;
        public float noise_level;

        public Vector2 GroundPosition => new Vector2(position != null ? position.x : 0f, position != null ? position.y : 0f);
    }

    [Serializable]
    public class FleetRiskPayload
    {
        public string scenario;
        public float t;
        public int turbine_count;
        public FleetRiskRow[] turbines;

        public FleetRiskRow Row(string turbineId)
        {
            foreach (FleetRiskRow row in turbines ?? Array.Empty<FleetRiskRow>())
            {
                if (row != null && row.turbine_id == turbineId)
                {
                    return row;
                }
            }

            return null;
        }
    }

    [Serializable]
    public class FleetRiskRow
    {
        public string turbine_id;
        public string site_id;
        public string site_name;
        public float health;
        public string health_state;
        public float risk_score;
        public string ttf_band;
        public float days_to_critical;
        public int event_count;
        public int rank;
        public int tick;
        public float asset_time_h;
    }

    /// <summary>One alert from the service's SSE stream.</summary>
    [Serializable]
    public class FleetAlert
    {
        public string turbine_id;
        public string event_id;
        public string component;
        public string type;
        public float severity;
        public float asset_time;
        public string message;
        public string status;

        public string Headline =>
            string.IsNullOrEmpty(message)
                ? $"{component} {type}".Trim()
                : message;
    }

    /// <summary>Shared risk rules so the map, the cards and the tests agree.</summary>
    public static class FleetRisk
    {
        public const float AtRiskHealth = 0.85f;

        public static bool IsAtRisk(FleetRiskRow row)
        {
            if (row == null)
            {
                return false;
            }

            return !string.IsNullOrEmpty(row.health_state)
                ? row.health_state != "healthy"
                : row.health < AtRiskHealth;
        }

        public static int AtRiskCount(FleetRiskPayload fleet, string siteId)
        {
            int count = 0;
            foreach (FleetRiskRow row in fleet?.turbines ?? Array.Empty<FleetRiskRow>())
            {
                if (row != null && row.site_id == siteId && IsAtRisk(row))
                {
                    count++;
                }
            }

            return count;
        }

        public static float WorstHealth(FleetRiskPayload fleet, string siteId)
        {
            float worst = 1f;
            bool found = false;
            foreach (FleetRiskRow row in fleet?.turbines ?? Array.Empty<FleetRiskRow>())
            {
                if (row == null || row.site_id != siteId)
                {
                    continue;
                }

                found = true;
                worst = Mathf.Min(worst, row.health);
            }

            return found ? worst : 1f;
        }

        /// <summary>Badge colour: green healthy, amber watch, red at risk.</summary>
        public static Color ColorFor(FleetRiskRow row)
        {
            if (!IsAtRisk(row))
            {
                return new Color(0.30f, 0.78f, 0.42f);
            }

            return row.health < 0.55f
                ? new Color(0.92f, 0.28f, 0.24f)
                : new Color(0.96f, 0.70f, 0.22f);
        }

        public static Color ColorForHealth(float health)
        {
            if (health >= AtRiskHealth)
            {
                return new Color(0.30f, 0.78f, 0.42f);
            }

            return health < 0.55f
                ? new Color(0.92f, 0.28f, 0.24f)
                : new Color(0.96f, 0.70f, 0.22f);
        }
    }
}
