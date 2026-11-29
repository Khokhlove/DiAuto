using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DiAvto.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCarListingDescriptionRu : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DescriptionRu",
                table: "CarListings",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DescriptionRu",
                table: "CarListings");
        }
    }
}
