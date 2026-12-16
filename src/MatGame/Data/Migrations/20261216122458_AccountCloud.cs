using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatGame.Data.Migrations
{
    /// <inheritdoc />
    public partial class AccountCloud : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "CloudUserId",
                schema: "matgame",
                table: "Account",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CloudUserName",
                schema: "matgame",
                table: "Account",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Account_CloudUserId",
                schema: "matgame",
                table: "Account",
                column: "CloudUserId",
                unique: true,
                filter: "\"CloudUserId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Account_CloudUserId",
                schema: "matgame",
                table: "Account");

            migrationBuilder.DropColumn(
                name: "CloudUserId",
                schema: "matgame",
                table: "Account");

            migrationBuilder.DropColumn(
                name: "CloudUserName",
                schema: "matgame",
                table: "Account");
        }
    }
}
