namespace Cockpit.Infrastructure;

internal readonly record struct ConnectionBackoff(int Failures, long FailedAt)
{
    public bool IsWaiting(TimeProvider time) => Failures > 0 && time.GetElapsedTime(FailedAt) <
        TimeSpan.FromSeconds(Math.Min(10 * Math.Pow(2, Failures - 1), 300));

    public ConnectionBackoff Failed(TimeProvider time) => new(Math.Min(Failures + 1, 6), time.GetTimestamp());
}
