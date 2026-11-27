using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Jarvis.Tools;

/// <summary>Weather, news, quick facts, web search, YouTube, websites.</summary>
public static class WebTools
{
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("JarvisDesktopAssistant/1.0");
        return http;
    }

    public static void Register(ToolRegistry r, ToolContext ctx)
    {
        r.Add(new Tool
        {
            Name = "get_weather",
            Description = "Get the current weather and today's forecast for a city. Leave city empty for the user's current location.",
            Parameters = Schema.Of(("city", "string", "City name, e.g. Chennai", false)),
            Run = a => Weather(a.Str("city")),
        });

        r.Add(new Tool
        {
            Name = "get_news",
            Description = "Get the latest news headlines, optionally about a topic (e.g. technology, cricket, stock market).",
            Parameters = Schema.Of(("topic", "string", "Optional topic", false)),
            Run = a => News(a.Str("topic"), ctx.Config.NewsRegion),
        });

        r.Add(new Tool
        {
            Name = "lookup",
            Description = "Look up a fact, person, place or definition online (Wikipedia / DuckDuckGo) and return a short summary.",
            Parameters = Schema.Of(("query", "string", "What to look up", true)),
            Run = a => Lookup(a.Str("query")),
        });

        r.Add(new Tool
        {
            Name = "web_search",
            Description = "Open a Google search for the query in the browser.",
            Parameters = Schema.Of(("query", "string", "Search text", true)),
            Run = a =>
            {
                Shell.Open("https://www.google.com/search?q=" + Uri.EscapeDataString(a.Str("query")));
                return Task.FromResult($"Opened Google results for '{a.Str("query")}'.");
            },
        });

        r.Add(new Tool
        {
            Name = "play_youtube",
            Description = "Play a song or video on YouTube in the browser.",
            Parameters = Schema.Of(("query", "string", "Song / video to play", true)),
            Run = a => PlayYouTube(a.Str("query")),
        });

        r.Add(new Tool
        {
            Name = "open_website",
            Description = "Open a website in the browser, e.g. youtube.com, gmail.com, github.com.",
            Parameters = Schema.Of(("url", "string", "Website address", true)),
            Run = a =>
            {
                var url = a.Str("url");
                if (!url.Contains("://")) url = "https://" + url;
                Shell.Open(url);
                return Task.FromResult($"Opened {url}.");
            },
        });
    }

    private static async Task<string> Weather(string city)
    {
        // wttr.in: free, no API key. %l location, %C condition, %t temp, %f feels like, %h humidity, %w wind.
        var place = Uri.EscapeDataString(city.Trim());
        var now = await Http.GetStringAsync($"https://wttr.in/{place}?m&format=%l:+%C,+%t+(feels+like+%f),+humidity+%h,+wind+%w");
        string forecast = "";
        try
        {
            var json = JsonNode.Parse(await Http.GetStringAsync($"https://wttr.in/{place}?format=j1"));
            var today = json?["weather"]?[0];
            if (today is not null)
                forecast = $" Today: min {today["mintempC"]}°C, max {today["maxtempC"]}°C, chance of rain {today["hourly"]?[4]?["chanceofrain"]}%.";
        }
        catch { /* forecast is optional */ }
        return now.Trim() + forecast;
    }

    private static async Task<string> News(string topic, string region)
    {
        var lang = $"hl=en-{region}&gl={region}&ceid={region}:en";
        var url = string.IsNullOrWhiteSpace(topic)
            ? $"https://news.google.com/rss?{lang}"
            : $"https://news.google.com/rss/search?q={Uri.EscapeDataString(topic)}&{lang}";
        var xml = XDocument.Parse(await Http.GetStringAsync(url));
        var titles = xml.Descendants("item").Select(i => (string?)i.Element("title")).Where(t => t is not null).Take(6).ToList();
        return titles.Count == 0 ? "No news found." : "Headlines:\n" + string.Join("\n", titles);
    }

    private static async Task<string> Lookup(string query)
    {
        try
        {
            var ddg = JsonNode.Parse(await Http.GetStringAsync(
                $"https://api.duckduckgo.com/?q={Uri.EscapeDataString(query)}&format=json&no_html=1&skip_disambig=1"));
            var answer = ddg?["Answer"]?.ToString();
            if (!string.IsNullOrWhiteSpace(answer)) return answer;
            var abs = ddg?["AbstractText"]?.ToString();
            if (!string.IsNullOrWhiteSpace(abs)) return Short(abs);
        }
        catch { /* try Wikipedia */ }

        var search = JsonNode.Parse(await Http.GetStringAsync(
            $"https://en.wikipedia.org/w/api.php?action=opensearch&limit=1&format=json&search={Uri.EscapeDataString(query)}"));
        var title = search?[1]?[0]?.ToString();
        if (string.IsNullOrWhiteSpace(title)) return $"No quick answer found for '{query}'. Offer to open a web search instead.";

        var summary = JsonNode.Parse(await Http.GetStringAsync(
            $"https://en.wikipedia.org/api/rest_v1/page/summary/{Uri.EscapeDataString(title.Replace(' ', '_'))}"));
        var extract = summary?["extract"]?.ToString();
        return string.IsNullOrWhiteSpace(extract) ? $"No quick answer found for '{query}'." : $"{title}: {Short(extract)}";

        static string Short(string s) => s.Length > 800 ? s[..800] + "..." : s;
    }

    private static async Task<string> PlayYouTube(string query)
    {
        var searchUrl = "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(query);
        try
        {
            var html = await Http.GetStringAsync(searchUrl);
            var m = Regex.Match(html, "\"videoId\":\"([\\w-]{11})\"");
            if (m.Success)
            {
                Shell.Open($"https://www.youtube.com/watch?v={m.Groups[1].Value}");
                return $"Playing '{query}' on YouTube.";
            }
        }
        catch { /* fall back to results page */ }
        Shell.Open(searchUrl);
        return $"Opened YouTube results for '{query}'.";
    }
}
