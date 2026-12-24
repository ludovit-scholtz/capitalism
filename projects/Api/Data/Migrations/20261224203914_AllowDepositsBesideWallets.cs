using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AllowDepositsBesideWallets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BankAccounts_PlayerId_CurrencyCode",
                table: "BankAccounts");

            migrationBuilder.CreateIndex(
                name: "IX_BankAccounts_PlayerId_BankBuildingId",
                table: "BankAccounts",
                columns: new[] { "PlayerId", "BankBuildingId" },
                unique: true,
                filter: "\"BankBuildingId\" IS NOT NULL AND \"ClosedAtUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BankAccounts_PlayerId_CurrencyCode",
                table: "BankAccounts",
                columns: new[] { "PlayerId", "CurrencyCode" },
                unique: true,
                filter: "\"BankBuildingId\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BankAccounts_PlayerId_BankBuildingId",
                table: "BankAccounts");

            migrationBuilder.DropIndex(
                name: "IX_BankAccounts_PlayerId_CurrencyCode",
                table: "BankAccounts");

            migrationBuilder.CreateIndex(
                name: "IX_BankAccounts_PlayerId_CurrencyCode",
                table: "BankAccounts",
                columns: new[] { "PlayerId", "CurrencyCode" },
                unique: true);
        }
    }
}
