using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TestPlanRunner.Models;

namespace TestPlanRunner.Services;

public sealed class AzureDevOpsClient(HttpClient http, DevOpsSettings settings)
{
    private string Root => $"https://dev.azure.com/{settings.Organization}";
    private string? PipelineRoot => string.IsNullOrWhiteSpace(settings.PipelineOrganization)
        ? null
        : $"https://dev.azure.com/{settings.PipelineOrganization}";
    private string Api(Guid project) => $"{Root}/{project:D}/_apis";
    private string PipelineApi(string project) =>
        $"{PipelineRoot}/{Uri.EscapeDataString(project)}/_apis";

    public async Task<(string Id, string Name)> AuthenticatePatAsync(DevOpsCredential credential, CancellationToken ct)
    {
        var json = await SendAsync(HttpMethod.Get, $"{Root}/_apis/connectionData?api-version=7.1-preview.1", credential, null, ct);
        var user = Required(json, "authenticatedUser");
        var id = Required(user, "id").GetString();
        // Public-access connection data also returns HTTP 200, but is not a PAT sign-in.
        if (!Guid.TryParse(id, out var guid) || guid == Guid.Empty ||
            guid == new Guid("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa") ||
            (user.TryGetProperty("isAuthenticated", out var authenticated) && authenticated.ValueKind == JsonValueKind.False))
            throw new DevOpsApiException("The PAT did not identify an authenticated Azure DevOps user.", 401);
        return (id, Required(user, "providerDisplayName").GetString() ?? "Azure DevOps user");
    }

    public async Task<IReadOnlyList<ProjectItem>> ProjectsAsync(DevOpsCredential credential, CancellationToken ct) =>
        (await PagesAsync($"{Root}/_apis/projects?$top=100&api-version=7.1", credential, ct))
        .Select(p => new ProjectItem(Required(p, "id").GetGuid(), Text(p, "name"))).ToArray();

    public async Task<IReadOnlyList<NamedItem>> PlansAsync(Guid project, DevOpsCredential credential, CancellationToken ct) =>
        (await PagesAsync($"{Api(project)}/testplan/plans?api-version=7.1", credential, ct))
        .Select(p => new NamedItem(Number(p, "id"), Text(p, "name"))).ToArray();

    public async Task<IReadOnlyList<NamedItem>> SuitesAsync(Guid project, int plan, DevOpsCredential credential, CancellationToken ct) =>
        (await PagesAsync($"{Api(project)}/testplan/Plans/{plan}/suites?api-version=7.1", credential, ct))
        .Select(s => new NamedItem(Number(s, "id"), Text(s, "name"))).ToArray();

    public async Task<IReadOnlyList<TestCaseItem>> CasesAsync(Guid project, int plan, int suite,
        DevOpsCredential credential, CancellationToken ct)
    {
        var cases = await SuiteCasesAsync(project, plan, suite, credential, ct);
        var ids = cases.Select(c => Number(Required(c, "workItem"), "id")).Distinct().ToArray();
        var result = new List<TestCaseItem>();
        foreach (var batch in ids.Chunk(200))
        {
            var json = await SendAsync(HttpMethod.Post, $"{Api(project)}/wit/workitemsbatch?api-version=7.1",
                credential, new { ids = batch, fields = new[] { "System.Title", "System.WorkItemType" }, errorPolicy = "Fail" }, ct);
            foreach (var item in Required(json, "value").EnumerateArray())
            {
                if (Text(Required(item, "fields"), "System.WorkItemType") != "Test Case")
                    throw new DevOpsApiException("The suite contained an unexpected work item type.");
                result.Add(new(Number(item, "id"), Text(Required(item, "fields"), "System.Title")));
            }
        }
        if (!ids.Order().SequenceEqual(result.Select(c => c.Id).Order()))
            throw new DevOpsApiException("Azure DevOps did not return every test case in the suite.");
        return result;
    }

