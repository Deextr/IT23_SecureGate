using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SecureGate1.Data;
using SecureGate1.Models;
using SecureGate1.Security;
using SecureGate1.Services;
using AppRoles = SecureGate1.Security.Roles;

namespace SecureGate.Tests;

public class InventoryServiceTests : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly string _emp1Id;
    private readonly string _emp2Id;
    private readonly string _inactiveEmpId;
    private readonly string _officerId;
    private readonly string _adminId;
    private readonly DateOnly _today;

    public InventoryServiceTests()
    {
        var services = new ServiceCollection();
        var databaseName = "inv-tests-" + Guid.NewGuid().ToString("N");
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(databaseName));
        services.AddDbContextFactory<ApplicationDbContext>(o => o.UseInMemoryDatabase(databaseName));
        services.AddIdentity<ApplicationUser, IdentityRole>(o =>
            {
                o.Password.RequiredLength = 12;
                o.Password.RequireDigit = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Options.Create(new SecurityPolicyOptions()));
        services.AddHttpContextAccessor();
        services.AddScoped<AlertService>();
        services.AddScoped<AuditService>();
        services.AddScoped<DashboardService>();
        services.AddScoped<InventoryService>();

        _provider = services.BuildServiceProvider();
        _today = DateOnly.FromDateTime(DateTime.Now);
        (_emp1Id, _emp2Id, _inactiveEmpId, _officerId, _adminId) = SeedAsync().GetAwaiter().GetResult();
    }

    public void Dispose() => _provider.Dispose();

    private async Task<(string Emp1, string Emp2, string InactiveEmp, string Officer, string Admin)> SeedAsync()
    {
        await using var scope = _provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.EnsureCreatedAsync();

        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in AppRoles.All)
        {
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole(role));
        }

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var emp1 = await CreateUserAsync(users, "inv-emp1@securegate.test", "Ana Cruz", AppRoles.Employee, true);
        var emp2 = await CreateUserAsync(users, "inv-emp2@securegate.test", "Ben Reyes", AppRoles.Employee, true);
        var inactive = await CreateUserAsync(users, "inv-inactive@securegate.test", "Inactive Staff", AppRoles.Employee, false);
        var officer = await CreateUserAsync(users, "inv-so@securegate.test", "Officer Vera", AppRoles.SecurityOfficer, true);
        var admin = await CreateUserAsync(users, "inv-admin@securegate.test", "Admin Lim", AppRoles.Administrator, true);

        return (emp1.Id, emp2.Id, inactive.Id, officer.Id, admin.Id);
    }

    private static async Task<ApplicationUser> CreateUserAsync(
        UserManager<ApplicationUser> users,
        string email,
        string displayName,
        string role,
        bool isActive)
    {
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            DisplayName = displayName,
            EmailConfirmed = true,
            IsActive = isActive,
            CreatedAtUtc = DateTime.UtcNow
        };
        var res = await users.CreateAsync(user, "SecureGate-Inv-123!");
        Assert.True(res.Succeeded, string.Join("; ", res.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        return user;
    }

    [Fact]
    public async Task CreateProduct_AutoGeneratesCode_ValidatesDuplicates_AndLogsOpeningStock()
    {
        await using var scope = _provider.CreateAsyncScope();
        var inv = scope.ServiceProvider.GetRequiredService<InventoryService>();

        var categories = await inv.ListCategoriesAsync();
        Assert.True(categories.Count >= 9);

        var created = await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Split-Type Inverter AC 1.5HP",
            CategoryId = categories[0].CategoryId,
            Brand = "Carrier",
            Model = "FP-53GCVBE015",
            SerialNumber = "SN-AC-001",
            InitialQuantity = 10,
            Unit = InventoryUnits.Unit,
            MinimumStockLevel = 4,
            Location = "Main Storage A1",
            IdempotencyKey = "open-key-1"
        });

        Assert.True(created.Succeeded, created.Message);
        Assert.NotNull(created.ProductId);
        Assert.StartsWith("PRD-", created.ProductCode);

        // Duplicate serial number (case-insensitive) is rejected
        var dupSerial = await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Another AC",
            CategoryId = categories[0].CategoryId,
            Brand = "Carrier",
            Model = "FP-53GCVBE015-B",
            SerialNumber = "sn-ac-001",
            InitialQuantity = 0,
            Unit = InventoryUnits.Unit,
            MinimumStockLevel = 2
        });
        Assert.False(dupSerial.Succeeded);
        Assert.Contains("Serial number", dupSerial.Message, StringComparison.OrdinalIgnoreCase);

        // Duplicate explicit product code is rejected
        var dupCode = await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductCode = created.ProductCode,
            ProductName = "Duplicate Code Fridge",
            CategoryId = categories[1].CategoryId,
            Brand = "LG",
            Model = "GR-B202",
            InitialQuantity = 0,
            Unit = InventoryUnits.Unit,
            MinimumStockLevel = 2
        });
        Assert.False(dupCode.Succeeded);
        Assert.Contains("Product ID", dupCode.Message, StringComparison.OrdinalIgnoreCase);

        // Duplicate opening-stock idempotency key is rejected
        var dupSubmit = await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Split-Type Inverter AC 1.5HP",
            CategoryId = categories[0].CategoryId,
            Brand = "Carrier",
            Model = "FP-53GCVBE015",
            InitialQuantity = 10,
            Unit = InventoryUnits.Unit,
            MinimumStockLevel = 4,
            IdempotencyKey = "open-key-1"
        });
        Assert.False(dupSubmit.Succeeded);
        Assert.True(dupSubmit.IsDuplicateSubmission);

        // Opening stock created a matching Stock In record
        var detail = await inv.GetProductDetailAsync(created.ProductId!.Value);
        Assert.NotNull(detail);
        Assert.Equal(10, detail!.Product.Quantity);
        Assert.Equal(InventoryStockStatuses.InStock, detail.Product.StockStatus);
        Assert.Equal(1, detail.TotalTransactions);
        Assert.Equal(10, detail.TotalReceivedUnits);
        Assert.Equal("Ana Cruz", detail.RecentTransactions[0].ProcessedByName);
    }

    [Fact]
    public async Task CreateProduct_RejectsIncompleteAndNegativeInputs_AndSupportsCustomCategory()
    {
        await using var scope = _provider.CreateAsyncScope();
        var inv = scope.ServiceProvider.GetRequiredService<InventoryService>();

        Assert.False((await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "A",
            CategoryId = 1,
            Brand = "LG",
            Model = "M1"
        })).Succeeded);

        Assert.False((await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Valid Name",
            CategoryId = 1,
            Brand = "",
            Model = "M1"
        })).Succeeded);

        Assert.False((await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Valid Name",
            CategoryId = 1,
            Brand = "LG",
            Model = "M1",
            InitialQuantity = -1
        })).Succeeded);

        Assert.False((await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Valid Name",
            CategoryId = 1,
            Brand = "LG",
            Model = "M1",
            MinimumStockLevel = -2
        })).Succeeded);

        // Custom inline category creation + case-insensitive reuse
        var first = await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "HEPA Air Purifier Pro",
            NewCategoryName = "Air Purifiers",
            Brand = "Sharp",
            Model = "FP-J40E",
            InitialQuantity = 0,
            MinimumStockLevel = 2
        });
        Assert.True(first.Succeeded, first.Message);

        var second = await inv.CreateProductAsync(_emp2Id, new CreateProductInput
        {
            ProductName = "Compact Air Purifier",
            NewCategoryName = "air purifiers",
            Brand = "Xiaomi",
            Model = "AC-M16",
            InitialQuantity = 0,
            MinimumStockLevel = 2
        });
        Assert.True(second.Succeeded, second.Message);

        var cats = await inv.ListCategoriesAsync();
        Assert.Single(cats, c => c.Name.Equals("Air Purifiers", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task StockInAndStockOut_UpdateQuantitiesStatuses_RejectInvalid_AndRecordSharedEmployees()
    {
        await using var scope = _provider.CreateAsyncScope();
        var inv = scope.ServiceProvider.GetRequiredService<InventoryService>();

        var prod = await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Two-Door Inverter Refrigerator",
            CategoryId = 2,
            Brand = "Panasonic",
            Model = "NR-BP260",
            InitialQuantity = 0,
            Unit = InventoryUnits.Unit,
            MinimumStockLevel = 3
        });
        Assert.True(prod.Succeeded);
        var pid = prod.ProductId!.Value;

        // Zero, negative, and future date rejected
        Assert.False((await inv.RecordStockInAsync(_emp1Id, new StockInInput { ProductId = pid, Quantity = 0, TransactionDate = _today })).Succeeded);
        Assert.False((await inv.RecordStockInAsync(_emp1Id, new StockInInput { ProductId = pid, Quantity = -5, TransactionDate = _today })).Succeeded);
        Assert.False((await inv.RecordStockInAsync(_emp1Id, new StockInInput { ProductId = pid, Quantity = 5, TransactionDate = _today.AddDays(3) })).Succeeded);

        // Stock In by Employee 1
        var stockIn = await inv.RecordStockInAsync(_emp1Id, new StockInInput
        {
            ProductId = pid,
            Quantity = 8,
            TransactionDate = _today,
            ReferenceNumber = "PO-2026-100",
            Remarks = "Supplier delivery batch 1",
            IdempotencyKey = "in-dup-test"
        });
        Assert.True(stockIn.Succeeded, stockIn.Message);
        Assert.Equal(8, stockIn.NewQuantity);
        Assert.Equal(InventoryStockStatuses.InStock, stockIn.NewStockStatus);

        // Duplicate idempotency key blocked
        var dupIn = await inv.RecordStockInAsync(_emp1Id, new StockInInput
        {
            ProductId = pid,
            Quantity = 8,
            TransactionDate = _today,
            IdempotencyKey = "in-dup-test"
        });
        Assert.False(dupIn.Succeeded);
        Assert.True(dupIn.IsDuplicateSubmission);

        // Stock Out exceeding available stock rejected
        var tooMuch = await inv.RecordStockOutAsync(_emp2Id, new StockOutInput
        {
            ProductId = pid,
            Quantity = 9,
            TransactionDate = _today,
            Reason = StockOutReasons.DepartmentIssuance
        });
        Assert.False(tooMuch.Succeeded);
        Assert.Contains("Insufficient stock", tooMuch.Message, StringComparison.OrdinalIgnoreCase);

        // Stock Out invalid reason rejected
        Assert.False((await inv.RecordStockOutAsync(_emp2Id, new StockOutInput
        {
            ProductId = pid,
            Quantity = 1,
            TransactionDate = _today,
            Reason = "InvalidReason"
        })).Succeeded);

        // Stock Out by Employee 2 brings stock from 8 -> 3 (Low Stock)
        var outLow = await inv.RecordStockOutAsync(_emp2Id, new StockOutInput
        {
            ProductId = pid,
            Quantity = 5,
            TransactionDate = _today,
            RecipientOrDepartment = "Admin Pantry",
            Reason = StockOutReasons.DepartmentIssuance,
            Remarks = "Issued to pantry floors",
            IdempotencyKey = "out-dup-test"
        });
        Assert.True(outLow.Succeeded, outLow.Message);
        Assert.Equal(3, outLow.NewQuantity);
        Assert.Equal(InventoryStockStatuses.LowStock, outLow.NewStockStatus);

        // Duplicate Stock Out idempotency key blocked
        var dupOut = await inv.RecordStockOutAsync(_emp2Id, new StockOutInput
        {
            ProductId = pid,
            Quantity = 5,
            TransactionDate = _today,
            Reason = StockOutReasons.DepartmentIssuance,
            IdempotencyKey = "out-dup-test"
        });
        Assert.False(dupOut.Succeeded);
        Assert.True(dupOut.IsDuplicateSubmission);

        // Stock Out remaining 3 -> 0 (Out of Stock)
        var outZero = await inv.RecordStockOutAsync(_emp1Id, new StockOutInput
        {
            ProductId = pid,
            Quantity = 3,
            TransactionDate = _today,
            RecipientOrDepartment = "Branch B",
            Reason = StockOutReasons.ApprovedTransfer
        });
        Assert.True(outZero.Succeeded);
        Assert.Equal(0, outZero.NewQuantity);
        Assert.Equal(InventoryStockStatuses.OutOfStock, outZero.NewStockStatus);

        // Verify shared history preserved distinct processor identities
        var history = await inv.SearchTransactionsAsync(new InventoryTransactionQuery { ProductId = pid, PageSize = 10 });
        Assert.Equal(3, history.Total);
        Assert.Contains(history.Items, t => t.ProcessedByUserId == _emp1Id && t.ProcessedByName == "Ana Cruz" && t.TransactionType == InventoryTransactionTypes.StockIn);
        Assert.Contains(history.Items, t => t.ProcessedByUserId == _emp2Id && t.ProcessedByName == "Ben Reyes" && t.TransactionType == InventoryTransactionTypes.StockOut);
    }

    [Fact]
    public async Task ProductEdit_PreservesHistoricalSnapshots_AndReversalMaintainsIntegrity()
    {
        await using var scope = _provider.CreateAsyncScope();
        var inv = scope.ServiceProvider.GetRequiredService<InventoryService>();

        var prod = await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Stand Fan Original Name",
            CategoryId = 4,
            Brand = "Asahi",
            Model = "SF-160",
            InitialQuantity = 6,
            Unit = InventoryUnits.Unit,
            MinimumStockLevel = 2
        });
        var pid = prod.ProductId!.Value;

        var stockOut = await inv.RecordStockOutAsync(_emp1Id, new StockOutInput
        {
            ProductId = pid,
            Quantity = 4,
            TransactionDate = _today,
            RecipientOrDepartment = "Lobby",
            Reason = StockOutReasons.CompanyUse
        });
        Assert.True(stockOut.Succeeded);
        Assert.Equal(2, stockOut.NewQuantity);

        // Update product name and category
        var updated = await inv.UpdateProductAsync(_emp2Id, new UpdateProductInput
        {
            ProductId = pid,
            ProductName = "Industrial Stand Fan Renamed",
            CategoryId = 9,
            Brand = "Asahi",
            Model = "SF-160-V2",
            Unit = InventoryUnits.Set,
            MinimumStockLevel = 1,
            Location = "Warehouse C"
        });
        Assert.True(updated.Succeeded, updated.Message);

        // Stock quantity stayed 2, historical snapshot kept original name/category/unit
        var detail = await inv.GetProductDetailAsync(pid);
        Assert.Equal(2, detail!.Product.Quantity);
        Assert.Equal("Industrial Stand Fan Renamed", detail.Product.ProductName);
        Assert.All(detail.RecentTransactions, t =>
        {
            Assert.Equal("Stand Fan Original Name", t.ProductNameSnapshot);
            Assert.Equal("Electric Fans", t.CategoryNameSnapshot);
            Assert.Equal(InventoryUnits.Unit, t.UnitSnapshot);
        });

        // Cannot reverse opening Stock In of 6 when only 2 remain (would go negative)
        var openingTxn = detail.RecentTransactions.Single(t => t.TransactionType == InventoryTransactionTypes.StockIn);
        var badRev = await inv.ReverseTransactionAsync(_emp2Id, new ReverseTransactionInput
        {
            OriginalTransactionId = openingTxn.TransactionId,
            Remarks = "Trying to reverse with insufficient stock"
        });
        Assert.False(badRev.Succeeded);
        Assert.Contains("only 2", badRev.Message, StringComparison.OrdinalIgnoreCase);

        // Reverse the Stock Out of 4 -> returns stock to 6
        var goodRev = await inv.ReverseTransactionAsync(_emp2Id, new ReverseTransactionInput
        {
            OriginalTransactionId = stockOut.TransactionId!.Value,
            Remarks = "Entered wrong quantity on release slip"
        });
        Assert.True(goodRev.Succeeded, goodRev.Message);
        Assert.Equal(6, goodRev.NewQuantity);

        // Cannot reverse same transaction twice
        var secondRev = await inv.ReverseTransactionAsync(_emp1Id, new ReverseTransactionInput
        {
            OriginalTransactionId = stockOut.TransactionId!.Value,
            Remarks = "Duplicate reversal attempt"
        });
        Assert.False(secondRev.Succeeded);
        Assert.Contains("already reversed", secondRev.Message, StringComparison.OrdinalIgnoreCase);

        // Cannot reverse a reversal transaction
        var revOfRev = await inv.ReverseTransactionAsync(_emp1Id, new ReverseTransactionInput
        {
            OriginalTransactionId = goodRev.TransactionId!.Value,
            Remarks = "Attempt reverse of reversal"
        });
        Assert.False(revOfRev.Succeeded);

        // Archive blocks new transactions while preserving history & excluding from active dashboard
        var arch = await inv.SetArchiveStatusAsync(_emp1Id, pid, archive: true);
        Assert.True(arch.Succeeded);
        Assert.False((await inv.RecordStockInAsync(_emp1Id, new StockInInput { ProductId = pid, Quantity = 1, TransactionDate = _today })).Succeeded);

        var dash = await inv.GetDashboardAsync();
        Assert.Equal(0, dash.TotalProducts);
        Assert.Equal(1, dash.ArchivedProducts);
        Assert.Equal(0, dash.TotalStock);
        Assert.Equal(3, dash.TotalTransactions); // Opening + StockOut + Reversal all preserved

        var restore = await inv.SetArchiveStatusAsync(_emp2Id, pid, archive: false);
        Assert.True(restore.Succeeded);
        var dashAfter = await inv.GetDashboardAsync();
        Assert.Equal(1, dashAfter.TotalProducts);
        Assert.Equal(6, dashAfter.TotalStock);
    }

    [Fact]
    public async Task Authorization_RejectsNonEmployeesAndInactiveEmployees_AndAllPagesRequireEmployeeOnly()
    {
        await using var scope = _provider.CreateAsyncScope();
        var inv = scope.ServiceProvider.GetRequiredService<InventoryService>();

        var input = new CreateProductInput
        {
            ProductName = "Microwave 25L",
            CategoryId = 6,
            Brand = "Samsung",
            Model = "MS23K",
            InitialQuantity = 2
        };

        Assert.False((await inv.CreateProductAsync(_adminId, input)).Succeeded);
        Assert.False((await inv.CreateProductAsync(_officerId, input)).Succeeded);
        Assert.False((await inv.CreateProductAsync(_inactiveEmpId, input)).Succeeded);

        var valid = await inv.CreateProductAsync(_emp1Id, input);
        Assert.True(valid.Succeeded);

        Assert.False((await inv.RecordStockInAsync(_adminId, new StockInInput { ProductId = valid.ProductId!.Value, Quantity = 1, TransactionDate = _today })).Succeeded);
        Assert.False((await inv.RecordStockOutAsync(_officerId, new StockOutInput { ProductId = valid.ProductId!.Value, Quantity = 1, TransactionDate = _today, Reason = StockOutReasons.CompanyUse })).Succeeded);
        Assert.False((await inv.SetArchiveStatusAsync(_inactiveEmpId, valid.ProductId!.Value, true)).Succeeded);

        // Every inventory PageModel explicitly declares [Authorize(Policy = Policies.EmployeeOnly)]
        var pageModelTypes = new[]
        {
            typeof(SecureGate1.Pages.Employee.Inventory.IndexModel),
            typeof(SecureGate1.Pages.Employee.Inventory.TransactionsModel),
            typeof(SecureGate1.Pages.Employee.Inventory.Products.IndexModel),
            typeof(SecureGate1.Pages.Employee.Inventory.Products.DetailsModel)
        };

        foreach (var type in pageModelTypes)
        {
            var attr = type.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(attr);
            Assert.Equal(Policies.EmployeeOnly, attr!.Policy);
        }

        // Verify landing page consolidation routes Employees to consolidated Dashboard and Admin/Officer to /Dashboard/Index
        var empPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, _emp1Id),
            new Claim(ClaimTypes.Role, AppRoles.Employee),
            new Claim(AppClaims.Amr, AppClaims.Mfa)
        ], "Test"));
        var adminPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, _adminId),
            new Claim(ClaimTypes.Role, AppRoles.Administrator),
            new Claim(AppClaims.Amr, AppClaims.Mfa)
        ], "Test"));
        var officerPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, _officerId),
            new Claim(ClaimTypes.Role, AppRoles.SecurityOfficer),
            new Claim(AppClaims.Amr, AppClaims.Mfa)
        ], "Test"));

        Assert.Equal("/Employee/Inventory/Index", SignInCompletionService.LandingPage(empPrincipal));
        Assert.Equal("/Dashboard/Index", SignInCompletionService.LandingPage(adminPrincipal));
        Assert.Equal("/Dashboard/Index", SignInCompletionService.LandingPage(officerPrincipal));
    }

    [Fact]
    public async Task SearchFilterPagination_AndDashboardStats_ReflectActualDatabaseRecords()
    {
        await using var scope = _provider.CreateAsyncScope();
        var inv = scope.ServiceProvider.GetRequiredService<InventoryService>();

        // Healthy stock (qty 12, min 4)
        await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Smart TV 55-inch",
            CategoryId = 5,
            Brand = "Samsung",
            Model = "CU7000",
            InitialQuantity = 12,
            MinimumStockLevel = 4,
            Location = "Showroom"
        });
        // Low stock (qty 2, min 3)
        await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Front-Load Washer 8kg",
            CategoryId = 3,
            Brand = "LG",
            Model = "FV1285",
            InitialQuantity = 2,
            MinimumStockLevel = 3,
            Location = "Storage B"
        });
        // Out of stock (qty 0, min 2)
        await inv.CreateProductAsync(_emp2Id, new CreateProductInput
        {
            ProductName = "Microwave Oven 20L",
            CategoryId = 6,
            Brand = "Sharp",
            Model = "R-20A0",
            InitialQuantity = 0,
            MinimumStockLevel = 2,
            Location = "Pantry"
        });

        var dash = await inv.GetDashboardAsync();
        Assert.Equal(3, dash.TotalProducts);
        Assert.Equal(14, dash.TotalStock);
        Assert.Equal(1, dash.InStockCount);
        Assert.Equal(1, dash.LowStockCount);
        Assert.Equal(1, dash.OutOfStockCount);
        Assert.Equal(2, dash.LowStockAlerts.Count);
        Assert.Equal("Microwave Oven 20L", dash.LowStockAlerts[0].ProductName); // Out of stock first

        // Line graph trend reflects actual Stock In (14 total) and Stock Out (0)
        Assert.True(dash.MovementTrend.HasData);
        Assert.Equal("daily", dash.MovementTrend.Grouping);
        Assert.Equal(7, dash.MovementTrend.Labels.Count);
        Assert.Equal(14, dash.MovementTrend.TotalStockIn);
        Assert.Equal(0, dash.MovementTrend.TotalStockOut);

        var searchSamsung = await inv.SearchProductsAsync(new InventoryProductQuery { Search = "samsung" });
        Assert.Single(searchSamsung.Items);

        var lowOnly = await inv.SearchProductsAsync(new InventoryProductQuery { StockStatus = InventoryStockStatuses.LowStock });
        Assert.Single(lowOnly.Items);
        Assert.Equal("Front-Load Washer 8kg", lowOnly.Items[0].ProductName);

        var page1 = await inv.SearchProductsAsync(new InventoryProductQuery { Sort = "name", Page = 1, PageSize = 2 });
        Assert.Equal(3, page1.Total);
        Assert.Equal(2, page1.TotalPages);
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal("Front-Load Washer 8kg", page1.Items[0].ProductName);

        var txIn = await inv.SearchTransactionsAsync(new InventoryTransactionQuery
        {
            TransactionType = InventoryTransactionTypes.StockIn,
            FromDate = _today,
            ToDate = _today
        });
        Assert.Equal(2, txIn.Total); // Smart TV + Washer opening stocks
    }

    [Fact]
    public async Task MovementTrend_AggregatesDailyAndMonthlyActualTransactions_AndHandlesEmptyRange()
    {
        await using var scope = _provider.CreateAsyncScope();
        var inv = scope.ServiceProvider.GetRequiredService<InventoryService>();

        var prod = await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Office Water Dispenser",
            CategoryId = 7,
            Brand = "Fujidenzo",
            Model = "FWD-200",
            InitialQuantity = 0,
            MinimumStockLevel = 2
        });
        var pid = prod.ProductId!.Value;

        var d1 = _today.AddDays(-3);
        var d2 = _today.AddDays(-1);
        Assert.True((await inv.RecordStockInAsync(_emp1Id, new StockInInput { ProductId = pid, Quantity = 12, TransactionDate = d1 })).Succeeded);
        Assert.True((await inv.RecordStockInAsync(_emp2Id, new StockInInput { ProductId = pid, Quantity = 4, TransactionDate = d2 })).Succeeded);
        Assert.True((await inv.RecordStockOutAsync(_emp1Id, new StockOutInput { ProductId = pid, Quantity = 5, TransactionDate = d2, Reason = StockOutReasons.CompanyUse })).Succeeded);
        // Failed Stock Out (exceeds remaining 11) must NOT show up in trend
        Assert.False((await inv.RecordStockOutAsync(_emp2Id, new StockOutInput { ProductId = pid, Quantity = 50, TransactionDate = _today, Reason = StockOutReasons.CompanyUse })).Succeeded);

        // Daily range (last 7 days)
        var dailyDash = await inv.GetDashboardAsync(DashboardPresets.Last7Days, null, null);
        Assert.Equal("daily", dailyDash.MovementTrend.Grouping);
        Assert.Equal(7, dailyDash.MovementTrend.Labels.Count);
        Assert.Equal(16, dailyDash.MovementTrend.TotalStockIn);
        Assert.Equal(5, dailyDash.MovementTrend.TotalStockOut);
        Assert.Equal(3, dailyDash.MovementTrend.TransactionsInRange);

        // Monthly range (last year)
        var yearlyDash = await inv.GetDashboardAsync(DashboardPresets.LastYear, null, null);
        Assert.Equal("monthly", yearlyDash.MovementTrend.Grouping);
        Assert.True(yearlyDash.MovementTrend.Labels.Count >= 12);
        Assert.Equal(16, yearlyDash.MovementTrend.TotalStockIn);
        Assert.Equal(5, yearlyDash.MovementTrend.TotalStockOut);

        // Empty custom range in the past -> HasData = false
        var emptyDash = await inv.GetDashboardAsync(DashboardPresets.Custom, new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 7));
        Assert.Null(emptyDash.RangeError);
        Assert.False(emptyDash.MovementTrend.HasData);
        Assert.Equal(0, emptyDash.MovementTrend.TotalStockIn);
        Assert.Equal(0, emptyDash.MovementTrend.TotalStockOut);
    }

    [Fact]
    public async Task PageModels_EndToEndWorkflow_HandlesConsolidatedDashboardAndTransactionModals()
    {
        await using var scope = _provider.CreateAsyncScope();
        var inv = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var policy = scope.ServiceProvider.GetRequiredService<IOptions<SecurityPolicyOptions>>();
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        PageContext MakeContext(string userId, bool isFetch = false)
        {
            var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId),
                new Claim(ClaimTypes.Role, AppRoles.Employee),
                new Claim(AppClaims.Amr, AppClaims.Mfa)
            ], "Test"));
            var http = new DefaultHttpContext { User = principal };
            if (isFetch)
                http.Request.Headers["X-Requested-With"] = "fetch";
            return new PageContext
            {
                HttpContext = http,
                ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
            };
        }

        ITempDataDictionary MakeTempData(HttpContext http) =>
            new TempDataDictionary(http, new StubTempDataProvider());

        // 1. Products Index: GET + invalid create + valid create with opening stock + duplicate create
        var productsPage = new SecureGate1.Pages.Employee.Inventory.Products.IndexModel(inv, policy)
        {
            PageContext = MakeContext(_emp1Id)
        };
        productsPage.TempData = MakeTempData(productsPage.HttpContext);
        await productsPage.OnGetAsync("open", CancellationToken.None);
        Assert.Equal("create", productsPage.OpenModal);

        productsPage.CreateProductName = "A";
        productsPage.CreateCategorySelection = "1";
        productsPage.CreateBrand = "Daikin";
        productsPage.CreateModel = "FTKQ25";
        var invalidCreate = await productsPage.OnPostCreateAsync(CancellationToken.None);
        Assert.IsType<PageResult>(invalidCreate);
        Assert.Equal("create", productsPage.OpenModal);
        Assert.False(string.IsNullOrEmpty(productsPage.CreateError));

        productsPage.CreateProductName = "Inverter Split AC 1.0HP";
        productsPage.CreateInitialQuantity = 4;
        productsPage.CreateMinimumStockLevel = 2;
        productsPage.CreateUnit = InventoryUnits.Unit;
        var createKey = productsPage.CreateIdempotencyKey;
        Assert.IsType<RedirectToPageResult>(await productsPage.OnPostCreateAsync(CancellationToken.None));
        Assert.NotNull(productsPage.TempData["Success"]);

        // Re-submitting with same key is rejected as duplicate
        productsPage.TempData.Clear();
        productsPage.CreateIdempotencyKey = createKey;
        Assert.IsType<RedirectToPageResult>(await productsPage.OnPostCreateAsync(CancellationToken.None));
        Assert.NotNull(productsPage.TempData["Error"]);

        await productsPage.OnGetAsync(null, CancellationToken.None);
        var createdProduct = Assert.Single(productsPage.Results.Items);

        // 2. Details page: 404 on invalid id, PageResult on valid id, edit updates metadata without changing qty
        var detailsPage = new SecureGate1.Pages.Employee.Inventory.Products.DetailsModel(inv)
        {
            PageContext = MakeContext(_emp2Id)
        };
        detailsPage.TempData = MakeTempData(detailsPage.HttpContext);
        Assert.IsType<NotFoundResult>(await detailsPage.OnGetAsync(999999, CancellationToken.None));
        Assert.IsType<PageResult>(await detailsPage.OnGetAsync(createdProduct.ProductId, CancellationToken.None));
        detailsPage.EditLocation = "North Wing Room 3";
        Assert.IsType<RedirectToPageResult>(await detailsPage.OnPostEditAsync(CancellationToken.None));

        // 3. Transaction History: modal query activation + Stock In (AJAX JSON + non-JS fallback) + Stock Out validation & duplicate protection
        var txPage = new SecureGate1.Pages.Employee.Inventory.TransactionsModel(inv, users, time, policy)
        {
            PageContext = MakeContext(_emp1Id)
        };
        txPage.TempData = MakeTempData(txPage.HttpContext);
        await txPage.OnGetAsync("stock-in", createdProduct.ProductId, CancellationToken.None);
        Assert.Equal("stock-in", txPage.OpenModal);
        Assert.Equal(createdProduct.ProductId, txPage.StockInProductId);
        Assert.Contains("Ana Cruz", txPage.ProcessedByDisplay);
        Assert.Single(txPage.ActiveProducts);

        // Non-JS invalid Stock In preserves bound fields and re-opens stock-in modal
        txPage.StockInQuantity = 0;
        txPage.StockInReferenceNumber = "PO-KEEP-INPUT";
        var invalidInResult = await txPage.OnPostStockInAsync(CancellationToken.None);
        Assert.IsType<PageResult>(invalidInResult);
        Assert.Equal("stock-in", txPage.OpenModal);
        Assert.False(string.IsNullOrEmpty(txPage.StockInError));
        Assert.Equal("PO-KEEP-INPUT", txPage.StockInReferenceNumber);

        // AJAX valid Stock In (+6: 4 -> 10)
        txPage.PageContext = MakeContext(_emp1Id, isFetch: true);
        txPage.StockInQuantity = 6;
        var inKey = txPage.StockInIdempotencyKey;
        var okInJson = Assert.IsType<JsonResult>(await txPage.OnPostStockInAsync(CancellationToken.None));
        Assert.Contains("10", okInJson.Value!.ToString());

        // AJAX duplicate Stock In submission returns 409 Conflict
        txPage.StockInIdempotencyKey = inKey;
        var dupInResult = Assert.IsType<ConflictObjectResult>(await txPage.OnPostStockInAsync(CancellationToken.None));
        Assert.Equal(409, dupInResult.StatusCode);

        // AJAX Stock Out exceeding available stock (11 > 10) returns 400 BadRequest without modifying stock
        var txOutPage = new SecureGate1.Pages.Employee.Inventory.TransactionsModel(inv, users, time, policy)
        {
            PageContext = MakeContext(_emp2Id, isFetch: true)
        };
        txOutPage.TempData = MakeTempData(txOutPage.HttpContext);
        await txOutPage.OnGetAsync("stock-out", createdProduct.ProductId, CancellationToken.None);
        Assert.Equal("stock-out", txOutPage.OpenModal);
        txOutPage.StockOutQuantity = 11;
        txOutPage.StockOutReason = StockOutReasons.DepartmentIssuance;
        var overOutRes = Assert.IsType<BadRequestObjectResult>(await txOutPage.OnPostStockOutAsync(CancellationToken.None));
        Assert.Equal(400, overOutRes.StatusCode);

        // AJAX valid Stock Out (-8: 10 -> 2 Low Stock)
        txOutPage.StockOutQuantity = 8;
        txOutPage.StockOutRecipientOrDepartment = "Operations";
        Assert.IsType<JsonResult>(await txOutPage.OnPostStockOutAsync(CancellationToken.None));

        // Filter validation on Transaction History (4 opening + 6 in - 8 out = 2 Low Stock)
        txPage.PageContext = MakeContext(_emp1Id);
        txPage.From = "2026-12-10";
        txPage.To = "2026-12-01";
        await txPage.OnGetAsync(null, null, CancellationToken.None);
        Assert.NotNull(txPage.DateError);

        txPage.From = null;
        txPage.To = null;
        await txPage.OnGetAsync(null, null, CancellationToken.None);
        Assert.Null(txPage.DateError);
        Assert.Equal(3, txPage.Results.Total);

        // 4. Consolidated Dashboard reflects real title ("Dashboard"), stats, and movement graph data
        var dashPage = new SecureGate1.Pages.Employee.Inventory.IndexModel(inv)
        {
            PageContext = MakeContext(_emp2Id)
        };
        await dashPage.OnGetAsync(DashboardPresets.Last7Days, null, null, CancellationToken.None);
        Assert.Equal("Dashboard", dashPage.ViewData["Title"]);
        Assert.Equal(1, dashPage.Dashboard.TotalProducts);
        Assert.Equal(2, dashPage.Dashboard.TotalStock);
        Assert.Equal(0, dashPage.Dashboard.InStockCount);
        Assert.Equal(1, dashPage.Dashboard.LowStockCount);
        Assert.Equal(3, dashPage.Dashboard.TotalTransactions);
        Assert.Equal(10, dashPage.Dashboard.MovementTrend.TotalStockIn); // 4 opening + 6 in
        Assert.Equal(8, dashPage.Dashboard.MovementTrend.TotalStockOut);
        Assert.IsType<JsonResult>(await dashPage.OnGetRefreshAsync(DashboardPresets.LastMonth, null, null, CancellationToken.None));

        // 5. Legacy /Dashboard/Index redirects Employees to consolidated /Employee/Inventory/Index
        var legacyDash = new SecureGate1.Pages.Dashboard.IndexModel(
            scope.ServiceProvider.GetRequiredService<DashboardService>())
        {
            PageContext = MakeContext(_emp1Id)
        };
        var redirect = Assert.IsType<RedirectToPageResult>(
            await legacyDash.OnGetAsync(null, null, null, CancellationToken.None));
        Assert.Equal("/Employee/Inventory/Index", redirect.PageName);
    }

    [Fact]
    public async Task ProductsModule_EditAndActivationLifecycle_WorksWithStatusFiltersAndHistoryPreservation()
    {
        await using var scope = _provider.CreateAsyncScope();
        var inv = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var policy = scope.ServiceProvider.GetRequiredService<IOptions<SecurityPolicyOptions>>();
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        PageContext MakeContext(string userId)
        {
            var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId),
                new Claim(ClaimTypes.Role, AppRoles.Employee),
                new Claim(AppClaims.Amr, AppClaims.Mfa)
            ], "Test"));
            return new PageContext
            {
                HttpContext = new DefaultHttpContext { User = principal },
                ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
            };
        }

        ITempDataDictionary MakeTempData(HttpContext http) =>
            new TempDataDictionary(http, new StubTempDataProvider());

        var activeCreated = await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Tower Cooling Fan",
            CategoryId = 4,
            Brand = "Asahi",
            Model = "TF-800",
            InitialQuantity = 6,
            MinimumStockLevel = 2,
            Location = "Main Warehouse"
        });
        Assert.True(activeCreated.Succeeded);
        var pid = activeCreated.ProductId!.Value;

        var productsPage = new SecureGate1.Pages.Employee.Inventory.Products.IndexModel(inv, policy)
        {
            PageContext = MakeContext(_emp1Id)
        };
        productsPage.TempData = MakeTempData(productsPage.HttpContext);

        // 1. Default view renders "Products" title and includes products under "all" status filter
        await productsPage.OnGetAsync(null, CancellationToken.None);
        Assert.Equal("Products", productsPage.ViewData["Title"]);
        Assert.Equal("all", productsPage.ArchiveFilter);
        var loaded = Assert.Single(productsPage.Results.Items);
        Assert.False(loaded.IsArchived);

        // 2. Edit Product via PageModel preserves ProductId and updates metadata
        productsPage.EditProductId = loaded.ProductId;
        productsPage.EditRowVersionBase64 = loaded.RowVersionBase64;
        productsPage.EditProductName = "Tower Cooling Fan Pro";
        productsPage.EditCategorySelection = loaded.CategoryId.ToString();
        productsPage.EditBrand = loaded.Brand;
        productsPage.EditModel = "TF-900";
        productsPage.EditUnit = loaded.Unit;
        productsPage.EditMinimumStockLevel = 3;
        productsPage.EditLocation = "Annex B";
        var editResult = await productsPage.OnPostEditAsync(CancellationToken.None);
        Assert.IsType<RedirectToPageResult>(editResult);
        Assert.Contains("updated", productsPage.TempData["Success"]?.ToString(), StringComparison.OrdinalIgnoreCase);

        // 3. Deactivate Product keeps product visible in "all" & "inactive", removes from "active" and Transaction dropdown
        productsPage.TempData.Clear();
        var deactivateResult = await productsPage.OnPostToggleArchiveAsync(pid, archive: true, CancellationToken.None);
        Assert.IsType<RedirectToPageResult>(deactivateResult);
        Assert.Contains("deactivated", productsPage.TempData["Success"]?.ToString(), StringComparison.OrdinalIgnoreCase);

        productsPage.ArchiveFilter = "all";
        await productsPage.OnGetAsync(null, CancellationToken.None);
        var inactiveRow = Assert.Single(productsPage.Results.Items);
        Assert.True(inactiveRow.IsArchived);
        Assert.Equal("Tower Cooling Fan Pro", inactiveRow.ProductName);

        productsPage.ArchiveFilter = "active";
        await productsPage.OnGetAsync(null, CancellationToken.None);
        Assert.Empty(productsPage.Results.Items);

        productsPage.ArchiveFilter = "inactive";
        await productsPage.OnGetAsync(null, CancellationToken.None);
        Assert.Single(productsPage.Results.Items);

        // Backwards compatibility: "archived" filter query maps to "inactive"
        productsPage.ArchiveFilter = "archived";
        await productsPage.OnGetAsync(null, CancellationToken.None);
        Assert.Equal("inactive", productsPage.ArchiveFilter);
        Assert.Single(productsPage.Results.Items);

        // Transaction History excludes inactive products from active dropdown, while preserving existing transactions
        var txPage = new SecureGate1.Pages.Employee.Inventory.TransactionsModel(inv, users, time, policy)
        {
            PageContext = MakeContext(_emp2Id)
        };
        txPage.TempData = MakeTempData(txPage.HttpContext);
        await txPage.OnGetAsync(null, null, CancellationToken.None);
        Assert.Empty(txPage.ActiveProducts);
        var preservedTx = Assert.Single(txPage.Results.Items);
        Assert.Equal(pid, preservedTx.ProductId);

        // 4. Activate Product returns product to active status and Stock In/Out availability
        productsPage.TempData.Clear();
        productsPage.ArchiveFilter = "all";
        var activateResult = await productsPage.OnPostToggleArchiveAsync(pid, archive: false, CancellationToken.None);
        Assert.IsType<RedirectToPageResult>(activateResult);
        Assert.Contains("activated", productsPage.TempData["Success"]?.ToString(), StringComparison.OrdinalIgnoreCase);

        await productsPage.OnGetAsync(null, CancellationToken.None);
        Assert.False(Assert.Single(productsPage.Results.Items).IsArchived);

        await txPage.OnGetAsync(null, null, CancellationToken.None);
        Assert.Single(txPage.ActiveProducts);

        // 5. Product Details modal endpoint returns totals & transaction history JSON, and 404 on invalid ID
        Assert.IsType<NotFoundResult>(await productsPage.OnGetProductDetailAsync(999999, CancellationToken.None));
        var modalJson = Assert.IsType<JsonResult>(await productsPage.OnGetProductDetailAsync(pid, CancellationToken.None));
        var jsonText = System.Text.Json.JsonSerializer.Serialize(modalJson.Value);
        Assert.Contains("\"totalReceivedUnits\":6", jsonText);
        Assert.Contains("\"totalTransactions\":1", jsonText);
        Assert.Contains("\"transactions\":", jsonText);
    }

    [Fact]
    public void ProductsViews_FollowUiActionPlacement_AndPreserveTransactionsModals()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var productsIndex = File.ReadAllText(Path.Combine(repoRoot, "Pages", "Employee", "Inventory", "Products", "Index.cshtml"));
        var productsDetails = File.ReadAllText(Path.Combine(repoRoot, "Pages", "Employee", "Inventory", "Products", "Details.cshtml"));
        var transactionsView = File.ReadAllText(Path.Combine(repoRoot, "Pages", "Employee", "Inventory", "Transactions.cshtml"));

        // Products Index: upper-right Add Product, three-dot Edit/Activate/Deactivate, zero Stock In / Stock Out action buttons or links
        Assert.Contains("data-inv-create-open", productsIndex);
        Assert.Contains("Add Product", productsIndex);
        Assert.DoesNotContain("modal=\"stock-in\"", productsIndex);
        Assert.DoesNotContain("modal=\"stock-out\"", productsIndex);
        Assert.DoesNotContain("<span>Stock In</span>", productsIndex);
        Assert.DoesNotContain("<span>Stock Out</span>", productsIndex);
        Assert.DoesNotContain("name=\"stock-in\"", productsIndex);
        Assert.DoesNotContain("name=\"stock-out\"", productsIndex);
        Assert.Contains("Edit Product", productsIndex);
        Assert.Contains("Deactivate Product", productsIndex);
        Assert.Contains("Activate Product", productsIndex);

        // Products Details: zero Stock In / Stock Out buttons or links, Edit + Activate/Deactivate preserved
        Assert.DoesNotContain("modal=\"stock-in\"", productsDetails);
        Assert.DoesNotContain("modal=\"stock-out\"", productsDetails);
        Assert.DoesNotContain("<span>Stock In</span>", productsDetails);
        Assert.DoesNotContain("<span>Stock Out</span>", productsDetails);
        Assert.Contains("Edit Product", productsDetails);
        Assert.Contains("Deactivate Product", productsDetails);
        Assert.Contains("Activate Product", productsDetails);

        // Transaction History: Stock In / Stock Out modal workflow intact
        Assert.Contains("data-inv-stockin-open", transactionsView);
        Assert.Contains("data-inv-stockout-open", transactionsView);
        Assert.Contains("sg-inv-stockin-modal", transactionsView);
        Assert.Contains("sg-inv-stockout-modal", transactionsView);
    }

    [Fact]
    public async Task EmployeeDashboard_RemovesHeaderActionButtons_AndMatchesAdminDateRangeFilter()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var empDashView = File.ReadAllText(Path.Combine(repoRoot, "Pages", "Employee", "Inventory", "Index.cshtml"));

        // Header action buttons removed cleanly
        Assert.DoesNotContain("sg-inv-head-actions", empDashView);
        Assert.DoesNotContain("<span>Add Product</span>", empDashView);
        Assert.DoesNotContain("<vc:sg-icon name=\"plus\"", empDashView);
        Assert.DoesNotContain("<vc:sg-icon name=\"stock-in\"", empDashView);
        Assert.DoesNotContain("<vc:sg-icon name=\"stock-out\"", empDashView);
        Assert.DoesNotContain("asp-route-modal=\"stock-out\"", empDashView);

        // Date range filter matches Admin dashboard and sits above dashboard KPIs
        var toolbarPos = empDashView.IndexOf("class=\"sg-dash-toolbar\"", StringComparison.Ordinal);
        var metricsPos = empDashView.IndexOf("class=\"sg-dash-metrics\"", StringComparison.Ordinal);
        Assert.True(toolbarPos >= 0 && metricsPos > toolbarPos, "Date range toolbar should appear before KPI metrics like Admin dashboard.");
        Assert.Contains(">Today</button>", empDashView);
        Assert.Contains(">Last 7 days</button>", empDashView);
        Assert.Contains(">Last month</button>", empDashView);
        Assert.Contains(">Last year</button>", empDashView);
        Assert.Contains(">Custom range</button>", empDashView);
        Assert.Contains("data-inv-custom", empDashView);
        Assert.Contains("data-inv-dashboard-invalid", empDashView);
        Assert.Contains("data-inv-dashboard-body", empDashView);

        // Date range queries filter range metrics & recent transactions accurately
        await using var scope = _provider.CreateAsyncScope();
        var inv = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var created = await inv.CreateProductAsync(_emp1Id, new CreateProductInput
        {
            ProductName = "Chest Freezer 200L",
            CategoryId = 2,
            Brand = "Condura",
            Model = "CF-200",
            InitialQuantity = 5,
            MinimumStockLevel = 2
        });
        Assert.True(created.Succeeded);

        var todayDash = await inv.GetDashboardAsync(DashboardPresets.Today, null, null);
        Assert.Null(todayDash.RangeError);
        Assert.Equal(DashboardPresets.Today, todayDash.Preset);
        Assert.Equal(1, todayDash.ProductsAddedInRange);
        Assert.Single(todayDash.RecentTransactions);

        var pastDash = await inv.GetDashboardAsync(DashboardPresets.Custom, new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 7));
        Assert.Null(pastDash.RangeError);
        Assert.Equal(DashboardPresets.Custom, pastDash.Preset);
        Assert.Equal(0, pastDash.ProductsAddedInRange);
        Assert.Empty(pastDash.RecentTransactions);

        var invalidDash = await inv.GetDashboardAsync(DashboardPresets.Custom, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 1));
        Assert.False(string.IsNullOrEmpty(invalidDash.RangeError));
        Assert.Empty(invalidDash.RecentTransactions);
    }

    [Fact]
    public void TransactionHistory_ReorganizesTableColumns_MovesDetailsToModal_AndRemovesReverseFunction()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var productsView = File.ReadAllText(Path.Combine(repoRoot, "Pages", "Employee", "Inventory", "Products", "Index.cshtml"));
        var txView = File.ReadAllText(Path.Combine(repoRoot, "Pages", "Employee", "Inventory", "Transactions.cshtml"));
        var invJs = File.ReadAllText(Path.Combine(repoRoot, "wwwroot", "js", "employee-inventory.js"));

        // Products table rows are clickable and open the Product Details modal with embedded history (no Full Details button)
        Assert.Contains("data-inv-product-row", productsView);
        Assert.Contains("data-inv-product-detail", productsView);
        Assert.Contains("id=\"sg-inv-product-detail-modal\"", productsView);
        Assert.Contains("id=\"sg-inv-pd-code\"", productsView);
        Assert.Contains("id=\"sg-inv-pd-description\"", productsView);
        Assert.Contains("id=\"sg-inv-pd-received\"", productsView);
        Assert.Contains("id=\"sg-inv-pd-released\"", productsView);
        Assert.Contains("id=\"sg-inv-pd-history-tbody\"", productsView);
        Assert.DoesNotContain("sg-inv-pd-full-link", productsView);
        Assert.DoesNotContain("Full Details", productsView);
        Assert.Contains("openProductDetailModal", invJs);
        Assert.Contains("renderProductHistory", invJs);

        // Reorganized Transaction History table: 5 concise headers, clickable rows, no Action column or Details button
        Assert.Contains("<th scope=\"col\">Transaction ID</th>", txView);
        Assert.Contains("<th scope=\"col\">Product</th>", txView);
        Assert.Contains("<th scope=\"col\">Type</th>", txView);
        Assert.Contains("<th scope=\"col\">Quantity</th>", txView);
        Assert.Contains("<th scope=\"col\">Date</th>", txView);
        Assert.DoesNotContain("<th scope=\"col\" class=\"sg-accounts-col-actions\">Action</th>", txView);
        Assert.DoesNotContain("<th scope=\"col\">Recipient / Dept</th>", txView);
        Assert.DoesNotContain("<th scope=\"col\">Processed By</th>", txView);
        Assert.DoesNotContain("<th scope=\"col\">Remarks</th>", txView);
        Assert.DoesNotContain("data-inv-tx-view", txView);
        Assert.Contains("data-inv-tx-row", txView);

        // Transaction Details modal displays full structured details
        Assert.Contains("id=\"sg-inv-tx-product-code\"", txView);
        Assert.Contains("id=\"sg-inv-tx-category\"", txView);
        Assert.Contains("id=\"sg-inv-tx-qty\"", txView);
        Assert.Contains("id=\"sg-inv-tx-balance\"", txView);
        Assert.Contains("id=\"sg-inv-tx-recorded\"", txView);
        Assert.Contains("id=\"sg-inv-tx-processed\"", txView);
        Assert.Contains("id=\"sg-inv-tx-ref\"", txView);
        Assert.Contains("id=\"sg-inv-tx-recipient\"", txView);
        Assert.Contains("id=\"sg-inv-tx-reason\"", txView);
        Assert.Contains("id=\"sg-inv-tx-remarks\"", txView);

        // Reverse Transaction function completely removed from Transaction History UI, PageModel, and JS
        Assert.DoesNotContain("Reverse", txView, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sg-inv-reverse", txView);
        Assert.DoesNotContain("sg-inv-reverse", invJs);
        Assert.Null(typeof(SecureGate1.Pages.Employee.Inventory.TransactionsModel).GetMethod("OnPostReverseAsync"));
    }

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
