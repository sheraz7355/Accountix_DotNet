using System.Threading.RateLimiting;
using Accountix.Platform.Audit;

namespace Accountix.Platform.Services;

/// <summary>
/// The sign-up page is open to everyone, and says whether an email or phone is already registered. One address
/// gets enough tries to fill in the form, not enough to run through a list of emails or to flood the requests.
/// </summary>
public sealed class SignupLimit : IDisposable
{
    public const int ChecksPerMinute = 30, RequestsPerQuarterHour = 10;

    private readonly PartitionedRateLimiter<string> _checks = PerAddress(ChecksPerMinute, TimeSpan.FromMinutes(1));
    private readonly PartitionedRateLimiter<string> _requests = PerAddress(RequestsPerQuarterHour, TimeSpan.FromMinutes(15));

    public bool MayCheck(HttpContext http) => May(_checks, http);
    public bool MayRequest(HttpContext http) => May(_requests, http);

    private static bool May(PartitionedRateLimiter<string> limiter, HttpContext http)
    {
        if (AuditWho.ClientIp(http) is not { } ip) return true;     // no connection behind it: a test host
        using var lease = limiter.AttemptAcquire(ip);
        return lease.IsAcquired;
    }

    private static PartitionedRateLimiter<string> PerAddress(int times, TimeSpan window) =>
        PartitionedRateLimiter.Create<string, string>(ip => RateLimitPartition.GetFixedWindowLimiter(ip,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = times, Window = window, QueueLimit = 0 }));

    public void Dispose()
    {
        _checks.Dispose();
        _requests.Dispose();
    }
}
