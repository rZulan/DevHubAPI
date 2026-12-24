using System.Text.Json;
using DevHub.Application.Common;
using DevHub.Application.Connections;
using DevHub.Application.ProjectTools;
using Microsoft.Extensions.DependencyInjection;

internal static class ConnectionAdapterChecks
{
    public static async Task Run(IServiceProvider services, ConnectionScope scope, CancellationToken ct)
    {
        var adapters = services.GetRequiredService<IConnectionTools>();
        var documents = services.GetRequiredService<IProjectToolsService>();
        Check(adapters.Catalog.All(entry => entry.Tool != "ui-editor") &&
            (await adapters.FindNodes(scope, null, ct)).All(node => node.Reference.Kind is not ("ui-editor" or "ui-screen" or "ui-layer")),
            "The removed editor is unavailable in Connections");

        async Task<ConnectionNodeRef> Create(ConnectionNodeRef target, string kind, params (string Key, string Value)[] arguments) =>
            (await Apply(target, kind, arguments)).CreatedNode ?? throw new InvalidOperationException($"{kind} returned no node ID.");
        async Task<ConnectionActionResult> Apply(ConnectionNodeRef target, string kind, params (string Key, string Value)[] arguments) =>
            Require(await adapters.Execute(scope, new(Guid.NewGuid(), target, kind, arguments.ToDictionary(pair => pair.Key, pair => pair.Value)), ct));
        async Task<JsonElement> Load(string tool) => Require(await documents.Get(scope.OrganizationId, scope.ProjectId, scope.UserId, tool, ct)).Document ??
            throw new InvalidOperationException($"{tool} returned no document.");

        var note = await Create(new("notes"), "create-note", ("title", "Migration notes"), ("body", "First"));
        await Apply(note, "append-body", ("body", "Second"));
        Check(Require(await adapters.Check(scope, new(note, "body-contains", new Dictionary<string, string> { ["text"] = "second" }), ct)),
            "Note body conditions read committed Markdown case-insensitively");
        Check((await Load("notes")).GetProperty("notes")[0].GetProperty("body").GetString() == "First\n\nSecond", "Notes append preserves the earlier body");

        var wiki = await Create(new("wiki"), "create-page", ("title", "Migration docs"), ("body", "Original"));
        var child = await Create(wiki, "create-subpage", ("title", "Details"));
        await Apply(wiki, "set-title", ("title", "Deployment docs"));
        var page = (await Load("wiki")).GetProperty("pages")[0];
        Check(page.GetProperty("slug").GetString() == "migration-docs" && page.GetProperty("history")[0].GetProperty("title").GetString() == "Migration docs",
            "Wiki actions retain slug and revision history");
        await Apply(wiki, "delete");
        var promoted = await Load("wiki");
        Check(promoted.GetProperty("homePageId").GetString() == child.Id && promoted.GetProperty("pages")[0].GetProperty("parentId").ValueKind == JsonValueKind.Null,
            "Wiki deletion promotes children and selects home");

        var diagram = await Create(new("uml"), "create-diagram", ("name", "Project structure"), ("type", "class"));
        var user = await Create(diagram, "add-element", ("symbol", "class"), ("text", "User"));
        var project = await Create(diagram, "add-element", ("symbol", "class"), ("text", "Project"));
        var association = await Create(diagram, "add-uml-relationship", ("symbol", "association"), ("startId", user.Id!), ("endId", project.Id!));
        await Apply(association, "reverse-relation");
        var connected = (await Load("uml")).GetProperty("diagrams")[0].GetProperty("items")[2].GetProperty("connection");
        Check(connected.GetProperty("start").GetProperty("shapeId").GetString() == project.Id, "UML relationship reversal swaps its endpoints");
        await Apply(user, "delete");
        Check((await Load("uml")).GetProperty("diagrams")[0].GetProperty("items").GetArrayLength() == 1, "UML element deletion cleans attached relationships");

        var circle = await Create(diagram, "add-element", ("symbol", "flow-final"), ("text", "Stop"));
        var arrows = new List<ConnectionNodeRef>();
        for (var i = 0; i < 4; i++)
        {
            var target = i % 2 == 0 ? (Start: circle, End: project) : (Start: project, End: circle);
            arrows.Add(await Create(diagram, "add-uml-relationship", ("symbol", "directed"),
                ("startId", target.Start.Id!), ("endId", target.End.Id!)));
        }
        var uml = (await Load("uml")).GetProperty("diagrams")[0].GetProperty("items");
        var circlePorts = uml.EnumerateArray().Where(item => item.TryGetProperty("connection", out _))
            .SelectMany(item => new[] { item.GetProperty("connection").GetProperty("start"), item.GetProperty("connection").GetProperty("end") })
            .Where(endpoint => endpoint.GetProperty("shapeId").GetString() == circle.Id)
            .Select(endpoint => (Side: endpoint.GetProperty("side").GetString(), Offset: endpoint.GetProperty("offset").GetDouble()))
            .ToArray();
        Check(circlePorts.Length == 4 && circlePorts.Select(port => port.Side).ToHashSet().SetEquals(["top", "right", "bottom", "left"])
            && circlePorts.All(port => port.Offset == 0.5), "UML circles reserve exactly one attachment at each side midpoint");
        var extra = await adapters.Execute(scope, new(Guid.NewGuid(), diagram, "add-uml-relationship",
            new Dictionary<string, string> { ["symbol"] = "directed", ["startId"] = circle.Id!, ["endId"] = project.Id! }), ct);
        Check(!extra.IsSuccess && extra.Error!.Description.Contains("all four sides"), "A fifth connection to a UML circle is rejected");
        await Apply(arrows[0], "reattach", ("startId", circle.Id!), ("endId", project.Id!));
        await Apply(arrows[0], "delete");
        await Create(diagram, "add-uml-relationship", ("symbol", "directed"), ("startId", circle.Id!), ("endId", project.Id!));
    }

    private static T Require<T>(Result<T> result) => result.IsSuccess ? result.Value! : throw new InvalidOperationException(result.Error!.Description);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
