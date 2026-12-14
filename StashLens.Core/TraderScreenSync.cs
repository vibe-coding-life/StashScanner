using System.Drawing;
using System.Text.RegularExpressions;
namespace StashLens.Recognition;

public sealed record TraderSyncState(string TraderId,string TraderName,bool Confirmed,TimeSpan? Countdown,string Reason);

public static class TraderScreenSync
{
    public static (IReadOnlyList<TraderSyncState> States, IReadOnlyList<TraderCountdown> Timers) MergePasses(
        IEnumerable<(DateTimeOffset CapturedAt, IReadOnlyList<TraderSyncState> States)> passes)
    {
        var observations = new Dictionary<string, (TraderSyncState State, DateTimeOffset CapturedAt)>();
        foreach (var pass in passes.OrderBy(p => p.CapturedAt))
        {
            foreach (var next in pass.States)
            {
                if (!observations.TryGetValue(next.TraderId, out var previous) || !previous.State.Confirmed)
                {
                    observations[next.TraderId] = (next, pass.CapturedAt);
                    continue;
                }

                // Each candidate has already passed the native checks for its own frame.
                // A repeated clock must not move the original absolute deadline forward.
                // Accept a new clock once the old read has reached its reset boundary.
                if (next.Confirmed && next.Countdown != previous.State.Countdown
                    && previous.State.Countdown is TimeSpan remaining && pass.CapturedAt > previous.CapturedAt
                    && pass.CapturedAt >= previous.CapturedAt + remaining)
                    observations[next.TraderId] = (next, pass.CapturedAt);
            }
        }

        var states = new List<TraderSyncState>();
        var timers = new List<TraderCountdown>();
        foreach (var trader in TraderWatch.Traders)
        {
            if (!observations.TryGetValue(trader.Id, out var observation))
            {
                states.Add(new(trader.Id, trader.Name, false, null, "Trader name not read"));
                continue;
            }
            states.Add(observation.State);
            if (observation.State.Confirmed && observation.State.Countdown is TimeSpan time && time > TimeSpan.Zero)
                timers.Add(new(trader.Id, trader.Name, observation.CapturedAt + time, "screen"));
        }
        return (states, timers);
    }

