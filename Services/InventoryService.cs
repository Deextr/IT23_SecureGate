using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SecureGate1.Data;
using SecureGate1.Models;
using SecureGate1.Security;

namespace SecureGate1.Services;

public partial class InventoryService
{
    public const int MaxStockQuantity = 1_000_000;
    public const int MaxTransactionQuantity = 100_000;
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private static readonly DateOnly MinTransactionDate = new(2000, 1, 1);

    // Guards stock movements when running against non-relational providers (e.g., EF InMemory unit tests).
    private static readonly SemaphoreSlim InMemoryStockGate = new(1, 1);

    private readonly IDbContextFactory<ApplicationDbContext> _factory;
    private readonly UserManager<ApplicationUser> _users;
    private readonly AuditService _audit;
    private readonly TimeProvider _time;
    private readonly SecurityPolicyOptions _policy;
    private readonly ILogger<InventoryService> _logger;

    public InventoryService(
        IDbContextFactory<ApplicationDbContext> factory,
        UserManager<ApplicationUser> users,
        AuditService audit,
        TimeProvider time,
        IOptions<SecurityPolicyOptions> policy,
        ILogger<InventoryService> logger)
    {
        _factory = factory;
        _users = users;
        _audit = audit;
        _time = time;
        _policy = policy.Value;
        _logger = logger;
    }

    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9\-_]{2,23}$")]
    private static partial Regex ProductCodePattern();

    public static string NewIdempotencyKey() => Guid.NewGuid().ToString("N");

    public async Task<IReadOnlyList<InventoryCategoryOption>> ListCategoriesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await db.InventoryCategories.AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name)
            .Select(c => new InventoryCategoryOption
            {
                CategoryId = c.CategoryId,
                Name = c.Name,
                Description = c.Description,
                ActiveProductCount = c.Products.Count(p => !p.IsArchived)
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<InventoryProductSelectOption>> ListActiveProductOptionsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await db.InventoryProducts.AsNoTracking()
            .Where(p => !p.IsArchived)
            .OrderBy(p => p.ProductName)
            .ThenBy(p => p.ProductCode)
            .Select(p => new InventoryProductSelectOption
            {
                ProductId = p.ProductId,
                ProductCode = p.ProductCode,
                ProductName = p.ProductName,
                CategoryName = p.Category.Name,
                Brand = p.Brand,
                Model = p.Model,
                Quantity = p.Quantity,
                Unit = p.Unit,
                MinimumStockLevel = p.MinimumStockLevel,
                Location = p.Location
            })
            .ToListAsync(cancellationToken);
    }

    public Task<InventoryDashboardDto> GetDashboardAsync(CancellationToken cancellationToken = default) =>
        GetDashboardAsync(DashboardPresets.Last7Days, null, null, cancellationToken);

    public async Task<InventoryDashboardDto> GetDashboardAsync(
        string? preset,
        DateOnly? fromLocal,
        DateOnly? toLocal,
        CancellationToken cancellationToken = default)
    {
        var maxRangeDays = Math.Max(31, _policy.MaxAuditRangeDays);
        var range = DashboardDateRange.Resolve(
            preset,
            fromLocal,
            toLocal,
            _time,
            TimeZoneInfo.Local,
            maxRangeDays,
            out var rangeError);

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var nowUtc = _time.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(nowUtc.ToLocalTime());
        var from7Days = today.AddDays(-6);
        var from30Days = today.AddDays(-29);

        var activeQuery = db.InventoryProducts.AsNoTracking().Where(p => !p.IsArchived);
        var totalProducts = await activeQuery.CountAsync(cancellationToken);
        var archivedProducts = await db.InventoryProducts.AsNoTracking().CountAsync(p => p.IsArchived, cancellationToken);
        var activeCategoriesWithProducts = await activeQuery.Select(p => p.CategoryId).Distinct().CountAsync(cancellationToken);
        var totalStock = await activeQuery.Select(p => (long?)p.Quantity).SumAsync(cancellationToken) ?? 0L;
        var outOfStockCount = await activeQuery.CountAsync(p => p.Quantity == 0, cancellationToken);
        var lowStockCount = await activeQuery.CountAsync(p => p.Quantity > 0 && p.Quantity <= p.MinimumStockLevel, cancellationToken);
        var inStockCount = await activeQuery.CountAsync(p => p.Quantity > p.MinimumStockLevel, cancellationToken);

        var txQuery = db.InventoryTransactions.AsNoTracking();
        var totalTransactions = await txQuery.CountAsync(cancellationToken);
        var txLast7 = txQuery.Where(t => t.TransactionDate >= from7Days);
        var transactionsLast7Days = await txLast7.CountAsync(cancellationToken);
        var unitsInLast7Days = await txLast7
            .Where(t => t.TransactionType == InventoryTransactionTypes.StockIn)
            .Select(t => (long?)t.Quantity)
            .SumAsync(cancellationToken) ?? 0L;
        var unitsOutLast7Days = await txLast7
            .Where(t => t.TransactionType == InventoryTransactionTypes.StockOut)
            .Select(t => (long?)t.Quantity)
            .SumAsync(cancellationToken) ?? 0L;

        var txLast30 = txQuery.Where(t => t.TransactionDate >= from30Days);
        var transactionsLast30Days = await txLast30.CountAsync(cancellationToken);
        var reversalsLast30Days = await txLast30.CountAsync(t => t.IsReversal, cancellationToken);

        var movementTrend = range is null
            ? new InventoryActivityTrendSeries()
            : await BuildMovementTrendAsync(txQuery, range, cancellationToken);

        var productsAddedInRange = range is null
            ? 0
            : await activeQuery.CountAsync(
                p => p.CreatedAtUtc >= range.FromUtc && p.CreatedAtUtc < range.ToUtcExclusive,
                cancellationToken);

        var reversalsInRange = range is null
            ? 0
            : await txQuery.CountAsync(
                t => t.TransactionDate >= range.FromLocal && t.TransactionDate <= range.ToLocal && t.IsReversal,
                cancellationToken);

        var recentProducts = await MaterializeProductsAsync(
            activeQuery
                .OrderByDescending(p => p.CreatedAtUtc)
                .ThenByDescending(p => p.ProductId)
                .Take(5),
            cancellationToken);

        var lowStockAlerts = await MaterializeProductsAsync(
            activeQuery
                .Where(p => p.Quantity <= p.MinimumStockLevel)
                .OrderBy(p => p.Quantity == 0 ? 0 : 1)
                .ThenBy(p => p.Quantity)
                .ThenBy(p => p.ProductName)
                .Take(6),
            cancellationToken);

        var recentTransactions = range is null
            ? []
            : await ProjectTransactions(
                    txQuery
                        .Where(t => t.TransactionDate >= range.FromLocal && t.TransactionDate <= range.ToLocal)
                        .OrderByDescending(t => t.RecordedAtUtc)
                        .ThenByDescending(t => t.TransactionId)
                        .Take(8))
                .ToListAsync(cancellationToken);

        return new InventoryDashboardDto
        {
            TotalProducts = totalProducts,
            ArchivedProducts = archivedProducts,
            ActiveCategoriesWithProducts = activeCategoriesWithProducts,
            TotalStock = totalStock,
            InStockCount = inStockCount,
            LowStockCount = lowStockCount,
            OutOfStockCount = outOfStockCount,
            TransactionsLast7Days = transactionsLast7Days,
            UnitsInLast7Days = unitsInLast7Days,
            UnitsOutLast7Days = unitsOutLast7Days,
            TransactionsLast30Days = transactionsLast30Days,
            TotalTransactions = totalTransactions,
            ReversalsLast30Days = reversalsLast30Days,
            ProductsAddedInRange = productsAddedInRange,
            ReversalsInRange = reversalsInRange,
            Preset = range?.Preset ?? (string.IsNullOrWhiteSpace(preset) ? DashboardPresets.Last7Days : preset.Trim().ToLowerInvariant()),
            From = range?.FromLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                ?? fromLocal?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                ?? "",
            To = range?.ToLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                ?? toLocal?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                ?? "",
            RangeLabel = range?.Label ?? rangeError ?? "Invalid date range",
            RangeError = rangeError,
            MovementTrend = movementTrend,
            RecentlyAddedProducts = recentProducts,
            RecentTransactions = recentTransactions,
            LowStockAlerts = lowStockAlerts
        };
    }

    public async Task<InventoryActivityTrendSeries> GetMovementTrendAsync(
        string? preset,
        DateOnly? fromLocal,
        DateOnly? toLocal,
        CancellationToken cancellationToken = default)
    {
        var maxRangeDays = Math.Max(31, _policy.MaxAuditRangeDays);
        var range = DashboardDateRange.Resolve(
            preset,
            fromLocal,
            toLocal,
            _time,
            TimeZoneInfo.Local,
            maxRangeDays,
            out _);

        if (range is null)
            return new InventoryActivityTrendSeries();

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await BuildMovementTrendAsync(db.InventoryTransactions.AsNoTracking(), range, cancellationToken);
    }

    private static async Task<InventoryActivityTrendSeries> BuildMovementTrendAsync(
        IQueryable<InventoryTransaction> txQuery,
        DashboardRange range,
        CancellationToken cancellationToken)
    {
        var grouped = await txQuery
            .Where(t => t.TransactionDate >= range.FromLocal && t.TransactionDate <= range.ToLocal)
            .GroupBy(t => new { t.TransactionDate, t.TransactionType })
            .Select(g => new
            {
                g.Key.TransactionDate,
                g.Key.TransactionType,
                TotalQty = g.Sum(x => (long)x.Quantity),
                TxCount = g.Count()
            })
            .ToListAsync(cancellationToken);

        var totalDays = range.ToLocal.DayNumber - range.FromLocal.DayNumber + 1;
        var useMonthly = totalDays > 62;

        var labels = new List<string>();
        var tooltipLabels = new List<string>();
        var stockIn = new List<long>();
        var stockOut = new List<long>();

        if (useMonthly)
        {
            var cursor = new DateOnly(range.FromLocal.Year, range.FromLocal.Month, 1);
            var last = new DateOnly(range.ToLocal.Year, range.ToLocal.Month, 1);
            var bucketIndex = new Dictionary<(int Year, int Month), int>();

            while (cursor <= last)
            {
                bucketIndex[(cursor.Year, cursor.Month)] = labels.Count;
                labels.Add(cursor.ToString("MMM yyyy", CultureInfo.InvariantCulture));
                tooltipLabels.Add(cursor.ToString("MMMM yyyy", CultureInfo.InvariantCulture));
                stockIn.Add(0);
                stockOut.Add(0);
                cursor = cursor.AddMonths(1);
            }

            foreach (var row in grouped)
            {
                if (!bucketIndex.TryGetValue((row.TransactionDate.Year, row.TransactionDate.Month), out var idx))
                    continue;

                if (row.TransactionType == InventoryTransactionTypes.StockIn)
                    stockIn[idx] += row.TotalQty;
                else if (row.TransactionType == InventoryTransactionTypes.StockOut)
                    stockOut[idx] += row.TotalQty;
            }
        }
        else
        {
            var bucketIndex = new Dictionary<DateOnly, int>();
            for (var date = range.FromLocal; date <= range.ToLocal; date = date.AddDays(1))
            {
                bucketIndex[date] = labels.Count;
                labels.Add(date.ToString("MMM d", CultureInfo.InvariantCulture));
                tooltipLabels.Add(date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture));
                stockIn.Add(0);
                stockOut.Add(0);
            }

            foreach (var row in grouped)
            {
                if (!bucketIndex.TryGetValue(row.TransactionDate, out var idx))
                    continue;

                if (row.TransactionType == InventoryTransactionTypes.StockIn)
                    stockIn[idx] += row.TotalQty;
                else if (row.TransactionType == InventoryTransactionTypes.StockOut)
                    stockOut[idx] += row.TotalQty;
            }
        }

        return new InventoryActivityTrendSeries
        {
            Grouping = useMonthly ? "monthly" : "daily",
            Labels = labels,
            TooltipLabels = tooltipLabels,
            StockInValues = stockIn,
            StockOutValues = stockOut,
            TotalStockIn = stockIn.Sum(),
            TotalStockOut = stockOut.Sum(),
            TransactionsInRange = grouped.Sum(g => g.TxCount)
        };
    }

    public async Task<InventoryProductPage> SearchProductsAsync(
        InventoryProductQuery input,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var query = db.InventoryProducts.AsNoTracking().AsQueryable();

        var archiveFilter = (input.ArchiveFilter ?? "active").Trim().ToLowerInvariant();
        if (archiveFilter is "archived" or "inactive")
            query = query.Where(p => p.IsArchived);
        else if (archiveFilter != "all")
            query = query.Where(p => !p.IsArchived);

        if (input.CategoryId.HasValue && input.CategoryId.Value > 0)
            query = query.Where(p => p.CategoryId == input.CategoryId.Value);

        if (!string.IsNullOrWhiteSpace(input.StockStatus) && InventoryStockStatuses.ValidSet.Contains(input.StockStatus))
        {
            query = input.StockStatus switch
            {
                InventoryStockStatuses.OutOfStock => query.Where(p => p.Quantity == 0),
                InventoryStockStatuses.LowStock => query.Where(p => p.Quantity > 0 && p.Quantity <= p.MinimumStockLevel),
                InventoryStockStatuses.InStock => query.Where(p => p.Quantity > p.MinimumStockLevel),
                _ => query
            };
        }

        if (!string.IsNullOrWhiteSpace(input.Search))
        {
            var term = CleanSearchTerm(input.Search);
            if (!string.IsNullOrEmpty(term))
            {
                var lower = term.ToLower();
                query = query.Where(p =>
                    p.ProductCode.ToLower().Contains(lower)
                    || p.ProductName.ToLower().Contains(lower)
                    || p.Category.Name.ToLower().Contains(lower)
                    || p.Brand.ToLower().Contains(lower)
                    || p.Model.ToLower().Contains(lower)
                    || (p.SerialNumber != null && p.SerialNumber.ToLower().Contains(lower))
                    || (p.Location != null && p.Location.ToLower().Contains(lower)));
            }
        }

        var sort = (input.Sort ?? "recent").Trim().ToLowerInvariant();
        query = sort switch
        {
            "name" => query.OrderBy(p => p.ProductName).ThenBy(p => p.ProductCode),
            "stock_asc" => query.OrderBy(p => p.Quantity).ThenBy(p => p.ProductName),
            "stock_desc" => query.OrderByDescending(p => p.Quantity).ThenBy(p => p.ProductName),
            "updated" => query.OrderByDescending(p => p.UpdatedAtUtc).ThenByDescending(p => p.ProductId),
            _ => query.OrderByDescending(p => p.CreatedAtUtc).ThenByDescending(p => p.ProductId)
        };

        var safePage = Math.Max(1, input.Page);
        var safeSize = Math.Clamp(input.PageSize, 1, 100);
        var total = await query.CountAsync(cancellationToken);

        var items = await MaterializeProductsAsync(
            query.Skip((safePage - 1) * safeSize).Take(safeSize),
            cancellationToken);

        return new InventoryProductPage
        {
            Items = items,
            Total = total,
            Page = safePage,
            PageSize = safeSize
        };
    }

    public async Task<InventoryProductDetail?> GetProductDetailAsync(
        long productId,
        int recentTransactionLimit = 20,
        CancellationToken cancellationToken = default)
    {
        if (productId <= 0)
            return null;

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var products = await MaterializeProductsAsync(
            db.InventoryProducts.AsNoTracking().Where(p => p.ProductId == productId),
            cancellationToken);
        var product = products.SingleOrDefault();

        if (product is null)
            return null;

        var txBase = db.InventoryTransactions.AsNoTracking().Where(t => t.ProductId == productId);
        var totalTransactions = await txBase.CountAsync(cancellationToken);
        var totalReceived = await txBase
            .Where(t => t.TransactionType == InventoryTransactionTypes.StockIn)
            .Select(t => (long?)t.Quantity)
            .SumAsync(cancellationToken) ?? 0L;
        var totalReleased = await txBase
            .Where(t => t.TransactionType == InventoryTransactionTypes.StockOut)
            .Select(t => (long?)t.Quantity)
            .SumAsync(cancellationToken) ?? 0L;

        var recent = await ProjectTransactions(
                txBase
                    .OrderByDescending(t => t.RecordedAtUtc)
                    .ThenByDescending(t => t.TransactionId)
                    .Take(Math.Clamp(recentTransactionLimit, 1, 100)))
            .ToListAsync(cancellationToken);

        return new InventoryProductDetail
        {
            Product = product,
            TotalReceivedUnits = totalReceived,
            TotalReleasedUnits = totalReleased,
            TotalTransactions = totalTransactions,
            RecentTransactions = recent
        };
    }

    public async Task<InventoryTransactionPage> SearchTransactionsAsync(
        InventoryTransactionQuery input,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var query = db.InventoryTransactions.AsNoTracking().AsQueryable();

        if (input.ProductId.HasValue && input.ProductId.Value > 0)
            query = query.Where(t => t.ProductId == input.ProductId.Value);

        if (!string.IsNullOrWhiteSpace(input.TransactionType) && InventoryTransactionTypes.ValidSet.Contains(input.TransactionType))
            query = query.Where(t => t.TransactionType == input.TransactionType);

        if (!string.IsNullOrWhiteSpace(input.CategoryName))
        {
            var categoryLower = input.CategoryName.Trim().ToLower();
            query = query.Where(t => t.CategoryNameSnapshot.ToLower() == categoryLower);
        }

        if (input.FromDate.HasValue)
            query = query.Where(t => t.TransactionDate >= input.FromDate.Value);

        if (input.ToDate.HasValue)
            query = query.Where(t => t.TransactionDate <= input.ToDate.Value);

        if (!string.IsNullOrWhiteSpace(input.Search))
        {
            var term = CleanSearchTerm(input.Search);
            if (!string.IsNullOrEmpty(term))
            {
                var lower = term.ToLower();
                query = query.Where(t =>
                    t.TransactionCode.ToLower().Contains(lower)
                    || t.ProductNameSnapshot.ToLower().Contains(lower)
                    || t.ProductCodeSnapshot.ToLower().Contains(lower)
                    || t.CategoryNameSnapshot.ToLower().Contains(lower)
                    || t.ProcessedByNameSnapshot.ToLower().Contains(lower)
                    || (t.ReferenceNumber != null && t.ReferenceNumber.ToLower().Contains(lower))
                    || (t.RecipientOrDepartment != null && t.RecipientOrDepartment.ToLower().Contains(lower))
                    || (t.Reason != null && t.Reason.ToLower().Contains(lower))
                    || (t.Remarks != null && t.Remarks.ToLower().Contains(lower)));
            }
        }

        var safePage = Math.Max(1, input.Page);
        var safeSize = Math.Clamp(input.PageSize, 1, 100);
        var total = await query.CountAsync(cancellationToken);

        var items = await ProjectTransactions(
                query
                    .OrderByDescending(t => t.RecordedAtUtc)
                    .ThenByDescending(t => t.TransactionId)
                    .Skip((safePage - 1) * safeSize)
                    .Take(safeSize))
            .ToListAsync(cancellationToken);

        return new InventoryTransactionPage
        {
            Items = items,
            Total = total,
            Page = safePage,
            PageSize = safeSize
        };
    }

    public async Task<IReadOnlyList<InventoryTransactionItem>> GetRecentTransactionsByTypeAsync(
        string transactionType,
        int limit = 8,
        CancellationToken cancellationToken = default)
    {
        if (!InventoryTransactionTypes.ValidSet.Contains(transactionType))
            return [];

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await ProjectTransactions(
                db.InventoryTransactions.AsNoTracking()
                    .Where(t => t.TransactionType == transactionType)
                    .OrderByDescending(t => t.RecordedAtUtc)
                    .ThenByDescending(t => t.TransactionId)
                    .Take(Math.Clamp(limit, 1, 50)))
            .ToListAsync(cancellationToken);
    }

    public async Task<InventoryProductResult> CreateProductAsync(
        string employeeId,
        CreateProductInput input,
        CancellationToken cancellationToken = default)
    {
        var employee = await GetActiveEmployeeAsync(employeeId);
        if (employee is null)
            return InventoryProductResult.Fail("Only active employees can register inventory products.");

        var name = AuditService.Clean(input.ProductName, 150);
        var brand = AuditService.Clean(input.Brand, 80);
        var model = AuditService.Clean(input.Model, 80);
        var unit = AuditService.Clean(input.Unit, 30) ?? InventoryUnits.Unit;
        var description = AuditService.CleanMultiline(input.Description, 1000);
        var serial = AuditService.Clean(input.SerialNumber, 80);
        var normalizedSerial = NormalizeOptionalKey(serial);
        var location = AuditService.Clean(input.Location, 120);
        var explicitCode = AuditService.Clean(input.ProductCode, 24)?.ToUpperInvariant();
        var idempotencyKey = NormalizeIdempotencyKey(input.IdempotencyKey);

        if (string.IsNullOrWhiteSpace(name) || name.Length < 2)
            return InventoryProductResult.Fail("Product name is required (at least 2 characters).");
        if (string.IsNullOrWhiteSpace(brand))
            return InventoryProductResult.Fail("Brand is required.");
        if (string.IsNullOrWhiteSpace(model))
            return InventoryProductResult.Fail("Model is required.");
        if (input.InitialQuantity < 0)
            return InventoryProductResult.Fail("Initial quantity cannot be negative.");
        if (input.InitialQuantity > MaxStockQuantity)
            return InventoryProductResult.Fail($"Initial quantity cannot exceed {MaxStockQuantity:N0}.");
        if (input.MinimumStockLevel < 0)
            return InventoryProductResult.Fail("Minimum stock level cannot be negative.");
        if (input.MinimumStockLevel > MaxStockQuantity)
            return InventoryProductResult.Fail($"Minimum stock level cannot exceed {MaxStockQuantity:N0}.");
        if (explicitCode is not null && !ProductCodePattern().IsMatch(explicitCode))
            return InventoryProductResult.Fail("Product ID must be 3–24 characters using letters, numbers, hyphens, or underscores.");

        var nowUtc = _time.GetUtcNow().UtcDateTime;
        var localToday = DateOnly.FromDateTime(nowUtc.ToLocalTime());

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var isRelational = db.Database.IsRelational();

        if (!isRelational)
            await InMemoryStockGate.WaitAsync(cancellationToken);

        try
        {
            await using var tx = isRelational
                ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                : null;

            if (input.InitialQuantity > 0 && !string.IsNullOrEmpty(idempotencyKey))
            {
                var existingOpening = await db.InventoryTransactions.AsNoTracking()
                    .FirstOrDefaultAsync(t => t.IdempotencyKey == idempotencyKey, cancellationToken);
                if (existingOpening is not null)
                {
                    return InventoryProductResult.Duplicate(
                        $"This product registration was already submitted ({existingOpening.ProductCodeSnapshot}). Duplicate submission was prevented.",
                        existingOpening.ProductId,
                        existingOpening.ProductCodeSnapshot);
                }
            }

            var (category, categoryError) = await ResolveCategoryAsync(db, input.CategoryId, input.NewCategoryName, nowUtc, cancellationToken);
            if (category is null)
                return InventoryProductResult.Fail(categoryError ?? "Select a valid appliance category.");

            if (normalizedSerial is not null)
            {
                var serialExists = await db.InventoryProducts.AsNoTracking()
                    .AnyAsync(p => p.NormalizedSerialNumber == normalizedSerial, cancellationToken);
                if (serialExists)
                    return InventoryProductResult.Fail($"Serial number '{serial}' is already registered to another product.");
            }

            string productCode;
            if (explicitCode is not null)
            {
                var codeExists = await db.InventoryProducts.AsNoTracking()
                    .AnyAsync(p => p.ProductCode == explicitCode, cancellationToken);
                if (codeExists)
                    return InventoryProductResult.Fail($"Product ID '{explicitCode}' is already registered.");
                productCode = explicitCode;
            }
            else
            {
                productCode = await GenerateUniqueProductCodeAsync(db, nowUtc, cancellationToken);
            }

            // Guard rapid duplicate zero-stock registrations from accidental double-click.
            var recentWindow = nowUtc.AddSeconds(-10);
            var recentDuplicate = await db.InventoryProducts.AsNoTracking()
                .FirstOrDefaultAsync(p =>
                    p.CreatedByUserId == employeeId
                    && p.CreatedAtUtc >= recentWindow
                    && p.CategoryId == category.CategoryId
                    && p.ProductName == name
                    && p.Brand == brand
                    && p.Model == model
                    && p.NormalizedSerialNumber == normalizedSerial,
                    cancellationToken);
            if (recentDuplicate is not null)
            {
                return InventoryProductResult.Duplicate(
                    $"Product '{recentDuplicate.ProductName}' ({recentDuplicate.ProductCode}) was just registered. Duplicate submission was prevented.",
                    recentDuplicate.ProductId,
                    recentDuplicate.ProductCode);
            }

            var product = new InventoryProduct
            {
                ProductCode = productCode,
                ProductName = name,
                CategoryId = category.CategoryId,
                Brand = brand,
                Model = model,
                Description = description,
                SerialNumber = serial,
                NormalizedSerialNumber = normalizedSerial,
                Quantity = input.InitialQuantity,
                Unit = unit,
                MinimumStockLevel = input.MinimumStockLevel,
                Location = location,
                IsArchived = false,
                CreatedAtUtc = nowUtc,
                CreatedByUserId = employeeId,
                UpdatedAtUtc = nowUtc,
                LastUpdatedByUserId = employeeId
            };

            db.InventoryProducts.Add(product);
            await db.SaveChangesAsync(cancellationToken);

            string? openingTxnCode = null;
            if (input.InitialQuantity > 0)
            {
                openingTxnCode = await GenerateUniqueTransactionCodeAsync(db, nowUtc, cancellationToken);
                db.InventoryTransactions.Add(new InventoryTransaction
                {
                    TransactionCode = openingTxnCode,
                    ProductId = product.ProductId,
                    ProductCodeSnapshot = product.ProductCode,
                    ProductNameSnapshot = product.ProductName,
                    CategoryNameSnapshot = category.Name,
                    UnitSnapshot = product.Unit,
                    TransactionType = InventoryTransactionTypes.StockIn,
                    Quantity = input.InitialQuantity,
                    QuantityBefore = 0,
                    QuantityAfter = input.InitialQuantity,
                    TransactionDate = localToday,
                    ReferenceNumber = "OPENING-STOCK",
                    Remarks = "Initial stock recorded during product registration.",
                    ProcessedByUserId = employeeId,
                    ProcessedByNameSnapshot = GetEmployeeDisplayName(employee),
                    IdempotencyKey = idempotencyKey ?? NewIdempotencyKey(),
                    IsReversal = false,
                    RecordedAtUtc = nowUtc
                });
                await db.SaveChangesAsync(cancellationToken);
            }

            if (tx is not null)
                await tx.CommitAsync(cancellationToken);

            await TryWriteAuditAsync(new AuditWrite
            {
                EventType = EventTypes.InventoryProductCreated,
                Outcome = Outcomes.Success,
                Severity = Severities.Info,
                ActorUserId = employeeId,
                SubjectIdentifier = employee.Email ?? employeeId,
                Details = $"Product={product.ProductCode}; Name={product.ProductName}; Category={category.Name}; InitialQty={product.Quantity}" +
                          (openingTxnCode is not null ? $"; OpeningTxn={openingTxnCode}" : "")
            }, cancellationToken);

            var msg = openingTxnCode is not null
                ? $"Product {product.ProductName} ({product.ProductCode}) registered with {product.Quantity} {product.Unit}(s) via opening Stock In {openingTxnCode}."
                : $"Product {product.ProductName} ({product.ProductCode}) has been registered.";
            return InventoryProductResult.Success(product.ProductId, product.ProductCode, msg);
        }
        catch (DbUpdateException ex)
        {
            var friendly = MapDatabaseError(ex, "Could not save the product record.");
            if (IsUniqueConstraintOn(ex, "IdempotencyKey"))
                return InventoryProductResult.Duplicate(friendly);
            return InventoryProductResult.Fail(friendly);
        }
        finally
        {
            if (!isRelational)
                InMemoryStockGate.Release();
        }
    }

    public async Task<InventoryProductResult> UpdateProductAsync(
        string employeeId,
        UpdateProductInput input,
        CancellationToken cancellationToken = default)
    {
        var employee = await GetActiveEmployeeAsync(employeeId);
        if (employee is null)
            return InventoryProductResult.Fail("Only active employees can update inventory products.");

        if (input.ProductId <= 0)
            return InventoryProductResult.Fail("Select a valid product to update.");

        var name = AuditService.Clean(input.ProductName, 150);
        var brand = AuditService.Clean(input.Brand, 80);
        var model = AuditService.Clean(input.Model, 80);
        var unit = AuditService.Clean(input.Unit, 30) ?? InventoryUnits.Unit;
        var description = AuditService.CleanMultiline(input.Description, 1000);
        var serial = AuditService.Clean(input.SerialNumber, 80);
        var normalizedSerial = NormalizeOptionalKey(serial);
        var location = AuditService.Clean(input.Location, 120);

        if (string.IsNullOrWhiteSpace(name) || name.Length < 2)
            return InventoryProductResult.Fail("Product name is required (at least 2 characters).");
        if (string.IsNullOrWhiteSpace(brand))
            return InventoryProductResult.Fail("Brand is required.");
        if (string.IsNullOrWhiteSpace(model))
            return InventoryProductResult.Fail("Model is required.");
        if (input.MinimumStockLevel < 0)
            return InventoryProductResult.Fail("Minimum stock level cannot be negative.");
        if (input.MinimumStockLevel > MaxStockQuantity)
            return InventoryProductResult.Fail($"Minimum stock level cannot exceed {MaxStockQuantity:N0}.");

        byte[]? expectedRowVersion = null;
        if (!string.IsNullOrWhiteSpace(input.RowVersionBase64))
        {
            try
            {
                expectedRowVersion = Convert.FromBase64String(input.RowVersionBase64.Trim());
            }
            catch (FormatException)
            {
                return InventoryProductResult.Fail("This form state is invalid. Refresh the page and try again.");
            }
        }

        var nowUtc = _time.GetUtcNow().UtcDateTime;
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var isRelational = db.Database.IsRelational();

        try
        {
            await using var tx = isRelational
                ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                : null;

            var product = await db.InventoryProducts
                .SingleOrDefaultAsync(p => p.ProductId == input.ProductId, cancellationToken);
            if (product is null)
                return InventoryProductResult.Fail("The requested product was not found.");

            if (isRelational && expectedRowVersion is { Length: > 0 })
                db.Entry(product).Property(p => p.RowVersion).OriginalValue = expectedRowVersion;

            var (category, categoryError) = await ResolveCategoryAsync(db, input.CategoryId, input.NewCategoryName, nowUtc, cancellationToken);
            if (category is null)
                return InventoryProductResult.Fail(categoryError ?? "Select a valid appliance category.");

            if (normalizedSerial is not null)
            {
                var duplicateSerial = await db.InventoryProducts.AsNoTracking()
                    .AnyAsync(p => p.ProductId != product.ProductId && p.NormalizedSerialNumber == normalizedSerial, cancellationToken);
                if (duplicateSerial)
                    return InventoryProductResult.Fail($"Serial number '{serial}' is already registered to another product.");
            }

            // Never mutate product.Quantity here; stock only moves via Stock In, Stock Out, or Reversal.
            product.ProductName = name;
            product.CategoryId = category.CategoryId;
            product.Brand = brand;
            product.Model = model;
            product.Description = description;
            product.SerialNumber = serial;
            product.NormalizedSerialNumber = normalizedSerial;
            product.Unit = unit;
            product.MinimumStockLevel = input.MinimumStockLevel;
            product.Location = location;
            product.UpdatedAtUtc = nowUtc;
            product.LastUpdatedByUserId = employeeId;

            await db.SaveChangesAsync(cancellationToken);
            if (tx is not null)
                await tx.CommitAsync(cancellationToken);

            await TryWriteAuditAsync(new AuditWrite
            {
                EventType = EventTypes.InventoryProductUpdated,
                Outcome = Outcomes.Success,
                Severity = Severities.Info,
                ActorUserId = employeeId,
                SubjectIdentifier = employee.Email ?? employeeId,
                Details = $"Product={product.ProductCode}; Name={product.ProductName}; Category={category.Name}; MinStock={product.MinimumStockLevel}"
            }, cancellationToken);

            return InventoryProductResult.Success(
                product.ProductId,
                product.ProductCode,
                $"Product {product.ProductName} ({product.ProductCode}) has been updated.");
        }
        catch (DbUpdateConcurrencyException)
        {
            return InventoryProductResult.Fail("This product was updated by another employee while you were editing. Refresh and try again.");
        }
        catch (DbUpdateException ex)
        {
            return InventoryProductResult.Fail(MapDatabaseError(ex, "Could not update the product record."));
        }
    }

    public async Task<ServiceResult> SetArchiveStatusAsync(
        string employeeId,
        long productId,
        bool archive,
        CancellationToken cancellationToken = default)
    {
        var employee = await GetActiveEmployeeAsync(employeeId);
        if (employee is null)
            return ServiceResult.Fail("Only active employees can activate or deactivate inventory products.");

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var product = await db.InventoryProducts.SingleOrDefaultAsync(p => p.ProductId == productId, cancellationToken);
        if (product is null)
            return ServiceResult.Fail("The requested product was not found.");

        if (archive && product.IsArchived)
            return ServiceResult.Ok($"Product {product.ProductCode} is already inactive.");
        if (!archive && !product.IsArchived)
            return ServiceResult.Ok($"Product {product.ProductCode} is already active.");

        var nowUtc = _time.GetUtcNow().UtcDateTime;
        product.IsArchived = archive;
        product.ArchivedAtUtc = archive ? nowUtc : null;
        product.ArchivedByUserId = archive ? employeeId : null;
        product.UpdatedAtUtc = nowUtc;
        product.LastUpdatedByUserId = employeeId;

        await db.SaveChangesAsync(cancellationToken);

        await TryWriteAuditAsync(new AuditWrite
        {
            EventType = archive ? EventTypes.InventoryProductArchived : EventTypes.InventoryProductRestored,
            Outcome = Outcomes.Success,
            Severity = Severities.Info,
            ActorUserId = employeeId,
            SubjectIdentifier = employee.Email ?? employeeId,
            Details = $"Product={product.ProductCode}; Name={product.ProductName}; QtyAtAction={product.Quantity}"
        }, cancellationToken);

        return archive
            ? ServiceResult.Ok($"Product {product.ProductName} ({product.ProductCode}) was deactivated. Existing transaction history is preserved.")
            : ServiceResult.Ok($"Product {product.ProductName} ({product.ProductCode}) was activated.");
    }

    public async Task<InventoryTransactionResult> RecordStockInAsync(
        string employeeId,
        StockInInput input,
        CancellationToken cancellationToken = default)
    {
        var employee = await GetActiveEmployeeAsync(employeeId);
        if (employee is null)
            return InventoryTransactionResult.Fail("Only active employees can record incoming inventory.");

        if (input.ProductId <= 0)
            return InventoryTransactionResult.Fail("Select an appliance product.");
        if (input.Quantity <= 0)
            return InventoryTransactionResult.Fail("Quantity received must be greater than zero.");
        if (input.Quantity > MaxTransactionQuantity)
            return InventoryTransactionResult.Fail($"Quantity received cannot exceed {MaxTransactionQuantity:N0} in a single transaction.");

        var nowUtc = _time.GetUtcNow().UtcDateTime;
        var dateError = ValidateTransactionDate(input.TransactionDate, nowUtc);
        if (dateError is not null)
            return InventoryTransactionResult.Fail(dateError);

        var reference = AuditService.Clean(input.ReferenceNumber, 64);
        var remarks = AuditService.CleanMultiline(input.Remarks, 1000);
        var idempotencyKey = NormalizeIdempotencyKey(input.IdempotencyKey) ?? NewIdempotencyKey();

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var isRelational = db.Database.IsRelational();

        if (!isRelational)
            await InMemoryStockGate.WaitAsync(cancellationToken);

        try
        {
            await using var tx = isRelational
                ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                : null;

            var duplicate = await db.InventoryTransactions.AsNoTracking()
                .FirstOrDefaultAsync(t => t.IdempotencyKey == idempotencyKey, cancellationToken);
            if (duplicate is not null)
            {
                return InventoryTransactionResult.Duplicate(
                    $"This transaction was already submitted ({duplicate.TransactionCode}). No duplicate stock movement was recorded.",
                    duplicate.TransactionId,
                    duplicate.TransactionCode);
            }

            var product = await LoadProductForUpdateAsync(db, input.ProductId, isRelational, cancellationToken);
            if (product is null)
                return InventoryTransactionResult.Fail("The selected product was not found.");
            if (product.IsArchived)
                return InventoryTransactionResult.Fail($"Product {product.ProductCode} is inactive. Activate it before recording Stock In.");

            var categoryName = await db.InventoryCategories.AsNoTracking()
                .Where(c => c.CategoryId == product.CategoryId)
                .Select(c => c.Name)
                .SingleAsync(cancellationToken);

            var quantityBefore = product.Quantity;
            if ((long)quantityBefore + input.Quantity > MaxStockQuantity)
                return InventoryTransactionResult.Fail($"This addition exceeds the maximum allowed stock limit of {MaxStockQuantity:N0} {product.Unit}(s).");

            var quantityAfter = quantityBefore + input.Quantity;
            var txnCode = await GenerateUniqueTransactionCodeAsync(db, nowUtc, cancellationToken);

            var record = new InventoryTransaction
            {
                TransactionCode = txnCode,
                ProductId = product.ProductId,
                ProductCodeSnapshot = product.ProductCode,
                ProductNameSnapshot = product.ProductName,
                CategoryNameSnapshot = categoryName,
                UnitSnapshot = product.Unit,
                TransactionType = InventoryTransactionTypes.StockIn,
                Quantity = input.Quantity,
                QuantityBefore = quantityBefore,
                QuantityAfter = quantityAfter,
                TransactionDate = input.TransactionDate,
                ReferenceNumber = reference,
                Remarks = remarks,
                ProcessedByUserId = employeeId,
                ProcessedByNameSnapshot = GetEmployeeDisplayName(employee),
                IdempotencyKey = idempotencyKey,
                IsReversal = false,
                RecordedAtUtc = nowUtc
            };

            product.Quantity = quantityAfter;
            product.UpdatedAtUtc = nowUtc;
            product.LastUpdatedByUserId = employeeId;

            db.InventoryTransactions.Add(record);
            await db.SaveChangesAsync(cancellationToken);

            if (tx is not null)
                await tx.CommitAsync(cancellationToken);

            await TryWriteAuditAsync(new AuditWrite
            {
                EventType = EventTypes.InventoryStockIn,
                Outcome = Outcomes.Success,
                Severity = Severities.Info,
                ActorUserId = employeeId,
                SubjectIdentifier = employee.Email ?? employeeId,
                Details = $"Txn={record.TransactionCode}; Product={product.ProductCode}; Added={input.Quantity}; Stock={quantityBefore}->{quantityAfter}" +
                          (reference is not null ? $"; Ref={reference}" : "")
            }, cancellationToken);

            var status = InventoryStockStatuses.Compute(quantityAfter, product.MinimumStockLevel);
            return InventoryTransactionResult.Success(
                record.TransactionId,
                record.TransactionCode,
                quantityAfter,
                status,
                $"Stock In {record.TransactionCode} recorded: +{input.Quantity} {product.Unit}(s) added to {product.ProductName}. Available stock is now {quantityAfter}.");
        }
        catch (DbUpdateException ex)
        {
            var friendly = MapDatabaseError(ex, "Could not record the Stock In transaction.");
            if (IsUniqueConstraintOn(ex, "IdempotencyKey"))
                return InventoryTransactionResult.Duplicate(friendly);
            return InventoryTransactionResult.Fail(friendly);
        }
        finally
        {
            if (!isRelational)
                InMemoryStockGate.Release();
        }
    }

    public async Task<InventoryTransactionResult> RecordStockOutAsync(
        string employeeId,
        StockOutInput input,
        CancellationToken cancellationToken = default)
    {
        var employee = await GetActiveEmployeeAsync(employeeId);
        if (employee is null)
            return InventoryTransactionResult.Fail("Only active employees can record outgoing inventory.");

        if (input.ProductId <= 0)
            return InventoryTransactionResult.Fail("Select an appliance product.");
        if (input.Quantity <= 0)
            return InventoryTransactionResult.Fail("Quantity released must be greater than zero.");
        if (input.Quantity > MaxTransactionQuantity)
            return InventoryTransactionResult.Fail($"Quantity released cannot exceed {MaxTransactionQuantity:N0} in a single transaction.");

        var nowUtc = _time.GetUtcNow().UtcDateTime;
        var dateError = ValidateTransactionDate(input.TransactionDate, nowUtc);
        if (dateError is not null)
            return InventoryTransactionResult.Fail(dateError);

        var reason = AuditService.Clean(input.Reason, 80);
        if (string.IsNullOrWhiteSpace(reason) || !StockOutReasons.ValidSelectableSet.Contains(reason))
            return InventoryTransactionResult.Fail("Select a valid reason for the inventory release.");

        var recipient = AuditService.Clean(input.RecipientOrDepartment, 120);
        var remarks = AuditService.CleanMultiline(input.Remarks, 1000);
        var idempotencyKey = NormalizeIdempotencyKey(input.IdempotencyKey) ?? NewIdempotencyKey();

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var isRelational = db.Database.IsRelational();

        if (!isRelational)
            await InMemoryStockGate.WaitAsync(cancellationToken);

        try
        {
            await using var tx = isRelational
                ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                : null;

            var duplicate = await db.InventoryTransactions.AsNoTracking()
                .FirstOrDefaultAsync(t => t.IdempotencyKey == idempotencyKey, cancellationToken);
            if (duplicate is not null)
            {
                return InventoryTransactionResult.Duplicate(
                    $"This transaction was already submitted ({duplicate.TransactionCode}). No duplicate stock movement was recorded.",
                    duplicate.TransactionId,
                    duplicate.TransactionCode);
            }

            var product = await LoadProductForUpdateAsync(db, input.ProductId, isRelational, cancellationToken);
            if (product is null)
                return InventoryTransactionResult.Fail("The selected product was not found.");
            if (product.IsArchived)
                return InventoryTransactionResult.Fail($"Product {product.ProductCode} is inactive. Activate it before recording Stock Out.");

            var quantityBefore = product.Quantity;
            if (input.Quantity > quantityBefore)
            {
                return InventoryTransactionResult.Fail(
                    $"Insufficient stock for {product.ProductName}. Available: {quantityBefore} {product.Unit}(s), requested: {input.Quantity}.");
            }

            var categoryName = await db.InventoryCategories.AsNoTracking()
                .Where(c => c.CategoryId == product.CategoryId)
                .Select(c => c.Name)
                .SingleAsync(cancellationToken);

            var quantityAfter = quantityBefore - input.Quantity;
            var txnCode = await GenerateUniqueTransactionCodeAsync(db, nowUtc, cancellationToken);

            var record = new InventoryTransaction
            {
                TransactionCode = txnCode,
                ProductId = product.ProductId,
                ProductCodeSnapshot = product.ProductCode,
                ProductNameSnapshot = product.ProductName,
                CategoryNameSnapshot = categoryName,
                UnitSnapshot = product.Unit,
                TransactionType = InventoryTransactionTypes.StockOut,
                Quantity = input.Quantity,
                QuantityBefore = quantityBefore,
                QuantityAfter = quantityAfter,
                TransactionDate = input.TransactionDate,
                RecipientOrDepartment = recipient,
                Reason = reason,
                Remarks = remarks,
                ProcessedByUserId = employeeId,
                ProcessedByNameSnapshot = GetEmployeeDisplayName(employee),
                IdempotencyKey = idempotencyKey,
                IsReversal = false,
                RecordedAtUtc = nowUtc
            };

            product.Quantity = quantityAfter;
            product.UpdatedAtUtc = nowUtc;
            product.LastUpdatedByUserId = employeeId;

            db.InventoryTransactions.Add(record);
            await db.SaveChangesAsync(cancellationToken);

            if (tx is not null)
                await tx.CommitAsync(cancellationToken);

            await TryWriteAuditAsync(new AuditWrite
            {
                EventType = EventTypes.InventoryStockOut,
                Outcome = Outcomes.Success,
                Severity = Severities.Info,
                ActorUserId = employeeId,
                SubjectIdentifier = employee.Email ?? employeeId,
                Details = $"Txn={record.TransactionCode}; Product={product.ProductCode}; Released={input.Quantity}; Stock={quantityBefore}->{quantityAfter}; Reason={reason}" +
                          (recipient is not null ? $"; Recipient={recipient}" : "")
            }, cancellationToken);

            var status = InventoryStockStatuses.Compute(quantityAfter, product.MinimumStockLevel);
            var statusNote = status switch
            {
                InventoryStockStatuses.OutOfStock => " Item is now Out of Stock.",
                InventoryStockStatuses.LowStock => " Item is now Low Stock.",
                _ => ""
            };

            return InventoryTransactionResult.Success(
                record.TransactionId,
                record.TransactionCode,
                quantityAfter,
                status,
                $"Stock Out {record.TransactionCode} recorded: -{input.Quantity} {product.Unit}(s) released from {product.ProductName}. Remaining stock: {quantityAfter}.{statusNote}");
        }
        catch (DbUpdateException ex)
        {
            var friendly = MapDatabaseError(ex, "Could not record the Stock Out transaction.");
            if (IsUniqueConstraintOn(ex, "IdempotencyKey"))
                return InventoryTransactionResult.Duplicate(friendly);
            return InventoryTransactionResult.Fail(friendly);
        }
        finally
        {
            if (!isRelational)
                InMemoryStockGate.Release();
        }
    }

    public async Task<InventoryTransactionResult> ReverseTransactionAsync(
        string employeeId,
        ReverseTransactionInput input,
        CancellationToken cancellationToken = default)
    {
        var employee = await GetActiveEmployeeAsync(employeeId);
        if (employee is null)
            return InventoryTransactionResult.Fail("Only active employees can reverse inventory transactions.");

        if (input.OriginalTransactionId <= 0)
            return InventoryTransactionResult.Fail("Select a valid transaction to reverse.");

        var remarks = AuditService.CleanMultiline(input.Remarks, 1000) ?? "";
        if (remarks.Length < 5)
            return InventoryTransactionResult.Fail("Provide a brief reason (at least 5 characters) explaining why this transaction is being reversed.");

        var idempotencyKey = NormalizeIdempotencyKey(input.IdempotencyKey) ?? NewIdempotencyKey();
        var nowUtc = _time.GetUtcNow().UtcDateTime;
        var localToday = DateOnly.FromDateTime(nowUtc.ToLocalTime());

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var isRelational = db.Database.IsRelational();

        if (!isRelational)
            await InMemoryStockGate.WaitAsync(cancellationToken);

        try
        {
            await using var tx = isRelational
                ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                : null;

            var duplicate = await db.InventoryTransactions.AsNoTracking()
                .FirstOrDefaultAsync(t => t.IdempotencyKey == idempotencyKey, cancellationToken);
            if (duplicate is not null)
            {
                return InventoryTransactionResult.Duplicate(
                    $"This reversal was already recorded ({duplicate.TransactionCode}). No duplicate adjustment was made.",
                    duplicate.TransactionId,
                    duplicate.TransactionCode);
            }

            var original = await db.InventoryTransactions.AsNoTracking()
                .SingleOrDefaultAsync(t => t.TransactionId == input.OriginalTransactionId, cancellationToken);
            if (original is null)
                return InventoryTransactionResult.Fail("The original transaction was not found.");
            if (original.IsReversal)
                return InventoryTransactionResult.Fail("A reversal transaction cannot be reversed again.");

            // Acquire product lock first for consistent lock ordering across Stock In / Stock Out / Reversal.
            var product = await LoadProductForUpdateAsync(db, original.ProductId, isRelational, cancellationToken);
            if (product is null)
                return InventoryTransactionResult.Fail("The associated product could not be found.");
            if (product.IsArchived)
                return InventoryTransactionResult.Fail($"Product {product.ProductCode} is inactive. Activate it before reversing a transaction.");

            var alreadyReversed = await db.InventoryTransactions.AsNoTracking()
                .FirstOrDefaultAsync(t => t.ReversedTransactionId == original.TransactionId, cancellationToken);
            if (alreadyReversed is not null)
            {
                return InventoryTransactionResult.Fail(
                    $"Transaction {original.TransactionCode} was already reversed by {alreadyReversed.TransactionCode}.");
            }

            var reversalType = original.TransactionType == InventoryTransactionTypes.StockIn
                ? InventoryTransactionTypes.StockOut
                : InventoryTransactionTypes.StockIn;

            var quantityBefore = product.Quantity;
            int quantityAfter;
            if (reversalType == InventoryTransactionTypes.StockOut)
            {
                if (quantityBefore < original.Quantity)
                {
                    return InventoryTransactionResult.Fail(
                        $"Cannot reverse Stock In {original.TransactionCode} ({original.Quantity} {product.Unit}(s)) because only {quantityBefore} {product.Unit}(s) are currently available.");
                }
                quantityAfter = quantityBefore - original.Quantity;
            }
            else
            {
                if ((long)quantityBefore + original.Quantity > MaxStockQuantity)
                {
                    return InventoryTransactionResult.Fail(
                        $"Cannot reverse Stock Out {original.TransactionCode} because stock would exceed {MaxStockQuantity:N0} {product.Unit}(s).");
                }
                quantityAfter = quantityBefore + original.Quantity;
            }

            var categoryName = await db.InventoryCategories.AsNoTracking()
                .Where(c => c.CategoryId == product.CategoryId)
                .Select(c => c.Name)
                .SingleAsync(cancellationToken);

            var txnCode = await GenerateUniqueTransactionCodeAsync(db, nowUtc, cancellationToken);
            var fullRemarks = $"Reversal of {original.TransactionCode}: {remarks}";
            if (fullRemarks.Length > 1000)
                fullRemarks = fullRemarks[..1000];

            var reversal = new InventoryTransaction
            {
                TransactionCode = txnCode,
                ProductId = product.ProductId,
                ProductCodeSnapshot = product.ProductCode,
                ProductNameSnapshot = product.ProductName,
                CategoryNameSnapshot = categoryName,
                UnitSnapshot = product.Unit,
                TransactionType = reversalType,
                Quantity = original.Quantity,
                QuantityBefore = quantityBefore,
                QuantityAfter = quantityAfter,
                TransactionDate = localToday,
                ReferenceNumber = original.TransactionCode,
                RecipientOrDepartment = original.RecipientOrDepartment,
                Reason = StockOutReasons.Reversal,
                Remarks = fullRemarks,
                ProcessedByUserId = employeeId,
                ProcessedByNameSnapshot = GetEmployeeDisplayName(employee),
                IdempotencyKey = idempotencyKey,
                ReversedTransactionId = original.TransactionId,
                IsReversal = true,
                RecordedAtUtc = nowUtc
            };

            product.Quantity = quantityAfter;
            product.UpdatedAtUtc = nowUtc;
            product.LastUpdatedByUserId = employeeId;

            db.InventoryTransactions.Add(reversal);
            await db.SaveChangesAsync(cancellationToken);

            if (tx is not null)
                await tx.CommitAsync(cancellationToken);

            await TryWriteAuditAsync(new AuditWrite
            {
                EventType = EventTypes.InventoryTransactionReversed,
                Outcome = Outcomes.Success,
                Severity = Severities.Info,
                ActorUserId = employeeId,
                SubjectIdentifier = employee.Email ?? employeeId,
                Details = $"Reversal={reversal.TransactionCode}; Original={original.TransactionCode}; Product={product.ProductCode}; Type={reversalType}; Qty={original.Quantity}; Stock={quantityBefore}->{quantityAfter}"
            }, cancellationToken);

            var status = InventoryStockStatuses.Compute(quantityAfter, product.MinimumStockLevel);
            return InventoryTransactionResult.Success(
                reversal.TransactionId,
                reversal.TransactionCode,
                quantityAfter,
                status,
                $"Recorded reversal {reversal.TransactionCode} for {original.TransactionCode}. Original record was preserved; {product.ProductName} stock is now {quantityAfter} {product.Unit}(s).");
        }
        catch (DbUpdateException ex)
        {
            var friendly = MapDatabaseError(ex, "Could not record the reversal transaction.");
            if (IsUniqueConstraintOn(ex, "IdempotencyKey"))
                return InventoryTransactionResult.Duplicate(friendly);
            return InventoryTransactionResult.Fail(friendly);
        }
        finally
        {
            if (!isRelational)
                InMemoryStockGate.Release();
        }
    }

    private async Task<ApplicationUser?> GetActiveEmployeeAsync(string employeeId)
    {
        if (string.IsNullOrWhiteSpace(employeeId))
            return null;

        var user = await _users.FindByIdAsync(employeeId);
        if (user is not { IsActive: true })
            return null;

        return await _users.IsInRoleAsync(user, Roles.Employee) ? user : null;
    }

    private static string GetEmployeeDisplayName(ApplicationUser user)
    {
        var name = AuditService.Clean(user.DisplayName, 100);
        if (!string.IsNullOrEmpty(name))
            return name;
        return AuditService.Clean(user.Email ?? user.UserName ?? user.Id, 100) ?? "Employee";
    }

    private static async Task<InventoryProduct?> LoadProductForUpdateAsync(
        ApplicationDbContext db,
        long productId,
        bool isRelational,
        CancellationToken cancellationToken)
    {
        if (isRelational)
        {
            return await db.InventoryProducts
                .FromSqlInterpolated($"SELECT * FROM InventoryProducts WITH (UPDLOCK, ROWLOCK) WHERE ProductId = {productId}")
                .SingleOrDefaultAsync(cancellationToken);
        }

        return await db.InventoryProducts
            .SingleOrDefaultAsync(p => p.ProductId == productId, cancellationToken);
    }

    private static async Task<(InventoryCategory? Category, string? Error)> ResolveCategoryAsync(
        ApplicationDbContext db,
        int? categoryId,
        string? newCategoryName,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var cleanNew = AuditService.Clean(newCategoryName, 80);
        if (!string.IsNullOrWhiteSpace(cleanNew))
        {
            if (cleanNew.Length < 2)
                return (null, "New category name must be at least 2 characters.");

            var normalized = cleanNew.ToUpperInvariant();
            var existing = await db.InventoryCategories
                .SingleOrDefaultAsync(c => c.NormalizedName == normalized, cancellationToken);
            if (existing is not null)
            {
                if (!existing.IsActive)
                {
                    existing.IsActive = true;
                    await db.SaveChangesAsync(cancellationToken);
                }
                return (existing, null);
            }

            var created = new InventoryCategory
            {
                Name = cleanNew,
                NormalizedName = normalized,
                IsActive = true,
                SortOrder = 50,
                CreatedAtUtc = nowUtc
            };
            db.InventoryCategories.Add(created);
            await db.SaveChangesAsync(cancellationToken);
            return (created, null);
        }

        if (!categoryId.HasValue || categoryId.Value <= 0)
            return (null, "Select an appliance category or enter a new category name.");

        var selected = await db.InventoryCategories
            .SingleOrDefaultAsync(c => c.CategoryId == categoryId.Value && c.IsActive, cancellationToken);
        return selected is not null
            ? (selected, null)
            : (null, "The selected appliance category was not found.");
    }

    private static async Task<string> GenerateUniqueProductCodeAsync(
        ApplicationDbContext db,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var suffix = RandomNumberGenerator.GetString(CodeAlphabet, 4);
            var candidate = $"PRD-{utcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-{suffix}";
            var exists = await db.InventoryProducts.AsNoTracking()
                .AnyAsync(p => p.ProductCode == candidate, cancellationToken);
            if (!exists)
                return candidate;
        }

        return $"PRD-{utcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-{RandomNumberGenerator.GetString(CodeAlphabet, 6)}";
    }

    private static async Task<string> GenerateUniqueTransactionCodeAsync(
        ApplicationDbContext db,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var suffix = RandomNumberGenerator.GetString(CodeAlphabet, 5);
            var candidate = $"TXN-{utcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-{suffix}";
            var exists = await db.InventoryTransactions.AsNoTracking()
                .AnyAsync(t => t.TransactionCode == candidate, cancellationToken);
            if (!exists)
                return candidate;
        }

        return $"TXN-{utcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-{RandomNumberGenerator.GetString(CodeAlphabet, 7)}";
    }

    private static string? ValidateTransactionDate(DateOnly date, DateTime nowUtc)
    {
        if (date == default)
            return "Enter a valid transaction date.";
        if (date < MinTransactionDate)
            return $"Transaction date cannot be earlier than {MinTransactionDate:yyyy-MM-dd}.";

        var utcToday = DateOnly.FromDateTime(nowUtc);
        var localToday = DateOnly.FromDateTime(nowUtc.ToLocalTime());
        var maxAllowed = utcToday > localToday ? utcToday : localToday;
        if (date > maxAllowed)
            return "Transaction date cannot be in the future.";

        return null;
    }

    private static string? NormalizeOptionalKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return value.Trim().ToUpperInvariant();
    }

    private static string? NormalizeIdempotencyKey(string? value)
    {
        var clean = AuditService.Clean(value, 64);
        return string.IsNullOrWhiteSpace(clean) ? null : clean;
    }

    private static string CleanSearchTerm(string raw)
    {
        var trimmed = raw.Trim();
        return trimmed.Length <= 100 ? trimmed : trimmed[..100];
    }

    private static async Task<List<InventoryProductListItem>> MaterializeProductsAsync(
        IQueryable<InventoryProduct> source,
        CancellationToken cancellationToken)
    {
        var rows = await source.Select(p => new
        {
            p.ProductId,
            p.ProductCode,
            p.ProductName,
            p.CategoryId,
            CategoryName = p.Category.Name,
            p.Brand,
            p.Model,
            p.Description,
            p.SerialNumber,
            p.Quantity,
            p.Unit,
            p.MinimumStockLevel,
            p.Location,
            p.IsArchived,
            p.ArchivedAtUtc,
            ArchivedByName = p.ArchivedByUser != null ? p.ArchivedByUser.DisplayName : null,
            p.CreatedAtUtc,
            CreatedByName = p.CreatedByUser.DisplayName,
            p.UpdatedAtUtc,
            LastUpdatedByName = p.LastUpdatedByUser.DisplayName,
            TransactionCount = p.Transactions.Count(),
            p.RowVersion
        }).ToListAsync(cancellationToken);

        return rows.Select(p => new InventoryProductListItem
        {
            ProductId = p.ProductId,
            ProductCode = p.ProductCode,
            ProductName = p.ProductName,
            CategoryId = p.CategoryId,
            CategoryName = p.CategoryName,
            Brand = p.Brand,
            Model = p.Model,
            Description = p.Description,
            SerialNumber = p.SerialNumber,
            Quantity = p.Quantity,
            Unit = p.Unit,
            MinimumStockLevel = p.MinimumStockLevel,
            Location = p.Location,
            IsArchived = p.IsArchived,
            ArchivedAtUtc = p.ArchivedAtUtc,
            ArchivedByName = p.ArchivedByName,
            CreatedAtUtc = p.CreatedAtUtc,
            CreatedByName = p.CreatedByName,
            UpdatedAtUtc = p.UpdatedAtUtc,
            LastUpdatedByName = p.LastUpdatedByName,
            TransactionCount = p.TransactionCount,
            RowVersionBase64 = p.RowVersion is { Length: > 0 } ? Convert.ToBase64String(p.RowVersion) : ""
        }).ToList();
    }

    private static IQueryable<InventoryTransactionItem> ProjectTransactions(IQueryable<InventoryTransaction> source)
    {
        return source.Select(t => new InventoryTransactionItem
        {
            TransactionId = t.TransactionId,
            TransactionCode = t.TransactionCode,
            ProductId = t.ProductId,
            ProductCodeSnapshot = t.ProductCodeSnapshot,
            ProductNameSnapshot = t.ProductNameSnapshot,
            CategoryNameSnapshot = t.CategoryNameSnapshot,
            UnitSnapshot = t.UnitSnapshot,
            ProductIsArchived = t.Product.IsArchived,
            TransactionType = t.TransactionType,
            Quantity = t.Quantity,
            QuantityBefore = t.QuantityBefore,
            QuantityAfter = t.QuantityAfter,
            TransactionDate = t.TransactionDate,
            ReferenceNumber = t.ReferenceNumber,
            RecipientOrDepartment = t.RecipientOrDepartment,
            Reason = t.Reason,
            Remarks = t.Remarks,
            ProcessedByUserId = t.ProcessedByUserId,
            ProcessedByName = t.ProcessedByNameSnapshot,
            IsReversal = t.IsReversal,
            ReversedTransactionId = t.ReversedTransactionId,
            ReversedTransactionCode = t.ReversedTransaction != null ? t.ReversedTransaction.TransactionCode : null,
            ReversalTransactionId = t.ReversalTransaction != null ? t.ReversalTransaction.TransactionId : null,
            ReversalTransactionCode = t.ReversalTransaction != null ? t.ReversalTransaction.TransactionCode : null,
            RecordedAtUtc = t.RecordedAtUtc
        });
    }

    private async Task TryWriteAuditAsync(AuditWrite write, CancellationToken cancellationToken)
    {
        try
        {
            await _audit.WriteAsync(write, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Inventory audit write failed for event {EventType}.", write.EventType);
        }
    }

    private static SqlException? FindSqlException(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlEx)
                return sqlEx;
        }
        return null;
    }

    private static bool IsUniqueConstraintOn(DbUpdateException ex, string fragment)
    {
        var sqlEx = FindSqlException(ex);
        return sqlEx is { Number: 2601 or 2627 }
            && sqlEx.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase);
    }

    private string MapDatabaseError(DbUpdateException ex, string fallback)
    {
        var sqlEx = FindSqlException(ex);
        if (sqlEx is not null)
        {
            if (sqlEx.Number is 2601 or 2627)
            {
                if (sqlEx.Message.Contains("IdempotencyKey", StringComparison.OrdinalIgnoreCase))
                    return "This transaction was already submitted. No duplicate stock movement was recorded.";
                if (sqlEx.Message.Contains("NormalizedSerialNumber", StringComparison.OrdinalIgnoreCase))
                    return "That serial number is already registered to another product.";
                if (sqlEx.Message.Contains("ProductCode", StringComparison.OrdinalIgnoreCase))
                    return "That Product ID is already registered. Try again.";
                if (sqlEx.Message.Contains("ReversedTransactionId", StringComparison.OrdinalIgnoreCase))
                    return "This transaction has already been reversed.";
                if (sqlEx.Message.Contains("NormalizedName", StringComparison.OrdinalIgnoreCase))
                    return "That category name already exists. Select it from the list instead.";
                if (sqlEx.Message.Contains("TransactionCode", StringComparison.OrdinalIgnoreCase))
                    return "A transaction identifier conflict occurred. Please submit again.";
            }

            if (sqlEx.Number == 547)
            {
                if (sqlEx.Message.Contains("CK_InventoryProducts_Quantity", StringComparison.OrdinalIgnoreCase)
                    || sqlEx.Message.Contains("CK_InventoryTransactions_QtyAfter", StringComparison.OrdinalIgnoreCase))
                    return "Stock quantity cannot become negative.";
                return "One or more referenced records or values are invalid. Check your entries and try again.";
            }
        }

        _logger.LogError(ex, "Database error during inventory operation.");
        return fallback + " Please try again.";
    }
}
