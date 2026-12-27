using System.Text.Json;
using System.Text.Json.Nodes;
using DevHub.Application.Common;
using DevHub.Application.Connections;
using DevHub.Application.ProjectTools;
using DevHub.Infrastructure.ProjectTools;

namespace DevHub.Infrastructure.Connections;

internal sealed class BuiltInConnectionRules(ConnectionAuthorization access, ProjectDocumentStore documents) : IBuiltInConnectionRules
{
    private const string CalendarDocument = "todo-calendar-rules";
    internal const string SdlcRulesProperty = "todoSyncRules";
    internal const string SdlcDefinitionProperty = "todoSyncDefinition";

    internal sealed record Definition(string Title, IReadOnlyList<ConnectionRule> Rules);

    public async Task<Result<BuiltInConnectionDocument>> Get(ConnectionScope scope, string id, CancellationToken ct)
    {
        var catalog = BuiltInRuleCatalog.Find(id);
        if (catalog is null || !await access.CanView(scope, ct)) return Result<BuiltInConnectionDocument>.Failure(ProjectConnections.Missing);
        if (id == BuiltInRuleCatalog.CalendarId)
        {
            var stored = await documents.Get(scope.OrganizationId, scope.ProjectId, CalendarDocument, ct);
            using var json = stored?.ContentJson is { } content ? JsonDocument.Parse(content) : null;
            var definition = json is null ? DefaultCalendar() : ReadCalendarDefinition(json.RootElement);
            return Result<BuiltInConnectionDocument>.Success(Response(definition, catalog, stored?.Revision ?? 0, null));
        }

        var roadmap = await documents.Get(scope.OrganizationId, scope.ProjectId, "sdlc", ct);
        if (roadmap?.ContentJson is not { } roadmapJson) return Result<BuiltInConnectionDocument>.Failure(ProjectConnections.Missing);
        using var parsed = JsonDocument.Parse(roadmapJson);
        var enabled = parsed.RootElement.TryGetProperty("connectToTodo", out var value) && value.ValueKind == JsonValueKind.True;
        return Result<BuiltInConnectionDocument>.Success(Response(ReadRoadmapDefinition(parsed.RootElement), catalog, roadmap.Revision, enabled));
    }

    public async Task<Result<BuiltInConnectionDocument>> Save(ConnectionScope scope, string id, SaveBuiltInConnectionRequest request, bool checkOnly, CancellationToken ct)
    {
        var catalog = BuiltInRuleCatalog.Find(id);
        if (catalog is null || !await access.CanView(scope, ct)) return Result<BuiltInConnectionDocument>.Failure(ProjectConnections.Missing);
        var isCalendar = id == BuiltInRuleCatalog.CalendarId;
        var permissions = await access.Permissions(scope, ct);
        if (!(isCalendar ? permissions.CanManage : permissions.CanManageSdlcTodo))
            return Result<BuiltInConnectionDocument>.Failure(ProjectConnections.Forbidden);
        if (catalog.Validate(request) is { } problem) return Result<BuiltInConnectionDocument>.Failure(problem);
        if (!isCalendar && request.Enabled is null)
            return Result<BuiltInConnectionDocument>.Failure(ProjectConnections.Invalid("Choose whether to sync the roadmap to To-Do."));

        var definition = new Definition(request.Title.Trim(), request.Rules.Select(rule => rule with { Title = rule.Title.Trim() }).ToArray());
        var tool = isCalendar ? CalendarDocument : "sdlc";
        var current = await documents.Get(scope.OrganizationId, scope.ProjectId, tool, ct);
        if ((current?.Revision ?? 0) != request.Revision) return Result<BuiltInConnectionDocument>.Failure(ProjectConnections.Conflict);
        JsonNode? roadmap = null;
        if (!isCalendar && (current?.ContentJson is not { } roadmapJson || (roadmap = JsonNode.Parse(roadmapJson)) is not JsonObject))
            return Result<BuiltInConnectionDocument>.Failure(ProjectConnections.Missing);
        if (checkOnly)
            return Result<BuiltInConnectionDocument>.Success(Response(definition, catalog, request.Revision, request.Enabled));

        var json = JsonSerializer.SerializeToNode(definition, JsonSerializerOptions.Web)!;
        if (roadmap is not null)
        {
            EnableRoadmap(roadmap.AsObject(), request.Enabled == true);
            roadmap[SdlcDefinitionProperty] = json;
            json = roadmap;
        }
        var saved = await documents.Save(scope.OrganizationId, scope.ProjectId, scope.UserId, tool, request.Revision, json.ToJsonString(), ct);
        return saved ? Result<BuiltInConnectionDocument>.Success(Response(definition, catalog, request.Revision + 1, request.Enabled)) :
            Result<BuiltInConnectionDocument>.Failure(ProjectConnections.Conflict);
    }

