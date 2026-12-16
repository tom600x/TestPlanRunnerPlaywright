using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TestPlanRunner.Models;
using TestPlanRunner.Services;

namespace TestPlanRunner.Controllers;

public sealed class AccountController(
    AzureDevOpsClient api, PatVault vault, SignInSettings signIn, DevOpsSettings settings) : Controller
{
    [AllowAnonymous, HttpGet]
    public IActionResult Login(string? message = null)
    {
        if (!string.IsNullOrEmpty(message)) ModelState.AddModelError("", message);
        return View(new LoginModel { Organization = settings.Organization, EntraEnabled = signIn.EntraEnabled });
    }

    [AllowAnonymous, HttpPost]
    public async Task<IActionResult> Login(LoginModel model, CancellationToken ct)
    {
        model.Organization = settings.Organization;
        model.EntraEnabled = signIn.EntraEnabled;
        var pat = model.Pat;
        model.Pat = "";
        ModelState.Remove(nameof(LoginModel.Pat));
        if (string.IsNullOrWhiteSpace(pat) || pat.Length > 256 || pat.Any(char.IsControl))
            ModelState.AddModelError(nameof(LoginModel.Pat), "Enter a valid PAT.");
        if (!ModelState.IsValid) return View(model);
        (string Id, string Name) user;
        try { user = await api.AuthenticatePatAsync(DevOpsCredential.FromPat(pat), ct); }
        catch (DevOpsApiException error)
        {
            HttpContext.RequestServices.GetRequiredService<ILogger<AccountController>>()
                .LogWarning("PAT validation failed with HTTP {StatusCode}", error.StatusCode);
            ModelState.AddModelError("", "PAT sign-in failed: " + error.Message);
            return View(model);
        }
        var oldSession = User.FindFirstValue(UserCredentialProvider.SessionClaim);
        if (oldSession is not null) vault.Remove(oldSession);
        var identity = new ClaimsIdentity([
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.Name),
            new(UserCredentialProvider.ModeClaim, "PAT"),
            new(UserCredentialProvider.SessionClaim, vault.Add(pat))
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return RedirectToAction("Index", "Runner");
    }

    [AllowAnonymous, HttpPost]
    public IActionResult Entra() => signIn.EntraEnabled
        ? Challenge(new AuthenticationProperties { RedirectUri = "/" }, "Entra")
        : BadRequest("Entra sign-in is not configured.");

    [Authorize, HttpPost]
    public async Task<IActionResult> Logout()
    {
        var session = User.FindFirstValue(UserCredentialProvider.SessionClaim);
        if (session is not null) vault.Remove(session);
        if (User.FindFirstValue(UserCredentialProvider.ModeClaim) != "PAT" && signIn.EntraEnabled)
            return SignOut(new AuthenticationProperties { RedirectUri = "/Account/Login" },
                CookieAuthenticationDefaults.AuthenticationScheme, "Entra");
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login));
    }
}
