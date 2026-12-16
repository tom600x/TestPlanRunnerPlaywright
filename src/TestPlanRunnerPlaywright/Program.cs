using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Identity.Web;
using TestPlanRunner.Services;

var builder = WebApplication.CreateBuilder(args);
var organization = builder.Configuration["AzureDevOps:Organization"] ?? "";
if (!System.Text.RegularExpressions.Regex.IsMatch(organization, @"^[A-Za-z0-9][A-Za-z0-9-]{0,49}$"))
    throw new InvalidOperationException("Configure AzureDevOps:Organization as an organization name, not a URL.");
var pipelineOrganization =
    builder.Configuration["AzureDevOps:PipelineOrganization"] ??
    builder.Configuration["AzureDevOps:PipeLineOrganizationName"];
var defaultProjectName = builder.Configuration["AzureDevOps:DefaultProjectName"];
var pipelineProject =
    builder.Configuration["AzureDevOps:PipeLineProjectName"] ??
    builder.Configuration["AzureDevOps:PipelineProjectName"];
var pipelineIdValue = builder.Configuration["AzureDevOps:PipelineId"];
int? pipelineId = int.TryParse(
    pipelineIdValue,
    System.Globalization.NumberStyles.None,
    System.Globalization.CultureInfo.InvariantCulture,
    out var parsedPipelineId)
    ? parsedPipelineId
    : null;

var allowedPipelineIds = builder.Configuration.GetSection("AzureDevOps:AllowedPipelineIds").Get<int[]>() ?? [];
if (allowedPipelineIds.Any(id => id <= 0))
    throw new InvalidOperationException("AzureDevOps:AllowedPipelineIds must contain positive pipeline IDs.");
var testConfigurationName = builder.Configuration["AzureDevOps:TestConfigurationName"] ?? "Playwrite Auto Test";
if (string.IsNullOrWhiteSpace(testConfigurationName))
    throw new InvalidOperationException("AzureDevOps:TestConfigurationName must not be blank.");
builder.Services.AddSingleton(new DevOpsSettings(
    organization, defaultProjectName, pipelineOrganization, pipelineProject, pipelineId,
    allowedPipelineIds, testConfigurationName.Trim()));
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<PatVault>();
builder.Services.AddSingleton<RunConfirmationStore>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<UserCredentialProvider>();
builder.Services.AddScoped<DevOpsExceptionFilter>();
builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
    options.Filters.AddService<DevOpsExceptionFilter>();
});
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "__Host-TestPlanRunner.Antiforgery";
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
});

var authentication = builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme);
authentication.AddCookie(options =>
{
    options.Cookie.Name = "__Host-TestPlanRunner.Auth";
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.LoginPath = "/Account/Login";
    options.ExpireTimeSpan = TimeSpan.FromHours(1);
    options.SlidingExpiration = false;
    options.Events.OnSigningIn = context =>
    {
        var identity = (System.Security.Claims.ClaimsIdentity)context.Principal!.Identity!;
        if (!identity.HasClaim(c => c.Type == UserCredentialProvider.SessionClaim))
            identity.AddClaim(new(UserCredentialProvider.SessionClaim, Guid.NewGuid().ToString("N")));
        return Task.CompletedTask;
    };
    options.Events.OnValidatePrincipal = async context =>
    {
        if (context.Principal?.FindFirst(UserCredentialProvider.ModeClaim)?.Value == "PAT" &&
            !context.HttpContext.RequestServices.GetRequiredService<PatVault>().Contains(
                context.Principal.FindFirst(UserCredentialProvider.SessionClaim)?.Value ?? ""))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    };
});
var entraEnabled = builder.Configuration.GetValue<bool>("AzureAd:Enabled");
builder.Services.AddSingleton(new SignInSettings(entraEnabled));
if (entraEnabled)
{
    authentication.AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("AzureAd"),
            openIdConnectScheme: "Entra", cookieScheme: null)
        .EnableTokenAcquisitionToCallDownstreamApi([UserCredentialProvider.DevOpsScope])
        .AddInMemoryTokenCaches();
    builder.Services.Configure<OpenIdConnectOptions>("Entra", options =>
    {
        options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.UsePkce = true;
        options.SaveTokens = false;
        options.Events.OnRemoteFailure = context =>
        {
            context.HandleResponse();
            context.Response.Redirect("/Account/Login?message=Entra%20sign-in%20failed.%20Check%20the%20app%20registration%20and%20consent.");
            return Task.CompletedTask;
        };
    });
}
builder.Services.AddHttpClient<AzureDevOpsClient>(client => client.Timeout = TimeSpan.FromSeconds(45))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

var app = builder.Build();
app.UseExceptionHandler("/Home/Error");
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.UseHttpsRedirection();
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; " +
        "frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    context.Response.Headers.CacheControl = "no-cache, no-store";
    context.Response.Headers.Pragma = "no-cache";
    await next();
});
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapStaticAssets();
app.MapControllerRoute("default", "{controller=Runner}/{action=Index}/{id?}").WithStaticAssets();
app.Run();

public partial class Program;
