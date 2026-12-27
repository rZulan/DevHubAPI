using DevHub.Application.Common;
using DevHub.Application.Connections;

namespace DevHub.Infrastructure.Connections;

internal sealed record BuiltInRuleCatalog(string Title, ConnectionNode[] Nodes, ConnectionCapability[] Capabilities)
{
    internal const string CalendarId = "todo-calendar";
    internal const string RoadmapId = "sdlc-todo";
    internal const string LinkedCalendarItem = "show-on-calendar";
    internal const string HideCalendarItem = "hide-from-calendar";
    internal const string Create = "create-linked-work";
    internal const string CopyDate = "copy-target-date";
    internal const string Complete = "complete-linked-task";
    internal const string Reopen = "reopen-linked-task";
    private static readonly Dictionary<string, string> NoArguments = [];
    private static readonly ConnectionChoice[] DateEvents =
    [Choice("target", "Has a target date"), Choice("start", "Has a start date"), Choice("either", "Has either date")];
    private static readonly ConnectionChoice[] TodoConditions =
    [Choice("open", "Is open"), Choice("complete", "Is complete"), Choice("name-contains", "Title contains", new ConnectionField("text", "Text", "text"))];
    private static readonly ConnectionChoice[] RoadmapEvents =
    [Choice("added", "Phase or deliverable is added"), Choice("date-changed", "Target date changes"), Choice("checked", "Deliverable is checked"),
        Choice("unchecked", "Deliverable is unchecked"), Choice("changed", "Linked work changes")];

    public static BuiltInRuleCatalog Calendar { get; } = new("To-Do → Calendar",
        [Node("todo-board", "To-Do › All boards"), Node("todo-task", "To-Do › All tasks"), Node("calendar", "Calendar")],
        [new("todo-board", "todo", "All boards", DateEvents, TodoConditions, []),
            new("todo-task", "todo", "All tasks", DateEvents, [..TodoConditions, Choice("assigned", "Has an assignee"), Choice("unassigned", "Has no assignee")], []),
            new("calendar", "calendar", "Calendar", [], [],
                [Choice(LinkedCalendarItem, "Show linked Calendar item", new ConnectionField("dates", "Dates", "choice", true,
                    [new("range", "Date range"), new("start", "Start date only"), new("target", "Target date only")])), Choice(HideCalendarItem, "Hide linked Calendar item")])]);

    public static BuiltInRuleCatalog Roadmap { get; } = new("SDLC Roadmap → To-Do",
        [Node("sdlc", "SDLC Roadmap"), Node("todo", "To-Do › Linked work")],
        [new("sdlc", "sdlc", "SDLC Roadmap", RoadmapEvents,
            [Choice("name-contains", "Name contains", new ConnectionField("text", "Text", "text")), Choice("has-date", "Has a target date"),
                Choice("work-type", "Work type is", new ConnectionField("type", "Work type", "choice", true, [new("phase", "Phase"), new("deliverable", "Deliverable")]))], []),
            new("todo", "todo", "Linked To-Do work", [], [],
                [Choice(Create, "Create linked board or task"), Choice(CopyDate, "Copy target date"), Choice(Complete, "Move linked task to final column"),
                    Choice(Reopen, "Move linked task to first column")])]);

    public static BuiltInRuleCatalog? Find(string id) => id switch { CalendarId => Calendar, RoadmapId => Roadmap, _ => null };

    internal static ConnectionRule[] CalendarDefaults(TodoCalendarRules settings) =>
    [CalendarRule(1, "Show board dates", "todo-board", settings.BoardTrigger, settings.BoardDates),
        CalendarRule(2, "Show task dates", "todo-task", settings.TaskTrigger, settings.TaskDates)];

    internal static ConnectionRule[] RoadmapDefaults(SdlcTodoRules settings) =>
    [Rule(3, "Create linked work", "sdlc", "added", "todo", Create, settings.CreateLinkedWork),
        Rule(4, "Copy target dates", "sdlc", "date-changed", "todo", CopyDate, settings.CopyTargetDates),
        Rule(5, "Complete checked deliverables", "sdlc", "checked", "todo", Complete, settings.CompleteCheckedTasks),
        Rule(6, "Reopen unchecked deliverables", "sdlc", "unchecked", "todo", Reopen, settings.ReopenUncheckedTasks)];

    internal Error? Validate(SaveBuiltInConnectionRequest request)
    {
        if (request.Revision is < 0 or int.MaxValue || string.IsNullOrWhiteSpace(request.Title) || request.Title.Trim().Length > 150 ||
            request.Rules is null || request.Rules.Count > 30 || request.Rules.Any(rule => rule is null || rule.Id == Guid.Empty) ||
            request.Rules.Select(rule => rule.Id).Distinct().Count() != request.Rules.Count)
            return ProjectConnections.Invalid("Enter a connection name and give each rule a unique ID.");

        foreach (var rule in request.Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Title) || rule.Title.Trim().Length > 150 || rule.RunOnce ||
                NodeFor(rule.Source) is not { } source || !ProjectConnections.ValidateChoice(rule.Event, rule.EventArguments,
                    Capabilities.Single(item => item.NodeKind == source.Reference.Kind).EventChoices, source) ||
                rule.Conditions is null || rule.Conditions.Count > 20 || rule.Actions is null || rule.Actions.Count is < 1 or > 20)
                return ProjectConnections.Invalid("Choose a source, event and at least one action for each rule.");

            var conditions = Capabilities.Single(item => item.NodeKind == source.Reference.Kind).ConditionChoices;
            if (rule.Conditions.Any(condition => condition is null || condition.Node != rule.Source ||
                !ProjectConnections.ValidateChoice(condition.Kind, condition.Arguments, conditions, source)))
                return ProjectConnections.Invalid("Choose conditions for the rule’s source item.");

            if (rule.Actions.Any(action => action is null || action.Id == Guid.Empty || action.TargetFromStepId is not null || action.ArgumentBindings is { Count: > 0 } ||
                NodeFor(action.Target) is not { } target || !ProjectConnections.ValidateChoice(action.Kind, action.Arguments,
                    Capabilities.Single(item => item.NodeKind == target.Reference.Kind).ActionChoices, target)) ||
                rule.Actions.Select(action => action.Id).Distinct().Count() != rule.Actions.Count)
                return ProjectConnections.Invalid("Choose a supported target and action for each step.");
        }
        return null;
    }

    private ConnectionNode? NodeFor(ConnectionNodeRef reference) => Nodes.FirstOrDefault(node => node.Reference == reference);

    private static ConnectionRule CalendarRule(int id, string title, string source, string trigger, string dates) => dates == "hidden"
        ? Rule(id, title, source, trigger, "calendar", HideCalendarItem, true)
        : Rule(id, title, source, trigger, "calendar", LinkedCalendarItem, true, new Dictionary<string, string> { ["dates"] = dates });

    private static ConnectionRule Rule(int id, string title, string source, string trigger, string target, string action, bool enabled,
        IReadOnlyDictionary<string, string>? arguments = null) => new(DefaultId(id), title, enabled, true, new(source), trigger, NoArguments, false, [],
            [new(DefaultId(id + 20), new(target), action, arguments ?? NoArguments)]);

    private static Guid DefaultId(int id) => new(id, 0x4d43, 0x451c, 0x93, 0xe7, 0, 0, 0, 0, 0, 0);
    private static ConnectionChoice Choice(string kind, string label, params ConnectionField[] fields) => new(kind, label, fields);
    private static ConnectionNode Node(string kind, string path) => new(new(kind), path.Split('›')[^1].Trim(), path);
}
