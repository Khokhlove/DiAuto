using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DiAvto.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCarListingPowerHp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PowerHp",
                table: "CarListings",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PowerHp",
                table: "CarListings");
        }
    }
}
