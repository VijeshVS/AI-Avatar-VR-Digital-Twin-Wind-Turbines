using System;
using UnityEngine;

namespace Vrar.Bootstrap
{
    /// <summary>
    /// Where the telemetry service lives: one validated URL, remembered on the
    /// device so an exported build asks once and then opens straight into the map.
    ///
    /// The command line and environment still win for development, but a build
    /// handed to someone else has neither, so the saved value is what makes it
    /// portable. Validation is deliberately small: http/https, a host, and no
    /// query or fragment. A service may live under a path, so the path is kept.
    /// </summary>
    public static class BackendEndpoint
    {
        public const string PreferenceKey = "vrar.backend.url";
        public const string Default = "http://127.0.0.1:8000";

        /// <summary>The remembered URL, or empty when the build has never been configured.</summary>
        public static string Saved
        {
            get
            {
                string value = PlayerPrefs.GetString(PreferenceKey, string.Empty);
                return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
            }
        }

        public static bool HasSaved => Saved.Length > 0;

        /// <summary>
        /// Accept a URL as a person types it: bare <c>host:port</c> gets http://,
        /// surrounding spaces and a trailing slash are dropped, and everything
        /// that is not an http(s) base URL is refused with a reason.
        /// </summary>
        public static bool TryNormalize(string input, out string endpoint, out string error)
        {
            endpoint = string.Empty;
            error = string.Empty;

            string trimmed = (input ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                error = "Enter the telemetry service URL.";
                return false;
            }

            if (!trimmed.Contains("://"))
            {
                trimmed = "http://" + trimmed;
            }

            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri))
            {
                error = "That does not look like a URL.";
                return false;
            }

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                error = "Use http:// or https://.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(uri.Host))
            {
                error = "The URL needs a host name or IP address.";
                return false;
            }

            if (uri.Query.Length > 0 || uri.Fragment.Length > 0)
            {
                error = "Use the base URL only, without a query or fragment.";
                return false;
            }

            endpoint = trimmed.TrimEnd('/');
            return true;
        }

        public static void Save(string endpoint)
        {
            PlayerPrefs.SetString(PreferenceKey, endpoint);
            PlayerPrefs.Save();
        }

        public static void Clear()
        {
            PlayerPrefs.DeleteKey(PreferenceKey);
            PlayerPrefs.Save();
        }
    }
}
