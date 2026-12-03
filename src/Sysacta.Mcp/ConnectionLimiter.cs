using System.Net;
using Microsoft.AspNetCore.Connections;

namespace Sysacta.Mcp;

/// <summary>
/// Kestrel connection middleware (S3-003): limits open TCP connections per socket peer address before any HTTP is read,
/// so one peer holding idle or header-less connections cannot take every slot of
/// <see cref="ServerEndpointOptions.MaxConcurrentConnections"/>. Kestrel applies that global limit outside this
/// middleware, so a refused connection held a global slot only for the moment it took to close it.
/// <para>
/// The key is the socket's remote address only (IPv4-mapped IPv6 → IPv4, IPv6 scope dropped, like
/// <see cref="RequestGuards.NormalizeAddress"/>); forwarded headers are never read. Loopback peers are not limited
/// individually: on the default loopback bind every local client and a reverse proxy such as Tailscale Serve share
/// 127.0.0.1/::1, and a per-peer limit would lock them all out together. They keep the global limit and the timeouts.
/// A peer without an IP address shares one "unknown" key with the same limit.
/// </para>
/// One instance belongs to one run of the host; a connection outliving a restart releases only its own run's count.
/// Entries exist only while a peer has an open counted connection, so the table never holds more entries than there are
/// open connections (≤ the global limit).
/// </summary>
internal sealed class ConnectionLimiter(int maxPerAddress, bool limitLoopback)
{
    private const string UnknownPeer = "unknown";
    private readonly Dictionary<string, int> _open = new(StringComparer.Ordinal);

    /// <summary>For tests: peers with at least one counted open connection.</summary>
    internal int TrackedAddresses
    {
        get
        {
            lock (_open)
            {
                return _open.Count;
            }
        }
    }

    /// <summary>For tests: counted open connections of <paramref name="key"/>.</summary>
    internal int OpenFor(string key)
    {
        lock (_open)
        {
            return _open.GetValueOrDefault(key);
        }
    }

    public async Task OnConnectionAsync(ConnectionContext connection, ConnectionDelegate next)
    {
        var key = KeyFor(connection.RemoteEndPoint);
        if (key is not null && !TryAcquire(key))
        {
            // Same as Kestrel's own connection limit: close at once, no queue, no HTTP response (none was read yet),
            // no audit record and no database access.
            await connection.Transport.Input.CompleteAsync().ConfigureAwait(false);
            await connection.Transport.Output.CompleteAsync().ConfigureAwait(false);
            return;
        }

        try
        {
            await next(connection).ConfigureAwait(false);
        }
        finally
        {
            if (key is not null)
            {
                Release(key);
            }
        }
    }

    /// <summary>The counting key of a peer, or null for a loopback peer that is not limited individually.</summary>
    internal string? KeyFor(EndPoint? remote)
    {
        if (remote is not IPEndPoint { Address: var address })
        {
            return UnknownPeer;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return !limitLoopback && IPAddress.IsLoopback(address) ? null : RequestGuards.NormalizeAddress(address);
    }

    internal bool TryAcquire(string key)
    {
        lock (_open)
        {
            var open = _open.GetValueOrDefault(key);
            if (open >= maxPerAddress)
            {
                return false;
            }

            _open[key] = open + 1;
            return true;
        }
    }

    internal void Release(string key)
    {
        lock (_open)
        {
            var open = _open[key] - 1;
            if (open == 0)
            {
                _open.Remove(key);
            }
            else
            {
                _open[key] = open;
            }
        }
    }
}