    public static string NormalizeName(string text)=>Regex.Replace(text.ToUpperInvariant(),"[^A-Z]","");
    public static IReadOnlyList<Rectangle> TimerRegions(MarketWord anchor,IReadOnlyList<MarketWord> pageWords,IReadOnlyList<MarketWord>? nameAnchors=null)
    {
        // A broad line includes the restock symbol and rating. Use those page reads
        // only to locate the six clock digits, then OCR their original pixels again.
        double centre=anchor.Bounds.Left+anchor.Bounds.Width/2d;
        bool Local(MarketWord w,MarketWord name)=>w.Scope=="page"&&w.Bounds.Top>name.Bounds.Bottom+name.Bounds.Height
            &&w.Bounds.Top<=name.Bounds.Bottom+name.Bounds.Height*6&&w.Bounds.Height<=name.Bounds.Height*1.5
            &&Math.Abs(w.Bounds.Left+w.Bounds.Width/2d-(name.Bounds.Left+name.Bounds.Width/2d))<=name.Bounds.Height*4;
        int Digits(MarketWord w)=>w.Text.Count(c=>char.IsDigit(c)||c is 'O' or 'o' or '@');
        var local=pageWords.Where(w=>w.Scope=="page"&&w.Bounds.Top>anchor.Bounds.Bottom+anchor.Bounds.Height
            &&w.Bounds.Top<=anchor.Bounds.Bottom+anchor.Bounds.Height*6
            &&Math.Abs(w.Bounds.Left+w.Bounds.Width/2d-centre)<=anchor.Bounds.Height*4
            &&w.Bounds.Height<=anchor.Bounds.Height*1.5
            &&w.Text.Count(c=>char.IsDigit(c)||c is 'O' or 'o' or '@')>=4)
            .ToArray();
        var regions=local.Select(w=>Rectangle.Inflate(w.Bounds,1,2)).Distinct().Take(8).ToList();
        if(nameAnchors is not null&&!local.Any(w=>Digits(w)==6))
        {
            // Other columns locate the common timer row/width, never its value.
            var peers=nameAnchors.Select(name=>new {Name=name,Clock=pageWords.Where(w=>Local(w,name)&&Digits(w)==6).OrderByDescending(w=>w.Confidence).FirstOrDefault()})
                .Where(p=>p.Clock is not null).ToArray();
            if(peers.Length>=3)
            {
                double Median(IEnumerable<double> values){var a=values.Order().ToArray();return a[a.Length/2];}
                double width=Median(peers.Select(p=>(double)p.Clock!.Bounds.Width)),height=Median(peers.Select(p=>(double)p.Clock!.Bounds.Height));
                double offset=Median(peers.Select(p=>p.Clock!.Bounds.Left+p.Clock.Bounds.Width/2d-p.Name.Bounds.Left-p.Name.Bounds.Width/2d));
                double y=Median(peers.Select(p=>(double)p.Clock!.Bounds.Top));
                regions.Add(Rectangle.Inflate(new((int)Math.Round(centre+offset-width/2),(int)y,(int)width,(int)height),2,3));
            }
        }
        return regions;
    }
    private static bool ScreenDuration(string text,out TimeSpan duration)
    {
        if(TraderWatch.TryDuration(text,out duration))return true;
        duration=TimeSpan.Zero;return Regex.IsMatch(text,@"^0{1,2}:00:00$");
    }
    public static bool TryClock(string text,out TimeSpan duration)
    {
        duration=default;
        var matches=Regex.Matches(text.ToUpperInvariant(),@"(?<![0-9O@])([0-9O@]{1,2})\s*[:.]\s*([0-9O@]{2})\s*[:.]\s*([0-9O@]{2})(?![0-9O@])");
        if(matches.Count!=1)return false;
        var m=matches[0];
        return ScreenDuration(string.Join(":",Enumerable.Range(1,3).Select(i=>m.Groups[i].Value.Replace('O','0').Replace('@','0'))),out duration);
    }
    public static bool TryClock(MarketWord word,out TimeSpan duration)
    {
        duration=default;
        if(word.Text.Count(c=>char.IsDigit(c)||c is 'O' or 'o' or '@')!=6
            ||!Regex.IsMatch(word.Text,@"^[0-9O@:.\s]+$",RegexOptions.IgnoreCase))return false;
        if(TryClock(word.Text,out duration))return true;
        // A tight clock crop may lose punctuation in OCR. Keep every observed
        // digit: never pad a missing digit or read arbitrary page numbers as time.
        if(!word.Scope.StartsWith("trader-clock",StringComparison.Ordinal)||!Regex.IsMatch(word.Text,@"^[0-9:.\s]+$"))return false;
        string digits=new(word.Text.Where(char.IsDigit).ToArray());
        return digits.Length==6&&ScreenDuration(digits[..2]+":"+digits[2..4]+":"+digits[4..],out duration);
    }
    public static IReadOnlyList<TraderCountdown> Recognize(IReadOnlyList<MarketWord> words,DateTimeOffset capturedAt)
        =>ReadStates(words).Where(s=>s.Confirmed&&s.Countdown>TimeSpan.Zero).Select(s=>new TraderCountdown(s.TraderId,s.TraderName,capturedAt+s.Countdown!.Value,"screen")).ToArray();
    public static IReadOnlyList<TraderSyncState> ReadStates(IReadOnlyList<MarketWord> words)
    {
        bool Native(MarketWord w)=>w.Confidence>=.75&&w.Confidence<=1&&!string.IsNullOrWhiteSpace(w.InputIdentity);
        var anchors=words.Where(Native).Select(w=>(Word:w,Trader:TraderWatch.Traders.FirstOrDefault(t=>NormalizeName(t.Name)==NormalizeName(w.Text))))
            .Where(v=>v.Trader is not null).GroupBy(v=>v.Trader!.Id).Select(g=>new {Trader=g.First().Trader!,Words=g.Select(x=>x.Word).ToArray(),Bounds=g.OrderByDescending(v=>v.Word.Confidence).First().Word.Bounds})
            .OrderBy(v=>v.Bounds.Left+v.Bounds.Width/2d).ToArray();
        var result=new List<TraderSyncState>();
        foreach(var anchor in anchors)
        {
            bool confirmed=anchor.Words.Any(a=>anchor.Words.Any(b=>a.InputIdentity!=b.InputIdentity&&a.Bounds.IntersectsWith(b.Bounds)));
            if(!confirmed){result.Add(new(anchor.Trader.Id,anchor.Trader.Name,false,null,"Name needs another native reading"));continue;}
            double centre=anchor.Bounds.Left+anchor.Bounds.Width/2d;
            double halfWidth=Math.Max(35,anchor.Bounds.Height*4);
            var clocks=words.Where(w=>w.Confidence>=0&&w.Confidence<=1&&!string.IsNullOrWhiteSpace(w.InputIdentity)).Where(w=>w.Bounds.Top>=anchor.Bounds.Bottom-2&&w.Bounds.Top<=anchor.Bounds.Bottom+anchor.Bounds.Height*6
                &&Math.Abs(w.Bounds.Left+w.Bounds.Width/2d-centre)<=halfWidth
                &&anchors.OrderBy(a=>Math.Abs(a.Bounds.Left+a.Bounds.Width/2d-(w.Bounds.Left+w.Bounds.Width/2d))).First()==anchor)
                .Select(w=>(Word:w,Valid:TryClock(w,out var time),Time:time)).Where(x=>x.Valid).ToArray();
            bool Pair(IEnumerable<MarketWord> values)
            {
                var list=values.ToArray();return list.Any(a=>list.Any(b=>a.InputIdentity!=b.InputIdentity&&a.Bounds.IntersectsWith(b.Bounds)));
            }
            var candidates=clocks.GroupBy(c=>c.Time).Where(g=>Pair(g.Select(c=>c.Word).Where(Native))).ToArray();
            bool Raw(MarketWord word)=>word.Scope!="trader-clock-glyphs";
            // Symbol certainty was overconfident for stylised zeros. A reproducible
            // whole-clock read outranks rival glyph-only interpretations. No value
            // is assembled from votes over individual digits or copied from peers.
            var whole=candidates.Where(g=>Pair(g.Select(c=>c.Word).Where(w=>Raw(w)&&w.Confidence>=.75))).ToArray();
            var contextual=candidates.Where(g=>g.Any(c=>c.Word.Scope=="page"&&c.Word.Confidence>=.75)
                &&Pair(g.Where(c=>c.Word.Scope.StartsWith("trader-clock",StringComparison.Ordinal)).Select(c=>c.Word).Where(Native))).ToArray();
            var supported=candidates.Where(g=>Pair(g.Select(c=>c.Word).Where(w=>Raw(w)&&w.Confidence>=.50))
                &&g.Any(c=>Raw(c.Word)&&c.Word.Confidence>=.70)).ToArray();
            var preferred=contextual.Length>0?contextual:whole.Length>0?whole:supported.Length>0?supported:candidates;
            if(preferred.Length!=1||clocks.Any(c=>c.Time!=preferred[0].Key&&Raw(c.Word)
                &&(c.Word.Confidence>=.85||c.Word.Scope=="page"&&c.Word.Confidence>=.75)))
            {result.Add(new(anchor.Trader.Id,anchor.Trader.Name,false,null,preferred.Length>1?"Conflicting whole-clock readings":"Countdown needs two consistent native readings"));continue;}
            string reason=preferred[0].Key==TimeSpan.Zero?"No active restock countdown":contextual.Length>0?"Synced from contextual clock and two native crop readings":whole.Length>0?"Synced from complete whole-clock readings":supported.Length>0?"Synced from whole-clock and native-symbol agreement":"Synced from consistent native readings";
            result.Add(new(anchor.Trader.Id,anchor.Trader.Name,true,preferred[0].Key,reason));
        }
        foreach(var trader in TraderWatch.Traders.Where(t=>result.All(s=>s.TraderId!=t.Id)))
            result.Add(new(trader.Id,trader.Name,false,null,"Trader name not read"));
        return result;
    }
}
