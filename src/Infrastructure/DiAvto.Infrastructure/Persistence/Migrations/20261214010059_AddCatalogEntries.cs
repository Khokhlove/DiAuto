using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DiAvto.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCatalogEntries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BodyStyle",
                table: "CarListings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DriveType",
                table: "CarListings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CatalogEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GroupKey = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    CountryBrand = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    CountryImport = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Brand = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    Model = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    BodyType = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Drive = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Engine = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Gearbox = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Power = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Age = table.Column<int>(type: "INTEGER", nullable: true),
                    Year = table.Column<int>(type: "INTEGER", nullable: true),
                    PriceFrom = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: true),
                    Note = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    ModelUrl = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    Mileage = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    OldPrice = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Source = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    LastSearchRequestId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CatalogEntries_SearchRequests_LastSearchRequestId",
                        column: x => x.LastSearchRequestId,
                        principalTable: "SearchRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogEntries_CountryImport_Brand_Year",
                table: "CatalogEntries",
                columns: new[] { "CountryImport", "Brand", "Year" });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogEntries_GroupKey",
                table: "CatalogEntries",
                column: "GroupKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CatalogEntries_LastSearchRequestId",
                table: "CatalogEntries",
                column: "LastSearchRequestId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CatalogEntries");

            migrationBuilder.DropColumn(
                name: "BodyStyle",
                table: "CarListings");

            migrationBuilder.DropColumn(
                name: "DriveType",
                table: "CarListings");
        }
    }
}
