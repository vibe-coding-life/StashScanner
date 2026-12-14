using System.Drawing;

namespace StashLens.Recognition;

/// <summary>Bounded delayed-tooltip retries, never continuous stationary scanning.</summary>
public sealed class HoverLookupPolicy
{
    private Point? _anchor;
    private TimeSpan _movedAt,_attemptedAt=TimeSpan.MinValue;
    private bool _attempted;
    public int Attempt {get;private set;}
    public void Reset(){_anchor=null;_attempted=false;Attempt=0;}
    public void Complete(bool confirmed)
    {
        if(!confirmed&&Attempt<3)_attempted=false;
    }
    public void CancelAttempt()
    {
        // Navigation interrupted this frame; it is not a completed recognition miss.
        Attempt=Math.Max(0,Attempt-1);_attempted=false;
    }
    public static bool SamePlace(Point a,Point b)=>Math.Abs(a.X-b.X)<=8&&Math.Abs(a.Y-b.Y)<=8;
    public bool ShouldLookup(Point cursor,TimeSpan now)
    {
        if(_anchor is null||!SamePlace(_anchor.Value,cursor))
        {_anchor=cursor;_movedAt=now;_attempted=false;Attempt=0;return false;}
        if(_attempted||now-_movedAt<TimeSpan.FromSeconds(1)||(_attemptedAt!=TimeSpan.MinValue&&now-_attemptedAt<TimeSpan.FromSeconds(2)))return false;
        _attempted=true;_attemptedAt=now;Attempt++;return true;
    }
}
