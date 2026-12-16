namespace Sentinel.Domain;

/// <summary>The two environments a service is delivered through: staging is verified first, then production.</summary>
public static class EnvironmentNames
{
    /// <summary>Verified before production.</summary>
    public const string Staging = "staging";
    /// <summary>What users see; deploys only after a person approves.</summary>
    public const string Production = "production";

    /// <summary>The message for a name that is neither.</summary>
    public const string Rule = "must be " + Staging + " or " + Production + ".";

    /// <summary>True for a name Sentinel knows.</summary>
    /// <param name="name">Name to check.</param>
    public static bool IsKnown(string? name) => name is Staging or Production;
}
