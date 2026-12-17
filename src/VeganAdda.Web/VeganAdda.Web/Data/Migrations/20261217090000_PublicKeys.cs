using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VeganAdda.Web.Data.Migrations;

/// <summary>
/// Short public addresses use the last 12 hex digits of an id (see PublicLinks). These indexes find
/// them and keep each one unique, so a short address can never name two members, events or discussions.
/// </summary>
[DbContext(typeof(CommunityDb))]
[Migration("20261217090000_PublicKeys")]
public sealed class PublicKeys : Migration
{
    internal static readonly string[] Tables = ["Accounts", "Events", "ForumThreads"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var table in Tables)
            migrationBuilder.Sql($"CREATE UNIQUE INDEX \"IX_{table}_PublicKey\" ON \"{table}\" (right(\"Id\"::text, 12));");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var table in Tables)
            migrationBuilder.Sql($"DROP INDEX \"IX_{table}_PublicKey\";");
    }
}