    public async Task<IReadOnlyList<PipelineItem>> ConfiguredPipelineAsync(
        DevOpsCredential credential, CancellationToken ct)
    {
        if (!settings.HasPipelineConfiguration) return [];
        var pipelines = new List<PipelineItem>();
        foreach (var id in settings.PipelineIds)
        {
            var definition = await PipelineDefinitionAsync(id, credential, ct);
            pipelines.Add(new PipelineItem(Number(definition, "id"), Text(definition, "name")));
        }
        return pipelines;
    }

    public async Task<RunSelection> ValidateAsync(SelectionInput input, DevOpsCredential credential, CancellationToken ct,
        bool prepareTestPoints = true)
    {
        if (input.ProjectId == Guid.Empty || input.PlanId <= 0 || input.SuiteId <= 0 ||
            input.PipelineId <= 0 || input.TestCaseIds.Length is < 1 or > 200 || input.TestCaseIds.Any(id => id <= 0))
            throw new DevOpsApiException("Choose a project, plan, suite, pipeline and 1-200 valid test cases.");
        var project = (await ProjectsAsync(credential, ct)).SingleOrDefault(p => p.Id == input.ProjectId)
            ?? throw new DevOpsApiException("The selected project is not accessible to this user.", 403);
        if (!(await PlansAsync(project.Id, credential, ct)).Any(p => p.Id == input.PlanId))
            throw new DevOpsApiException("The selected plan is not in this project.");
        if (!(await SuitesAsync(project.Id, input.PlanId, credential, ct)).Any(s => s.Id == input.SuiteId))
            throw new DevOpsApiException("The selected suite is not in this plan.");
        var cases = await CasesAsync(project.Id, input.PlanId, input.SuiteId, credential, ct);
        var ids = input.TestCaseIds.Distinct().ToArray();
        if (ids.Any(id => !cases.Any(c => c.Id == id)))
            throw new DevOpsApiException("A selected case is no longer a direct member of the suite. No run was queued.");
        if (!settings.HasPipelineConfiguration)
            throw new DevOpsApiException(settings.PipelineConfigurationMessage ?? "No pipeline is configured.");
        if (!settings.PipelineIds.Contains(input.PipelineId))
            throw new DevOpsApiException("The selected pipeline is not in the administrator allowlist.");
        if (!string.Equals(settings.Organization, settings.PipelineOrganization, StringComparison.OrdinalIgnoreCase))
            throw new DevOpsApiException("The Playwright pipelines require Test Plans and the pipeline to be in the same organization (System.CollectionUri).");
        var definition = await PipelineDefinitionAsync(input.PipelineId, credential, ct);
        var pipelineProject = Required(definition, "project");
        var pipelineProjectId = Required(pipelineProject, "id").GetGuid();
        var type = Number(Required(definition, "process"), "type");
        if (type is not (1 or 2)) throw new DevOpsApiException("This pipeline type is not supported.");
        if (definition.TryGetProperty("queueStatus", out var status) && status.GetString() != "enabled")
            throw new DevOpsApiException("The pipeline is paused or disabled.");
        if (type == 1)
        {
            var variables = Required(definition, "variables");
            foreach (var name in new[] { "sourceProject", "testPlanId", "testSuiteId", "testCaseIds", "testPointIds" })
            {
                if (!variables.TryGetProperty(name, out var variable) ||
                    !variable.TryGetProperty("allowOverride", out var allowed) || allowed.ValueKind != JsonValueKind.True)
                    throw new DevOpsApiException($"Classic pipeline requires queue-time variable '{name}' with 'Let users override this value when running this pipeline' enabled.");
            }
        }
        var selectedCases = ids.Select(id => cases.Single(c => c.Id == id)).ToArray();
        var (ready, invalid) = await PreflightAsync(project.Id, input.PlanId, input.SuiteId,
            selectedCases, credential, prepareTestPoints, ct);
        return new(
            project.Id, project.Name, input.PlanId, input.SuiteId,
            settings.PipelineOrganization!, pipelineProjectId, settings.PipelineProjectName!,
            new(Number(definition, "id"), Text(definition, "name"), type == 2),
            ready, invalid, settings.TestConfigurationName);
    }

