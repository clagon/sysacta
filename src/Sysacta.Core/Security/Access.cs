using Sysacta.Core.Tools;

namespace Sysacta.Core.Security;

public enum CallerKind
{
    /// <summary>An MCP client authenticated with a Bearer token.</summary>
    McpClient,
    /// <summary>The local management console's "test" action. Subject to global permission, validation and audit.</summary>
    LocalConsole,
}

/// <summary>Who is calling. Built only by the authentication layer (MCP) or the console.</summary>
/// <param name="CredentialHash">
/// SHA-256 of the token that authenticated this request (MCP clients only). Re-checked at execution time so that a
/// call authenticated with a token that has since been re-issued is refused. Never logged or returned.
/// </param>
public sealed record Caller(CallerKind Kind, string? ClientId, string DisplayName, string? RemoteAddress, string? CredentialHash = null)
{
    public static Caller LocalConsole { get; } = new(CallerKind.LocalConsole, null, "Local console", null);

    public static Caller Client(string clientId, string name, string? remoteAddress, string credentialHash) =>
        new(CallerKind.McpClient, clientId, name, remoteAddress, credentialHash);

    public string Source => Kind == CallerKind.McpClient ? "mcp" : "local_console";
}

/// <summary>A registered MCP client (never contains the token).</summary>
public sealed record ClientRecord(
    string Id,
    string Name,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset? LastUsedAt)
{
    public bool IsRevoked => RevokedAt is not null;

    public bool IsExpired(DateTimeOffset now) => ExpiresAt is { } e && e <= now;

    public bool IsActive(DateTimeOffset now) => !IsRevoked && !IsExpired(now);
}

/// <summary>
/// Read side of the permission data, as seen by the request pipeline.
/// Deliberately has no write operations for permissions or clients: the MCP layer only receives this interface,
/// so it has no way to change authentication or authorization settings (spec §6).
/// Implementations must read the current persisted state on every call (no caching), so changes apply immediately.
/// </summary>
public interface IAccessStore
{
    bool IsToolEnabled(string toolName);

    ClientRecord? GetClient(string clientId);

    /// <summary>Looks up a client by SHA-256 token hash (lowercase hex). Returns the stored hash for constant-time comparison.</summary>
    (ClientRecord Client, string TokenHash)? FindClientByTokenHash(string tokenHash);

    bool IsClientToolAllowed(string clientId, string toolName);

    void RecordClientUse(string clientId, DateTimeOffset at);
}

public enum AccessDecision
{
    Allowed,
    NotAvailable,
    ToolDisabled,
    ClientInactive,
    NotPermitted,
}

/// <summary>Effective permission = global ∩ client ∩ capability (spec §6).</summary>
public sealed class AccessPolicy(IAccessStore store, TimeProvider time)
{
    public AccessDecision Evaluate(Caller caller, SysactaTool tool)
    {
        if (tool.Descriptor.DefaultPolicy != DefaultPolicy.Experimental)
        {
            return tool.GetAvailability().IsAvailable ? EvaluatePermission(caller, tool) : AccessDecision.NotAvailable;
        }

        // S3-005: an experimental capability check may load an undocumented API (e.g. a private COM class). It runs only
        // when the tool is enabled and the caller is permitted, never for a disabled tool or a caller without a grant.
        var decision = EvaluatePermission(caller, tool);
        return decision == AccessDecision.Allowed && !tool.GetAvailability().IsAvailable ? AccessDecision.NotAvailable : decision;
    }

    private AccessDecision EvaluatePermission(Caller caller, SysactaTool tool)
    {
        // Local recovery actions have no permission of their own: only the local console may run them.
        if (tool.Descriptor.LocalOnly)
        {
            return caller.Kind == CallerKind.LocalConsole ? AccessDecision.Allowed : AccessDecision.NotPermitted;
        }

        if (!store.IsToolEnabled(tool.Name))
        {
            return AccessDecision.ToolDisabled;
        }

        if (caller.Kind == CallerKind.LocalConsole)
        {
            return AccessDecision.Allowed;
        }

        // The credential that authenticated the request must still belong to the client: revocation, expiry and
        // re-issue (which replaces the token hash) all take effect for calls that are already queued.
        if (caller.ClientId is null || caller.CredentialHash is null
            || store.FindClientByTokenHash(caller.CredentialHash) is not { } found
            || found.Client.Id != caller.ClientId
            || !found.Client.IsActive(time.GetUtcNow()))
        {
            return AccessDecision.ClientInactive;
        }

        var client = found.Client;

        return store.IsClientToolAllowed(client.Id, tool.Name) ? AccessDecision.Allowed : AccessDecision.NotPermitted;
    }

    internal static ToolResult ToResult(AccessDecision decision, SysactaTool tool) => decision switch
    {
        AccessDecision.NotAvailable => NotAvailable(tool.GetAvailability()),
        AccessDecision.ToolDisabled => ToolResult.Fail(ErrorCodes.ToolDisabled, "The tool is disabled on this server."),
        AccessDecision.ClientInactive => ToolResult.Fail(ErrorCodes.PermissionDenied, "The client credentials are no longer valid."),
        AccessDecision.NotPermitted => ToolResult.Fail(ErrorCodes.PermissionDenied, "This client is not permitted to use the tool."),
        _ => throw new ArgumentOutOfRangeException(nameof(decision)),
    };

    private static ToolResult NotAvailable(ToolAvailability availability) =>
        ToolResult.Fail(availability.ErrorCode ?? ErrorCodes.NotSupported, availability.Reason ?? "The tool is not supported in this environment.");
}

/// <summary>Permission presets offered when a client is issued (spec §6).</summary>
public enum PermissionPreset
{
    /// <summary>All tools that are globally enabled at issue time.</summary>
    AllEnabled,
    /// <summary>Only globally enabled read-only tools.</summary>
    ReadOnly,
    /// <summary>Nothing; grant tools individually.</summary>
    None,
}

public static class PermissionPresets
{
    /// <summary>
    /// Initial per-client grants. Tools added later are never granted automatically, because grants are stored
    /// as explicit rows and absence means deny.
    /// </summary>
    public static IReadOnlyList<string> InitialGrants(PermissionPreset preset, IEnumerable<SysactaTool> tools, Func<string, bool> isGloballyEnabled) =>
        preset switch
        {
            // Never a tool this version does not offer (S3-002), whatever its stored global flag.
            PermissionPreset.AllEnabled => [.. tools.Where(t => t.Descriptor.Offered && isGloballyEnabled(t.Name)).Select(t => t.Name)],
            PermissionPreset.ReadOnly => [.. tools.Where(t => t.Descriptor.Offered && t.Descriptor.ReadOnly && isGloballyEnabled(t.Name)).Select(t => t.Name)],
            _ => [],
        };
}
