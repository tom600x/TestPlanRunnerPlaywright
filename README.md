# Playwright pipeline launcher for Azure Test Plans

The files shown in the customer screenshot belong to **Test Case work items**,
not the plan itself. A plan/suite identifies its cases; each case's `AttachedFile`
relations supply the input files. TFVC is not required for these inputs.

## MVC application: checkbox-driven pipeline launcher

`src\TestPlanRunner` is an **ASP.NET Core MVC / .NET 10** application. This is a
separate web UI, not an extension inside the built-in Azure Test Plans page.
It provides the checkbox-to-pipeline workflow without MSTest/NUnit associations:

**Sign in -> accessible projects -> test plans -> suites -> check cases ->
filter and choose a test plan/suite -> review the configured pipeline -> queue
one run with all selected IDs.**

The MVC app checks selected cases before queueing: each needs a nonblank action
step, a directly attached `.xlsx` or `.json` workbook, and exactly one point for
the configured test configuration. The pipeline downloads and validates workbook
contents, executes cases sequentially, and records actual outcomes in Test Plans.
The launcher itself does not change automation status or record test results.
This version queues **YAML or Classic build pipelines** in the
configured pipeline project, not Classic release definitions. It does not depend on the
previously configured `test` release.

### Start locally with PAT sign-in

Install a .NET 10 SDK. From the repository root:

```powershell
dotnet run --project .\src\TestPlanRunner --launch-profile https
```

Open **https://localhost:7106**. Test Plans are read from
`AzureDevOps:Organization`. `AzureDevOps:DefaultProjectName` preselects an
accessible Test Plans project when the page opens. The default build pipeline is read from
`AzureDevOps:PipelineOrganization`, `AzureDevOps:PipeLineProjectName`, and
`AzureDevOps:PipelineId`. Configure organization values as **names**, not URLs.
The supplied GenericPlaywrightTesting pipelines require the pipeline organization
to match the Test Plans organization, because they use `System.CollectionUri`;
the pipeline project may differ. The signed-in identity must have access to both
projects. Environment-variable forms use
double underscores, for example `AzureDevOps__PipelineId`.
If the HTTPS development certificate is not trusted, configure it locally with
`dotnet dev-certs https --trust`; do not bypass browser certificate warnings.

Enter a PAT in the application's password field. Do not put it in appsettings,
the URL, source control or a pipeline parameter. Required PAT scopes:
**Project and Team (Read)**, **Test Management (Read & write)**,
**Work Items (Read)** and **Build (Read & execute)**. The user also needs actual
project access and **Queue builds** permission. PAT authentication validates
the credential against Azure DevOps before issuing an application session.
The connection-data endpoint requires `api-version=7.1-preview.1`; using the
non-preview `7.1` version returns HTTP 400 even before any pipeline is called.
Anonymous public-access responses are not accepted as authenticated PAT sessions.

### Enable Microsoft Entra sign-in

Entra code is included, but disabled until an app registration is supplied.
No registration, secret, consent or tenant permissions were created by this work.

1. Register a **Web** application in the organization's associated Entra directory.
   Use the Web redirect URI `https://localhost:7106/signin-oidc`.
2. Add the **Azure DevOps delegated `user_impersonation` permission** and arrange
   consent according to your tenant's policy. The application uses authorization
   code flow with PKCE through Microsoft.Identity.Web, not application-wide access.
3. Configure the tenant ID, client ID and a confidential-client credential.
   For local development, use user secrets rather than a checked-in secret:

```powershell
dotnet user-secrets init --project .\src\TestPlanRunner
dotnet user-secrets set "AzureAd:TenantId" "<tenant-id>" --project .\src\TestPlanRunner
dotnet user-secrets set "AzureAd:ClientId" "<client-id>" --project .\src\TestPlanRunner
# Set AzureAd:ClientSecret through a secure local secret-management workflow,
# or the AzureAd__ClientSecret environment variable; never commit its value.
dotnet user-secrets set "AzureAd:Enabled" "true" --project .\src\TestPlanRunner
```

Restart the app to show **Sign in with Microsoft Entra ID**. The requested scope
is `499b84ac-1321-427f-aa17-267ca6975798/user_impersonation`. Azure DevOps still
enforces the signed-in user's permissions. Microsoft personal accounts do not
have the same Azure DevOps Entra flow support; use PAT sign-in where applicable.
For a hosted deployment, register the hosted HTTPS callback, configure
`AllowedHosts`, use protected server credentials (prefer certificates for
production), and configure trusted proxy forwarding if TLS terminates upstream.

