using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Connections;
using Sysacta.Infrastructure;

namespace Sysacta.Mcp.Tests;

/// <summary>
/// S3-003: per-peer connection limit and header/keep-alive timeouts, before any HTTP is read. Only the isolated test
/// host on loopback is used. Independent peers are 127.0.0.2/127.0.0.3 with <c>LimitLoopbackPeers</c> (test policy);
/// the production loopback exemption is tested separately with 127.0.0.1.
/// </summary>
public class ConnectionLimitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly IPAddress PeerA = IPAddress.Parse("127.0.0.2");
    private static readonly IPAddress PeerB = IPAddress.Parse("127.0.0.3");

    // ---- ConnectionLimiter (unit) ----

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("fe80::1%7", "fe80::1")]
    [InlineData("2001:db8::1", "2001:db8::1")]
    public void Keys_are_the_normalized_socket_address(string remote, string key)
    {
        var limiter = new ConnectionLimiter(4, limitLoopback: false);

        Assert.Equal(key, limiter.KeyFor(new IPEndPoint(IPAddress.Parse(remote), 1234)));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.2")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public void Loopback_peers_are_not_limited_individually_in_production(string remote)
    {
        Assert.Null(new ConnectionLimiter(4, limitLoopback: false).KeyFor(new IPEndPoint(IPAddress.Parse(remote), 1)));
        Assert.NotNull(new ConnectionLimiter(4, limitLoopback: true).KeyFor(new IPEndPoint(IPAddress.Parse(remote), 1)));
    }

    [Fact]
    public void Peers_without_an_ip_address_share_one_limited_key()
    {
        var limiter = new ConnectionLimiter(1, limitLoopback: false);

        var a = limiter.KeyFor(null);
        var b = limiter.KeyFor(new UnixDomainSocketEndPoint("/tmp/x"));
        var c = limiter.KeyFor(new DnsEndPoint("example.invalid", 1));

        Assert.NotNull(a);
        Assert.Equal(a, b);
        Assert.Equal(a, c);
        Assert.True(limiter.TryAcquire(a!));
        Assert.False(limiter.TryAcquire(b!));
    }

    [Fact]
    public void Refusal_leaves_the_count_unchanged_and_empty_entries_are_removed()
    {
        var limiter = new ConnectionLimiter(2, limitLoopback: false);

        Assert.True(limiter.TryAcquire("a"));
        Assert.True(limiter.TryAcquire("a"));
        Assert.False(limiter.TryAcquire("a"));
        Assert.Equal(2, limiter.OpenFor("a"));
        Assert.True(limiter.TryAcquire("b"));

        limiter.Release("a");
        Assert.True(limiter.TryAcquire("a")); // same peer again after a release
        limiter.Release("a");
        limiter.Release("a");
        limiter.Release("b");

        Assert.Equal(0, limiter.TrackedAddresses);
    }

    [Fact]
    public async Task Concurrent_acquires_never_exceed_the_limit_and_churn_leaves_no_entries()
    {
        var limiter = new ConnectionLimiter(16, limitLoopback: false);
        using var start = new Barrier(64);

        // Barrier: all 64 contend at once; each worker is its own thread so a small runner cannot starve the barrier.
        var acquired = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Factory.StartNew(() => { start.SignalAndWait(TimeSpan.FromSeconds(30), Ct); return limiter.TryAcquire("same"); }, Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default)));

        Assert.Equal(16, acquired.Count(x => x));
        Assert.Equal(16, limiter.OpenFor("same"));

        // Many peers coming and going at once, including the full one.
        await Task.WhenAll(Enumerable.Range(0, 2000).Select(i => Task.Run(() =>
        {
            var key = "peer-" + (i % 50);
            if (limiter.TryAcquire(key))
            {
                limiter.Release(key);
            }
        }, Ct)));
        for (var i = 0; i < 16; i++)
        {
            limiter.Release("same");
        }

        Assert.Equal(0, limiter.TrackedAddresses);
    }

    [Fact]
    public async Task The_slot_is_released_once_when_the_connection_ends_normally_fails_or_is_canceled()
    {
        var limiter = new ConnectionLimiter(1, limitLoopback: false);

        await limiter.OnConnectionAsync(Connection(), _ => Task.CompletedTask);
        await Assert.ThrowsAsync<IOException>(() => limiter.OnConnectionAsync(Connection(), _ => throw new IOException("synthetic")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => limiter.OnConnectionAsync(Connection(), _ => throw new OperationCanceledException()));

        Assert.Equal(0, limiter.TrackedAddresses);
    }

    [Fact]
    public async Task A_refused_connection_never_reaches_the_http_stage()
    {
        var limiter = new ConnectionLimiter(1, limitLoopback: false);
        var holding = new TaskCompletionSource();
        var reached = 0;

        var first = limiter.OnConnectionAsync(Connection(), _ => holding.Task);
        await limiter.OnConnectionAsync(Connection(), _ => { reached++; return Task.CompletedTask; });

        Assert.Equal(0, reached);
        Assert.Equal(1, limiter.OpenFor("198.51.100.1"));
        holding.SetResult();
        await first;
        Assert.Equal(0, limiter.TrackedAddresses);
    }

    private static DefaultConnectionContext Connection()
    {
        Pipe input = new(), output = new();
        return new(Guid.NewGuid().ToString("N"), new Duplex(input.Reader, output.Writer), new Duplex(output.Reader, input.Writer))
        {
            RemoteEndPoint = new IPEndPoint(IPAddress.Parse("198.51.100.1"), 40000),
        };
    }

    private sealed record Duplex(PipeReader Input, PipeWriter Output) : IDuplexPipe;

    // ---- Real TCP on the test host ----

    [Fact]
    public async Task One_peer_over_its_limit_is_closed_at_once_and_another_peer_still_connects()
    {
        await using var f = await ServerFixture.StartAsync(new ServerEndpointOptions { Port = 0, MaxConnectionsPerAddress = 2, LimitLoopbackPeers = true });
        var limiter = f.Host.LastBuiltConnections!;
        var audited = f.Audit.Query(new AuditQuery()).Count;

        using var a1 = await ConnectFrom(PeerA, f);
        using var a2 = await ConnectFrom(PeerA, f);
        await Wait.Until(() => limiter.OpenFor("127.0.0.2") == 2);

        using var a3 = await ConnectFrom(PeerA, f);
        // A forwarded header cannot move the connection to another peer: nothing of HTTP is read at this stage.
        await TrySend(a3, "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1\r\nX-Forwarded-For: 203.0.113.9\r\n\r\n");
        Assert.True(await ClosedWithin(a3, TimeSpan.FromSeconds(5)), "The excess connection must be closed without waiting.");
        Assert.Equal(2, limiter.OpenFor("127.0.0.2"));
        Assert.Equal(audited, f.Audit.Query(new AuditQuery()).Count); // connection-stage refusals write nothing

        using var b = await ConnectFrom(PeerB, f);
        await Wait.Until(() => limiter.OpenFor("127.0.0.3") == 1);
        Assert.Equal(HttpStatusCode.Unauthorized, await RawStatus(b, f));

        a1.Close();
        a2.Close();
        await Wait.Until(() => limiter.OpenFor("127.0.0.2") == 0);
        using var again = await ConnectFrom(PeerA, f);
        Assert.Equal(HttpStatusCode.Unauthorized, await RawStatus(again, f));
    }

    [Fact]
    public async Task Local_clients_and_a_local_proxy_sharing_loopback_are_not_locked_out_by_the_per_peer_limit()
    {
        await using var f = await ServerFixture.StartAsync(new ServerEndpointOptions { Port = 0, MaxConnectionsPerAddress = 1, MaxConcurrentConnections = 8 });
        var issued = f.Issue("audio_get_state");

        // Several connections from 127.0.0.1, as a reverse proxy and local clients would hold.
        using var held1 = await ConnectFrom(IPAddress.Loopback, f);
        using var held2 = await ConnectFrom(IPAddress.Loopback, f);
        await using var c1 = await f.ClientAsync(issued.Token);
        await using var c2 = await f.ClientAsync(issued.Token);

        Assert.NotEmpty(await c1.ListToolsAsync(cancellationToken: Ct));
        Assert.NotEmpty(await c2.ListToolsAsync(cancellationToken: Ct));
        Assert.Equal(0, f.Host.LastBuiltConnections!.TrackedAddresses);
    }

    [Fact]
    public async Task Keys_come_from_the_peer_of_a_real_accepted_socket()
    {
        // The limiter sees the accepted socket's RemoteEndPoint. Real non-loopback peers need a non-loopback bind, which
        // the automated tests never use (isolated loopback host only); they are covered by the synthetic keys above and
        // manual test Y2. The production policy on loopback is covered by the integration tests below.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            client.Bind(new IPEndPoint(PeerA, 0));
        }
        catch (SocketException)
        {
            Assert.Skip($"This OS cannot use {PeerA} as a separate loopback source address.");
        }

        var accepting = listener.AcceptSocketAsync(Ct).AsTask();
        await client.ConnectAsync(listener.LocalEndpoint, Ct);
        using var accepted = await accepting;

        Assert.Null(new ConnectionLimiter(1, limitLoopback: false).KeyFor(accepted.RemoteEndPoint));
        Assert.Equal("127.0.0.2", new ConnectionLimiter(1, limitLoopback: true).KeyFor(accepted.RemoteEndPoint));
    }

    [Fact]
    public async Task Incomplete_headers_are_closed_after_the_headers_timeout()
    {
        await using var f = await ServerFixture.StartAsync(new ServerEndpointOptions { Port = 0, RequestHeadersTimeout = TimeSpan.FromSeconds(1), KeepAliveTimeout = TimeSpan.FromMinutes(1), LimitLoopbackPeers = true });

        using var slow = await ConnectFrom(PeerA, f);
        await TrySend(slow, "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1\r\n");

        Assert.True(await ClosedWithin(slow, TimeSpan.FromSeconds(15)), "A connection that never completes its headers must be closed.");
        await Wait.Until(() => f.Host.LastBuiltConnections!.TrackedAddresses == 0);
    }

    [Fact]
    public async Task A_connection_that_sends_nothing_is_closed_after_the_keep_alive_timeout()
    {
        // Kestrel starts the headers timer only at the first byte; before that the keep-alive timeout applies.
        await using var f = await ServerFixture.StartAsync(new ServerEndpointOptions { Port = 0, RequestHeadersTimeout = TimeSpan.FromMinutes(1), KeepAliveTimeout = TimeSpan.FromSeconds(1), LimitLoopbackPeers = true });

        using var silent = await ConnectFrom(PeerA, f);

        Assert.True(await ClosedWithin(silent, TimeSpan.FromSeconds(15)));
        await Wait.Until(() => f.Host.LastBuiltConnections!.TrackedAddresses == 0);
    }

    [Fact]
    public async Task An_idle_keep_alive_connection_is_closed_after_the_keep_alive_timeout()
    {
        await using var f = await ServerFixture.StartAsync(new ServerEndpointOptions { Port = 0, RequestHeadersTimeout = TimeSpan.FromMinutes(1), KeepAliveTimeout = TimeSpan.FromSeconds(1), LimitLoopbackPeers = true });

        using var idle = await ConnectFrom(PeerA, f);
        Assert.Equal(HttpStatusCode.Unauthorized, await RawStatus(idle, f));

        Assert.True(await ClosedWithin(idle, TimeSpan.FromSeconds(15)), "An idle kept-alive connection must be closed.");
        await Wait.Until(() => f.Host.LastBuiltConnections!.TrackedAddresses == 0);
    }

    [Fact]
    public async Task A_request_waiting_for_a_slow_tool_is_not_treated_as_idle()
    {
        await using var f = await ServerFixture.StartAsync(new ServerEndpointOptions { Port = 0, RequestHeadersTimeout = TimeSpan.FromSeconds(1), KeepAliveTimeout = TimeSpan.FromSeconds(1) });
        await using var c = await f.ClientAsync(f.Issue(f.Blocking.Name).Token);

        var call = c.CallToolAsync(f.Blocking.Name, new Dictionary<string, object?> { ["resource"] = "slow" }, cancellationToken: Ct).AsTask();
        await Wait.Until(() => f.Blocking.Started == 1);
        await Task.Delay(TimeSpan.FromSeconds(3), Ct); // several times both timeouts while the response is pending
        f.Blocking.Gates["slow"].Release();

        Assert.False((await call).IsError);
        // Reconnecting after idle connections were closed works too.
        Assert.NotEmpty(await c.ListToolsAsync(cancellationToken: Ct));
    }

    [Fact]
    public async Task A_restart_starts_from_empty_counts_and_old_connections_do_not_touch_them()
    {
        await using var f = await ServerFixture.StartAsync(new ServerEndpointOptions { Port = 0, MaxConnectionsPerAddress = 1, LimitLoopbackPeers = true });
        var old = f.Host.LastBuiltConnections!;
        using var held = await ConnectFrom(PeerA, f);
        await Wait.Until(() => old.OpenFor("127.0.0.2") == 1);

        var options = f.Host.Options!;
        await f.Host.StopAsync();
        await Wait.Until(() => old.TrackedAddresses == 0); // stopping ended the connection and released it once
        await f.Host.StartAsync(options, Ct);
        var current = f.Host.LastBuiltConnections!;

        Assert.NotSame(old, current);
        using var fresh = await ConnectFrom(PeerA, f);
        await Wait.Until(() => current.OpenFor("127.0.0.2") == 1);
        Assert.Equal(0, old.TrackedAddresses);
        Assert.Equal(HttpStatusCode.Unauthorized, await RawStatus(fresh, f));
    }

    [Fact]
    public async Task Short_lived_connections_from_several_peers_leave_no_entries()
    {
        await using var f = await ServerFixture.StartAsync(new ServerEndpointOptions { Port = 0, MaxConnectionsPerAddress = 4, LimitLoopbackPeers = true, RequestsPerMinutePerAddress = 10_000, RequestsPerMinute = 10_000 });

        await Task.WhenAll(Enumerable.Range(0, 40).Select(async i =>
        {
            using var s = await ConnectFrom(i % 2 == 0 ? PeerA : PeerB, f);
            await TrySend(s, "GET /mcp HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
            await ClosedWithin(s, TimeSpan.FromSeconds(10));
        }));

        await Wait.Until(() => f.Host.LastBuiltConnections!.TrackedAddresses == 0);
    }

    [Fact]
    public async Task Invalid_connection_limits_fail_the_start_and_a_failed_apply_restores_the_previous_settings()
    {
        await using var f = await ServerFixture.StartAsync();
        var previous = f.Host.Options!;

        var error = await f.Host.ApplyAsync(previous with { MaxConnectionsPerAddress = previous.MaxConcurrentConnections + 1 });

        Assert.NotNull(error);
        Assert.Equal(ServerState.Running, f.Host.State);
        Assert.Equal(previous.Port, f.Host.BoundPort);
        await using var c = await f.ClientAsync(f.Issue("audio_get_state").Token);
        Assert.NotEmpty(await c.ListToolsAsync(cancellationToken: Ct));

        await f.Host.StopAsync();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Host.StartAsync(previous with { KeepAliveTimeout = TimeSpan.Zero }, Ct));
        Assert.Equal(ServerState.Faulted, f.Host.State);
    }

    // ---- helpers ----

    private static async Task<Socket> ConnectFrom(IPAddress from, ServerFixture f)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Bind(new IPEndPoint(from, 0));
        }
        catch (SocketException)
        {
            socket.Dispose();
            Assert.Skip($"This OS cannot use {from} as a separate loopback source address; covered by the unit tests only.");
        }

        await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, f.Host.BoundPort!.Value), Ct);
        return socket;
    }

    private static async Task TrySend(Socket socket, string text)
    {
        try
        {
            await socket.SendAsync(Encoding.ASCII.GetBytes(text), SocketFlags.None, Ct);
        }
        catch (SocketException)
        {
            // Already closed by the server.
        }
    }

    /// <summary>Sends one unauthenticated request and returns its status (the connection stays open).</summary>
    private static async Task<HttpStatusCode> RawStatus(Socket socket, ServerFixture f)
    {
        var body = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""";
        await socket.SendAsync(Encoding.ASCII.GetBytes(
            $"POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:{f.Host.BoundPort}\r\nContent-Type: application/json\r\nAccept: application/json, text/event-stream\r\nContent-Length: {body.Length}\r\n\r\n{body}"), SocketFlags.None, Ct);
        var buffer = new byte[4096];
        var received = new StringBuilder();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!received.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var n = await socket.ReceiveAsync(buffer, SocketFlags.None, timeout.Token);
            Assert.NotEqual(0, n);
            received.Append(Encoding.ASCII.GetString(buffer, 0, n));
        }

        var statusLine = received.ToString().Split("\r\n")[0];
        return (HttpStatusCode)int.Parse(statusLine.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<bool> ClosedWithin(Socket socket, TimeSpan limit)
    {
        var buffer = new byte[4096];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(limit);
        try
        {
            while (true)
            {
                if (await socket.ReceiveAsync(buffer, SocketFlags.None, timeout.Token) == 0)
                {
                    return true;
                }
            }
        }
        catch (SocketException)
        {
            return true; // reset by the server
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            return false;
        }
    }
}
