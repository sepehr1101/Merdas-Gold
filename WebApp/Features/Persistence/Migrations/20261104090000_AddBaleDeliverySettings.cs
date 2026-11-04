using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MerdasGold.Features.Persistence.Migrations;

public partial class AddBaleDeliverySettings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "BaleChannel", table: "StoreSocialNetwork", type: "nvarchar(100)", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "ProtectedBaleToken", table: "StoreSocialNetwork", type: "nvarchar(max)", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ProtectedBaleToken", table: "StoreSocialNetwork");
        migrationBuilder.DropColumn(name: "BaleChannel", table: "StoreSocialNetwork");
    }
}
