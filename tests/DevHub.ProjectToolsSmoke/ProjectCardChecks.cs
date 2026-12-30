using System.Text.Json;
using DevHub.Application.Common;
using DevHub.Application.Projects;
using DevHub.Application.ProjectTools;
using DevHub.Domain.Projects;
using DevHub.Domain.Todos;
using DevHub.Domain.Users;
using DevHub.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

internal static class ProjectCardChecks
{
    public static async Task Run(IServiceProvider services, ApplicationDbContext db)
    {
        var sender = services.GetRequiredService<ISender>();
        var tools = services.GetRequiredService<IProjectToolsService>();
        var project = await db.Projects.AsNoTracking().SingleAsync();
        var organization = await db.Organizations.Include(item => item.Members).Include(item => item.Roles).SingleAsync();
        var ownerId = organization.OwnerUserId;
        var list = new ListProjectCardsQuery(organization.Id, ownerId);
        var empty = (await sender.Send(list)).Value!.Single();
        Check(empty.Appearance == new ProjectCardAppearance(null, null, null) && empty.RecentActivity.Count == 0,
            "A project without a cover or tool changes has empty card details.");

        var now = DateTimeOffset.UtcNow;
        var outsider = User.Create("cards@example.test", "cards_reader", "Cards", "Reader", "test-only-hash", now);
        db.Add(outsider);
        organization.AddMember(outsider.Id, now);
        var board = new Todo(project.Id, "Design tasks", "", null, now.AddMinutes(-2));
        var issue = BugReport.Create(project.Id, Guid.NewGuid(), "", "Correct the layout", "", "", "", null, "medium", "team", now.AddMinutes(-1));
        db.AddRange(board, issue);
        await db.SaveChangesAsync();
        var notes = await tools.Save(organization.Id, project.Id, ownerId, "notes",
            new(0, JsonSerializer.SerializeToElement(new {notes = Array.Empty<object>()})), default);
        Check(notes.IsSuccess, "Notes saved for the project card activity.");

        const string image = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jY9sAAAAASUVORK5CYII=";
        var appearance = new ProjectCardAppearance("rocket", "ocean", image, image);
        var update = new SetProjectCardAppearanceCommand(organization.Id, project.Id, ownerId, appearance);
        Check((await sender.Send(update)).Value == appearance, "A project owner can save a card cover, color and icon image.");
        db.ChangeTracker.Clear();
        var card = (await sender.Send(list)).Value!.Single();
        Check(card.Appearance == appearance, "Appearance persists in the database.");
        foreach (var fit in new[] {"fit", "stretch", "fill"})
        {
            appearance = appearance with {CoverFit = fit};
            update = update with {Appearance = appearance};
            Check((await sender.Send(update)).Value == appearance && (await sender.Send(list)).Value!.Single().Appearance == appearance,
                $"Saving a cover with {fit} preserves its fit and image.");
        }
        appearance = appearance with {CoverFit = "fit"};
        update = update with {Appearance = appearance};
        await sender.Send(update);
        Check((await sender.Send(update with {Appearance = appearance with {CoverFit = null}})).Value == appearance,
            "An appearance update from an older client preserves the cover fit.");
        Check((await sender.Send(update with {Appearance = appearance with {CoverFit = "repeat"}})).Error?.Type == ErrorType.Validation,
            "Unsupported cover fit modes are rejected.");
        Check(card.RecentActivity.Select(item => item.Kind).SequenceEqual(new[] {"notes", "bug-report", "todo-board"}) &&
            card.RecentActivity[1].ItemId == issue.Id && card.RecentActivity[2].Title == board.Name,
            "Project cards show saved tool activity in reverse chronological order.");
        Check((await sender.Send(list with {RequestingUserId = outsider.Id})).Value!.Count == 0,
            "Members outside the project team cannot read its activity or appearance.");
        Check((await sender.Send(update with {RequestingUserId = outsider.Id})).Error?.Type == ErrorType.NotFound,
            "Members outside the project team cannot edit its appearance.");
        Check((await sender.Send(update with {Appearance = appearance with {CoverImage = "https://example.test/cover.png"}})).Error?.Type == ErrorType.Validation,
            "Project card uploads reject remote images.");
        Check((await sender.Send(update with {Appearance = appearance with {IconImage = "data:image/svg+xml;base64,PHN2Zy8+"}})).Error?.Type == ErrorType.Validation,
            "Icon images reject unsupported formats.");
        var builtIn = appearance with {IconImage = null};
        Check((await sender.Send(update with {Appearance = builtIn})).IsSuccess &&
            (await sender.Send(list)).Value!.Single().Appearance == builtIn, "Removing the icon image keeps the built-in icon and cover.");
        var withoutCover = (await sender.Send(update with {Appearance = appearance with {CoverImage = null}})).Value;
        Check(withoutCover?.CoverImage is null && withoutCover?.CoverFit is null &&
            (await sender.Send(list)).Value!.Single().Appearance == withoutCover, "Removing the cover also clears the saved fit.");
        Check((await sender.Send(update with {Appearance = new(null, null, null)})).IsSuccess &&
            (await sender.Send(list)).Value!.Single().Appearance == empty.Appearance, "Resetting appearance restores the defaults.");
    }

    private static void Check(bool success, string description)
    {
        if (!success) throw new InvalidOperationException(description);
        Console.WriteLine("PASS: " + description);
    }
}
