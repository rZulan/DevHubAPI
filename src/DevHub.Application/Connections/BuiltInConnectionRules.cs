using System.Text.Json.Serialization;
using DevHub.Application.Common;
using DevHub.Application.ProjectTools;

namespace DevHub.Application.Connections;

public sealed record TodoCalendarRules([property: JsonRequired] string BoardDates, [property: JsonRequired] string TaskDates,
    string BoardTrigger = "target", string TaskTrigger = "target")
{
    public static TodoCalendarRules Default { get; } = new("range", "range");
    public bool IsValid() => ValidAction(BoardDates) && ValidAction(TaskDates) && ValidTrigger(BoardTrigger) && ValidTrigger(TaskTrigger);
    private static bool ValidAction(string value) => value is "range" or "start" or "target" or "hidden";
    private static bool ValidTrigger(string value) => value is "start" or "target" or "either";
}

public sealed record TodoCalendarRulesDocument(int Revision, [property: JsonRequired] TodoCalendarRules Rules);

public sealed record SdlcTodoRules(
    [property: JsonRequired] bool CreateLinkedWork,
    [property: JsonRequired] bool CopyTargetDates,
    [property: JsonRequired] bool CompleteCheckedTasks,
    [property: JsonRequired] bool ReopenUncheckedTasks)
{
    public static SdlcTodoRules Default { get; } = new(true, true, true, true);
}

public sealed record SaveSdlcTodoRulesRequest(int Revision, [property: JsonRequired] bool Enabled, [property: JsonRequired] SdlcTodoRules Rules);

public sealed record SaveBuiltInConnectionRequest(int Revision, string Title, bool? Enabled, IReadOnlyList<ConnectionRule> Rules);
public sealed record BuiltInConnectionDocument(string Title, int Revision, bool? Enabled, IReadOnlyList<ConnectionRule> Rules,
    IReadOnlyList<ConnectionNode> Nodes, IReadOnlyList<ConnectionCapability> Catalog);

public interface IBuiltInConnectionRules
{
    Task<Result<TodoCalendarRulesDocument>> GetCalendarRules(ConnectionScope scope, CancellationToken ct);
    Task<Result<TodoCalendarRulesDocument>> SaveCalendarRules(ConnectionScope scope, TodoCalendarRulesDocument request, CancellationToken ct);
    Task<Result<ToolDocumentResponse>> SaveSdlcTodoRules(ConnectionScope scope, SaveSdlcTodoRulesRequest request, CancellationToken ct);
    Task<Result<BuiltInConnectionDocument>> Get(ConnectionScope scope, string id, CancellationToken ct);
    Task<Result<BuiltInConnectionDocument>> Save(ConnectionScope scope, string id, SaveBuiltInConnectionRequest request, bool checkOnly, CancellationToken ct);
}
