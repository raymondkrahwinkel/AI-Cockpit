using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Mcp;
using Cockpit.Core.Swarm;
using Cockpit.Infrastructure.Mcp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cockpit.Infrastructure.Swarm;

internal sealed class SwarmKick(SwarmMembershipStore store, SwarmIdentity identity,
    NodeSelfSignedCertificate certificate, ConnectKeyVerifier keys, IMcpServerStore servers,
    SwarmNetworkPolicy network, SwarmManualAddress manual, ILogger<SwarmKick> logger) : ISingletonService
{
    internal event Action<SwarmMember>? RemovalRequested;
    internal void RequestRemoval(SwarmMember member) => RemovalRequested?.Invoke(member);
    private const string MembershipRefusedHeader = "Cockpit-Swarm-Membership-Refused";
    private readonly SemaphoreSlim _deliveryGate = new(1, 1);
    private readonly ConcurrentDictionary<SwarmMemberId, RemovalDelivery> _deliveries = new();
    internal TimeProvider Time { get; init; } = TimeProvider.System;
    internal static string KeyLabel(SwarmMember member) => $"swarm:{member.Id.Value}:{member.Rank}";

    internal async Task<string> ResetAsync(CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            SwarmMembership register;
            try
            {
                register = await store.LoadAsync(ct);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                logger.LogWarning(ex, "Resetting an unreadable swarm log; the original file will be backed up.");
                register = new();
            }
            await RevokeAsync(register, ct, reset: true);
            _deliveries.Clear();
            return store.Reset();
        }
        finally
        {
            store.Gate.Release();
        }
    }

    internal async Task RemoveAsync(SwarmMemberId member, CancellationToken ct)
    {
        await store.Gate.WaitAsync(ct);
        try
        {
            var register = await store.LoadAsync(ct);
            var record = identity.Sign(SwarmMembership.ToPayload(new SwarmTombstone(member, identity.MemberId,
                DateTimeOffset.UtcNow, register.Sequence + 1)));
            if (register.Accept(record) != SwarmMembershipVerdict.Accepted)
            {
                throw new InvalidDataException("swarm_removal_refused");
            }
            store.Save(register);
            await RevokeAsync(register, ct);
        }
        finally { store.Gate.Release(); }
        await DeliverAsync(ct);
    }

    internal async Task RevokeAsync(SwarmMembership register, CancellationToken ct, bool reset = false)
    {
        var removed = register.Tombstones.Select(item => item.Member).ToHashSet();
        var left = reset || removed.Contains(identity.MemberId);
        foreach (var (key, _) in await keys.ListAsync(ct))
        {
            if (key.RevokedAt is null && key.Label.StartsWith("swarm:", StringComparison.Ordinal) &&
                (left || !register.Members.Any(member => key.Label == KeyLabel(member))))
            {
                await keys.RevokeAsync(key.Prefix, new NodeCaller(null, "swarm removal", ConnectKeyCapability.Admin, "local", CancellationToken.None), ct);
            }
        }
        var names = register.Log.Select(record => record.Payload.Deserialize<SwarmChange>(SwarmRecordJson.Options))
            .OfType<SwarmMember>().Where(member => left || removed.Contains(member.Id)).Select(member => NodeServerName.PrefixFor(member.Name)).ToArray();
        var known = await servers.LoadAsync(ct);
        var kept = known.Where(server => !server.IsNodeConnection || !names.Any(name => server.Name.StartsWith(name, StringComparison.Ordinal))).ToArray();
        if (kept.Length != known.Count)
        {
            await servers.SaveAsync(kept, ct);
        }
    }

    internal async Task<string> StatusAsync(CancellationToken ct)
    {
        var generation = store.Generation;
        var register = await store.LoadAsync(ct);
        var tombstone = register.Tombstones.FirstOrDefault(item => item.Member == identity.MemberId);
        if (tombstone is not null)
        {
            var name = register.Log.Select(record => record.Payload.Deserialize<SwarmChange>(SwarmRecordJson.Options))
                .OfType<SwarmMember>().First(member => member.Id == tombstone.RemovedBy).Name;
            return $"{name} removed this machine from the swarm. Your sessions here keep running. Join again with confirmation on both screens and a new rank. removed_from_swarm";
        }
        if (!register.Tombstones.Any())
        {
            return "";
        }
        var sequence = register.Tombstones.Max(item => item.Sequence);
        var peers = register.Members.Where(member => member.Id != identity.MemberId)
            .Select(member => _DeliveryFor(generation, member, sequence)).ToArray();
        if (peers.Any(delivery => delivery.Outcome == DeliveryOutcome.Pending))
        {
            return "Kicked · removal_pending: sleeping members learn the signed removal at their next contact.";
        }
        return peers.Any(delivery => delivery.Outcome == DeliveryOutcome.Refused)
            ? "Kicked. A peer refused the removal because the swarm pairing is no longer valid."
            : "Kicked. The signed removal reached every member.";
    }

    internal async Task DeliverAsync(CancellationToken ct)
    {
        await _deliveryGate.WaitAsync(ct);
        try
        {
            var generation = store.Generation;
            var register = await store.LoadAsync(ct);
            await RevokeAsync(register, ct);
            var removals = register.Tombstones.ToDictionary(item => item.Member);
            var self = identity.MemberId;
            if (removals.Count == 0 || (register.PublicKeyOf(self) is null && removals.GetValueOrDefault(self)?.RemovedBy != self))
            {
                return;
            }
            var latestRemoval = removals.Values.Max(item => item.Sequence);
            var activePeers = register.Members.Where(member => member.Id != self).ToArray();
            // A member can still receive its own kick until it applies it. A self-removal was already signed there.
            var removedPeers = register.Log.Reverse().Select(record => record.Payload.Deserialize<SwarmChange>(SwarmRecordJson.Options))
                .OfType<SwarmMember>().DistinctBy(member => member.Id)
                .Where(member => removals.TryGetValue(member.Id, out var removal) && removal.RemovedBy != member.Id);
            await Task.WhenAll(activePeers.Concat(removedPeers).Select(member => _DeliverToAsync(
                register, generation, member, removals.GetValueOrDefault(member.Id)?.Sequence ?? latestRemoval, ct)));
        }
        finally
        {
            _deliveryGate.Release();
        }
    }

    private RemovalDelivery _DeliveryFor(long generation, SwarmMember member, long sequence) =>
        _deliveries.TryGetValue(member.Id, out var delivery) && delivery.Generation == generation &&
        delivery.Rank == member.Rank && delivery.Sequence == sequence
            ? delivery : new(generation, member.Rank, sequence, DeliveryOutcome.Pending, default);

    private async Task _DeliverToAsync(SwarmMembership register, long generation, SwarmMember member, long sequence, CancellationToken ct)
    {
        var delivery = _DeliveryFor(generation, member, sequence);
        if (generation != store.Generation || delivery.Outcome != DeliveryOutcome.Pending || delivery.Backoff.IsWaiting(Time))
        {
            return;
        }
        var address = await manual.ForMemberAsync(member.Id, ct) ?? new UriBuilder("https", member.Addresses[0], member.Port).Uri;
        try
        {
            using var handler = new SocketsHttpHandler { ConnectCallback = network.ConnectAsync };
            handler.SslOptions.ClientCertificates = new X509CertificateCollection { certificate.Value };
            handler.SslOptions.RemoteCertificateValidationCallback = (_, remote, _, _) =>
            {
                if (remote is null)
                {
                    return false;
                }
                using var peer = X509CertificateLoader.LoadCertificate(remote.GetRawCertData());
                return SwarmMemberId.FromPublicKey(peer.PublicKey.ExportSubjectPublicKeyInfo()) == member.Id;
            };
            using var client = new HttpClient(handler) { BaseAddress = address, Timeout = NodeConnectionFailure.DefaultBudget };
            using var response = await client.PostAsJsonAsync("swarm/removal", new SwarmRecords(0, null, register.Log), SwarmRecordJson.Options, ct);
            if (response.StatusCode == HttpStatusCode.Forbidden && response.Headers.Contains(MembershipRefusedHeader))
            {
                _deliveries[member.Id] = delivery with { Outcome = DeliveryOutcome.Refused };
                if (delivery.Backoff.Failures == 0)
                {
                    logger.LogWarning("Swarm peer {Member} at {Address} refused removal from {Caller}: invalid swarm membership.",
                        member.Id, address.Authority, identity.MemberId);
                }
                return;
            }
            response.EnsureSuccessStatusCode();
            _deliveries[member.Id] = delivery with { Outcome = DeliveryOutcome.Delivered };
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException)
        {
            _deliveries[member.Id] = delivery with { Backoff = delivery.Backoff.Failed(Time) };
            if (delivery.Backoff.Failures == 0)
            {
                logger.LogWarning(ex, "Swarm removal pending for {Member} at {Address}, sent as {Caller}.",
                    member.Id, address.Authority, identity.MemberId);
            }
        }
    }

    public void MapRoutes(IEndpointRouteBuilder routes, IServiceProvider services)
    {
        SwarmNetworkPolicy.MapGroup(routes, services).MapPost("/removal", (Delegate)(async (HttpContext context) =>
        {
            var generation = store.Generation;
            using var peer = await context.Connection.GetClientCertificateAsync(context.RequestAborted);
            if (peer is null)
            {
                return Results.Unauthorized();
            }
            var register = await store.LoadAsync(context.RequestAborted);
            var id = SwarmMemberId.FromPublicKey(peer.PublicKey.ExportSubjectPublicKeyInfo());
            if (register.PublicKeyOf(identity.MemberId) is null || register.PublicKeyOf(id) is null)
            {
                context.Response.Headers[MembershipRefusedHeader] = "1";
                return Results.StatusCode(403);
            }
            try
            {
                var delta = await context.Request.ReadFromJsonAsync<SwarmRecords>(SwarmRecordJson.Options, context.RequestAborted);
                if (delta is null || delta.Records is null || delta.Records.Any(record => record is null || record.Signatures is null) ||
                    !delta.Records.Any(record =>
                    record.Payload.Deserialize<SwarmChange>(SwarmRecordJson.Options) is SwarmTombstone))
                {
                    return Results.BadRequest();
                }
                await services.GetRequiredService<SwarmPropagation>().ApplyAsync(delta, context.RequestAborted, generation);
                return Results.Ok();
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                return Results.StatusCode(403);
            }
        }));
    }

    private sealed record RemovalDelivery(long Generation, long Rank, long Sequence, DeliveryOutcome Outcome, ConnectionBackoff Backoff);

    private enum DeliveryOutcome { Pending, Delivered, Refused }
}
