using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CloudTicketAzure.Migrations;

/// <inheritdoc />
public partial class _20261225085208_AddOutboxRetryColumns : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "AttemptCount",
            table: "OutboxMessages",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTime>(
            name: "NextAttemptAt",
            table: "OutboxMessages",
            type: "datetime2",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AttemptCount",
            table: "OutboxMessages");

        migrationBuilder.DropColumn(
            name: "NextAttemptAt",
            table: "OutboxMessages");
    }
}
