using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DevHub.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261212111000_AddWorkshopRealtimeTransport")]
public sealed class AddWorkshopRealtimeTransport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE dbo.WorkshopRealtimeEvents (
            Id bigint IDENTITY PRIMARY KEY,
            Origin uniqueidentifier NOT NULL,
            Target nvarchar(128) NOT NULL,
            Method nvarchar(64) NOT NULL,
            Arguments nvarchar(max) NOT NULL,
            Excluded nvarchar(max) NOT NULL,
            IsUser bit NOT NULL,
            CreatedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
        );
        CREATE INDEX IX_WorkshopRealtimeEvents_Created ON dbo.WorkshopRealtimeEvents(CreatedAtUtc);

        CREATE TABLE dbo.WorkshopPresenceLeases (
            OrganizationId uniqueidentifier NOT NULL,
            UserId uniqueidentifier NOT NULL,
            ConnectionId nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
            NodeId uniqueidentifier NULL,
            Status nvarchar(10) NOT NULL,
            ExpiresAtUtc datetime2 NOT NULL,
            PRIMARY KEY (OrganizationId, UserId, ConnectionId),
            CONSTRAINT FK_WorkshopPresenceLeases_Member FOREIGN KEY (OrganizationId, UserId)
                REFERENCES dbo.OrganizationMembers (OrganizationId, UserId) ON DELETE CASCADE
        );
        CREATE INDEX IX_WorkshopPresenceLeases_Node ON dbo.WorkshopPresenceLeases(NodeId, ConnectionId);
        CREATE INDEX IX_WorkshopPresenceLeases_Expires ON dbo.WorkshopPresenceLeases(ExpiresAtUtc);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE dbo.WorkshopPresenceLeases;
        DROP TABLE dbo.WorkshopRealtimeEvents;
        """);
}