### Pipeline parameter contract

| Name | Example | Purpose |
| --- | --- | --- |
| `sourceProject` | `DHHS-Testing` | Selected project name |
| `testPlanId` | `101` | Selected plan |
| `testSuiteId` | `102` | Selected suite |
| `testCaseIds` | `107,108` | Deduplicated selected IDs, comma-separated |
| `testPointIds` | `1107,1108` | Exactly one verified test point per selected case, in matching order |

YAML pipelines receive these as **runtime template parameters** through
`POST .../_apis/pipelines/{id}/runs`. Use `azure-pipelines.yml` or
`azure-pipelines-workspace.yml` from GenericPlaywrightTesting. Other parameters
and the branch use pipeline defaults: environment `local`, scenario `ALL`, and
the YAML's pool/service connection. Set the workspace service connection default
in the YAML and configure `PLAYWRIGHT_SERVICE_URL` on that pipeline; users do not
choose infrastructure settings in the launcher.

Classic build pipelines must define these five **queue-time variables** with
**Let users override this value when running this pipeline** enabled. The app
checks this before queueing and submits them through the Builds API's JSON-string
`parameters` property. Read them as pipeline variables in the PowerShell task.
It does not insert a task or enable overrides automatically.

### Administrator configuration and readiness checks

`AzureDevOps:PipelineId` is the preselected pipeline and is always allowed.
`AzureDevOps:AllowedPipelineIds` is an array of additional approved build pipeline
IDs in the same configured pipeline organization/project. Users can choose only
these pipelines; posting another ID is rejected on the server. For example:

```json
{
  "AzureDevOps": {
    "Organization": "your-org",
    "PipelineOrganization": "your-org",
    "PipeLineProjectName": "your-pipeline-project",
    "PipelineId": 21,
    "AllowedPipelineIds": [22],
    "TestConfigurationName": "Playwright Auto Test"
  }
}
```

Replace example IDs with the actual GenericPlaywrightTesting pipeline IDs.
The retained local `PipelineId=14` is an old download-only trial, not a Playwright
pipeline; update it before using the launcher. Legacy `test-Selium.yaml` and the
download-only templates below use the old four-parameter contract and are not
compatible launcher targets without updating their parameter contract and tasks.

After selecting individual cases or **Select all**, click **Check tests and
prepare test points**. This is a modifying operation, disclosed next to the button:

- Checks direct suite members only, at most 200 selected cases. A Test Case must
  contain at least one nonblank action in `Microsoft.VSTS.TCM.Steps`; a blank
  action, expected-result-only text, malformed XML or shared-step reference alone
  does not qualify.
- Checks directly attached workbook filenames and attachment IDs. Duplicate
  filenames in the same format (case-insensitive) are invalid. An `.xlsx`/`.json`
  pair with the same base name is allowed; the pipeline prefers `.xlsx`. All
  other distinct workbook names are also run. Metadata checks do not download
  files, validate JSON/Excel contents, or prove that an arbitrary JSON attachment
  is a runnable workbook.
- Uses the active test configuration named by `AzureDevOps:TestConfigurationName`
  (default **Playwrite Auto Test**, spelling intentional). It creates the
  configuration if absent, assigns it to eligible selected cases as needed,
  preserves all existing configuration assignments, and reads back the resulting
  test point IDs. It does not change project/suite defaults. Duplicate/inactive
  configurations, ambiguous/missing points, permission failures and unsuccessful
  read-back are shown as errors rather than choosing an unrelated point.

The review page lists ready cases/point IDs and each invalid case with its reasons.
To queue a partial selection the user must explicitly check **Exclude the invalid
cases**. An all-invalid selection cannot queue. Preparation changes persist even
if the user cancels or no pipeline is queued. The signed-in identity needs test
configuration creation and suite configuration assignment permissions in addition
to Test Management write scope. Uncertain setup responses are not retried; inspect
Test Plans before trying again.

Immediately before queueing, the app rechecks membership, steps, attachment
metadata, allowed pipeline and point mappings without making setup changes.
Any newly invalid case or changed point blocks the whole queue operation and
requires another review; there is no silent further exclusion.

### Historical download-only trial (not a current launcher target)