    private static BuiltInConnectionDocument Response(Definition definition, BuiltInRuleCatalog catalog, int revision, bool? enabled) =>
        new(definition.Title, revision, enabled, definition.Rules, catalog.Nodes, catalog.Capabilities);

    private static Definition DefaultCalendar() => new(BuiltInRuleCatalog.Calendar.Title, BuiltInRuleCatalog.CalendarDefaults(TodoCalendarRules.Default));

    private static Definition ReadCalendarDefinition(JsonElement document) => document.TryGetProperty("rules", out _)
        ? document.Deserialize<Definition>(JsonSerializerOptions.Web) ?? DefaultCalendar()
        : new(BuiltInRuleCatalog.Calendar.Title, BuiltInRuleCatalog.CalendarDefaults(document.Deserialize<TodoCalendarRules>(JsonSerializerOptions.Web) ?? TodoCalendarRules.Default));

    internal static Definition ReadRoadmapDefinition(JsonElement document) =>
        document.ValueKind == JsonValueKind.Object && document.TryGetProperty(SdlcDefinitionProperty, out var definition) && definition.ValueKind == JsonValueKind.Object
            ? definition.Deserialize<Definition>(JsonSerializerOptions.Web) ?? DefaultRoadmap(document)
            : DefaultRoadmap(document);

    private static Definition DefaultRoadmap(JsonElement document) => new(BuiltInRuleCatalog.Roadmap.Title, BuiltInRuleCatalog.RoadmapDefaults(ReadSdlcRules(document)));

    public async Task<Result<TodoCalendarRulesDocument>> GetCalendarRules(ConnectionScope scope, CancellationToken ct)
    {
        if (!await access.CanView(scope, ct))
            return Result<TodoCalendarRulesDocument>.Failure(ProjectConnections.Missing);
        var document = await documents.Get(scope.OrganizationId, scope.ProjectId, CalendarDocument, ct);
        using var parsed = document?.ContentJson is { } json ? JsonDocument.Parse(json) : null;
        var rules = parsed is not null && !parsed.RootElement.TryGetProperty("rules", out _) ? parsed.RootElement.Deserialize<TodoCalendarRules>(JsonSerializerOptions.Web) : null;
        return Result<TodoCalendarRulesDocument>.Success(new(document?.Revision ?? 0, rules ?? TodoCalendarRules.Default));
    }