    public async Task<QueuedRun> QueueAsync(RunSelection selection, DevOpsCredential credential, CancellationToken ct,
        bool excludeInvalidCases = false)
    {
        if (selection.InvalidCases.Count > 0 && !excludeInvalidCases)
            throw new DevOpsApiException("Explicitly confirm excluding the invalid cases before queueing.");
        if (selection.Cases.Count == 0)
            throw new DevOpsApiException("No valid test cases remain. No run was queued.");
        // Queue-time checks are read-only: never repair or silently shrink an approved selection.
        var current = await ValidateAsync(new()
        {
            ProjectId = selection.ProjectId, PlanId = selection.PlanId, SuiteId = selection.SuiteId,
            PipelineId = selection.Pipeline.Id, TestCaseIds = selection.Cases.Select(c => c.Id).ToArray()
        }, credential, ct, prepareTestPoints: false);
        if (current.InvalidCases.Count > 0 ||
            !current.Cases.Select(c => (c.Id, c.TestPointId)).SequenceEqual(selection.Cases.Select(c => (c.Id, c.TestPointId))))
            throw new DevOpsApiException("Test case readiness or test points changed. Review the selection again. No run was queued.");
        selection = current;
        var yaml = selection.Pipeline.IsYaml;
        var url = yaml
            ? $"{PipelineRoot}/{selection.PipelineProjectId:D}/_apis/pipelines/{selection.Pipeline.Id}/runs?api-version=7.1"
            : $"{PipelineRoot}/{selection.PipelineProjectId:D}/_apis/build/builds?api-version=7.1";
        object body = yaml
            ? new { templateParameters = selection.Parameters }
            : new { definition = new { id = selection.Pipeline.Id }, parameters = JsonSerializer.Serialize(selection.Parameters) };
        var json = await SendAsync(HttpMethod.Post, url, credential, body, ct, isQueue: true);
        var id = Number(json, "id");
        if (id <= 0) throw new DevOpsApiException("Azure DevOps returned no run ID. Check pipeline history before retrying.");
        return new(id, new Uri($"{PipelineRoot}/{selection.PipelineProjectId:D}/_build/results?buildId={id}"));
    }

    private Task<List<JsonElement>> SuiteCasesAsync(Guid project, int plan, int suite,
        DevOpsCredential credential, CancellationToken ct, int? caseId = null) =>
        PagesAsync($"{Api(project)}/testplan/Plans/{plan}/Suites/{suite}/TestCase?isRecursive=false" +
            (caseId.HasValue ? $"&testIds={caseId.Value}" : "") + "&api-version=7.1", credential, ct);

