using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DevHub.Application.Connections;
using DevHub.Domain.Todos;
using DevHub.Infrastructure.Connections;
using DevHub.Infrastructure.Persistence;
using DevHub.Infrastructure.Todos;
using Microsoft.EntityFrameworkCore;

namespace DevHub.Infrastructure.ProjectTools;

internal sealed class SdlcTodoSync(ApplicationDbContext db, TodoConnectionEvents events, TimeProvider clock)
{
    private sealed record SyncRule(ConnectionRule Rule, bool Backfill);
    private sealed record Work(string Name, DateOnly? Date, bool? Checked = null);
    private sealed record Step(string Kind, bool Backfill);

    internal async Task<(bool Changed, IReadOnlyList<Guid> BoardsToQueue)> Sync(
        Guid organizationId, Guid projectId, Guid userId, JsonElement previous, JsonElement next, CancellationToken ct)
    {
        if (RoadmapId(next) is not { } roadmapId) return (false, []);
        var initializing = RoadmapId(previous) != roadmapId;
        var priorRules = BuiltInConnectionRules.ReadRoadmapDefinition(previous).Rules.Where(rule => rule.Enabled)
            .ToDictionary(rule => rule.Id, RuleBehavior);
        var rules = BuiltInConnectionRules.ReadRoadmapDefinition(next).Rules.Where(rule => rule.Enabled)
            .Select(rule => new SyncRule(rule, initializing || priorRules.GetValueOrDefault(rule.Id) != RuleBehavior(rule))).ToArray();
        if (rules.Length == 0) return (false, []);

        var applyAllPhases = rules.Any(rule => rule.Backfill);
        var previousPhases = initializing ? [] : SdlcConnections.TodoPhases(previous).ToDictionary(phase => phase.Key);
        var phases = SdlcConnections.TodoPhases(next).Where(phase =>
            applyAllPhases || !previousPhases.TryGetValue(phase.Key, out var prior) ||
            prior.TargetDate != phase.TargetDate || !prior.Deliverables.SequenceEqual(phase.Deliverables)).ToArray();
        if (phases.Length == 0) return (false, []);

        var boardIds = phases.Select(phase => LinkedId(roadmapId, "phase", phase.Key)).ToArray();
        var boards = await db.Set<Todo>().Include(board => board.Tasks)
            .Where(board => board.ProjectId == projectId && boardIds.Contains(board.Id))
            .ToDictionaryAsync(board => board.Id, ct);
        var now = clock.GetUtcNow();
        var changed = false;
        var boardsToQueue = new List<Guid>();
        foreach (var phase in phases)
        {
            var id = LinkedId(roadmapId, "phase", phase.Key);
            var board = boards.GetValueOrDefault(id);
            var prior = previousPhases.GetValueOrDefault(phase.Key);
            var boardSteps = Steps(rules, new(phase.Name, phase.TargetDate), prior is null ? null : new(prior.Name, prior.TargetDate), board is null);
            var tasks = board?.Tasks.ToDictionary(task => task.Id) ?? [];
            var previousItems = prior?.Deliverables.ToDictionary(item => item.Name, StringComparer.Ordinal) ?? [];
            var plans = phase.Deliverables.Select(item =>
            {
                var taskId = LinkedId(id, "deliverable", item.Name);
                var task = tasks.GetValueOrDefault(taskId);
                var before = previousItems.GetValueOrDefault(item.Name);
                return (Item: item, Id: taskId, Task: task, Steps: Steps(rules, new(item.Name, item.TargetDate, item.Checked),
                    before is null ? null : new(before.Name, before.TargetDate, before.Checked), task is null));
            }).ToArray();

            var isNew = board is null;
            var copyBoardDate = boardSteps.Any(step => step.Kind == BuiltInRuleCatalog.CopyDate);
            if (board is null)
            {
                var creating = boardSteps.Concat(plans.SelectMany(plan => plan.Steps)).Where(step => step.Kind == BuiltInRuleCatalog.Create).ToArray();
                if (creating.Length == 0) continue;
                board = new Todo(projectId, phase.Name, phase.Description, copyBoardDate ? phase.TargetDate : null, now, id: id);
                db.Add(board);
                if (creating.Any(step => step.Backfill)) boardsToQueue.Add(id);
                await events.Board(organizationId, userId, board, "board-created", ct);
            }

            var boardChanged = isNew;
            var wasFinished = board.IsFinished();
            if (copyBoardDate && board.TargetDate != phase.TargetDate)
            {
                board.SetDates(CompatibleStart(board.StartDate, phase.TargetDate), phase.TargetDate, now);
                await events.Board(organizationId, userId, board, "board-dates-changed", ct);
                boardChanged = true;
            }

            var first = board.Columns[0].Id;
            var final = board.Columns[^1].Id;
            foreach (var (item, taskId, existing, steps) in plans)
            {
                if (steps.Length == 0) continue;
                var task = existing;
                var copyDate = steps.Any(step => step.Kind == BuiltInRuleCatalog.CopyDate);
                var status = steps.LastOrDefault(step => step.Kind == BuiltInRuleCatalog.Complete || step.Kind == BuiltInRuleCatalog.Reopen);
                if (task is null)
                {
                    if (!steps.Any(step => step.Kind == BuiltInRuleCatalog.Create)) continue;
                    var label = item.Name.Trim();
                    var name = ShortTitle(label);
                    task = new TodoTask(board.Id, name, label.Length > name.Length ? label : "",
                        status?.Kind == BuiltInRuleCatalog.Complete ? final : first, now, taskId);
                    if (copyDate) task.SetDates(null, item.TargetDate, now);
                    task.RecordCompletion(false, final, now);
                    if (isNew) task.SetSortOrder(board.Tasks.Count);
                    board.Tasks.Add(task);
                    db.Add(task);
                    await events.TaskEvent(organizationId, userId, board, task, "task-created", ct);
                    boardChanged = true;
                    continue;
                }

                if (copyDate && task.TargetDate != item.TargetDate)
                {
                    task.SetDates(CompatibleStart(task.StartDate, item.TargetDate), item.TargetDate, now);
                    await events.TaskEvent(organizationId, userId, board, task, "task-updated", ct);
                    boardChanged = true;
                }
                if (status is null || (status.Kind == BuiltInRuleCatalog.Reopen && status.Backfill && task.Status != final)) continue;
                var nextStatus = status.Kind == BuiltInRuleCatalog.Complete ? final : first;
                if (task.Status == nextStatus) continue;
                var previousStatus = task.Status;
                task.Move(nextStatus, now);
                task.RecordCompletion(previousStatus == final, final, now);
                await events.TaskTransition(organizationId, userId, board, task, previousStatus, previousStatus == final, ct);
                boardChanged = true;
            }

            // Removing a roadmap deliverable preserves its linked To-Do task and manual work.
            if (!boardChanged) continue;
            board.RecordCompletion(wasFinished, now);
            board.TouchBoard(now);
            await events.BoardCompletion(organizationId, userId, board, wasFinished, ct);
            changed = true;
        }
        return (changed, boardsToQueue);
    }

