using System.Text.RegularExpressions;

namespace Sysacta.Core.Devices;

/// <summary>User-defined device aliases (spec §8). Unique per category; resolution never falls back to another device.</summary>
public interface IDeviceAliases
{
    /// <summary>Returns the device id registered for <paramref name="alias"/> in <paramref name="category"/>, or null.</summary>
    string? Resolve(string category, string alias);

    /// <summary>All aliases of the category, ordered by alias.</summary>
    IReadOnlyList<DeviceAlias> List(string category);
}

public sealed record DeviceAlias(string Alias, string DeviceId);

public static partial class DeviceAliasRules
{
    /// <summary>Reserved words that can never be aliases.</summary>
    public static readonly IReadOnlySet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "all", "default" };

    /// <summary>
    /// True when <paramref name="value"/> is an id candidate of any category, in any letter case (S3-001):
    /// display-/net-/bt- + 32 hex digits, a Core Audio endpoint id (<c>{0.0.0.00000000}.{GUID}</c>, optionally behind a
    /// device-path prefix), or any value containing '{' or '}'. Endpoint ids are opaque strings, but every known
    /// representation contains braces, so braces are reserved for ids altogether and aliases never contain them. Such a
    /// value is always treated as an id and never resolved as an alias, even when it is not a valid id (wrong case,
    /// Guid.Empty) or the OS cannot find it. This reserves the form only; whether an id exists is decided against the OS.
    /// </summary>
    public static bool IsIdForm(string value) => value.AsSpan().IndexOfAny('{', '}') >= 0 || IdForm().IsMatch(value);

    /// <summary>
    /// False for stored aliases that are never used for resolution: reserved words and id-form values. Rows written by an
    /// older version are kept (the user renames or removes them on the device page) but are ignored here.
    /// </summary>
    public static bool IsUsable(string alias) => !Reserved.Contains(alias) && !IsIdForm(alias);

    [GeneratedRegex(@"^(?:(?:display|net|bt)-[0-9a-f]{32}|(?:[^{}]*\\)?\{[0-9a-f]+(?:\.[0-9a-f]+)*\}\.\{[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\})\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IdForm();
}
