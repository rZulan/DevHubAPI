using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using DevHub.Api.Controllers;
using DevHub.Application;
using DevHub.Application.Abstractions.Persistence;
using DevHub.Application.BugReports;
using DevHub.Application.Connections;
using DevHub.Domain.Organizations;
using DevHub.Domain.Projects;
using DevHub.Domain.Users;
using DevHub.Infrastructure;
using DevHub.Infrastructure.BugReports;
using DevHub.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Real MVC/multipart/authorization and SQL checks in a disposable local database.
// Run from api/: dotnet run --project tests/DevHub.BugReportsSmoke -c Release
var configuration = new ConfigurationBuilder().SetBasePath(Path.GetFullPath("src/DevHub.Api"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", optional: true)
    .AddUserSecrets(Assembly.Load("DevHub.Api"), optional: true).AddEnvironmentVariables().Build();
await using var isolated = new IsolatedSmokeDatabase(configuration);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions {EnvironmentName = "Development"});
builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
builder.Services.AddApplication().AddInfrastructure(configuration);
builder.Services.AddControllers().AddApplicationPart(typeof(BugReportsController).Assembly);
await using var app = builder.Build();
app.UseRouting(); app.UseAuthentication();
// Test-only identities never enter the production app.
app.Use(async (context, next) =>
{
    if (Guid.TryParse(context.Request.Headers["X-Test-User"], out var userId)) context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, userId.ToString())], "Smoke"));
    await next();
});
app.UseAuthorization(); app.MapControllers();
Guid owner, orgId, projectId, viewer;
var oldToken = "00112233445566778899" + new string('a', 44);
await using (var seed = app.Services.CreateAsyncScope())
{
    var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await db.Database.MigrateAsync();
    await isolated.Seed(db);
    var project = await db.Projects.SingleAsync(); projectId = project.Id; orgId = project.OrganizationId;
    var repository = seed.ServiceProvider.GetRequiredService<IOrganizationRepository>(); var organization = (await repository.GetByIdAsync(orgId))!; owner = organization.OwnerUserId;
    var member = User.Create("viewer@example.test", "bug_viewer", "Bug", "Viewer", "test-only-hash", DateTimeOffset.UtcNow); viewer = member.Id;
    db.Users.Add(member); organization.AddMember(viewer, DateTimeOffset.UtcNow); organization.Teams.Single().AddMember(viewer, DateTimeOffset.UtcNow); await db.SaveChangesAsync();
    await db.Database.ExecuteSqlAsync($"INSERT INTO BugReportPortals (ProjectId, Token, Enabled, Revision) VALUES ({projectId}, {oldToken}, 1, 0)");
}
await app.StartAsync();
using var client = new HttpClient {BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
var path = $"/api/organizations/{orgId}/projects/{projectId}/bug-reports";
async Task<HttpResponseMessage> Send(HttpMethod method, string url, object? json = null, Guid? user = null, HttpContent? body = null)
{
    using var request = new HttpRequestMessage(method, url) {Content = body ?? (json is null ? null : JsonContent.Create(json))};
    if (user is not null) request.Headers.Add("X-Test-User", user.ToString());
    return await client.SendAsync(request);
}
async Task<T> Read<T>(HttpResponseMessage response, int expected = 200)
{
    if ((int)response.StatusCode != expected) throw new Exception($"Expected {expected}, received {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    return (await response.Content.ReadFromJsonAsync<T>())!;
}
void Check(bool condition, string label) {if (!condition) throw new Exception(label); Console.WriteLine("PASS: " + label);}
var category = await Read<BugCategoryResponse>(await Send(HttpMethod.Post, path + "/categories", new {name = "Interface", archived = false}, owner));
Check((await Send(HttpMethod.Post, path + "/categories", new {name = " interface ", archived = false}, owner)).StatusCode == HttpStatusCode.BadRequest, "Duplicate categories rejected without a server error");
var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR1kAAAAASUVORK5CYII=");
MultipartFormDataContent Form(Guid? submissionId = null, Guid? categoryId = null, string? email = "tester@example.test", string fileName = "screenshot.png", byte[]? bytes = null,
    string? steps = "1. Open settings\n2. Click Save", string? environment = "Chrome on Windows", string? priority = "high", bool attach = true)
{
    var form = new MultipartFormDataContent();
    foreach (var (name, value) in new Dictionary<string, string?> {{"submissionId", (submissionId ?? Guid.NewGuid()).ToString()}, {"email", email}, {"title", "Save button does not respond"}, {"description", "Clicking Save leaves the settings unchanged."}, {"steps", steps}, {"environment", environment}, {"priority", priority}, {"categoryId", (categoryId ?? category.Id).ToString()}}) if (value is not null) form.Add(new StringContent(value), name);
    if (attach) form.Add(new ByteArrayContent(bytes ?? image), "files", fileName);
    return form;
}
var submissionId = Guid.NewGuid();
foreach (var token in new[] {oldToken, "ABEiM0RVZneImQ"})
{
    var retiredPath = $"/api/public/bug-reports/{token}";
    Check((await Send(HttpMethod.Get, retiredPath)).StatusCode == HttpStatusCode.NotFound &&
        (await Send(HttpMethod.Post, retiredPath, body: Form())).StatusCode == HttpStatusCode.NotFound, "Previously enabled links cannot load a form or accept issues");
}
Check((await Send(HttpMethod.Get, path + "/portal", user: owner)).StatusCode == HttpStatusCode.NotFound &&
    (await Send(HttpMethod.Put, path + "/portal", new {enabled = true, rotate = false, revision = 0}, owner)).StatusCode == HttpStatusCode.NotFound, "Project owners can no longer configure a public issue link");
Check((await Send(HttpMethod.Post, path, body: Form())).StatusCode == HttpStatusCode.Unauthorized, "Issue submission requires authentication");
Check((await Send(HttpMethod.Post, path, user: viewer, body: Form())).StatusCode == HttpStatusCode.Forbidden, "A project viewer needs permission to report issues");
var receipt = await Read<BugReceipt>(await Send(HttpMethod.Post, path, user: owner, body: Form(submissionId)), 201);
Check(receipt.Reference.StartsWith("BUG-"), "Authorized multipart reports still receive a reference");
var retry = await Read<BugReceipt>(await Send(HttpMethod.Post, path, user: owner, body: Form(submissionId, email: null)), 201);
Check(retry.Reference == receipt.Reference, "Retrying does not create a duplicate report");
Check((await Send(HttpMethod.Post, path, user: owner, body: Form(fileName: "fake.png", bytes: Encoding.UTF8.GetBytes("not an image")))).StatusCode == HttpStatusCode.BadRequest, "Spoofed image content rejected");
Check((await Send(HttpMethod.Post, path, user: owner, body: Form(fileName: "program.exe"))).StatusCode == HttpStatusCode.BadRequest, "Unsupported executable attachment rejected");
Check((await Send(HttpMethod.Post, path, user: owner, body: Form(categoryId: Guid.NewGuid()))).StatusCode == HttpStatusCode.BadRequest, "Foreign or missing categories rejected");
Check((await Send(HttpMethod.Post, path, user: owner, body: Form(fileName: "oversized.log", bytes: new byte[BugFileValidation.MaxFileBytes + 1]))).StatusCode == HttpStatusCode.BadRequest, "Attachment size limit enforced over HTTP");
var inbox = await Read<BugInboxResponse>(await Send(HttpMethod.Get, path, user: owner));
Check(inbox.Total == 1 && inbox.NewCount == 1 && inbox.Items[0].Email == "owner@example.test" && inbox.Items[0].Source == "team" && inbox.Items[0].AttachmentCount == 1, "Private inbox preserves attachment metadata and uses the signed-in account email");
var report = await Read<BugDetail>(await Send(HttpMethod.Get, path + $"/{inbox.Items[0].Id}", user: owner));
Check((await Send(HttpMethod.Get, path)).StatusCode == HttpStatusCode.Unauthorized, "Anonymous visitors cannot list private reports");
Check((await Send(HttpMethod.Get, path + $"/{report.Id}/attachments/{report.Attachments[0].Id}")).StatusCode == HttpStatusCode.Unauthorized, "Anonymous visitors cannot download attachments");
Check((await Send(HttpMethod.Get, path.Replace(projectId.ToString(), Guid.NewGuid().ToString()) + $"/{report.Id}", user: owner)).StatusCode == HttpStatusCode.NotFound, "Reports cannot be accessed through another project");
Check((await Send(HttpMethod.Get, path.Replace(orgId.ToString(), Guid.NewGuid().ToString()) + $"/{report.Id}", user: owner)).StatusCode == HttpStatusCode.NotFound, "Reports cannot be accessed through another organization");
var downloaded = await Send(HttpMethod.Get, path + $"/{report.Id}/attachments/{report.Attachments[0].Id}", user: owner);
Check(downloaded.IsSuccessStatusCode && (await downloaded.Content.ReadAsByteArrayAsync()).SequenceEqual(image) && downloaded.Content.Headers.ContentDisposition?.DispositionType == "attachment" && downloaded.Headers.GetValues("X-Content-Type-Options").Single() == "nosniff", "Private attachment bytes round-trip safely as a download");
var defaults = inbox.Workflow!;
Check(defaults.Statuses.Select(status => status.Name).SequenceEqual(new[] {"Pending", "Open", "Closed"}) &&
    defaults.Statuses.All(status => status.BuiltIn) && report.Status == defaults.Statuses[0].Id, "New projects start with three protected statuses and issues start Pending");
var statusInputs = defaults.Statuses.Select(status => new BugStatusInput(status.Id, status.Name)).ToList();
statusInputs.Insert(1, new(null, "Investigating"));
var proposed = new SaveBugWorkflowRequest(defaults.Revision, statusInputs);
Check((await Send(HttpMethod.Put, path + "/statuses", proposed, viewer)).StatusCode == HttpStatusCode.Forbidden, "Viewers cannot edit the status master list");
Check((await Send(HttpMethod.Put, path + "/statuses", proposed with {Statuses = [new("new", "Renamed"), new("triaged", "Open"), new("closed", "Closed")]}, owner)).StatusCode == HttpStatusCode.BadRequest,
    "Built-in status names are protected by the API");
Check((await Send(HttpMethod.Put, path + "/statuses", proposed with {Statuses = [new("new", "Pending"), new(null, "Other"), new("closed", "Closed")]}, owner)).StatusCode == HttpStatusCode.BadRequest,
    "Built-in statuses cannot be removed");
var workflow = await Read<BugWorkflowResponse>(await Send(HttpMethod.Put, path + "/statuses", proposed, owner));
var custom = workflow.Statuses.Single(status => !status.BuiltIn);
Check(workflow.Statuses[1] == custom && custom.Name == "Investigating" && workflow.Revision == 0, "A custom status persists between protected statuses");
Check((await Send(HttpMethod.Put, path + "/statuses", proposed, owner)).StatusCode == HttpStatusCode.Conflict, "Stale status edits are rejected");
var triage = new TriageBugRequest(report.Revision, custom.Id, "critical", category.Id, "Investigating the form handler.");
Check((await Send(HttpMethod.Put, path + $"/{report.Id}", triage, viewer)).StatusCode == HttpStatusCode.Forbidden, "Project viewers cannot triage without permission");
await using (var grant = app.Services.CreateAsyncScope())
{
    var db = grant.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var organization = (await grant.ServiceProvider.GetRequiredService<IOrganizationRepository>().GetByIdAsync(orgId))!;
    var role = organization.AddRole("Bug triage", "#38bdf8", [OrganizationPermissions.ManageBugReports], DateTimeOffset.UtcNow);
    organization.AssignRole(viewer, role.Id, DateTimeOffset.UtcNow); await db.SaveChangesAsync();
}
var updated = await Read<BugDetail>(await Send(HttpMethod.Put, path + $"/{report.Id}", triage, owner));
Check(updated.Status == custom.Id && updated.Revision == 1 && updated.InternalNotes == triage.InternalNotes, "Custom triage status, priority and private notes persist");
Check((await Send(HttpMethod.Put, path + $"/{report.Id}", triage, owner)).StatusCode == HttpStatusCode.Conflict, "Stale triage changes cannot overwrite another session");
Check((await Read<BugInboxResponse>(await Send(HttpMethod.Get, path + $"?status={custom.Id}&categoryId={category.Id}&search=Save", user: viewer))).Total == 1, "Category, custom status, and search filters work through SQL");
var archivePath = path + $"/{report.Id}/archive";
var archivedIssue = await Read<BugDetail>(await Send(HttpMethod.Put, archivePath, new ArchiveBugRequest(updated.Revision, true), owner));
Check(archivedIssue.Archived && (await Read<BugInboxResponse>(await Send(HttpMethod.Get, path, user: owner))).Total == 0 &&
    (await Read<BugInboxResponse>(await Send(HttpMethod.Get, path + "?archived=true", user: viewer))).Items.Single().Id == report.Id, "Archived issues move to archives without changing their status");
Check((await Send(HttpMethod.Put, path + "/statuses", new SaveBugWorkflowRequest(workflow.Revision,
    defaults.Statuses.Select(status => new BugStatusInput(status.Id, status.Name)).ToArray()), owner)).StatusCode == HttpStatusCode.BadRequest,
    "An archived issue still protects its status from removal");
var restored = await Read<BugDetail>(await Send(HttpMethod.Put, archivePath, new ArchiveBugRequest(archivedIssue.Revision, false), viewer));
Check(!restored.Archived && restored.Status == custom.Id, "A user with Manage issues can restore an archived issue");
var independentGrant = await Read<BugDetail>(await Send(HttpMethod.Put, path + $"/{report.Id}", triage with {Revision = restored.Revision, Status = "triaged"}, viewer));
Check(independentGrant.Status == "triaged", "The dedicated bug permission allows triage changes");
await using (var grant = app.Services.CreateAsyncScope())
{
    var db = grant.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var organization = (await grant.ServiceProvider.GetRequiredService<IOrganizationRepository>().GetByIdAsync(orgId))!;
    var role = organization.Roles.Single(role => role.Name == "Bug triage");
    role.Update(role.Name, role.Color, role.Position, [OrganizationPermissions.ReportIssues], DateTimeOffset.UtcNow);
    await db.SaveChangesAsync();
}
var minimalReceipt = await Read<BugReceipt>(await Send(HttpMethod.Post, path, user: viewer,
    body: Form(email: null, steps: null, environment: null, priority: null, attach: false)), 201);
var minimalIssue = (await Read<BugInboxResponse>(await Send(HttpMethod.Get, path + $"?search={minimalReceipt.Reference}", user: viewer))).Items.Single();
Check(minimalIssue.Email == "viewer@example.test" && minimalIssue.Priority == "medium" && minimalIssue.AttachmentCount == 0,
    "Report issues alone allows submission with the Workshop form's default fields");
Check((await Send(HttpMethod.Put, path + $"/{report.Id}", triage with {Revision = independentGrant.Revision}, viewer)).StatusCode == HttpStatusCode.Forbidden,
    "Reporters cannot triage issues without permission");
Check((await Send(HttpMethod.Put, archivePath, new ArchiveBugRequest(independentGrant.Revision, true), viewer)).StatusCode == HttpStatusCode.Forbidden,
    "Reporters cannot archive issues without permission");
category = await Read<BugCategoryResponse>(await Send(HttpMethod.Put, path + $"/categories/{category.Id}", new {name = "User interface", archived = true}, owner));
Check((await Send(HttpMethod.Post, path, user: owner, body: Form())).StatusCode == HttpStatusCode.BadRequest, "An open form cannot submit an archived category");
Check((await Read<BugDetail>(await Send(HttpMethod.Get, path + $"/{report.Id}", user: owner))).CategoryId == category.Id, "Archiving a category preserves existing report classification");
category = await Read<BugCategoryResponse>(await Send(HttpMethod.Put, path + $"/categories/{category.Id}", new {name = "User interface", archived = false}, owner));
Check((await Read<BugInboxResponse>(await Send(HttpMethod.Get, path, user: owner))).Categories.Single() == category &&
    category.Name == "User interface" && !category.Archived, "Renamed categories can be restored without changing their identity");
Check((await Send(HttpMethod.Post, path, user: owner, body: Form(fileName: "browser.log", bytes: Encoding.UTF8.GetBytes("Error: button handler failed")))).StatusCode == HttpStatusCode.Created, "Team reports accept log attachments");
Check(BugFileValidation.SafeName("..\\secret/screenshot.png") == "screenshot.png" && BugFileValidation.ContentType("binary.txt", [0, 1, 2]) is null, "Attachment names are sanitized and binary content cannot masquerade as text");
Guid legacyProjectId;
await using (var legacySeed = app.Services.CreateAsyncScope())
{
    var db = legacySeed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var project = await db.Projects.SingleAsync(p => p.Id == projectId);
    var other = Project.Create(orgId, project.TeamId, owner, "Legacy issue project", "Test-only", ProjectStatus.Planning, [], null, null, null, null, null, null, [], null, null, DateTimeOffset.UtcNow);
    legacyProjectId = other.Id;
    db.Projects.Add(other);
    foreach (var previousStatus in new[] {"in-progress", "resolved"})
    {
        var legacy = BugReport.Create(other.Id, Guid.NewGuid(), "owner@example.test", $"Existing {previousStatus} issue",
            "Sample", "", "", null, "medium", previousStatus == "resolved" ? "public" : "team", DateTimeOffset.UtcNow);
        legacy.Triage(previousStatus, legacy.Priority, null, "", DateTimeOffset.UtcNow);
        db.BugReports.Add(legacy);
    }
    await db.SaveChangesAsync();
}
var legacyPath = path.Replace(projectId.ToString(), legacyProjectId.ToString());
var legacyInbox = await Read<BugInboxResponse>(await Send(HttpMethod.Get, legacyPath, user: owner));
var formerPublicReport = legacyInbox.Items.Single(issue => issue.Source == "public");
Check((await Read<BugDetail>(await Send(HttpMethod.Get, legacyPath + $"/{formerPublicReport.Id}", user: owner))).Source == "public",
    "Previously submitted public reports remain accessible in the private inbox");
var legacyWorkflow = legacyInbox.Workflow!;
Check(legacyWorkflow.Statuses.Where(status => !status.BuiltIn).Select(status => status.Id).SequenceEqual(new[] {"in-progress", "resolved"}) &&
    legacyInbox.Items.All(issue => legacyWorkflow.Statuses.Any(status => status.Id == issue.Status)),
    "Existing In progress and Resolved issues keep their statuses when the project adopts the workflow");
var legacyDraft = legacyWorkflow.Statuses.Select(status => new BugStatusInput(status.Id, status.Name)).ToList();
legacyDraft.RemoveAt(2);
legacyDraft.Insert(1, new("in-progress", "Under investigation"));
await Read<BugWorkflowResponse>(await Send(HttpMethod.Put, legacyPath + "/statuses", new SaveBugWorkflowRequest(legacyWorkflow.Revision, legacyDraft), owner));
var legacyFiltered = await Read<BugInboxResponse>(await Send(HttpMethod.Get, legacyPath + "?status=in-progress", user: owner));
Check(legacyFiltered.Items.Single().Status == "in-progress" && legacyFiltered.Workflow!.Statuses[1].Name == "Under investigation",
    "Renaming and reordering a custom status retains its existing issue assignments");
foreach (var optional in new string?[] {"", null})
{
    var teamSubmitted = await Read<BugReceipt>(await Send(HttpMethod.Post, path, user: owner, body: Form(email: null, steps: optional, environment: optional)), 201);
    var teamInbox = await Read<BugInboxResponse>(await Send(HttpMethod.Get, path + $"?search={teamSubmitted.Reference}", user: owner));
    Check(teamInbox.Items.Single().Email == "owner@example.test" && teamInbox.Items.Single().Priority == "high",
        "Team submissions accept optional multipart fields and use the signed-in account");
}
await using (var paging = app.Services.CreateAsyncScope())
{
    var db = paging.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    for (var index = 29; index >= 0; index--)
        db.BugReports.Add(BugReport.Create(projectId, Guid.NewGuid(), "owner@example.test", $"Pagination sample {index:00}",
            "Sample", "", "", null, "medium", "team", DateTimeOffset.UtcNow));
    await db.SaveChangesAsync();
}
var firstPage = await Read<BugInboxResponse>(await Send(HttpMethod.Get, path + "?search=Pagination&sort=title", user: owner));
var nextPage = await Read<BugInboxResponse>(await Send(HttpMethod.Get, path + "?search=Pagination&sort=title&page=1", user: owner));
Check(firstPage.Total == 30 && firstPage.Items.Count == 25 && nextPage.Items.Count == 5 &&
    firstPage.Items.Concat(nextPage.Items).Select(item => item.Title).SequenceEqual(Enumerable.Range(0, 30).Select(index => $"Pagination sample {index:00}")),
    "Sorting applies across the whole filtered list before pagination");
await using (var connections = app.Services.CreateAsyncScope())
{
    var db = connections.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var untitled = BugReport.Create(projectId, Guid.NewGuid(), "owner@example.test", " ", "Sample", "", "", null, "medium", "team", DateTimeOffset.UtcNow);
    db.BugReports.Add(untitled);
    await db.SaveChangesAsync();

    var tools = connections.ServiceProvider.GetRequiredService<IConnectionTools>();
    var scope = new ConnectionScope(orgId, projectId, owner);
    foreach (var (id, reference, label) in new[] { (report.Id, report.Reference, report.Title), (untitled.Id, untitled.Reference, untitled.Reference) })
    {
        var nodeRef = new ConnectionNodeRef("bug-report", id.ToString());
        var resolved = await tools.ResolveNode(scope, nodeRef, default);
        var found = (await tools.FindNodes(scope, reference, default)).Single(node => node.Reference == nodeRef);
        Check(found.Label == label && found.Path.EndsWith($" › {label}") && resolved?.Label == found.Label && resolved.Path == found.Path,
            $"Connection node label is {label} in exact lookup and reference search");
    }
}
await app.StopAsync();
Console.WriteLine("Bug report HTTP and SQL checks completed; disposable database will be removed.");
