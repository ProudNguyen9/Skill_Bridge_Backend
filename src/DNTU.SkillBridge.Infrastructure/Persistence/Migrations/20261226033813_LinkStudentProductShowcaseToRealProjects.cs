using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DNTU.SkillBridge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LinkStudentProductShowcaseToRealProjects : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsFeatured",
                table: "student_products",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsPublished",
                table: "student_products",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProjectId",
                table: "student_products",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PublicWikiShareId",
                table: "student_products",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "student_product_inquiries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductSlug = table.Column<string>(type: "nvarchar(220)", maxLength: 220, nullable: false),
                    ProductTitle = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Intent = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    FullName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Company = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Email = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    Message = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    RequesterUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_student_product_inquiries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_student_product_inquiries_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_student_products_ProjectId",
                table: "student_products",
                column: "ProjectId",
                unique: true,
                filter: "[ProjectId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_student_product_inquiries_ProductSlug_CreatedAt",
                table: "student_product_inquiries",
                columns: new[] { "ProductSlug", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_student_product_inquiries_ProjectId_CreatedAt",
                table: "student_product_inquiries",
                columns: new[] { "ProjectId", "CreatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_student_products_projects_ProjectId",
                table: "student_products",
                column: "ProjectId",
                principalTable: "projects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // Purge legacy mock showcase records (SmartWMS, PortPulse, AgriSens, etc.).
            migrationBuilder.Sql("DELETE FROM [student_products] WHERE [ProjectId] IS NULL;");
            migrationBuilder.Sql("""
                IF OBJECT_ID(N'dbo.admin_policy_settings', N'U') IS NOT NULL
                    DELETE FROM [dbo].[admin_policy_settings] WHERE [Category] = N'student_products_catalog';
                """);
            migrationBuilder.Sql("""
                IF OBJECT_ID(N'admin_policy_settings', N'U') IS NOT NULL
                    DELETE FROM [admin_policy_settings] WHERE [Category] = N'student_products_catalog';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_student_products_projects_ProjectId",
                table: "student_products");

            migrationBuilder.DropTable(
                name: "student_product_inquiries");

            migrationBuilder.DropIndex(
                name: "IX_student_products_ProjectId",
                table: "student_products");

            migrationBuilder.DropColumn(
                name: "IsFeatured",
                table: "student_products");

            migrationBuilder.DropColumn(
                name: "IsPublished",
                table: "student_products");

            migrationBuilder.DropColumn(
                name: "ProjectId",
                table: "student_products");

            migrationBuilder.DropColumn(
                name: "PublicWikiShareId",
                table: "student_products");
        }
    }
}
