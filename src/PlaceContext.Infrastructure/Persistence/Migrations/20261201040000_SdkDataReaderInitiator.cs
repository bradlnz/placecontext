using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PlaceContext.Infrastructure.Persistence;

namespace PlaceContext.Infrastructure.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261201040000_SdkDataReaderInitiator")]
public sealed class SdkDataReaderInitiator : Migration
{
	protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.AddColumn<Guid>(
		name: "DataReaderUserId", table: "sdk_invocations", type: "uuid", nullable: true);

	protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropColumn(
		name: "DataReaderUserId", table: "sdk_invocations");
}
