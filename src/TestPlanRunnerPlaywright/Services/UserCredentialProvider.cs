using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Identity.Client;
using Microsoft.Identity.Web;

namespace TestPlanRunner.Services;

public sealed record DevOpsSettings(
    string Organization,
    string? DefaultProjectName = null,
    string? PipelineOrganization = null,
    string? PipelineProjectName = null,
    int? PipelineId = null,
    IReadOnlyList<int>? AllowedPipelineIds = null,
    string TestConfigurationName = "Playwrite Auto Test")
{
    public IReadOnlyList<int> PipelineIds =>
        (AllowedPipelineIds ?? []).Concat(PipelineId is > 0 ? [PipelineId.Value] : Array.Empty<int>()).Distinct().ToArray();

    public bool HasPipelineConfiguration =>
        IsOrganizationName(PipelineOrganization) &&
        !string.IsNullOrWhiteSpace(PipelineProjectName) &&
        PipelineId is > 0;

    public string? PipelineConfigurationMessage
    {
        get
        {
            if (string.IsNullOrWhiteSpace(PipelineOrganization) &&
                string.IsNullOrWhiteSpace(PipelineProjectName) &&
                PipelineId is null)
                return "No pipeline is configured. Set the pipeline organization, project and ID in appsettings.";
            if (!IsOrganizationName(PipelineOrganization))
                return "The configured pipeline organization is invalid.";
            if (string.IsNullOrWhiteSpace(PipelineProjectName))
                return "The configured pipeline project is missing.";
            if (PipelineId is not > 0)
                return "The configured pipeline ID is invalid.";
            return null;
        }
    }

    private static bool IsOrganizationName(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z0-9][A-Za-z0-9-]{0,49}$");
}
public sealed record SignInSettings(bool EntraEnabled);
public sealed record DevOpsCredential(string Scheme, string Value)
{
    public static DevOpsCredential FromPat(string pat) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + pat)));
    public AuthenticationHeaderValue Header => new(Scheme, Value);
    public override string ToString() => $"DevOpsCredential({Scheme}, [REDACTED])";
}

public sealed class PatVault(IMemoryCache cache)
{
    public string Add(string pat)
    {
        var id = Guid.NewGuid().ToString("N");
        cache.Set("pat:" + id, pat, TimeSpan.FromHours(1));
        return id;
    }

    public bool Contains(string id) => cache.TryGetValue<string>("pat:" + id, out _);
    public void Remove(string id) => cache.Remove("pat:" + id);
    public string Get(string id) => cache.Get<string>("pat:" + id) ??
        throw new SignInRequiredException();
}

public sealed class SignInRequiredException : Exception
{
    public SignInRequiredException() : base("Your credential session expired. Sign in again.") { }
}

public sealed class UserCredentialProvider(
    IHttpContextAccessor accessor, PatVault vault, IServiceProvider services)
{
    public const string DevOpsScope = "499b84ac-1321-427f-aa17-267ca6975798/user_impersonation";
    public const string SessionClaim = "runner-session";
    public const string ModeClaim = "runner-auth-mode";

    public async Task<DevOpsCredential> GetAsync()
    {
        var user = accessor.HttpContext?.User ?? throw new SignInRequiredException();
        if (user.Identity?.IsAuthenticated != true) throw new SignInRequiredException();
        if (user.FindFirstValue(ModeClaim) == "PAT")
            return DevOpsCredential.FromPat(vault.Get(user.FindFirstValue(SessionClaim) ?? ""));
        try
        {
            var token = await services.GetRequiredService<ITokenAcquisition>()
                .GetAccessTokenForUserAsync([DevOpsScope], authenticationScheme: "Entra", user: user);
            return new("Bearer", token);
        }
        catch (MicrosoftIdentityWebChallengeUserException) { throw new SignInRequiredException(); }
        catch (MsalUiRequiredException) { throw new SignInRequiredException(); }
        catch (MsalServiceException)
        {
            throw new DevOpsApiException("Entra token acquisition failed. Check delegated Azure DevOps consent and app credentials.");
        }
    }
}
