using System;
using MakeItOffline.Avalonia.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MakeItOffline.Avalonia.Migrations
{
    /// <summary>When a check found the video, for the Recent view.</summary>
    [DbContext(typeof(MakeItOfflineDbContext))]
    [Migration("20261223000000_AddFoundAtToVideo")]
    public partial class AddFoundAtToVideo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.AddColumn<DateTime>(name: "FoundAt", table: "Videos", type: "TEXT", nullable: true);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.DropColumn(name: "FoundAt", table: "Videos");
    }
}
