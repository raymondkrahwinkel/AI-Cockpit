using System.Net;
using System.Text.RegularExpressions;

namespace Cockpit.Infrastructure.Mcp;

// The SDK can hide HTTP status codes when negotiation fails. Keep only the response verdict.
internal class McpOAuthResponseObserver : DelegatingHandler
{
    public bool ForbiddenWithoutChallenge { get; private set; }
    public bool InsufficientScope { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            ForbiddenWithoutChallenge |= response.Headers.WwwAuthenticate.Count == 0;
            InsufficientScope |= response.Headers.WwwAuthenticate.Any(challenge =>
                string.Equals(challenge.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
                && challenge.Parameter is { } parameter
                && Regex.IsMatch(parameter, @"(^|[\s,])error\s*=\s*""?insufficient_scope""?\s*(,|$)", RegexOptions.IgnoreCase));
        }

        return response;
    }
}
