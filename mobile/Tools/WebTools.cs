using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using JarvisMobile.Core;

namespace JarvisMobile.Tools;

/// <summary>Weather, news, facts, web search, YouTube, Spotify, websites.</summary>
public static class WebTools
{
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = Net.CreateClient(TimeSpan.FromSeconds(15));
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Linux; Android 14) JarvisMobile/1.0");
        return http;
    }

    public static void Register(ToolRegistry r, ToolContext ctx)
    {
        r.Add(new Tool
        {
            Name = "get_weather",
            Description = "Current weather and today's forecast for a city. Leave city empty for the user's current area.",
            Parameters = [("city", "string", "City name", false)],
            Run = a => Weather(a.Str("city")),
        });

        r.Add(new Tool
        {
            Name = "get_news",
            Description = "Latest news headlines, optionally about a topic (cricket, technology, Tamil Nadu, stock market...).",
            Parameters = [("topic", "string", "Optional topic", false)],
            Run = a => News(a.Str("topic")),
        });

        r.Add(new Tool
        {
            Name = "lookup",
            Description = "Look up facts about a person, place, event or thing on Wikipedia (use for recent or specific facts).",
            Parameters = [("query", "string", "What to look up", true)],
            Run = a => Lookup(a.Str("query")),
        });

        r.Add(new Tool
        {
            Name = "web_search",
            Description = "Open a Google search in the browser.",
            Parameters = [("query", "string", "Search text", true)],
            Run = a => Task.FromResult(Droid.OpenUri("https://www.google.com/search?q=" + Uri.EscapeDataString(a.Str("query")))
                ? "Opened Google results." : "Error: no browser found."),
        });

        r.Add(new Tool
        {
            Name = "open_website",
            Description = "Open a website, e.g. amazon.in, irctc.co.in.",
            Parameters = [("url", "string", "Website address", true)],
            Run = a =>
            {
                var url = a.Str("url");
                if (!url.Contains("://")) url = "https://" + url;
                return Task.FromResult(Droid.OpenUri(url) ? $"Opened {url}." : "Error: no browser found.");
            },
        });

        r.Add(new Tool
        {
            Name = "play_youtube",
            Description = "Play a song or video on YouTube.",
            Parameters = [("query", "string", "Song or video", true)],
            Run = a => PlayYouTube(a.Str("query")),
        });

        r.Add(new Tool
        {
            Name = "play_spotify",
            Description = "Search and play music in Spotify.",
            Parameters = [("query", "string", "Song, artist or playlist", true)],
            Run = a => Task.FromResult(Droid.OpenUri("spotify:search:" + Uri.EscapeDataString(a.Str("query")))
                ? "Opened Spotify search." : "Error: Spotify is not installed."),
        });
    }

    private static async Task<string> Weather(string city)
    {
        var place = Uri.EscapeDataString(city.Trim());
        var now = await Net.GetStringAsync(Http, $"https://wttr.in/{place}?m&format=%l:+%C,+%t+(feels+like+%f),+humidity+%h,+wind+%w");
        try
        {
            var today = JsonNode.Parse(await Net.GetStringAsync(Http, $"https://wttr.in/{place}?format=j1"))?["weather"]?[0];
            if (today is not null)
                now += $". Today min {today["mintempC"]}°C, max {today["maxtempC"]}°C, chance of rain {today["hourly"]?[4]?["chanceofrain"]}%.";
        }
        catch { /* forecast optional */ }
        return now.Trim();
    }

    private static async Task<string> News(string topic)
    {
        const string lang = "hl=en-IN&gl=IN&ceid=IN:en";
        var url = string.IsNullOrWhiteSpace(topic)
            ? $"https://news.google.com/rss?{lang}"
            : $"https://news.google.com/rss/search?q={Uri.EscapeDataString(topic)}&{lang}";
        var xml = XDocument.Parse(await Net.GetStringAsync(Http, url));
        var titles = xml.Descendants("item").Select(i => (string?)i.Element("title")).OfType<string>().Take(6).ToList();
        return titles.Count == 0 ? "No news found." : "Headlines:\n" + string.Join("\n", titles);
    }

    private static async Task<string> Lookup(string query)
    {
        var search = JsonNode.Parse(await Net.GetStringAsync(Http, 
            $"https://en.wikipedia.org/w/api.php?action=opensearch&limit=1&format=json&search={Uri.EscapeDataString(query)}"));
        var title = search?[1]?[0]?.ToString();
        if (string.IsNullOrWhiteSpace(title)) return $"Nothing found on Wikipedia for '{query}'. Answer from your own knowledge or offer a web search.";
        var summary = JsonNode.Parse(await Net.GetStringAsync(Http, 
            $"https://en.wikipedia.org/api/rest_v1/page/summary/{Uri.EscapeDataString(title.Replace(' ', '_'))}"));
        var extract = summary?["extract"]?.ToString() ?? "";
        return $"{title}: {(extract.Length > 900 ? extract[..900] + "..." : extract)}";
    }

    private static async Task<string> PlayYouTube(string query)
    {
        var results = "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(query);
        try
        {
            var m = Regex.Match(await Net.GetStringAsync(Http, results), "\"videoId\":\"([\\w-]{11})\"");
            if (m.Success && Droid.OpenUri($"https://www.youtube.com/watch?v={m.Groups[1].Value}"))
                return $"Playing '{query}' on YouTube.";
        }
        catch { /* fall back to the results page */ }
        return Droid.OpenUri(results) ? $"Opened YouTube results for '{query}'." : "Error: YouTube could not be opened.";
    }
}
