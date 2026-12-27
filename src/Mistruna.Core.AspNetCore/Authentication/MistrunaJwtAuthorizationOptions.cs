namespace Mistruna.Core.AspNetCore.Authentication;

public static class MistrunaAuthorizationPolicies
{
    public const string AdminOnly = nameof(AdminOnly);
}

public static class MistrunaRoles
{
    public const string Administrator = nameof(Administrator);
}

public sealed class MistrunaJwtAuthorizationOptions
{
    public string Issuer { get; set; } = "Mistruna";

    public string Audience { get; set; } = "Mistruna";

    /// <summary>Shared signing key. Required only without <see cref="MetadataAddress"/>.</summary>
    public string? Key { get; set; }

    /// <summary>
    /// Address of the OpenID configuration of the service that issues the tokens. Its public keys (ES256) are loaded
    /// and refreshed from there. A <see cref="Key"/> next to it also keeps tokens with the shared key valid.
    /// </summary>
    public string? MetadataAddress { get; set; }

    public string? KeyId { get; set; } = "mistruna-signing-key";

    public string RoleClaimType { get; set; } = "role";

    public bool RequireHttpsMetadata { get; set; } = true;
}
