using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace SecureGate1.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEmployeeInventoryModule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InventoryCategories",
                columns: table => new
                {
                    CategoryId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    NormalizedName = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryCategories", x => x.CategoryId);
                });

            migrationBuilder.CreateTable(
                name: "InventoryProducts",
                columns: table => new
                {
                    ProductId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProductCode = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    ProductName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    CategoryId = table.Column<int>(type: "int", nullable: false),
                    Brand = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Model = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    SerialNumber = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    NormalizedSerialNumber = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    Unit = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false, defaultValue: "Unit"),
                    MinimumStockLevel = table.Column<int>(type: "int", nullable: false),
                    Location = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    IsArchived = table.Column<bool>(type: "bit", nullable: false),
                    ArchivedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ArchivedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastUpdatedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryProducts", x => x.ProductId);
                    table.CheckConstraint("CK_InventoryProducts_MinStock", "[MinimumStockLevel] >= 0");
                    table.CheckConstraint("CK_InventoryProducts_Quantity", "[Quantity] >= 0");
                    table.ForeignKey(
                        name: "FK_InventoryProducts_AspNetUsers_ArchivedByUserId",
                        column: x => x.ArchivedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryProducts_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryProducts_AspNetUsers_LastUpdatedByUserId",
                        column: x => x.LastUpdatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryProducts_InventoryCategories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "InventoryCategories",
                        principalColumn: "CategoryId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryTransactions",
                columns: table => new
                {
                    TransactionId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TransactionCode = table.Column<string>(type: "nvarchar(28)", maxLength: 28, nullable: false),
                    ProductId = table.Column<long>(type: "bigint", nullable: false),
                    ProductCodeSnapshot = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    ProductNameSnapshot = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    CategoryNameSnapshot = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    UnitSnapshot = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    TransactionType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    QuantityBefore = table.Column<int>(type: "int", nullable: false),
                    QuantityAfter = table.Column<int>(type: "int", nullable: false),
                    TransactionDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ReferenceNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    RecipientOrDepartment = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    Remarks = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ProcessedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ProcessedByNameSnapshot = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ReversedTransactionId = table.Column<long>(type: "bigint", nullable: true),
                    IsReversal = table.Column<bool>(type: "bit", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryTransactions", x => x.TransactionId);
                    table.CheckConstraint("CK_InventoryTransactions_QtyAfter", "[QuantityAfter] >= 0");
                    table.CheckConstraint("CK_InventoryTransactions_QtyBefore", "[QuantityBefore] >= 0");
                    table.CheckConstraint("CK_InventoryTransactions_Quantity", "[Quantity] > 0");
                    table.CheckConstraint("CK_InventoryTransactions_Reversal", "([IsReversal] = 0 AND [ReversedTransactionId] IS NULL) OR ([IsReversal] = 1 AND [ReversedTransactionId] IS NOT NULL)");
                    table.CheckConstraint("CK_InventoryTransactions_StockMath", "([TransactionType] = 'StockIn' AND [QuantityAfter] = [QuantityBefore] + [Quantity]) OR ([TransactionType] = 'StockOut' AND [QuantityAfter] = [QuantityBefore] - [Quantity])");
                    table.CheckConstraint("CK_InventoryTransactions_Type", "[TransactionType] IN ('StockIn','StockOut')");
                    table.ForeignKey(
                        name: "FK_InventoryTransactions_AspNetUsers_ProcessedByUserId",
                        column: x => x.ProcessedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransactions_InventoryProducts_ProductId",
                        column: x => x.ProductId,
                        principalTable: "InventoryProducts",
                        principalColumn: "ProductId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryTransactions_InventoryTransactions_ReversedTransactionId",
                        column: x => x.ReversedTransactionId,
                        principalTable: "InventoryTransactions",
                        principalColumn: "TransactionId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "InventoryCategories",
                columns: new[] { "CategoryId", "CreatedAtUtc", "Description", "IsActive", "Name", "NormalizedName", "SortOrder" },
                values: new object[,]
                {
                    { 1, new DateTime(2026, 12, 8, 0, 0, 0, 0, DateTimeKind.Utc), "Window, split-type, inverter, and portable air conditioning units.", true, "Air Conditioners", "AIR CONDITIONERS", 1 },
                    { 2, new DateTime(2026, 12, 8, 0, 0, 0, 0, DateTimeKind.Utc), "Single-door, two-door, inverter refrigerators, and chillers.", true, "Refrigerators", "REFRIGERATORS", 2 },
                    { 3, new DateTime(2026, 12, 8, 0, 0, 0, 0, DateTimeKind.Utc), "Top-load, front-load, twin-tub washers, and dryers.", true, "Washing Machines", "WASHING MACHINES", 3 },
                    { 4, new DateTime(2026, 12, 8, 0, 0, 0, 0, DateTimeKind.Utc), "Stand, desk, wall-mounted, industrial, and ceiling fans.", true, "Electric Fans", "ELECTRIC FANS", 4 },
                    { 5, new DateTime(2026, 12, 8, 0, 0, 0, 0, DateTimeKind.Utc), "LED, OLED, smart TVs, and display monitors for office or display use.", true, "Television Units", "TELEVISION UNITS", 5 },
                    { 6, new DateTime(2026, 12, 8, 0, 0, 0, 0, DateTimeKind.Utc), "Solo, grill, and convection microwave oven units.", true, "Microwave Ovens", "MICROWAVE OVENS", 6 },
                    { 7, new DateTime(2026, 12, 8, 0, 0, 0, 0, DateTimeKind.Utc), "Hot and cold standing or tabletop water dispensers.", true, "Water Dispensers", "WATER DISPENSERS", 7 },
                    { 8, new DateTime(2026, 12, 8, 0, 0, 0, 0, DateTimeKind.Utc), "Coffee makers, electric kettles, induction cookers, and similar units.", true, "Kitchen Appliances", "KITCHEN APPLIANCES", 8 },
                    { 9, new DateTime(2026, 12, 8, 0, 0, 0, 0, DateTimeKind.Utc), "Other company-owned electrical and facility appliances.", true, "Other Appliances", "OTHER APPLIANCES", 99 }
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCategories_IsActive_SortOrder_Name",
                table: "InventoryCategories",
                columns: new[] { "IsActive", "SortOrder", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCategories_NormalizedName",
                table: "InventoryCategories",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryProducts_ArchivedByUserId",
                table: "InventoryProducts",
                column: "ArchivedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryProducts_CategoryId",
                table: "InventoryProducts",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryProducts_CreatedAtUtc",
                table: "InventoryProducts",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryProducts_CreatedByUserId",
                table: "InventoryProducts",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryProducts_IsArchived_CategoryId",
                table: "InventoryProducts",
                columns: new[] { "IsArchived", "CategoryId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryProducts_IsArchived_Quantity_MinimumStockLevel",
                table: "InventoryProducts",
                columns: new[] { "IsArchived", "Quantity", "MinimumStockLevel" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryProducts_LastUpdatedByUserId",
                table: "InventoryProducts",
                column: "LastUpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryProducts_NormalizedSerialNumber",
                table: "InventoryProducts",
                column: "NormalizedSerialNumber",
                unique: true,
                filter: "[NormalizedSerialNumber] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryProducts_ProductCode",
                table: "InventoryProducts",
                column: "ProductCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_IdempotencyKey",
                table: "InventoryTransactions",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_ProcessedByUserId",
                table: "InventoryTransactions",
                column: "ProcessedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_ProductId_RecordedAtUtc",
                table: "InventoryTransactions",
                columns: new[] { "ProductId", "RecordedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_ReversedTransactionId",
                table: "InventoryTransactions",
                column: "ReversedTransactionId",
                unique: true,
                filter: "[ReversedTransactionId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_TransactionCode",
                table: "InventoryTransactions",
                column: "TransactionCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_TransactionDate_RecordedAtUtc",
                table: "InventoryTransactions",
                columns: new[] { "TransactionDate", "RecordedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransactions_TransactionType_TransactionDate",
                table: "InventoryTransactions",
                columns: new[] { "TransactionType", "TransactionDate" });

            migrationBuilder.Sql(
                """
                CREATE TRIGGER TR_InventoryTransactions_AppendOnly
                ON InventoryTransactions
                INSTEAD OF UPDATE, DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    THROW 50002, 'Inventory transactions are append-only and cannot be updated or deleted. Record a reversal transaction to make a correction.', 1;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS TR_InventoryTransactions_AppendOnly;");

            migrationBuilder.DropTable(
                name: "InventoryTransactions");

            migrationBuilder.DropTable(
                name: "InventoryProducts");

            migrationBuilder.DropTable(
                name: "InventoryCategories");
        }
    }
}
