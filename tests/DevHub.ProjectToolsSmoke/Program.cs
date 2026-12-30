using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevHub.Application;
using DevHub.Application.Common;
using DevHub.Application.ProjectTools;
using DevHub.Infrastructure;
using DevHub.Infrastructure.ProjectTools;
using DevHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// Run from api/: dotnet run --project tests/DevHub.ProjectToolsSmoke -c Release
// All real database writes are rolled back, including on test failures.
ErdSchemaChecks.Run();
NotesChecks.Run();
WikiChecks.Run();
RoadmapChecks.Run();
CalendarChecks.Run();
UmlLibraryChecks.Run();
Check(!ToolDocumentValidation.Valid("ui-editor", JsonSerializer.SerializeToElement(new { layers = Array.Empty<object>() })), "The removed editor no longer accepts documents");
if (args.Contains("--schema-only")) return;
var configuration = new ConfigurationBuilder().SetBasePath(Path.GetFullPath("src/DevHub.Api"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", optional: true)
    .AddUserSecrets(Assembly.Load("DevHub.Api"), optional: true).AddEnvironmentVariables().Build();
var projectCardsOnly = args.Contains("--project-cards-only");
await using var isolatedDatabase = args.Contains("--isolated") || projectCardsOnly ? new IsolatedSmokeDatabase(configuration) : null;
var services = new ServiceCollection(); services.AddLogging(); services.AddInfrastructure(configuration);
if (projectCardsOnly) services.AddApplication();
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
var service = scope.ServiceProvider.GetRequiredService<IProjectToolsService>();
if (isolatedDatabase is not null)
{
    if (projectCardsOnly)
    {
        await isolatedDatabase.Seed(db, migrate: true);
        await ProjectCardChecks.Run(scope.ServiceProvider, db);
        return;
    }
    await isolatedDatabase.Seed(db, ProjectDocumentMigrationChecks.LegacyMigration, ProjectDocumentMigrationChecks.Run);
    var builtInsOnly = args.Contains("--built-ins-only");
    if (!builtInsOnly) await ProjectDocumentPersistenceChecks.Run(provider);
    await ConnectionChecks.Run(provider, builtInsOnly);
    if (builtInsOnly) return;
}
await CollaborationChecks.Run();
JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);
var documents = new Dictionary<string, JsonElement>
{
    ["calendar"] = Json("""{"timeZone":"Asia/Manila","events":[{"id":"milestone","title":"Release","description":"Ship","kind":"milestone","startDate":"2026-10-28","endDate":"2026-10-28","allDay":true,"startTime":"","endTime":""}]}"""),
    ["erd"] = Json("""
    {"tables":[{"id":"t1","name":"users","x":10,"y":20,"fields":[{"id":"f1","name":"id","type":"UUID","length":"","primary":true,"nullable":false,"unique":false,"defaultValue":""}]},{"id":"t2","name":"orders","x":400,"y":200,"fields":[{"id":"f2","name":"user_id","type":"UUID","length":"","primary":false,"nullable":false,"unique":false,"defaultValue":""}]}],"relationships":[{"id":"r1","fromTable":"t1","fromField":"f1","toTable":"t2","toField":"f2","cardinality":"1:N","onDelete":"CASCADE"}]}
    """),
    ["sdlc"] = Json("""{"model":"waterfall","currentPhase":2,"completed":false,"notes":{"implementation":"Building the project"}}"""),
    ["notes"] = Json("""{"notes":[{"id":"note-1","title":"Next release","body":"Review onboarding","color":"#f6e7a6","updatedAt":"2026-10-20T00:00:00.000Z"}]}"""),
    ["wiki"] = Json("""{"homePageId":"home","pages":[{"id":"home","slug":"home","title":"Home","body":"# Welcome","message":"Create home","authorId":"member","updatedAt":"2026-10-26T05:00:00.000Z","history":[{"id":"version-1","title":"Home","body":"Earlier content","message":"Initial page","authorId":"member","updatedAt":"2026-10-25T05:00:00.000Z"}]},{"id":"child","parentId":"home","slug":"installation","title":"Installation","body":"![Architecture](https://example.com/diagram.png){width=400 height=240}","message":"Add nested guide","authorId":"member","updatedAt":"2026-10-29T05:00:00.000Z","history":[]}]}""")
};
documents["uml"] = Json(UmlLibraryChecks.Example);
foreach (var (tool, document) in documents) Check(ToolDocumentValidation.Valid(tool, document), $"Valid {tool} document accepted");
Check(!ToolDocumentValidation.Valid("erd", Json(documents["erd"].GetRawText().Replace("\"toField\":\"f2\"", "\"toField\":\"missing\""))), "Dangling ERD reference rejected");
var optionalEnds = Json(documents["erd"].GetRawText().Replace("\"cardinality\":\"1:N\"", "\"cardinality\":\"1:N\",\"leftEnd\":\"zero-one\",\"rightEnd\":\"zero-many\""));
Check(ToolDocumentValidation.Valid("erd", optionalEnds), "Custom optional endpoint symbols accepted");
Check(!ToolDocumentValidation.Valid("erd", Json(optionalEnds.GetRawText().Replace("\"zero-many\"", "\"one\""))), "Cardinality and endpoint disagreement rejected");
Check(!ToolDocumentValidation.Valid("erd", Json(optionalEnds.GetRawText().Replace("\"zero-one\"", "\"invalid\""))), "Unknown endpoint symbols rejected");
var reversed = Json(documents["erd"].GetRawText().Replace("\"fromTable\":\"t1\",\"fromField\":\"f1\",\"toTable\":\"t2\",\"toField\":\"f2\",\"cardinality\":\"1:N\"", "\"fromTable\":\"t2\",\"fromField\":\"f2\",\"toTable\":\"t1\",\"toField\":\"f1\",\"cardinality\":\"N:1\",\"leftEnd\":\"many\",\"rightEnd\":\"one\""));
Check(ToolDocumentValidation.Valid("erd", reversed), "Many-to-one validates the referenced key on the right");
Check(!ToolDocumentValidation.Valid("sdlc", Json("""{"model":"unknown","currentPhase":0,"completed":false,"notes":{}}""")), "Unsupported SDLC model rejected");
Check(!ToolDocumentValidation.Valid("sdlc", Json("""{"model":"waterfall","currentPhase":2,"completed":true,"notes":{}}""")), "Premature roadmap completion rejected");
Check(!ToolDocumentValidation.Valid("sdlc", Json("""{"model":"waterfall","currentPhase":{},"completed":false,"notes":{}}""")), "Malformed numeric property rejected without throwing");
await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
{
    await using var transaction = await db.Database.BeginTransactionAsync();
    try
    {
        var projects = db.Projects.AsNoTracking();
        var project = isolatedDatabase is null ? await projects.FirstAsync() : await projects.SingleAsync(item => item.Name == "Smoke project");
        var owner = await db.Organizations.Where(o => o.Id == project.OrganizationId).Select(o => o.OwnerUserId).SingleAsync();
        var retiredDocument = Json("""{"layers":[]}""");
        var retiredGet = await service.Get(project.OrganizationId, project.Id, owner, "ui-editor", default);
        var retiredSave = await service.Save(project.OrganizationId, project.Id, owner, "ui-editor", new(0, retiredDocument), default);
        Check(retiredGet.Error?.Code == "Tools.NotFound" && retiredSave.Error?.Code == "Tools.NotFound",
            "The removed editor's document API rejects reads and writes");
        await OrganizationPermissionPersistenceChecks.Run(scope.ServiceProvider, project, documents);
        foreach (var (tool, document) in documents)
        {
            var initial = Require(await service.Get(project.OrganizationId, project.Id, owner, tool, default));
            if (tool == "sdlc" && (initial.Document is not { } roadmap || roadmap.GetProperty("model").GetString() != "waterfall"))
                initial = Require(await service.InitializeSdlc(project.OrganizationId, project.Id, owner, new(initial.Revision, "waterfall", false), default));
            var saved = Require(await service.Save(project.OrganizationId, project.Id, owner, tool, new(initial.Revision, document), default));
            var loaded = Require(await service.Get(project.OrganizationId, project.Id, owner, tool, default));
            Check(loaded.Revision == initial.Revision + 1 && loaded.Document?.GetRawText() == saved.Document?.GetRawText()
                && SameDocument(tool, document, loaded.Document!.Value), $"{tool} round trips through SQL with its own revision");
            var stored = await db.ProjectDocuments.AsNoTracking().SingleAsync(row => row.ProjectId == project.Id && row.ToolType == tool);
            Check(stored.ContentJson == saved.Document?.GetRawText() && stored.Revision == saved.Revision && stored.UpdatedByUserId == owner && stored.UpdatedAtUtc is not null,
                $"{tool} saves its content and editor metadata in ProjectDocuments");
            Check((await service.Save(project.OrganizationId, project.Id, owner, tool, new(initial.Revision, document), default)).Error?.Type == ErrorType.Conflict, $"{tool} stale writes cannot overwrite newer changes");
            Check((await service.Save(project.OrganizationId, project.Id, Guid.NewGuid(), tool, new(saved.Revision, document), default)).Error?.Type == ErrorType.NotFound, $"{tool} non-members cannot write");
            Check((await service.Get(Guid.NewGuid(), project.Id, owner, tool, default)).Error?.Type == ErrorType.NotFound, $"{tool} cannot be read through another organization");
            Check((await service.Save(project.OrganizationId, project.Id, owner, tool, new(saved.Revision, Json("{}")), default)).Error?.Type == ErrorType.Validation, $"{tool} malformed documents rejected");
        }
        Check((await service.Get(project.OrganizationId, project.Id, owner, "unknown", default)).Error?.Type == ErrorType.NotFound, "Unknown project tools rejected");
        var erd = Require(await service.Get(project.OrganizationId, project.Id, owner, "erd", default));
        var arrowSaved = Require(await service.Save(project.OrganizationId, project.Id, owner, "erd", new(erd.Revision, reversed), default));
        Check(Require(await service.Get(project.OrganizationId, project.Id, owner, "erd", default)).Document?.GetRawText() == reversed.GetRawText(), "Custom arrows and many-to-one relationships persist through SQL");
        foreach (var json in new[] {
            """{"model":"agile","currentPhase":1,"completed":false,"notes":{"planning":"Sprint scope"},"cycle":2,"work":{"planning":{"ownerId":"member","targetDate":"2026-11-01","checked":["Sprint Goal"],"blocked":true,"blocker":"Dependencies pending"}},"history":[{"cycle":1,"notes":{},"work":{"planning":{"checked":["Sprint Goal"]}}}]}""",
            """{"model":"iterative","currentPhase":5,"completed":true,"notes":{},"work":{"evaluate":{"ownerId":"member"}},"release":{"currentPhase":0,"completed":false,"notes":{"deployment":"Release plan"},"work":{"deployment":{"targetDate":"2026-11-02","blocked":true,"blocker":"Release window"}}},"modelStates":{"waterfall":{"currentPhase":0,"completed":false,"notes":{},"work":{"requirements":{"checked":["Requirements specification"]}}}}}""",
            """{"model":"v-model","currentPhase":8,"completed":true,"notes":{"acceptance":"Approved"},"modelStates":{"waterfall":{"currentPhase":2,"completed":false,"notes":{"implementation":"Original work"}}}}""",
            """{"model":"agile","currentPhase":0,"completed":false,"notes":{"backlog":"Next sprint"},"cycle":2,"history":[{"cycle":1,"notes":{"review":"Feedback retained"}}]}""",
            """{"model":"agile","currentPhase":7,"completed":true,"released":false,"notes":{"review":"Feedback","retrospective":"Improve automation"},"cycle":2,"history":[{"cycle":1,"notes":{"review":"Earlier feedback","retrospective":"Earlier improvement"},"released":true}]}""",
            """{"model":"iterative","currentPhase":0,"completed":false,"notes":{"planning":"Refine the prototype"},"cycle":2,"history":[{"cycle":1,"notes":{"evaluate":"User feedback"}}]}""",
            """{"model":"iterative","currentPhase":5,"completed":true,"notes":{"evaluate":"Release criteria met"},"release":{"currentPhase":0,"completed":false,"notes":{"deployment":"Release plan"}}}""",
            """{"model":"waterfall","currentPhase":0,"completed":false,"notes":{},"modelStates":{"iterative":{"currentPhase":5,"completed":true,"notes":{"evaluate":"Release approved"},"release":{"currentPhase":1,"completed":false,"notes":{"deployment":"Shipped","maintenance":"Monitoring"}}}}}""",
            """{"model":"iterative","currentPhase":0,"completed":false,"notes":{"planning":"Next version"},"cycle":2,"history":[{"cycle":1,"notes":{"evaluate":"Approved"},"release":{"currentPhase":1,"completed":true,"notes":{"deployment":"Shipped","maintenance":"Reviewed"}}}]}"""
        })
        {
            var snapshot = JsonNode.Parse(json)!.AsObject();
            snapshot.Remove("modelStates");
            var roadmap = JsonSerializer.SerializeToElement(snapshot);
            var model = roadmap.GetProperty("model").GetString()!;
            var before = Require(await service.Get(project.OrganizationId, project.Id, owner, "sdlc", default));
            var initialized = Require(await service.InitializeSdlc(project.OrganizationId, project.Id, owner, new(before.Revision, model, false), default));
            var saved = Require(await service.Save(project.OrganizationId, project.Id, owner, "sdlc", new(initialized.Revision, roadmap), default));
            var loaded = Require(await service.Get(project.OrganizationId, project.Id, owner, "sdlc", default));
            Check(loaded.Revision == saved.Revision && SameDocument("sdlc", roadmap, loaded.Document!.Value),
                $"{model} progress and cycle notes persist through SQL");
        }
    }
    finally {await transaction.RollbackAsync(); Console.WriteLine("All project document test writes rolled back.");}
});
static bool SameDocument(string tool, JsonElement draft, JsonElement saved)
{
    if (tool != "sdlc") return saved.GetRawText() == draft.GetRawText();
    var roadmap = JsonNode.Parse(saved.GetRawText())!.AsObject();
    roadmap.Remove("creatorId");
    roadmap.Remove("roadmapId");
    roadmap.Remove("connectToTodo");
    return JsonElement.DeepEquals(draft, JsonSerializer.SerializeToElement(roadmap));
}
static T Require<T>(Result<T> result) => result.IsSuccess ? result.Value! : throw new Exception(result.Error!.Code);
static void Check(bool condition, string message) {if (!condition) throw new Exception(message); Console.WriteLine("PASS: " + message);}
