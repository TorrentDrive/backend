using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TorrentDrive.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSecurityStamp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SecurityStamp",
                schema: "dev",
                table: "Users",
                type: "text",
                nullable: false,
                defaultValue: "");

            // Give existing accounts a random stamp. Their old tokens carry none, so
            // everyone signs in once more after the upgrade.
            migrationBuilder.Sql("""UPDATE dev."Users" SET "SecurityStamp" = replace(gen_random_uuid()::text, '-', '');""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SecurityStamp",
                schema: "dev",
                table: "Users");
        }
    }
}