    private static Step[] Steps(IEnumerable<SyncRule> rules, Work work, Work? prior, bool unlinked)
    {
        var steps = new List<Step>();
        foreach (var (rule, backfill) in rules)
        {
            var matches = rule.Event switch
            {
                "added" => (backfill || prior is null || unlinked),
                "date-changed" => backfill || unlinked || prior is null || work.Date != prior.Date,
                "checked" => work.Checked == true && (backfill || unlinked || prior?.Checked != work.Checked),
                "unchecked" => work.Checked == false && (backfill || unlinked || prior?.Checked != work.Checked),
                "changed" => backfill || !Equals(work, prior),
                _ => false,
            };
            if (!matches || (rule.Conditions.Count > 0 && !(rule.MatchAny
                ? rule.Conditions.Any(condition => Passes(condition, work))
                : rule.Conditions.All(condition => Passes(condition, work))))) continue;

            steps.AddRange(rule.Actions.Select(action => new Step(action.Kind, backfill)));
        }
        return [..steps];
    }

    private static bool Passes(ConnectionCondition condition, Work work) => condition.Kind switch
    {
        "has-date" => work.Date is not null,
        "name-contains" => work.Name.Contains(condition.Arguments["text"].Trim(), StringComparison.OrdinalIgnoreCase),
        "work-type" => (work.Checked is null ? "phase" : "deliverable") == condition.Arguments["type"],
        _ => false,
    };

    private static string RuleBehavior(ConnectionRule rule) => JsonSerializer.Serialize(new
    {
        rule.Event, rule.MatchAny, rule.Conditions, Actions = rule.Actions.Select(action => action.Kind)
    });

    private static Guid? RoadmapId(JsonElement document) =>
        document.ValueKind == JsonValueKind.Object && document.TryGetProperty("connectToTodo", out var enabled) && enabled.ValueKind == JsonValueKind.True &&
        document.TryGetProperty("roadmapId", out var id) && id.ValueKind == JsonValueKind.String &&
        id.TryGetGuid(out var roadmapId) ? roadmapId : null;

    private static Guid LinkedId(Guid parent, string kind, string key) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"devhub:sdlc:{kind}/{parent:N}/{key}")).AsSpan(0, 16));

    private static DateOnly? CompatibleStart(DateOnly? start, DateOnly? target) => start <= target ? start : null;

    private static string ShortTitle(string title) =>
        title.Length <= 150 ? title : title[..(char.IsHighSurrogate(title[149]) ? 149 : 150)];
}
