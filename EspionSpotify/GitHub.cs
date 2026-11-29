using System;

namespace EspionSpotify
{
    // The automatic GitHub release check and the self-updater were removed so the app never
    // phones home. This class now only holds the (user-clicked) documentation links.
    internal static class GitHub
    {
        // FAQ / donate still point to the original author (jwallet) as attribution.
        public const string WEBSITE_FAQ_URL = "https://jwallet.github.io/spy-spotify/faq.html";

        public const string WEBSITE_FAQ_SPOTIFY_API_URL =
            "https://jwallet.github.io/spy-spotify/faq.html#media-tags-not-found";

        public const string WEBSITE_DONATE_URL = "https://jwallet.github.io/spy-spotify/donate.html";
    }
}
