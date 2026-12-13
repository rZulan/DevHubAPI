using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DevHub.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261212170000_BackfillWorkshopPermissions")]
public sealed class BackfillWorkshopPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE dbo.OrganizationRoles
        SET PermissionsValue = CONCAT(PermissionsValue, '|Manage calendar')
        WHERE CHARINDEX('|Manage tasks|', CONCAT('|', PermissionsValue, '|') COLLATE Latin1_General_100_BIN2) > 0
          AND CHARINDEX('|Manage calendar|', CONCAT('|', PermissionsValue, '|') COLLATE Latin1_General_100_BIN2) = 0;

        UPDATE dbo.OrganizationRoles
        SET PermissionsValue = CONCAT(PermissionsValue, '|Manage issue portal')
        WHERE CHARINDEX('|Manage bug reports|', CONCAT('|', PermissionsValue, '|') COLLATE Latin1_General_100_BIN2) > 0
          AND CHARINDEX('|Manage issue portal|', CONCAT('|', PermissionsValue, '|') COLLATE Latin1_General_100_BIN2) = 0;

        UPDATE roles
        SET PermissionsValue = CONCAT(PermissionsValue, '|Manage connection defaults')
        FROM dbo.OrganizationRoles AS roles
        CROSS APPLY (VALUES (CONCAT('|', PermissionsValue, '|') COLLATE Latin1_General_100_BIN2)) AS existing(Grants)
        WHERE (CHARINDEX('|Manage connections|', existing.Grants) > 0 OR CHARINDEX('|Manage projects|', existing.Grants) > 0)
          AND CHARINDEX('|Manage connection defaults|', existing.Grants) = 0;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Older versions ignore the new grants. Keep saved role choices intact on a downgrade.
    }
}
