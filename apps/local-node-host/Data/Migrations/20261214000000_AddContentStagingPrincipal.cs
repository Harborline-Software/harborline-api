using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace Harborline.Api.LocalNodeHost.Data.Migrations;

/// <summary>
/// The staged item's authenticated put actor (T-1353, ADR 0142 Consequences: a durable backing persists the staging principal
/// with the staged item). The column is nullable and nothing backfills it: a row staged before this migration names no principal,
/// and the platform refuses to promote it, so the sweep reclaims it.
/// </summary>
public partial class AddContentStagingPrincipal : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "StagingPrincipal", table: "content_store_staged", type: "TEXT", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "StagingPrincipal", table: "content_store_staged");
    }
}