    private async Task<(IReadOnlyList<TestCaseItem> Ready, IReadOnlyList<InvalidTestCase> Invalid)> PreflightAsync(
        Guid project, int plan, int suite, IReadOnlyList<TestCaseItem> cases,
        DevOpsCredential credential, bool prepareTestPoints, CancellationToken ct)
    {
        var ready = new List<TestCaseItem>();
        var invalid = new List<InvalidTestCase>();
        var candidates = new List<TestCaseItem>();
        foreach (var item in cases)
        {
            var workItem = await SendAsync(HttpMethod.Get,
                $"{Api(project)}/wit/workitems/{item.Id}?$expand=relations&api-version=7.1", credential, null, ct);
            var issues = TestCaseReadiness.Issues(workItem);
            if (issues.Count > 0) invalid.Add(new(item.Id, item.Title, issues));
            else candidates.Add(item);
        }
        if (candidates.Count == 0) return (ready, invalid);

        var configurations = await PagesAsync($"{Api(project)}/testplan/configurations?api-version=7.1", credential, ct);
        var matches = configurations.Where(c =>
            string.Equals(Text(c, "name"), settings.TestConfigurationName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length > 1 || (matches.Length == 1 && Text(matches[0], "state") != "active"))
        {
            foreach (var item in candidates)
                invalid.Add(new(item.Id, item.Title, [$"Configuration '{settings.TestConfigurationName}' is duplicated or inactive. An administrator must resolve it."]));
            return (ready, invalid);
        }
        int? configurationId = matches.Length == 1 ? Number(matches[0], "id") : null;
        if (configurationId is null && prepareTestPoints)
        {
            try
            {
                var created = await SendAsync(HttpMethod.Post, $"{Api(project)}/testplan/configurations?api-version=7.1",
                    credential, new
                    {
                        name = settings.TestConfigurationName, description = settings.TestConfigurationName,
                        isDefault = false, state = "active", values = Array.Empty<object>()
                    }, ct, isMutation: true);
                configurationId = Number(created, "id");
                if (configurationId <= 0) throw new DevOpsApiException("Azure DevOps returned an invalid configuration ID.");
            }
            catch (DevOpsApiException ex)
            {
                foreach (var item in candidates)
                    invalid.Add(new(item.Id, item.Title, [$"Could not create configuration '{settings.TestConfigurationName}': {ex.Message}"]));
                return (ready, invalid);
            }
        }
        foreach (var item in candidates)
        {
            if (configurationId is null)
            {
                invalid.Add(new(item.Id, item.Title, [$"Configuration '{settings.TestConfigurationName}' is missing."]));
                continue;
            }
            // Read fresh assignments before each update and retain every existing configuration.
            var suiteCases = await SuiteCasesAsync(project, plan, suite, credential, ct, item.Id);
            var suiteCase = suiteCases.SingleOrDefault(c => Number(Required(c, "workItem"), "id") == item.Id);
            if (suiteCase.ValueKind == JsonValueKind.Undefined)
                throw new DevOpsApiException("A selected case is no longer a direct member of the suite. No run was queued.");
            var assignments = Required(suiteCase, "pointAssignments").EnumerateArray().ToArray();
            var points = assignments.Where(p => Number(p, "configurationId") == configurationId).ToArray();
            if (points.Length == 0 && prepareTestPoints)
            {
                try
                {
                    await SendAsync(HttpMethod.Patch,
                        $"{Api(project)}/testplan/Plans/{plan}/Suites/{suite}/TestCase?api-version=7.1", credential,
                        new[]
                        {
                            new
                            {
                                workItem = new { id = item.Id },
                                pointAssignments = assignments.Select(p => Number(p, "configurationId"))
                                    .Append(configurationId.Value).Distinct().Select(id => new { configurationId = id }).ToArray()
                            }
                        }, ct, isMutation: true);
                    suiteCases = await SuiteCasesAsync(project, plan, suite, credential, ct, item.Id);
                    suiteCase = suiteCases.SingleOrDefault(c => Number(Required(c, "workItem"), "id") == item.Id);
                    points = suiteCase.ValueKind == JsonValueKind.Undefined ? [] :
                        Required(suiteCase, "pointAssignments").EnumerateArray()
                            .Where(p => Number(p, "configurationId") == configurationId).ToArray();
                }
                catch (DevOpsApiException ex)
                {
                    invalid.Add(new(item.Id, item.Title, [$"Could not assign configuration '{settings.TestConfigurationName}': {ex.Message}"]));
                    continue;
                }
            }
            if (points.Length != 1 || Number(points[0], "id") <= 0)
                invalid.Add(new(item.Id, item.Title, [$"Expected exactly one test point for configuration '{settings.TestConfigurationName}'; found {points.Length}."]));
            else
                ready.Add(item with { TestPointId = Number(points[0], "id") });
        }
        if (ready.Select(c => c.TestPointId).Distinct().Count() != ready.Count)
            throw new DevOpsApiException("Azure DevOps returned duplicate test point IDs for different cases. No run was queued.");
        return (ready, invalid);
    }

    private async Task<JsonElement> PipelineDefinitionAsync(int id, DevOpsCredential credential, CancellationToken ct)
    {
        if (!settings.HasPipelineConfiguration)
            throw new DevOpsApiException(settings.PipelineConfigurationMessage ?? "No pipeline is configured.");
        return await SendAsync(HttpMethod.Get,
            $"{PipelineApi(settings.PipelineProjectName!)}/build/definitions/{id}?api-version=7.1",
            credential, null, ct);
    }

    private async Task<List<JsonElement>> PagesAsync(string url, DevOpsCredential credential, CancellationToken ct)
    {
        var items = new List<JsonElement>();
        var seen = new HashSet<string>();
        var token = "";
        do
        {
            var pageUrl = url + (token.Length == 0 ? "" : "&continuationToken=" + Uri.EscapeDataString(token));
            using var response = await RequestAsync(HttpMethod.Get, pageUrl, credential, null, ct);
            var json = await ReadAsync(response, ct);
            var value = Required(json, "value");
            if (value.ValueKind != JsonValueKind.Array) throw new DevOpsApiException("Azure DevOps returned an invalid collection.");
            items.AddRange(value.EnumerateArray().Select(e => e.Clone()));
            token = response.Headers.TryGetValues("x-ms-continuationtoken", out var tokens) ? string.Join("", tokens) : "";
            if (token.Length > 0 && !seen.Add(token))
                throw new DevOpsApiException("Azure DevOps repeated a pagination token; the list is incomplete.");
        } while (token.Length > 0);
        return items;
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string url, DevOpsCredential credential,
        object? body, CancellationToken ct, bool isQueue = false, bool isMutation = false)
    {
        using var response = await RequestAsync(method, url, credential, body, ct, isQueue, isMutation);
        return await ReadAsync(response, ct, isQueue);
    }

    private async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string url, DevOpsCredential credential,
        object? body, CancellationToken ct, bool isQueue = false, bool isMutation = false)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = credential.Header;
        request.Headers.Accept.ParseAdd("application/json");
        if (body is not null) request.Content = JsonContent.Create(body);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct); }
        catch (HttpRequestException)
        {
            if (isMutation) throw new DevOpsApiException("Connection failed during test point setup. Changes may have been saved; inspect Test Plans before trying again.");
            throw new DevOpsApiException(isQueue
                ? "Connection failed while queueing. The run may have been created; check pipeline history before retrying."
                : "Could not connect to Azure DevOps. Check network access.");
        }
        catch (OperationCanceledException)
        {
            if (isMutation) throw new DevOpsApiException("Test point setup timed out or was cancelled. Changes may have been saved; inspect Test Plans before trying again.");
            throw new DevOpsApiException(isQueue
                ? "Queue request timed out or was cancelled. The run may have been created; check pipeline history before retrying."
                : "Azure DevOps request timed out or was cancelled.");
        }
        if (response.IsSuccessStatusCode) return response;
        var status = (int)response.StatusCode;
        response.Dispose();
        var message = status switch
        {
            401 => "Azure DevOps rejected the credential. Sign in again with a valid token.",
            403 => "Azure DevOps denied access. Check project permissions, PAT scopes and Queue builds permission.",
            404 => "The Azure DevOps resource was not found or is not accessible.",
            _ => $"Azure DevOps returned HTTP {status}. " + (isQueue
                ? "Check the pipeline parameter contract and organization configuration."
                : "Check the organization and API configuration.")
        };
        if (isMutation && status == 403)
            message = "Azure DevOps denied access to test point setup. Check Test Management write scope and permissions to create test configurations and assign suite configurations.";
        if (isQueue && status >= 500) message += " The run may have been created; check pipeline history before retrying.";
        if (isMutation && status >= 500) message += " Test point setup changes may have been saved; inspect Test Plans before trying again.";
        throw new DevOpsApiException(message, status);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken ct, bool isQueue = false)
    {
        try
        {
            if (response.Content.Headers.ContentType?.MediaType is not "application/json")
                throw new DevOpsApiException("Azure DevOps returned a non-JSON response. Check authentication." +
                    (isQueue ? " Check pipeline history before retrying." : ""));
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return json.RootElement.Clone();
        }
        catch (JsonException) { throw new DevOpsApiException("Azure DevOps returned malformed JSON. Check pipeline history before retrying if queueing a run."); }
    }

    private static JsonElement Required(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value : throw new DevOpsApiException($"Azure DevOps response is missing '{name}'.");
    private static string Text(JsonElement element, string name) =>
        Required(element, name).GetString() ?? throw new DevOpsApiException($"Azure DevOps response has no '{name}'.");
    private static int Number(JsonElement element, string name)
    {
        var value = Required(element, name);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out number)) return number;
        throw new DevOpsApiException($"Azure DevOps response has an invalid '{name}'.");
    }
}
