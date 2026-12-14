using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StashLens.Recognition;

public sealed record GoonReport(string Map,DateTimeOffset? ReportedAt,DateTimeOffset CheckedAt);

public static class GoonTracking
{
    public const string Source="https://www.tarkov-goon-tracker.com/";
    public static readonly TimeSpan RefreshInterval=TimeSpan.FromMinutes(5);
    private static readonly string[] Maps=["Woods","Customs","Shoreline","Lighthouse"];
    public static GoonReport? Parse(string html,DateTimeOffset checkedAt)
    {
        if(html.Length>2*1024*1024)throw new InvalidDataException("Goons response exceeds size limit.");
        var script=Regex.Match(html,"<script\\b[^>]*\\bid=[\"']__NEXT_DATA__[\"'][^>]*>(.*?)</script>",RegexOptions.Singleline|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));
        if(script.Success)
        {
            using var json=JsonDocument.Parse(script.Groups[1].Value);
            if(json.RootElement.TryGetProperty("props",out var props)&&props.TryGetProperty("pageProps",out var page)&&page.TryGetProperty("trackings",out var trackings)&&trackings.ValueKind==JsonValueKind.Array)
            {
                var reports=new List<GoonReport>();
                foreach(var entry in trackings.EnumerateArray())
                {
                    if(!entry.TryGetProperty("map",out var map)||map.ValueKind!=JsonValueKind.Object||!map.TryGetProperty("name",out var name)||name.ValueKind!=JsonValueKind.String
                        ||!entry.TryGetProperty("currentDate",out var date)||date.ValueKind!=JsonValueKind.String)continue;
                    string? canonical=Maps.FirstOrDefault(m=>string.Equals(m,name.GetString(),StringComparison.OrdinalIgnoreCase));
                    if(canonical is null||!DateTimeOffset.TryParse(date.GetString(),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var reportedAt)
                        ||reportedAt>checkedAt.AddMinutes(2))continue;
                    reports.Add(new(canonical,reportedAt,checkedAt));
                }
                return reports.OrderByDescending(r=>r.ReportedAt).FirstOrDefault();
            }
        }
        // The public heading is a fallback for a changed page schema. Never bind generated CSS classes.
        var heading=Regex.Match(html,@"The Goons were last seen on:\s*(?:<!--.*?-->\s*)?<span\b[^>]*>\s*([^<]+)\s*</span>",RegexOptions.Singleline|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));
        string? fallback=heading.Success?Maps.FirstOrDefault(m=>string.Equals(m,WebUtility.HtmlDecode(heading.Groups[1].Value).Trim(),StringComparison.OrdinalIgnoreCase)):null;
        return fallback is null?null:new(fallback,null,checkedAt);
    }
    public static bool IsValid(GoonReport report,DateTimeOffset now)=>Maps.Contains(report.Map)&&report.CheckedAt<=now.AddMinutes(2)
        &&(report.ReportedAt is null||report.ReportedAt<=now.AddMinutes(2));
    public static string Label(GoonReport report,DateTimeOffset now,bool unavailable=false)
    {
        double minutes=Math.Max(0,(now-(report.ReportedAt??report.CheckedAt)).TotalMinutes);
        string age=minutes<1?"just now":minutes<60?$"{(int)minutes}m ago":minutes<1440?$"{(int)(minutes/60)}h ago":$"{(int)(minutes/1440)}d ago";
        return $"Goons last reported: {report.Map} · {(report.ReportedAt is null?"checked ":"")}{age}"+(unavailable?" · offline":"");
    }
}
