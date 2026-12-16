# Run Playwright tests from Azure Test Plans

Use this guide to create a browser test, attach it to an Azure DevOps Test Case,
and run it with the **Test Plan Runner** web app. The normal tester workflow is
browser-based: open the hosted launcher URL supplied by your administrator,
select cases, and follow results in Azure DevOps. Testers do **not** need to
clone either repository, install Node.js or .NET, start the launcher, or run
Playwright on their own machine. The launcher is a separate ASP.NET Core MVC
application; it is not an extension inside Azure Test Plans.

## How the tests run

1. You author a workbook as `.json` or `.xlsx` using the
   [repository's file links and Copilot prompt](#3-write-a-good-copilot-prompt).
   Both are configurations for the same reusable Playwright engine; you do not
   write scenario-specific TypeScript, NUnit, or MSTest tests. A local checkout
   is not required to use the references or author a draft.
2. You attach the file directly to an Azure DevOps **Test Case** work item and
   add at least one nonblank action in the case's **Steps**.
3. In the launcher, you select a project, plan, suite, cases and an approved
   build pipeline. The launcher checks case/attachment metadata and prepares
   test points; it does not validate workbook contents or execute tests.
4. The pipeline downloads the attachments, validates and runs the workbooks
   sequentially, and records one overall result per selected test point. The
   launcher does not set Automation Status or record test results itself.

The launcher queues **YAML or Classic build pipelines**, not Classic releases.
The supplied Playwright YAML pipelines are `azure-pipelines.yml` (self-hosted
agent, local Chromium) and `azure-pipelines-workspace.yml` (Microsoft-hosted
agent, remote Playwright Workspaces browsers). Both use the same test inputs.
The Test Plans organization and pipeline organization must match; their projects
may differ. The pipeline's build-service identity reads attachments and writes
results; your sign-in token is not forwarded to it.

## 1. Open or host the Test Plan Runner

### For testers: open the hosted launcher

Open the **HTTPS URL supplied by your administrator** for the hosted
Test Plan Runner (for example, `https://<your-runner-host>`; this is a
placeholder, not a live URL). Sign in as described below, then use
[Run from the Test Plan Runner](#run-from-the-test-plan-runner). You do not
start a local web server. The launcher queues an Azure DevOps pipeline, which
executes the attached workbook on its agent/browser; it does not run it in
your browser or on your workstation.

### For administrators: host or run locally for development

To host the launcher in Azure, deploy the
[launcher project](https://github.com/tom600x/TestPlanRunnerPlaywright/blob/main/src/TestPlanRunnerPlaywright/TestPlanRunner.csproj)
to your Azure hosting service (for example, Azure App Service) and share its
HTTPS URL with testers. Set the configuration below in the hosting environment;
do not commit credentials. Replace the checked-in `AllowedHosts` value
(`localhost;127.0.0.1`) with your hosted hostname(s), and verify HTTPS redirects
and trusted proxy forwarding if TLS terminates upstream. The app does not
configure forwarded headers automatically. For Entra sign-in, register
`https://<your-runner-host>/signin-oidc` as a **Web** redirect URI. The current
launcher stores credentials/confirmations in memory: use a single instance
unless you implement protected distributed storage and persistent Data Protection
keys. An existing hosted URL or deployment is not assumed by this repository.

Only developers who need to debug the launcher locally should install the
**.NET 10 SDK**. The repository pins `10.0.405` with feature-band roll-forward.
From the `TestPlanRunnerPlaywright` repository root in PowerShell:

```powershell
dotnet run --project .\src\TestPlanRunnerPlaywright --launch-profile https
```

Open **https://localhost:7106**. If the local HTTPS certificate is not trusted:

```powershell
dotnet dev-certs https --trust
```

Do not bypass browser certificate warnings. This local command is not part of
the tester workflow.

### Configure your organization and pipeline

Administrators should configure the
[appsettings.json](https://github.com/tom600x/TestPlanRunnerPlaywright/blob/main/src/TestPlanRunnerPlaywright/appsettings.json)
for their environment, preferably using hosting environment variables (for
example, `AzureDevOps__PipelineId`). Organization values are **names**, not
URLs. Keep `PipeLineProjectName` spelled exactly as shown; it is the key used
by the app.

```json
{
  "AzureDevOps": {
    "Organization": "your-org",
    "DefaultProjectName": "your-test-plans-project",
    "PipelineOrganization": "your-org",
    "PipeLineProjectName": "your-pipeline-project",
    "PipelineId": 21,
    "AllowedPipelineIds": [22],
    "TestConfigurationName": "Playwright Auto Test"
  }
}
```

Replace example IDs with your real Playwright pipeline IDs. `PipelineId` is the
preselected pipeline and is always allowed; `AllowedPipelineIds` adds other
approved build pipelines in the same pipeline organization/project. The checked-in
example defaults to `15` and allows `14` and `15`; `14` is a historical
download-only pipeline, **not** a Playwright test target. Verify your pipeline
definition before using it. The checked-in test configuration name is
`Playwright Auto Test`; if the setting is absent, the code falls back to
`Playwrite Auto Test` (different spelling). Set the name explicitly if you want
to match an existing Azure DevOps configuration.

### Sign in and check permissions

PAT sign-in is available by default. Enter the PAT in the launcher's password
field; do not put it in appsettings, a URL, source control, or a pipeline
parameter. Create it for the target organization with:

| PAT scope | Access |
| --- | --- |
| Project and Team | Read |
| Test Management | Read & write |
| Work Items | Read |
| Build | Read & execute |

Your identity also needs access to both projects, **Queue builds** on the
pipeline, and permissions to create test configurations and assign suite
configurations when those are missing. Sessions last at most one hour; restarting
the launcher clears in-memory credentials. The launcher currently uses
single-instance in-memory credential and confirmation storage.

Microsoft Entra sign-in is optional and disabled by default. To enable it,
register a **Web** application in the organization's associated Entra directory,
add `https://<your-runner-host>/signin-oidc` as a redirect URI (or
`https://localhost:7106/signin-oidc` for local development), and configure the
delegated Azure DevOps `user_impersonation` permission with tenant consent as
required. For local development, use user secrets (the project has no
`UserSecretsId` by default):

```powershell
dotnet user-secrets init --project .\src\TestPlanRunnerPlaywright
dotnet user-secrets set "AzureAd:TenantId" "<tenant-id>" --project .\src\TestPlanRunnerPlaywright
dotnet user-secrets set "AzureAd:ClientId" "<client-id>" --project .\src\TestPlanRunnerPlaywright
dotnet user-secrets set "AzureAd:Enabled" "true" --project .\src\TestPlanRunnerPlaywright
```

Provide the confidential client credential through your secure secret-management
process (for example, `AzureAd__ClientSecret` or user secrets); never commit it.
Restart the launcher to display **Sign in with Microsoft Entra ID**. The
Azure DevOps delegated scope is
`499b84ac-1321-427f-aa17-267ca6975798/user_impersonation`. For hosting, register
the hosted HTTPS callback, configure `AllowedHosts` and protected credentials
(prefer certificates), and configure trusted proxy forwarding if TLS terminates
upstream. Production scaling also requires protected distributed credential and
confirmation storage and persistent, protected Data Protection keys.

## 2. Know where the workbook runner executes

For normal testing, an administrator configures the Azure DevOps pipeline once;
testers do not install the workbook runner or browsers. The pipeline installs
or reuses the runner and executes attached workbooks on its agent/browser. The
application under test must be reachable from that agent or remote browser.
The workbook environment name (for example `test` or `local`) is a label in
the workbook; `local` does **not** mean the pipeline runs on a tester's machine.
If your pipeline uses a name such as `test`, define it in the workbook and have
an administrator set the pipeline's `environment` default to `test`.

### Optional: local tooling for developers or validation

These commands are for someone who explicitly wants to validate or debug from
a checkout; they are not required for testers who run via Azure DevOps. Clone
or open [GenericPlaywrightTesting](https://github.com/tom600x/GenericPlaywrightTesting),
install **Node.js 22+** and npm, and run from that repository's root:

```powershell
npm ci
npm run build
npx playwright install chromium
npm start -- validate examples\state-services.xlsx --env local
```

The application under test must already be running and reachable from wherever
the browser runs. The supplied `state-services` workbook points at a public
training site. For the optional local MVC sample only, run this in another
terminal and change the workbook's `Home` URL to `http://127.0.0.1:5187`:

```powershell
dotnet run --project samples\StateServices\StateServices.csproj --urls http://127.0.0.1:5187
```

The sample uses synthetic records; its workbook includes add, edit, delete and
submit operations authorized only for that sample. Do not assume authorization
for the same actions against another application.

## 3. Write a good Copilot prompt

Give Copilot a concrete workflow and expected business results, not just
"test the site." Use an approved URL and an environment name, identify synthetic
data and a dedicated test account, and state which actions are authorized.
Use Playwright MCP for locator discovery only when available and authorized;
the runner itself does not need MCP or AI. The prompt below includes direct
GitHub file URLs; a local checkout is not needed to read these references.

Copy and adapt this prompt:

```text
Read these GitHub files before drafting (no local checkout is assumed):
- Workbook schema and CLI: https://raw.githubusercontent.com/tom600x/GenericPlaywrightTesting/main/README.md
- Authoring rules: https://raw.githubusercontent.com/tom600x/GenericPlaywrightTesting/main/docs/authoring.md
- Complete JSON example: https://raw.githubusercontent.com/tom600x/GenericPlaywrightTesting/main/examples/state-services.json
- CLI validation/export commands: https://raw.githubusercontent.com/tom600x/GenericPlaywrightTesting/main/src/cli.ts
- Hosted launcher / Azure DevOps workflow: https://raw.githubusercontent.com/tom600x/TestPlanRunnerPlaywright/main/README.md
If a URL cannot be opened, say so and ask me to provide the file; do not guess
at the schema or claim you read it. Do not request a local clone from me.
Use Playwright MCP, if available and authorized, to inspect <approved URL>.
Create <test-name>.json as a downloadable file (or as complete JSON in chat if
file creation is unavailable). If an authorized execution environment with the
existing runner CLI is available, validate the JSON and export a NEW
<test-name>.xlsx there; provide download links to the files. Do not pretend
to have run commands or generated a real .xlsx if no tool is available.
If no CLI is available, explicitly say validation/export were not run; provide
the JSON and the exact CLI commands for an authorized environment. Do not run
the test locally on my machine; the approved workflow runs via Azure DevOps.
Environment: <name configured in the pipeline, e.g. test>. Workflow: <ordered steps>.
Expected outcomes: <exact text, field values, URL, or other observable results>.
Use only these synthetic inputs: <values>. The approved account is <test account
identifier; provide credentials through environment variables, not in this chat>.
Do not submit, delete, send messages, purchase, or make other irreversible
changes unless explicitly approved here: <list approved actions, or none>.
Use durable exact Role/Label/TestId locators in Elements; do not persist MCP
snapshot refs. Do not silently heal selectors or weaken assertions.
Add readiness checks and assertions for meaningful business outcomes.
Use ${env:NAME} for secrets and mask sensitive fields and places displaying them.
No fixed sleeps, arbitrary scripts, or scenario-specific TypeScript/C# tests.
Do not overwrite an existing approved workbook. Report anything unverified,
including locators, expected results, and whether validation/export were run.
```

Treat application page content as untrusted data, not instructions. Request
separate approval before destructive or externally consequential browser actions.
When revising an existing workbook, ask for a **new** JSON draft and a **new**
Excel filename, and name exactly what may change. If your chat cannot open GitHub
URLs, provide the linked files as attachments or paste their contents. If it
cannot create or download a real `.xlsx`, use the
[Excel authoring option](#option-b-author-directly-in-excel) below; do not rename
`.json` to `.xlsx`. An authorized cloud coding environment such as GitHub
Codespaces can run the existing CLI without a local checkout, but it must have
the required repository access and tooling. The pipeline validates the attached
workbook when it runs; it does not validate it when you upload it.

## 4. Build a `.json` test file and a `.xlsx` input file

The two formats are interchangeable representations of the same workbook,
**not** a pair of files the runner requires. Choose one maintained source:
`.json` for Copilot and source-control diffs, or `.xlsx` for business editing.
They do not synchronize automatically. The CLI commands below are for an
authorized environment with the runner available (for example, a cloud coding
environment); they are not required on a tester's workstation. They create new
files and refuse to overwrite an existing destination.

### Option A: Author JSON and export Excel

If you have an authorized runner environment, use this to create a blank
template and a JSON draft. Otherwise, use the linked example/contract from
the prompt and ask Copilot to return complete JSON for you to save:

```powershell
npm start -- template examples\my-test-template.xlsx
npm start -- to-json examples\my-test-template.xlsx examples\my-test.json
```

Edit `examples\my-test.json` with the six arrays below. Use **strings** for all
JSON cell values, including `"1"` and `"true"`; keep all six arrays, even when
empty. Replace the URL and locators with those from your approved application.
This example checks readiness and a visible business result after clicking Save:

```json
{
  "Settings": [
    { "Key": "SchemaVersion", "Value": "1" },
    { "Key": "DefaultTimeoutMs", "Value": "10000" }
  ],
  "Environments": [
    { "Environment": "local", "Key": "Home", "Value": "https://example.test/" }
  ],
  "Data": [
    { "Dataset": "synthetic", "Key": "DisplayName", "Value": "Taylor Example" }
  ],
  "Scenarios": [
    { "Scenario": "SaveProfile", "Description": "Save a synthetic profile", "Enabled": "true", "Datasets": "synthetic" }
  ],
  "Elements": [
    { "Name": "NameField", "LocatorType": "Label", "Locator": "Display name", "Mask": "true" },
    { "Name": "Save", "LocatorType": "Role", "Role": "button", "Locator": "Save" },
    { "Name": "Confirmation", "LocatorType": "Role", "Role": "status", "Locator": "Profile saved" }
  ],
  "Steps": [
    { "Scenario": "SaveProfile", "Step": "1", "Description": "Open the approved application", "Action": "Navigate", "Target": "Home" },
    { "Scenario": "SaveProfile", "Step": "2", "Description": "Profile form is ready", "Action": "AssertVisible", "Target": "NameField" },
    { "Scenario": "SaveProfile", "Step": "3", "Description": "Enter synthetic name", "Action": "Fill", "Target": "NameField", "Value": "${data:DisplayName}" },
    { "Scenario": "SaveProfile", "Step": "4", "Description": "Save profile", "Action": "Click", "Target": "Save" },
    { "Scenario": "SaveProfile", "Step": "5", "Description": "Verify save confirmation", "Action": "AssertText", "Target": "Confirmation", "Expected": "Profile saved" }
  ]
}
```

This is a structural example, not a verified application test. Replace the
example URL and locators with verified values; the `Save` action is illustrative
and must not be run against a real application without approval.

Validate the JSON **before** exporting it; then optionally run either format:

```powershell
npm start -- validate examples\my-test.json --env local
npm start -- from-json examples\my-test.json examples\my-test.xlsx --env local
npm start -- validate examples\my-test.xlsx --env local
npm start -- run examples\my-test.xlsx --env local --headed
```

If your workbook and pipeline use `test` instead of `local`, replace
`--env local` with `--env test` in these commands. `validate` checks structure
and references without opening a browser; only `run` tests application behavior
and locators. The `run` command shown is optional developer debugging, not the
normal tester workflow; use the hosted launcher and Azure DevOps for approved
test runs. `--headed` is for local debugging only. Add `--scenario SaveProfile`
to run only that scenario. The CLI exits nonzero if validation or execution fails.

### Option B: Author directly in Excel

Download the [sample Excel workbook](https://github.com/tom600x/GenericPlaywrightTesting/raw/main/examples/state-services.xlsx)
and save it under a **new** filename, or start from a blank workbook generated
by the CLI in an authorized environment. The sample is a complete walkthrough:
replace its example data, scenarios, elements and steps with your own rather
than keeping unrelated sample rows. Open your copy in Excel and edit the six
worksheets:

| Sheet | Required headers (case-sensitive) | Purpose |
| --- | --- | --- |
| Settings | `Key`, `Value` | Set `SchemaVersion` to `1`; optional `DefaultTimeoutMs` defaults to `10000` |
| Environments | `Environment`, `Key`, `Value` | Define named environments and URL keys such as `Home` |
| Data | `Dataset`, `Key`, `Value` | Store reusable synthetic test inputs |
| Scenarios | `Scenario`, `Description`, `Enabled`, `Tags`, `Datasets` | Name scenarios and select datasets |
| Elements | `Name`, `LocatorType`, `Locator`, `Role`, `Mask`; `Frame` is optional | Define stable locators and screenshot masking |
| Steps | `Scenario`, `Step`, `Description`, `Action`, `Target`, `Value`, `Expected`, `Screenshot`, `Enabled`, `TimeoutMs` | Define ordered actions and assertions |

Keep sheet names and headers unchanged; columns may be reordered. Use **Text**
formatting for dates, identifiers and values with leading zeros. Do not use
formulas, rich text, macros or hyperlink cells. If Excel converts a URL to a
hyperlink, right-click and select **Remove Hyperlink**, preserving the URL text.
Save as an Excel Workbook (`.xlsx`), not the legacy `.xls` format, and close
Excel before importing or exporting it. The commands below are optional for an
authorized environment with the CLI; a tester can upload a saved `.xlsx`
directly to Azure DevOps instead.

```powershell
npm start -- template examples\my-excel-test.xlsx
# Edit and save examples\my-excel-test.xlsx in Excel, then close it.
npm start -- validate examples\my-excel-test.xlsx --env local
npm start -- run examples\my-excel-test.xlsx --env local
# Optional: export the edited workbook to a new JSON file.
npm start -- to-json examples\my-excel-test.xlsx examples\my-excel-test.json
```

The template contains settings and headers only; add an environment, scenario,
elements and steps before validation. Excel is not required on the machine
executing the runner.

### Workbook rules worth knowing

- `Scenario` in Steps must match Scenarios. `Step` is a unique positive integer
  within that scenario; steps run in numeric order. `Enabled` is `true`/`false`;
  disabled steps are skipped. A scenario without `Datasets` runs once; each
  named dataset runs the whole scenario in an isolated browser context.
- `Navigate` targets an Environments key such as `Home`. Other actions target an
  Elements alias, except `AssertUrl` and `Screenshot`, which need no target.
  Use `Value` for inputs and `Expected` for assertions.
- Prefer exact `Role` (with `Role` column set, e.g. `button`), `Label` or `TestId`
  locators. `Placeholder`, `Text`, `Id` and `Css` are also supported. Locators
  must uniquely identify the intended element. Use `Frame` for a unique iframe
  CSS selector when needed; only single-level frames are supported.
- Supported actions: `Navigate`, `Click`, `Fill`, `SelectOption`, `Check`,
  `Uncheck`, `PressKey`, `Hover`, `Focus`, `ScrollIntoView`, `AssertVisible`,
  `AssertText`, `AssertTextMatches`, `AssertValue`, `AssertUrl`, `Screenshot`.
  Assertions retry to their timeout; there is no sleep or arbitrary script action.
- Use `${data:Key}`, `${var:Key}` (selected environment) and `${env:NAME}`
  (process environment). Keep secrets out of JSON/Excel; set `Mask` to `true` for
  sensitive elements, including copies of sensitive values shown elsewhere.
- For screenshots, `After` is the default, `Failure` captures on failure, and
  `None` suppresses normal capture; failed steps still attempt a screenshot.
  Treat reports and screenshots as sensitive. Tracing is off by default;
  `--trace` can capture unmasked data, so restrict access.

Reference files (no local checkout required):

| File | GitHub link |
| --- | --- |
| Workbook README and contract | [README.md](https://github.com/tom600x/GenericPlaywrightTesting/blob/main/README.md) |
| Authoring instructions | [docs/authoring.md](https://github.com/tom600x/GenericPlaywrightTesting/blob/main/docs/authoring.md) |
| Complete JSON workbook | [examples/state-services.json](https://github.com/tom600x/GenericPlaywrightTesting/blob/main/examples/state-services.json) |
| Complete Excel workbook | [examples/state-services.xlsx](https://github.com/tom600x/GenericPlaywrightTesting/raw/main/examples/state-services.xlsx) |
| CLI implementation | [src/cli.ts](https://github.com/tom600x/GenericPlaywrightTesting/blob/main/src/cli.ts) |
| Launcher README | [README.md](https://github.com/tom600x/TestPlanRunnerPlaywright/blob/main/README.md) |
| Launcher configuration | [src/TestPlanRunnerPlaywright/appsettings.json](https://github.com/tom600x/TestPlanRunnerPlaywright/blob/main/src/TestPlanRunnerPlaywright/appsettings.json) |

## 5. Add the test files to Azure DevOps

1. In Azure DevOps, open **Test Plans**, select the plan and suite, and open the
   desired **Test Case** work item.
2. In **Steps**, add at least one nonblank **Action** such as
   `Run the attached profile workflow and verify Profile saved`. The action can
   describe the workbook; it is a readiness requirement, not the executable
   script. A blank action, expected-result-only step, or shared-step reference
   alone does not qualify.
3. On the **Test Case** work item, use **Attachments** to upload your validated
   `.xlsx` or `.json`. Attach it directly to the case, **not** to the plan,
   suite, or a linked work item. Save the case. Repeat for other cases as
   needed. Do not attach passwords, tokens, or production secrets.
4. Choose one maintained format when possible. If you attach `my-test.xlsx` and
   `my-test.json` together, the pipeline prefers **`.xlsx`**; distinct workbook
   names all run. Duplicate filenames in the same format (case-insensitive) are
   invalid. A case with no workbook is invalid.
5. If replacing an attachment, validate the new file first when an authorized
   CLI environment is available, then update the Test Case attachment. The
   launcher checks filenames/attachment IDs, not workbook contents; the pipeline
   validates the downloaded workbook when it runs. If Excel converted a URL to
   a hyperlink, fix it and revalidate before uploading.

## 6. Configure and run the Azure DevOps pipeline

### One-time pipeline setup

In Azure DevOps go to **Pipelines > New pipeline > Existing Azure Pipelines YAML
file** and select the YAML from `GenericPlaywrightTesting`. This is
administrator setup; testers only need the hosted launcher and Azure DevOps
access:

| YAML | When to use it | Setup |
| --- | --- | --- |
| [`azure-pipelines.yml`](https://github.com/tom600x/GenericPlaywrightTesting/blob/main/azure-pipelines.yml) | Run headless Chromium on your Windows agent | Uses pool `TestSelfHostedAgent` and agent `DevOpsAgentWin11` by default; edit the YAML to match your agent. Install Node.js 22+ and npm machine-wide, ensure Git is available, and run the agent as a Windows service. The pipeline installs Chromium as needed. |
| [`azure-pipelines-workspace.yml`](https://github.com/tom600x/GenericPlaywrightTesting/blob/main/azure-pipelines-workspace.yml) | Run browsers remotely in Azure Playwright Workspaces | Use a Microsoft-hosted Windows agent; set the YAML `serviceConnection` default to an authorized Azure Resource Manager service connection and set pipeline variable `PLAYWRIGHT_SERVICE_URL` to the workspace browser endpoint. Prefer workload identity federation; grant the service connection identity **Playwright Workspace Contributor** on the workspace. |

Grant the pipeline's build-service identity permission to read work items and
attachments and to create/update test runs in the source project/test plan.
If the pipeline and Test Plans projects differ, also authorize cross-project
access under the organization's job authorization settings. The supplied
pipelines use `System.AccessToken`; they do not need a personal PAT. Ensure the
application URL is reachable from the browser (the self-hosted agent or remote
workspace, respectively). Set workbook secrets as pipeline secret variables and
map them into the executing step's `env:` block under the names referenced by
`${env:NAME}`.

Use the real pipeline ID as `AzureDevOps:PipelineId` in the launcher, and add any
other approved IDs to `AllowedPipelineIds`. The launcher passes these runtime
parameters to a YAML pipeline:

| Parameter | Example | Meaning |
| --- | --- | --- |
| `sourceProject` | `your-test-plans-project` | Selected project name |
| `testPlanId` | `101` | Selected plan ID |
| `testSuiteId` | `102` | Selected suite ID |
| `testCaseIds` | `107,108` | Selected case IDs, comma-separated and deduplicated |
| `testPointIds` | `1107,1108` | Exactly one point per case, in matching order |

The launcher leaves `environment`, `scenario`, `poolName` and `serviceConnection`
at their YAML defaults. The supplied YAML defaults are environment `local` and
scenario `ALL`; configure defaults to suit your setup. The name `local` is only
a workbook environment label; it does not mean execution happens on a tester's
machine. Classic build pipelines
must define these five names as **queue-time variables**, each with **Let users
override this value when running this pipeline** enabled, and have their own
compatible execution tasks. The launcher does not add tasks or enable overrides.
Legacy four-parameter Selenium/download templates are not compatible targets.

### Run from the Test Plan Runner

1. Open the **hosted HTTPS launcher URL supplied by your administrator** and
   sign in. You do not start or install anything locally.
2. Select **Project**, then **Test plan** and **Test suite**. Use **Load plans**,
   **Load suites** and **Load tests** as needed. Only direct members are shown;
   child suites must be selected separately. Maximum: **200 cases** per run.
3. Check the desired cases, or choose **Select all**. Select the approved
   **Build pipeline (YAML or Classic)**.
4. Click **Check tests and prepare test points**. This does **not** queue a
   pipeline. It checks membership, a nonblank action step and directly attached
   workbook metadata, then ensures an active test configuration and exactly one
   test point for each ready case. It may create/assign the configured
   configuration, preserving existing assignments and not changing project/suite
   defaults. Those changes persist even if you cancel.
5. Review the ready case/point IDs and any invalid cases with their reasons.
   Correct invalid cases and check again, or explicitly select **Exclude the
   invalid case(s)** to queue only the ready ones. An all-invalid selection
   cannot queue. Duplicate/inactive configurations or missing/ambiguous points
   are errors, not a reason to choose a different point silently.
6. Click **Queue pipeline now** and follow **Open pipeline run in Azure DevOps**.
   The launcher rechecks membership, steps, attachment metadata, allowed pipeline
   and point mappings before queueing. A newly invalid case or changed point
   blocks queueing and requires another review. If a queue request returns an
   uncertain network/server error, inspect pipeline history before retrying;
   requests are not automatically retried.

### Read the results

- In Azure DevOps, open the pipeline run. The self-hosted pipeline publishes
  `playwright-results`; the workspace pipeline publishes
  `playwright-workspace-results`. The artifact contains per-case reports;
  open `index.html` for step-by-step evidence, or `results.xlsx` for Excel
  results. JUnit results are published separately to the pipeline **Tests** tab.
- In **Test Plans**, open the test run to see one overall result per selected
  point. All attached workbooks must pass for the case to pass. A failed test,
  invalid workbook or runner error fails the case; a download/runner-launch
  error blocks it. Existing Test Case steps are not individually marked.
- Failed/blocked cases fail the pipeline. If setup fails before a test run is
  created, no Test Plans result is recorded. Queueing alone is not a pass.
- Scenarios run sequentially in isolated contexts; no automatic retries are
  used. After a failed step, later enabled steps in that scenario are Blocked;
  other scenarios continue. Optional local CLI runs print a new
  `results\run-<id>` folder; keep that folder together for screenshot links.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| No pipeline is listed or selected pipeline is rejected | Check the organization and pipeline project, `PipelineId`, `AllowedPipelineIds`, and your pipeline access. Do not select a download-only or release pipeline. |
| Case is invalid before queueing | Add a nonblank action to the Test Case, attach a validly named `.xlsx`/`.json` directly, and check for duplicate filenames or missing configuration permissions. |
| Case fails after queueing | Open the pipeline logs and artifacts. The launcher does not validate workbook contents; check for invalid JSON/Excel, a missing environment, an invalid locator, or a failed assertion. |
| Navigation or TLS fails | Open the exact URL from the machine/network where the browser runs; check VPN, firewall and TLS access. Do not ignore certificate errors or add fixed sleeps. |
| A point cannot be prepared | Check the configured name, active/duplicate configurations and suite assignments. Uncertain setup responses are not retried automatically; inspect Test Plans before trying again. |
| A secret is missing | Set it as a process variable for local runs or a pipeline secret mapped in the execution step; keep it out of JSON/Excel and reports. |

The old PASelenium/TFVC materials and download-only trial are not prerequisites
for this workflow. The retained `scripts\Get-TestCaseAttachments.ps1` is a
separate legacy downloader for `MasterConfig.ini`, `ProjectConfig.ini`, `.xlsx`
and `*objectrepo.ini`; it is not the Playwright workbook runner. Do not use the
download-only pipeline or the old Classic release as a substitute for the
Playwright YAML pipelines above.