    public async Task<Result<TodoCalendarRulesDocument>> SaveCalendarRules(ConnectionScope scope, TodoCalendarRulesDocument request, CancellationToken ct)
    {
        if (!await access.CanView(scope, ct))
            return Result<TodoCalendarRulesDocument>.Failure(ProjectConnections.Missing);
        if (!await access.HasManagePermission(scope, ct))
            return Result<TodoCalendarRulesDocument>.Failure(ProjectConnections.Forbidden);
        if (request.Revision is < 0 or int.MaxValue || request.Rules is null || !request.Rules.IsValid())
            return Result<TodoCalendarRulesDocument>.Failure(ProjectConnections.Invalid("Choose a valid Calendar trigger and action for boards and tasks."));

        var current = await documents.Get(scope.OrganizationId, scope.ProjectId, CalendarDocument, ct);
        using var parsed = current?.ContentJson is { } json ? JsonDocument.Parse(json) : null;
        if (parsed?.RootElement.TryGetProperty("rules", out _) == true)
            return Result<TodoCalendarRulesDocument>.Failure(ProjectConnections.Conflict);

        var saved = await documents.Save(scope.OrganizationId, scope.ProjectId, scope.UserId, CalendarDocument, request.Revision,
            JsonSerializer.Serialize(request.Rules, JsonSerializerOptions.Web), ct);
        return saved ? Result<TodoCalendarRulesDocument>.Success(request with { Revision = request.Revision + 1 }) :
            Result<TodoCalendarRulesDocument>.Failure(ProjectConnections.Conflict);
    }

    public async Task<Result<ToolDocumentResponse>> SaveSdlcTodoRules(ConnectionScope scope, SaveSdlcTodoRulesRequest request, CancellationToken ct)
    {
        if (!await access.CanView(scope, ct))
            return Result<ToolDocumentResponse>.Failure(ProjectConnections.Missing);
        if (!(await access.Permissions(scope, ct)).CanManageSdlcTodo)
            return Result<ToolDocumentResponse>.Failure(ProjectConnections.Forbidden);
        if (request.Revision is < 1 or int.MaxValue || request.Rules is null)
            return Result<ToolDocumentResponse>.Failure(ProjectConnections.Invalid("Open an existing roadmap before changing its To-Do rules."));

        var current = await documents.Get(scope.OrganizationId, scope.ProjectId, "sdlc", ct);
        if (current?.Revision != request.Revision)
            return Result<ToolDocumentResponse>.Failure(ProjectConnections.Conflict);

        if (current.ContentJson is not { } json || JsonNode.Parse(json) is not JsonObject roadmap)
            return Result<ToolDocumentResponse>.Failure(ProjectConnections.Invalid("Open an existing roadmap before changing its To-Do rules."));
        if (roadmap.ContainsKey(SdlcDefinitionProperty)) return Result<ToolDocumentResponse>.Failure(ProjectConnections.Conflict);
        EnableRoadmap(roadmap, request.Enabled);
        roadmap[SdlcRulesProperty] = JsonSerializer.SerializeToNode(request.Rules, JsonSerializerOptions.Web);
        var result = JsonSerializer.SerializeToElement(roadmap);
        var saved = await documents.Save(scope.OrganizationId, scope.ProjectId, scope.UserId, "sdlc", request.Revision, result.GetRawText(), ct);
        return saved ? Result<ToolDocumentResponse>.Success(new(request.Revision + 1, result)) :
            Result<ToolDocumentResponse>.Failure(ProjectConnections.Conflict);
    }

    private static void EnableRoadmap(JsonObject roadmap, bool enabled)
    {
        if (enabled && (roadmap["roadmapId"] is not JsonValue id ||
            !id.TryGetValue<string>(out var storedId) || !Guid.TryParse(storedId, out _)))
            roadmap["roadmapId"] = Guid.NewGuid().ToString();
        roadmap["connectToTodo"] = enabled;
    }

    internal static SdlcTodoRules ReadSdlcRules(JsonElement roadmap)
    {
        if (roadmap.ValueKind != JsonValueKind.Object || !roadmap.TryGetProperty(SdlcRulesProperty, out var rules) ||
            rules.ValueKind != JsonValueKind.Object)
            return SdlcTodoRules.Default;

        return new(Enabled("createLinkedWork"), Enabled("copyTargetDates"), Enabled("completeCheckedTasks"), Enabled("reopenUncheckedTasks"));

        bool Enabled(string property) => !rules.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.False;
    }
}
