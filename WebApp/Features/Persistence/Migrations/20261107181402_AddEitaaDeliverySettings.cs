using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MerdasGold.Features.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEitaaDeliverySettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EitaaChannel",
                table: "StoreSocialNetwork",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "EitaaEnabled",
                table: "StoreSocialNetwork",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "EitaaSendTimes",
                table: "StoreSocialNetwork",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProtectedEitaaToken",
                table: "StoreSocialNetwork",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "StoreSocialNetwork",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "EitaaChannel", "EitaaEnabled", "EitaaSendTimes", "ProtectedEitaaToken" },
                values: new object[] { null, false, null, null });

            migrationBuilder.UpdateData(
                table: "StoreSocialNetwork",
                keyColumn: "Id",
                keyValue: 2,
                columns: new[] { "EitaaChannel", "EitaaEnabled", "EitaaSendTimes", "ProtectedEitaaToken" },
                values: new object[] { null, false, null, null });

            migrationBuilder.UpdateData(
                table: "StoreSocialNetwork",
                keyColumn: "Id",
                keyValue: 3,
                columns: new[] { "EitaaChannel", "EitaaEnabled", "EitaaSendTimes", "ProtectedEitaaToken" },
                values: new object[] { null, false, null, null });

            migrationBuilder.UpdateData(
                table: "StoreSocialNetwork",
                keyColumn: "Id",
                keyValue: 4,
                columns: new[] { "EitaaChannel", "EitaaEnabled", "EitaaSendTimes", "ProtectedEitaaToken" },
                values: new object[] { null, false, null, null });

            migrationBuilder.UpdateData(
                table: "StoreSocialNetwork",
                keyColumn: "Id",
                keyValue: 5,
                columns: new[] { "EitaaChannel", "EitaaEnabled", "EitaaSendTimes", "ProtectedEitaaToken" },
                values: new object[] { null, false, null, null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EitaaChannel",
                table: "StoreSocialNetwork");

            migrationBuilder.DropColumn(
                name: "EitaaEnabled",
                table: "StoreSocialNetwork");

            migrationBuilder.DropColumn(
                name: "EitaaSendTimes",
                table: "StoreSocialNetwork");

            migrationBuilder.DropColumn(
                name: "ProtectedEitaaToken",
                table: "StoreSocialNetwork");
        }
    }
}
