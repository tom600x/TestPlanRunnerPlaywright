using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TestPlanRunner.Models;
using TestPlanRunner.Services;

namespace TestPlanRunner.Controllers;

[Authorize]
public sealed class RunnerController(
    AzureDevOpsClient api, UserCredentialProvider credentials,
    RunConfirmationStore confirmations, DevOpsSettings settings) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(Guid? projectId, int? planId, int? suiteId, CancellationToken ct)
    {
        if (!ModelState.IsValid || planId is <= 0 || suiteId is <= 0) return BadRequest("Invalid selection.");
        var credential = await credentials.GetAsync();
        var projects = await api.ProjectsAsync(credential, ct);
        if (!projectId.HasValue && !string.IsNullOrWhiteSpace(settings.DefaultProjectName))
        {
            projectId = projects.FirstOrDefault(project =>
                string.Equals(project.Name, settings.DefaultProjectName, StringComparison.OrdinalIgnoreCase))?.Id;
        }
        var model = new BrowseModel
        {
            Organization = settings.Organization, ProjectId = projectId, PlanId = planId, SuiteId = suiteId,
            Projects = projects,
            PipelineNotice = settings.PipelineConfigurationMessage,
            DefaultPipelineId = settings.PipelineId,
            TestConfigurationName = settings.TestConfigurationName
        };
        if (projectId.HasValue)
        {
            if (!model.Projects.Any(p => p.Id == projectId))
                throw new DevOpsApiException("This project is not accessible to the signed-in user.", 403);
            model.Plans = await api.PlansAsync(projectId.Value, credential, ct);
            if (planId.HasValue)
            {
                if (!model.Plans.Any(p => p.Id == planId)) throw new DevOpsApiException("This plan is not in the selected project.");
                model.Suites = await api.SuitesAsync(projectId.Value, planId.Value, credential, ct);
                if (suiteId.HasValue)
                {
                    if (!model.Suites.Any(s => s.Id == suiteId)) throw new DevOpsApiException("This suite is not in the selected plan.");
                    model.Cases = await api.CasesAsync(projectId.Value, planId.Value, suiteId.Value, credential, ct);
                    try
                    {
                        model.Pipelines = await api.ConfiguredPipelineAsync(credential, ct);
                    }
                    catch (DevOpsApiException ex) when (ex.StatusCode is 403 or 404)
                    {
                        model.PipelineNotice =
                            "An allowed pipeline is unavailable. Check the pipeline organization, project, allowlisted IDs and permissions.";
                    }
                }
            }
        }
        return View(model);
    }

    [HttpPost]
    public async Task<IActionResult> Confirm(SelectionInput input, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest("Select a pipeline and 1-200 test cases.");
        var selection = await api.ValidateAsync(input, await credentials.GetAsync(), ct);
        var nonce = confirmations.Add(SessionId(), selection);
        return View(new ConfirmModel(nonce, selection));
    }

    [HttpPost]
    public async Task<IActionResult> Queue(string nonce, bool excludeInvalidCases, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(nonce)) return BadRequest("Confirmation is required.");
        var selection = confirmations.Consume(SessionId(), nonce);
        var result = await api.QueueAsync(selection, await credentials.GetAsync(), ct, excludeInvalidCases);
        HttpContext.RequestServices.GetRequiredService<ILogger<RunnerController>>().LogInformation(
            "User queued build {BuildId} for pipeline {PipelineId} with {CaseCount} test cases",
            result.Id, selection.Pipeline.Id, selection.Cases.Count);
        TempData["RunId"] = result.Id.ToString();
        TempData["RunUrl"] = result.Url.AbsoluteUri;
        return RedirectToAction(nameof(Result));
    }

    [HttpGet]
    public IActionResult Result() => View();

    private string SessionId() => User.FindFirstValue(UserCredentialProvider.SessionClaim)
        ?? throw new SignInRequiredException();
}
