using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeganAdda.Web.Data.Migrations;

[DbContext(typeof(CommunityDb))]
[Migration("20261212210000_NotificationDeleteUndo")]
public sealed class NotificationDeleteUndo : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>("DeleteUndoId", "Notifications", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<DateTimeOffset>("DeleteUndoUntil", "Notifications", type: "timestamp with time zone", nullable: true);
        migrationBuilder.CreateIndex("IX_Notifications_DeleteUndoUntil", "Notifications", "DeleteUndoUntil",
            filter: "\"DeleteUndoUntil\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DELETE FROM \"Notifications\" WHERE \"DeleteUndoId\" IS NOT NULL;");
        migrationBuilder.DropIndex("IX_Notifications_DeleteUndoUntil", "Notifications");
        migrationBuilder.DropColumn("DeleteUndoUntil", "Notifications");
        migrationBuilder.DropColumn("DeleteUndoId", "Notifications");
    }
}