The original download-only trial used YAML pipeline
**[14 - Test Plans - Download selected case files](https://dev.azure.com/TomOrdille/4818d0dd-7086-48ea-bc02-e7f936b060c4/_build/definition?definitionId=14)**.
Its YAML and downloader are committed to **TestPipeline/main** at
`4d83f4cc796bb82432505e29c262cf67ea6981f7`. The small deployment repository keeps
`test-plan-download-mock.yml` and `Get-TestCaseAttachments.ps1` at its root, so
the deployed YAML references the root script. The source template here remains
`pipelines\test-plan-download-mock.yml` with its `scripts\Get-TestCaseAttachments.ps1`
reference; preserve the corresponding layout when publishing future updates.
That trial used plan
**101**, suite **102**, cases **107/108** (or sample plan **105**, suite **106**).
By default it downloads all four required files for each selected case and
publishes case-ID folders and `manifest.json` as **SelectedTestInputs**.
The optional `inputKind` parameter can be set to **ProjectConfig** for a one-file
smoke test. No Selenium or VSTest
runs. Cases **103/104** have no attachments and will fail a download trial.
The original report-only build is not a compatible mock just because it is
listed in the dropdown.

The pipeline uses **its own** `System.AccessToken`; the user's PAT/Entra token
is never forwarded. Its build-service identity needs Test Management and Work
Items read permissions. Existing Classic TFVC pipelines require an appropriate
way to deliver the PowerShell script; the provided mock YAML needs Git.
The YAML pipeline accepts `sourceProject=DHHS-Testing`, `testPlanId=101`,
`testSuiteId=102`, and `testCaseIds=107,108`. The download task uses inline
PowerShell and splats environment-variable values into the downloader. Do not
put `$env:...` expressions into `PowerShell@2`'s `arguments` field: its argument
validation can reject them before the script starts.
Run 99 hit that validation error. Run 100 passed task generation but failed on
an empty `InputKind`: the task consumes the reserved `INPUT_` environment prefix.
The published correction uses `DOWNLOAD_INPUT_KIND` instead, preserving both
`All` and `ProjectConfig` modes. Queue a new run from `main` to pick up the fix;
retrying an old run can retain its original source revision.
A successful live download and build-service attachment access have not yet
been verified.
The MVC application remains local; it has not been deployed to Azure DevOps.

### Session and dispatch safeguards

Credentials and Entra token caches remain in server memory; the browser receives
only an encrypted, HttpOnly, Secure cookie. Sessions last at most one hour and
PATs are removed on sign-out. Restarting the app loses credential/token caches.
This is a **single-instance** starting implementation, not a distributed
credential store. Production scaling requires protected distributed token and
confirmation storage plus persistent, protected Data Protection keys.

All modifying forms require antiforgery tokens. The server rechecks project,
plan, suite and case membership before dispatch; child suites are not implicitly
included. Review confirmations are user-bound, expire after ten minutes, and
are consumed once. At most 200 cases are accepted per run. Queue calls are not
automatically retried: on an uncertain network/server response, inspect pipeline
history before retrying.

Focused checks use an in-memory MVC host and fake Azure DevOps responses:

```powershell
dotnet run --project .\tests\TestPlanRunner.Checks
```

They cover PAT/CSRF handling, browsing and pagination, escaped checkbox labels,
allowlisted/default pipeline selection, YAML/Classic five-parameter request bodies,
step/attachment readiness, configuration creation/assignment and point read-back,
explicit invalid-case exclusion, all-invalid and stale selections, replay rejection
and Entra configuration. They use fake Azure DevOps responses; they do not claim
a real Entra login, live configuration setup or live pipeline execution succeeded.

## Created sample

[Open the sample plan](https://dev.azure.com/TomOrdille/DHHS-Testing/_testPlans/define?planId=105&suiteId=106)
in **TomOrdille / DHHS-Testing**:

| Resource | ID |
| --- | --- |
| Plan | 105 |
| Suite | 106 |
| Login case | 107 |
| Search case | 108 |

Each case has `MasterConfig.ini`, `ProjectConfig.ini`, `Demo.xlsx`, and
`Demo_objectrepo.ini` attached. The cases deliberately use identical filenames
and different project config contents. Other sample files are shared attachment
fixtures. They are **not runnable PASelenium tests**: replace them with actual
customer workbooks, element definitions, and configs before Selenium execution.
Do not attach passwords, tokens, or production secrets.

## Download locally without Azure Pipelines

Use PowerShell 7. No Azure DevOps CLI or pipeline variables are needed. Create a
PAT in the target organization with **Work Items (Read)** and **Test Management
(Read)**, and project access. Enter it at the credential prompt, not in source
code or command-line history:

```powershell
$credential = Get-Credential -UserName PAT -Message 'Enter your Azure DevOps PAT as the password'
$env:AZURE_DEVOPS_EXT_PAT = $credential.GetNetworkCredential().Password
try {
    .\scripts\Get-TestCaseAttachments.ps1 `
        -OrganizationUrl 'https://dev.azure.com/TomOrdille' `
        -Project 'DHHS-Testing' -PlanId 105 -SuiteId 106 `
        -TestCaseIds '107,108' -OutputDirectory '.\downloaded-inputs'
} finally {
    Remove-Item Env:\AZURE_DEVOPS_EXT_PAT
}
```

Alternatively, supply an already acquired Entra access token for the Azure DevOps
resource in `AZURE_DEVOPS_ACCESS_TOKEN`. Authentication precedence is
`SYSTEM_ACCESSTOKEN`, then `AZURE_DEVOPS_ACCESS_TOKEN`, then `AZURE_DEVOPS_EXT_PAT`.
Expired tokens, sign-in HTML, and API errors are failures, not successful downloads.

Output is `downloaded-inputs\107\...`, `downloaded-inputs\108\...`, and a JSON
array in `manifest.json` containing the selected case IDs and absolute file paths.
Use a **new or empty** output directory each time. This command downloads only;
it never launches Selenium or modifies installed configs.

Selection is explicit: IDs must be direct members of the given suite. No wildcard
or implicit "run everything" behavior; duplicate IDs are deduplicated. Child suites
are not traversed. Each case must have exactly one of each required input:
case-insensitive `MasterConfig.ini`, `ProjectConfig.ini`, `*.xlsx`, and
`*objectrepo.ini`. Unrelated attachments are ignored. Missing/duplicate matches
fail rather than choosing an arbitrary attachment. Object repository filenames
do not have to match workbook stems.

To generate replacement download fixtures locally:

```powershell
.\scripts\New-SampleTestInputs.ps1 -OutputDirectory '.\sample-search' -Scenario Search
```

## Pipeline changes

`test-Selium.yaml` now takes `sourceProject`, `testPlanId`, `testSuiteId`, and
comma-separated `testCaseIds` instead of TFVC folder/workbook selection.
`pipelines\test-plans-selenium-all-apps.yml` provides the same Test Plans input
flow while retaining the all-apps pipeline's PASelenium install paths, workbook
execution, report publication, and configuration restoration. It requires each
selected case to contain exactly one `MasterConfig.ini`, `ProjectConfig.ini`,
`.xlsx`, and `*objectrepo.ini`; missing or duplicate inputs stop the run.
For the demo use `DHHS-Testing`, `105`, `106`, and `107,108`.
For customer use, set IDs/project to those in the customer's organization; the
pipeline uses its own `System.CollectionUri`, not the demo organization.

Store this YAML and `scripts\Get-TestCaseAttachments.ps1` together in an Azure
Pipelines-supported Git repository. The YAML now checks out `self` to load the
shared script. A TFVC Classic pipeline can instead use a PowerShell task with a
copy of this script or a downloaded script artifact; attachments no longer
require TFVC, but this YAML itself does not run from a TFVC repository.

The pipeline maps `System.AccessToken` through the step environment. Its build
service identity needs access to the source project, test plans, and test case
work items, including cross-project permissions when applicable.

Each selected case downloads to a separate directory. Before each execution,
its own project config and master template are loaded, the application URL and
existing runtime overrides are applied, and its object repository is installed.
Outputs are separated by **case ID**, not workbook name. Original installation
configs are backed up and restored by the final `always()` step. PASelenium,
the interactive Windows agent/pool, credentials referenced by real configs, and
Edge support remain prerequisites. Serialize jobs using the same installation.
The installed object repository copy retains the existing pipeline's overwrite
behavior; do not share that directory with concurrent/manual executions.

The existing live Classic demo build was not reconfigured or queued.
No customer Selenium installation was exercised.

## Saved test release scaffold

[Classic release `test`, definition 1](https://dev.azure.com/TomOrdille/DHHS-Testing/_releaseDefinition?definitionId=1)
in **TomOrdille / DHHS-Testing** now contains the stage
**Run selected PASelenium tests** with:

- A **Manual only** stage trigger, with no release schedule.
- **Visual Studio Test Platform Installer v1**, using Official Nuget and Latest Stable.
- **Visual Studio Test v3**, selecting **Test run** with `$(test.RunId)` and
  the platform **Installed by Tools Installer**.
- One agent job with no job parallelism; VSTest multi-core parallelism is disabled.

This configuration was saved and reloaded to confirm persistence. No release
was created or executed. Build **INI Report Demo - TFVC Classic**, definition
**12**, is now linked as the release artifact source, using **Latest**. This
fixes the Test Plan release picker: it filters releases to those that consume
the selected build's artifacts. Both current builds appear under the picker's
**Classic** tab.

[Plan 101, test files](https://dev.azure.com/TomOrdille/DHHS-Testing/_testPlans/define?planId=101&suiteId=102)
now has saved settings for build **12** (latest build), release **1**, and stage
**1**, **Run selected PASelenium tests**. The release appeared in the picker
after adding the build source; the saved plan linkage was verified through the
Test Plans API. Sample plan **105** is unchanged.

This fixes selection/linkage, not execution: build **98** publishes only
`IniReports`, not automated-test binaries. Build **DHHS-Testing-CI**, definition
**13**, has no completed build in the inspected results. The project still lacks
verified PASelenium automation wrapper binaries.
The job retains the Microsoft-hosted **Azure Pipelines / windows-2025** agent
as a scaffold default; it does not contain the customer's `E:\Apps\PASelenium`
installation. **Test mix contains UI tests** is off. Before running real tests,
configure the appropriate Windows agent and runtime; non-headless browser tests
require an interactive self-hosted agent and enabling that UI-test option.

To complete native Test Plans execution, publish the discoverable wrapper methods
and their dependencies as a build artifact, attach that build to the release,
associate the methods with the test cases, and select the matching build,
release, and stage in the intended Test Plan's settings. The release's VSTest task
does not itself download the case attachments or invoke PASelenium; the wrappers
must perform those operations as described below.

## Can users select multiple cases and click Run?

**Yes, with automation integration, but not from attachments alone.**
The updated YAML can be queued manually with multiple case IDs now. It does not
receive the Test Plans UI selection automatically and does not publish per-case
outcomes back to Test Plans; its existing HTML failure checks and build artifacts
are retained.

Microsoft's native on-demand flow requires test cases associated with discoverable
automated test methods, a build containing those test binaries, and an execution
pipeline/stage configured with **VSTest: Select tests using = Test run**. Merely
selecting a build in the plan settings, changing Automation Status, or adding a
download task does not associate `PASelenium.exe` with individual cases.

For PASelenium, implement an MSTest/NUnit adapter wrapper with a discoverable test
method per case (or a suitable custom test adapter), associate those methods with
the cases, and have each wrapper download its case attachments and invoke the
runner with these config overrides. Keep execution non-parallel because the
installation is shared. The wrapper must fail when either the executable exits
nonzero or its HTML report contains failures; process exit alone is insufficient.
VSTest then honors selected test points and reports outcomes. A custom Test Plans
extension that passes selected IDs to the YAML is another option, but it must
explicitly handle results if Test Plans reporting is required.

The sample cases remain **Not Automated** intentionally: no fictitious method
associations were created. The saved release provides Test Run selection wiring,
but wrappers, test-binary build artifacts, case-method associations, and agent
setup remain prerequisites for native click-to-run execution.

References:

- [Run automated tests from test plans](https://learn.microsoft.com/en-us/azure/devops/test/run-automated-tests-from-test-hub?view=azure-devops)
- [Suite Test Case - Get Test Case List](https://learn.microsoft.com/en-us/rest/api/azure/devops/testplan/suite-test-case/get-test-case-list?view=azure-devops-rest-7.1)
- [Work Items - Get Work Item](https://learn.microsoft.com/en-us/rest/api/azure/devops/wit/work-items/get-work-item?view=azure-devops-rest-7.1)
- [Attachments - Get](https://learn.microsoft.com/en-us/rest/api/azure/devops/wit/attachments/get?view=azure-devops-rest-7.1)

## Local regression checks

```powershell
.\tests\Test-AttachmentDownload.ps1
.\tests\Test-PipelineInputs.ps1
```

These are dependency-free, mocked checks. They cover selections/pagination,
input isolation, ambiguous/missing/unsafe attachments, failed downloads, per-case
configuration loading, report isolation, and config restoration. They do not
replace a live download using your own authorized credential or real Selenium
execution on the customer's agent.
