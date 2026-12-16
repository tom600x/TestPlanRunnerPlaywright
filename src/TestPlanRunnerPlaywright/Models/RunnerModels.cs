using System.ComponentModel.DataAnnotations;

namespace TestPlanRunner.Models;

public sealed record ProjectItem(Guid Id, string Name);
public sealed record NamedItem(int Id, string Name);
public sealed record TestCaseItem(int Id, string Title, int? TestPointId = null);
public sealed record InvalidTestCase(int Id, string Title, IReadOnlyList<string> Reasons);
public sealed record PipelineItem(int Id, string Name);
public sealed record PipelineDefinition(int Id, string Name, bool IsYaml);
public sealed record RunSelection(
    Guid ProjectId, string ProjectName, int PlanId, int SuiteId,
    string PipelineOrganization, Guid PipelineProjectId, string PipelineProjectName,
    PipelineDefinition Pipeline,
    IReadOnlyList<TestCaseItem> Cases,
    IReadOnlyList<InvalidTestCase> InvalidCases,
    string TestConfigurationName)
{
    public Dictionary<string, string> Parameters => new()
    {
        ["sourceProject"] = ProjectName,
        ["testPlanId"] = PlanId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["testSuiteId"] = SuiteId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["testCaseIds"] = string.Join(",", Cases.Select(c => c.Id)),
        ["testPointIds"] = string.Join(",", Cases.Select(c => c.TestPointId))
    };
}

public sealed class LoginModel
{
    [Required, StringLength(256), DataType(DataType.Password)]
    public string Pat { get; set; } = "";
    public bool EntraEnabled { get; set; }
    public string Organization { get; set; } = "";
}

public sealed class SelectionInput
{
    public Guid ProjectId { get; set; }
    [Range(1, int.MaxValue)] public int PlanId { get; set; }
    [Range(1, int.MaxValue)] public int SuiteId { get; set; }
    [Range(1, int.MaxValue)] public int PipelineId { get; set; }
    [MinLength(1), MaxLength(200)]
    public int[] TestCaseIds { get; set; } = [];
}

public sealed class BrowseModel
{
    public string Organization { get; set; } = "";
    public Guid? ProjectId { get; set; }
    public int? PlanId { get; set; }
    public int? SuiteId { get; set; }
    public IReadOnlyList<ProjectItem> Projects { get; set; } = [];
    public IReadOnlyList<NamedItem> Plans { get; set; } = [];
    public IReadOnlyList<NamedItem> Suites { get; set; } = [];
    public IReadOnlyList<TestCaseItem> Cases { get; set; } = [];
    public IReadOnlyList<PipelineItem> Pipelines { get; set; } = [];
    public int? DefaultPipelineId { get; set; }
    public string TestConfigurationName { get; set; } = "";
    public string? PipelineNotice { get; set; }
}

public sealed record ConfirmModel(string Nonce, RunSelection Selection);
public sealed record QueuedRun(int Id, Uri Url);
