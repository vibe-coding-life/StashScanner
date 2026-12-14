namespace StashLens.Recognition;

public sealed record TraderIdentity(string Id,string Name);
public sealed record TraderCountdown(string TraderId,string TraderName,DateTimeOffset ResetsAt,string Source,bool Notified=false);

public static class TraderWatch
{
    public static IReadOnlyList<TraderIdentity> Traders {get;} = [
        new("54cb50c76803fa8b248b4571","Prapor"),new("54cb57776803fa99248b456e","Therapist"),
        new("58330581ace78e27b8b10cee","Skier"),new("5935c25fb3acc3127c3d8cd9","Peacekeeper"),
        new("5a7c2eca46aef81a7ca2145d","Mechanic"),new("5ac3b934156ae10c4430e83c","Ragman"),
        new("5c0647fdd443bc2504c2d371","Jaeger"),new("6617beeaa9cfa777ca915b7c","Ref"),
        new("579dc571d53a0658a154fbec","Fence")];
    public static List<TraderCountdown> Copy(IEnumerable<TraderCountdown>? values)=>
        (values??[]).Where(v=>v is not null&&v.ResetsAt.Year is >=2020 and <=2100&&Traders.Any(t=>t.Id==v.TraderId))
        .GroupBy(v=>v.TraderId).Take(Traders.Count).Select(g=>g.Last() with {TraderName=Traders.Single(t=>t.Id==g.Key).Name,Source=g.Last().Source is "live" or "screen"?g.Last().Source:"manual"}).ToList();
    public static bool TryDuration(string text,out TimeSpan duration)
    {
        duration=default;var parts=text.Trim().Split(':');
        if(parts.Length!=3||parts.Any(p=>p.Length==0||p.Any(c=>c<'0'||c>'9'))||!int.TryParse(parts[0],out int h)||!int.TryParse(parts[1],out int m)||!int.TryParse(parts[2],out int s)
            ||h>72||m>59||s>59)return false;
        duration=TimeSpan.FromSeconds(h*3600+m*60+s);return duration>TimeSpan.Zero&&duration<=TimeSpan.FromHours(72);
    }
    public static TimeSpan Remaining(TraderCountdown timer,DateTimeOffset now)=>timer.ResetsAt>now?timer.ResetsAt-now:TimeSpan.Zero;
    public static bool IsDue(TraderCountdown timer,DateTimeOffset now)=>!timer.Notified&&now>=timer.ResetsAt;
    public static string Format(TimeSpan duration)=>$"{(long)Math.Ceiling(Math.Max(0,duration.TotalSeconds))/3600:00}:{((long)Math.Ceiling(Math.Max(0,duration.TotalSeconds))%3600)/60:00}:{(long)Math.Ceiling(Math.Max(0,duration.TotalSeconds))%60:00}";
}
