using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SecureGate1.Models;

namespace SecureGate1.Data;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    public DbSet<UserMfaSetting> UserMfaSettings => Set<UserMfaSetting>();
    public DbSet<UserRecoveryCode> UserRecoveryCodes => Set<UserRecoveryCode>();
    public DbSet<AuthenticationAuditLog> AuthenticationAuditLogs => Set<AuthenticationAuditLog>();
    public DbSet<SecurityAlert> SecurityAlerts => Set<SecurityAlert>();
    public DbSet<InvestigationRecord> InvestigationRecords => Set<InvestigationRecord>();
    public DbSet<SecuritySettings> SecuritySettings => Set<SecuritySettings>();
    public DbSet<MfaResetRequest> MfaResetRequests => Set<MfaResetRequest>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<SecurityIncident> SecurityIncidents => Set<SecurityIncident>();
    public DbSet<SecurityIncidentHistory> SecurityIncidentHistories => Set<SecurityIncidentHistory>();
    public DbSet<SecurityNotification> SecurityNotifications => Set<SecurityNotification>();
    public DbSet<InventoryCategory> InventoryCategories => Set<InventoryCategory>();
    public DbSet<InventoryProduct> InventoryProducts => Set<InventoryProduct>();
    public DbSet<InventoryTransaction> InventoryTransactions => Set<InventoryTransaction>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(u => u.DisplayName).HasMaxLength(100).IsRequired();
            entity.Property(u => u.ProfilePhotoPath).HasMaxLength(260);
            entity.Property(u => u.CreatedById).HasMaxLength(450);
            entity.Property(u => u.CreatedAtUtc).HasColumnType("datetime2");
            entity.Property(u => u.DeactivatedAtUtc).HasColumnType("datetime2");
            entity.Property(u => u.LastSignInAtUtc).HasColumnType("datetime2");
        });

        builder.Entity<UserMfaSetting>(entity =>
        {
            entity.HasKey(e => e.UserId);
            entity.Property(e => e.UserId).HasMaxLength(450);
            entity.Property(e => e.ProtectedSecret).HasMaxLength(1000);
            entity.Property(e => e.EnrolledAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.LastVerifiedAtUtc).HasColumnType("datetime2");
            entity.HasOne(e => e.User)
                .WithOne()
                .HasForeignKey<UserMfaSetting>(e => e.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<UserRecoveryCode>(entity =>
        {
            entity.HasKey(e => e.RecoveryCodeId);
            entity.Property(e => e.UserId).HasMaxLength(450);
            entity.Property(e => e.Salt).HasMaxLength(16).IsRequired();
            entity.Property(e => e.CodeHash).HasMaxLength(32).IsRequired();
            entity.Property(e => e.CreatedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.UsedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.RevokedAtUtc).HasColumnType("datetime2");
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => new { e.UserId, e.UsedAtUtc, e.RevokedAtUtc });
        });

        builder.Entity<AuthenticationAuditLog>(entity =>
        {
            entity.HasKey(e => e.EventId);
            entity.Property(e => e.EventId).UseIdentityColumn();
            entity.Property(e => e.OccurredAtUtc).HasColumnType("datetime2").IsRequired();
            entity.Property(e => e.EventType).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Outcome).HasMaxLength(20).IsRequired();
            entity.Property(e => e.Severity).HasMaxLength(20).IsRequired();
            entity.Property(e => e.ActorUserId).HasMaxLength(450);
            entity.Property(e => e.TargetUserId).HasMaxLength(450);
            entity.Property(e => e.SubjectIdentifier).HasMaxLength(50);
            entity.Property(e => e.IpAddress).HasMaxLength(45);
            entity.Property(e => e.UserAgent).HasMaxLength(512);
            entity.Property(e => e.CorrelationId).HasMaxLength(64);
            entity.Property(e => e.Details).HasMaxLength(1000);
            entity.HasIndex(e => e.OccurredAtUtc);
            entity.HasIndex(e => e.EventType);
            entity.HasIndex(e => e.Outcome);
            entity.HasIndex(e => e.ActorUserId);
            entity.HasIndex(e => e.TargetUserId);
            entity.ToTable(t => t.HasTrigger("TR_AuthenticationAuditLogs_AppendOnly"));
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(e => e.ActorUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(e => e.TargetUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<SecurityAlert>(entity =>
        {
            entity.HasKey(e => e.AlertId);
            entity.Property(e => e.RuleKey).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Title).HasMaxLength(200).IsRequired();
            entity.Property(e => e.Severity).HasMaxLength(20).IsRequired();
            entity.Property(e => e.Status).HasMaxLength(20).IsRequired();
            entity.Property(e => e.TargetUserId).HasMaxLength(450);
            entity.Property(e => e.SourceIp).HasMaxLength(45);
            entity.Property(e => e.AcknowledgedById).HasMaxLength(450);
            entity.Property(e => e.ResolvedById).HasMaxLength(450);
            entity.Property(e => e.ResponsibleOfficerId).HasMaxLength(450);
            entity.Property(e => e.CreatedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.AcknowledgedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.ResolvedAtUtc).HasColumnType("datetime2");
            entity.ToTable(t =>
            {
                t.HasCheckConstraint("CK_SecurityAlerts_Severity", "[Severity] IN ('Low','Medium','High','Critical')");
                t.HasCheckConstraint("CK_SecurityAlerts_Status", "[Status] IN ('Open','Acknowledged','Resolved')");
            });
            entity.HasIndex(e => new { e.RuleKey, e.RelatedEventId })
                .IsUnique()
                .HasFilter("[RelatedEventId] IS NOT NULL");
            entity.HasIndex(e => new { e.Status, e.CreatedAtUtc });
            entity.HasOne(e => e.RelatedEvent)
                .WithMany()
                .HasForeignKey(e => e.RelatedEventId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<InvestigationRecord>(entity =>
        {
            entity.HasKey(e => e.InvestigationId);
            entity.Property(e => e.AssignedOfficerId).HasMaxLength(450).IsRequired();
            entity.Property(e => e.Status).HasMaxLength(20).IsRequired();
            entity.Property(e => e.Notes).HasMaxLength(2000).IsRequired();
            entity.Property(e => e.CreatedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.UpdatedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.ClosedAtUtc).HasColumnType("datetime2");
            entity.HasIndex(e => e.AlertId).IsUnique();
            entity.ToTable(t => t.HasCheckConstraint(
                "CK_InvestigationRecords_Status",
                "[Status] IN ('Open','InProgress','Closed')"));
            entity.HasOne(e => e.Alert)
                .WithOne(a => a.Investigation)
                .HasForeignKey<InvestigationRecord>(e => e.AlertId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(e => e.AssignedOfficerId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<SecuritySettings>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.UpdatedById).HasMaxLength(450);
            entity.Property(e => e.UpdatedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.RowVersion).IsRowVersion();
            entity.ToTable(t =>
            {
                t.HasCheckConstraint("CK_SecuritySettings_Singleton", "[Id] = 1");
                t.HasCheckConstraint("CK_SecuritySettings_LockoutAttempts", "[LockoutFailedAttempts] BETWEEN 3 AND 20");
                t.HasCheckConstraint("CK_SecuritySettings_LockoutMinutes", "[LockoutMinutes] BETWEEN 1 AND 1440");
                t.HasCheckConstraint("CK_SecuritySettings_TotpLimit", "[TotpFailureLimit] BETWEEN 3 AND 20");
                t.HasCheckConstraint("CK_SecuritySettings_TotpWindow", "[TotpFailureWindowMinutes] BETWEEN 1 AND 60");
                t.HasCheckConstraint("CK_SecuritySettings_TotpCooldown", "[TotpCooldownMinutes] BETWEEN 1 AND 1440");
                t.HasCheckConstraint("CK_SecuritySettings_RecoveryLimit", "[RecoveryFailureLimit] BETWEEN 3 AND 20");
                t.HasCheckConstraint("CK_SecuritySettings_RecoveryWindow", "[RecoveryFailureWindowMinutes] BETWEEN 1 AND 60");
                t.HasCheckConstraint("CK_SecuritySettings_RecoveryCooldown", "[RecoveryCooldownMinutes] BETWEEN 1 AND 1440");
                t.HasCheckConstraint("CK_SecuritySettings_StepUp", "[StepUpMinutes] BETWEEN 1 AND 30");
                t.HasCheckConstraint("CK_SecuritySettings_Retention", "[AuditRetentionDays] BETWEEN 365 AND 3650");
            });
            entity.HasData(new SecuritySettings
            {
                Id = 1,
                LockoutFailedAttempts = 5,
                LockoutMinutes = 15,
                TotpFailureLimit = 5,
                TotpFailureWindowMinutes = 5,
                TotpCooldownMinutes = 15,
                RecoveryFailureLimit = 5,
                RecoveryFailureWindowMinutes = 15,
                RecoveryCooldownMinutes = 15,
                StepUpMinutes = 5,
                AuditRetentionDays = 365,
                UpdatedAtUtc = new DateTime(2026, 11, 11, 0, 0, 0, DateTimeKind.Utc)
            });
        });

        builder.Entity<MfaResetRequest>(entity =>
        {
            entity.HasKey(e => e.MfaResetRequestId);
            entity.Property(e => e.TargetUserId).HasMaxLength(450).IsRequired();
            entity.Property(e => e.RequesterUserId).HasMaxLength(450).IsRequired();
            entity.Property(e => e.RequestType).HasMaxLength(40).IsRequired().HasDefaultValue(AssistanceRequestTypes.OfficerRecovery);
            entity.Property(e => e.VerificationMethod).HasMaxLength(40).IsRequired();
            entity.Property(e => e.Notes).HasMaxLength(2000).IsRequired();
            entity.Property(e => e.Status).HasMaxLength(20).IsRequired();
            entity.Property(e => e.ReviewerUserId).HasMaxLength(450);
            entity.Property(e => e.DecisionNotes).HasMaxLength(2000);
            entity.Property(e => e.CreatedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.ReviewedAtUtc).HasColumnType("datetime2");
            entity.ToTable(t =>
            {
                t.HasCheckConstraint(
                    "CK_MfaResetRequests_Status",
                    "[Status] IN ('Pending','Approved','Rejected')");
                t.HasCheckConstraint(
                    "CK_MfaResetRequests_Method",
                    "[VerificationMethod] IN ('InPerson','OrganizationRecord','ManagerConfirmation','SelfServiceRequest')");
                t.HasCheckConstraint(
                    "CK_MfaResetRequests_RequestType",
                    "[RequestType] IN ('OfficerRecovery','MfaProblem','LostAuthenticator','AccountRecovery','PasswordReset')");
            });
            entity.HasIndex(e => e.TargetUserId)
                .IsUnique()
                .HasFilter("[Status] = 'Pending'");
            entity.HasOne(e => e.TargetUser)
                .WithMany()
                .HasForeignKey(e => e.TargetUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.RequesterUser)
                .WithMany()
                .HasForeignKey(e => e.RequesterUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(e => e.ReviewerUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<UserSession>(entity =>
        {
            entity.HasKey(e => e.SessionId);
            entity.Property(e => e.SessionId).HasMaxLength(64);
            entity.Property(e => e.UserId).HasMaxLength(450).IsRequired();
            entity.Property(e => e.IpAddress).HasMaxLength(45);
            entity.Property(e => e.UserAgent).HasMaxLength(512);
            entity.Property(e => e.DeviceName).HasMaxLength(100).IsRequired();
            entity.Property(e => e.BrowserName).HasMaxLength(100).IsRequired();
            entity.Property(e => e.DeviceFingerprint).HasMaxLength(128).IsRequired();
            entity.Property(e => e.CreatedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.LastActivityAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.ExpiresAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.RevokedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.RevokedByUserId).HasMaxLength(450);
            entity.Property(e => e.RevocationReason).HasMaxLength(200);
            entity.HasIndex(e => new { e.UserId, e.IsRevoked, e.ExpiresAtUtc });
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<SecurityIncident>(entity =>
        {
            entity.HasKey(e => e.IncidentId);
            entity.Property(e => e.IncidentId).UseIdentityColumn();
            entity.Property(e => e.IncidentCode).HasMaxLength(24).IsRequired();
            entity.Property(e => e.EmployeeId).HasMaxLength(450).IsRequired();
            entity.Property(e => e.Category).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(2000).IsRequired();
            entity.Property(e => e.ActivityOccurredAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.Status).HasMaxLength(40).IsRequired();
            entity.Property(e => e.AssignedOfficerId).HasMaxLength(450);
            entity.Property(e => e.EscalatedByOfficerId).HasMaxLength(450);
            entity.Property(e => e.ResponsibleRole).HasMaxLength(40).IsRequired();
            entity.Property(e => e.AssessmentOutcome).HasMaxLength(64).IsRequired();
            entity.Property(e => e.InvestigationNotes).HasMaxLength(2000);
            entity.Property(e => e.ResolutionRemarks).HasMaxLength(2000);
            entity.Property(e => e.RequiredEmployeeAction).HasMaxLength(500);
            entity.Property(e => e.AdminDecisionNotes).HasMaxLength(2000);
            entity.Property(e => e.AdminActionSummary).HasMaxLength(200);
            entity.Property(e => e.CreatedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.UpdatedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.EscalatedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.ResolvedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.LastUpdatedById).HasMaxLength(450);
            entity.HasIndex(e => e.IncidentCode).IsUnique();
            entity.HasIndex(e => new { e.EmployeeId, e.CreatedAtUtc });
            entity.HasIndex(e => new { e.Status, e.UpdatedAtUtc });
            entity.HasIndex(e => e.LinkedAlertId);
            entity.ToTable(t =>
            {
                t.HasCheckConstraint(
                    "CK_SecurityIncidents_Status",
                    "[Status] IN ('PendingInvestigation','UnderInvestigation','Escalated','ActionRequired','Resolved','ClosedFalseAlarm')");
                t.HasCheckConstraint(
                    "CK_SecurityIncidents_Category",
                    "[Category] IN ('UnrecognizedLogin','UnauthorizedAccountAccess','SuspiciousDevice','SuspiciousLoginLocation','OtherSecurityConcern')");
                t.HasCheckConstraint(
                    "CK_SecurityIncidents_Assessment",
                    "[AssessmentOutcome] IN ('None','FalseAlarm','SuspiciousRequiresAction','ConfirmedUnauthorizedAccess')");
            });
            entity.HasOne(e => e.Employee)
                .WithMany()
                .HasForeignKey(e => e.EmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.AssignedOfficer)
                .WithMany()
                .HasForeignKey(e => e.AssignedOfficerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.RelatedAuditEvent)
                .WithMany()
                .HasForeignKey(e => e.RelatedAuditEventId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.LinkedAlert)
                .WithMany()
                .HasForeignKey(e => e.LinkedAlertId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<SecurityIncidentHistory>(entity =>
        {
            entity.HasKey(e => e.HistoryId);
            entity.Property(e => e.HistoryId).UseIdentityColumn();
            entity.Property(e => e.PreviousStatus).HasMaxLength(40);
            entity.Property(e => e.NewStatus).HasMaxLength(40).IsRequired();
            entity.Property(e => e.ActionName).HasMaxLength(100).IsRequired();
            entity.Property(e => e.ChangedByUserId).HasMaxLength(450).IsRequired();
            entity.Property(e => e.ChangedByRole).HasMaxLength(40).IsRequired();
            entity.Property(e => e.Notes).HasMaxLength(2000);
            entity.Property(e => e.OccurredAtUtc).HasColumnType("datetime2");
            entity.HasIndex(e => new { e.IncidentId, e.OccurredAtUtc });
            entity.HasOne(e => e.Incident)
                .WithMany(i => i.History)
                .HasForeignKey(e => e.IncidentId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.ChangedByUser)
                .WithMany()
                .HasForeignKey(e => e.ChangedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<SecurityNotification>(entity =>
        {
            entity.HasKey(e => e.NotificationId);
            entity.Property(e => e.NotificationId).UseIdentityColumn();
            entity.Property(e => e.UserId).HasMaxLength(450).IsRequired();
            entity.Property(e => e.Title).HasMaxLength(200).IsRequired();
            entity.Property(e => e.Message).HasMaxLength(1000).IsRequired();
            entity.Property(e => e.Category).HasMaxLength(40).IsRequired();
            entity.Property(e => e.Severity).HasMaxLength(20).IsRequired();
            entity.Property(e => e.LinkUrl).HasMaxLength(300);
            entity.Property(e => e.ReadAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.CreatedAtUtc).HasColumnType("datetime2");
            entity.HasIndex(e => new { e.UserId, e.IsRead, e.CreatedAtUtc });
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.RelatedIncident)
                .WithMany()
                .HasForeignKey(e => e.RelatedIncidentId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<InventoryCategory>(entity =>
        {
            entity.HasKey(e => e.CategoryId);
            entity.Property(e => e.CategoryId).UseIdentityColumn();
            entity.Property(e => e.Name).HasMaxLength(80).IsRequired();
            entity.Property(e => e.NormalizedName).HasMaxLength(80).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(300);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.CreatedAtUtc).HasColumnType("datetime2");
            entity.HasIndex(e => e.NormalizedName).IsUnique();
            entity.HasIndex(e => new { e.IsActive, e.SortOrder, e.Name });

            var seededAt = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
            entity.HasData(
                new InventoryCategory { CategoryId = 1, Name = "Air Conditioners", NormalizedName = "AIR CONDITIONERS", Description = "Window, split-type, inverter, and portable air conditioning units.", IsActive = true, SortOrder = 1, CreatedAtUtc = seededAt },
                new InventoryCategory { CategoryId = 2, Name = "Refrigerators", NormalizedName = "REFRIGERATORS", Description = "Single-door, two-door, inverter refrigerators, and chillers.", IsActive = true, SortOrder = 2, CreatedAtUtc = seededAt },
                new InventoryCategory { CategoryId = 3, Name = "Washing Machines", NormalizedName = "WASHING MACHINES", Description = "Top-load, front-load, twin-tub washers, and dryers.", IsActive = true, SortOrder = 3, CreatedAtUtc = seededAt },
                new InventoryCategory { CategoryId = 4, Name = "Electric Fans", NormalizedName = "ELECTRIC FANS", Description = "Stand, desk, wall-mounted, industrial, and ceiling fans.", IsActive = true, SortOrder = 4, CreatedAtUtc = seededAt },
                new InventoryCategory { CategoryId = 5, Name = "Television Units", NormalizedName = "TELEVISION UNITS", Description = "LED, OLED, smart TVs, and display monitors for office or display use.", IsActive = true, SortOrder = 5, CreatedAtUtc = seededAt },
                new InventoryCategory { CategoryId = 6, Name = "Microwave Ovens", NormalizedName = "MICROWAVE OVENS", Description = "Solo, grill, and convection microwave oven units.", IsActive = true, SortOrder = 6, CreatedAtUtc = seededAt },
                new InventoryCategory { CategoryId = 7, Name = "Water Dispensers", NormalizedName = "WATER DISPENSERS", Description = "Hot and cold standing or tabletop water dispensers.", IsActive = true, SortOrder = 7, CreatedAtUtc = seededAt },
                new InventoryCategory { CategoryId = 8, Name = "Kitchen Appliances", NormalizedName = "KITCHEN APPLIANCES", Description = "Coffee makers, electric kettles, induction cookers, and similar units.", IsActive = true, SortOrder = 8, CreatedAtUtc = seededAt },
                new InventoryCategory { CategoryId = 9, Name = "Other Appliances", NormalizedName = "OTHER APPLIANCES", Description = "Other company-owned electrical and facility appliances.", IsActive = true, SortOrder = 99, CreatedAtUtc = seededAt }
            );
        });

        builder.Entity<InventoryProduct>(entity =>
        {
            entity.HasKey(e => e.ProductId);
            entity.Property(e => e.ProductId).UseIdentityColumn();
            entity.Property(e => e.ProductCode).HasMaxLength(24).IsRequired();
            entity.Property(e => e.ProductName).HasMaxLength(150).IsRequired();
            entity.Property(e => e.Brand).HasMaxLength(80).IsRequired();
            entity.Property(e => e.Model).HasMaxLength(80).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(1000);
            entity.Property(e => e.SerialNumber).HasMaxLength(80);
            entity.Property(e => e.NormalizedSerialNumber).HasMaxLength(80);
            entity.Property(e => e.Unit).HasMaxLength(30).IsRequired().HasDefaultValue(InventoryUnits.Unit);
            entity.Property(e => e.Location).HasMaxLength(120);
            entity.Property(e => e.ArchivedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.ArchivedByUserId).HasMaxLength(450);
            entity.Property(e => e.CreatedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.CreatedByUserId).HasMaxLength(450).IsRequired();
            entity.Property(e => e.UpdatedAtUtc).HasColumnType("datetime2");
            entity.Property(e => e.LastUpdatedByUserId).HasMaxLength(450).IsRequired();
            entity.Property(e => e.RowVersion).IsRowVersion();

            entity.ToTable(t =>
            {
                t.HasCheckConstraint("CK_InventoryProducts_Quantity", "[Quantity] >= 0");
                t.HasCheckConstraint("CK_InventoryProducts_MinStock", "[MinimumStockLevel] >= 0");
            });

            entity.HasIndex(e => e.ProductCode).IsUnique();
            entity.HasIndex(e => e.NormalizedSerialNumber)
                .IsUnique()
                .HasFilter("[NormalizedSerialNumber] IS NOT NULL");
            entity.HasIndex(e => new { e.IsArchived, e.CategoryId });
            entity.HasIndex(e => new { e.IsArchived, e.Quantity, e.MinimumStockLevel });
            entity.HasIndex(e => e.CreatedAtUtc);

            entity.HasOne(e => e.Category)
                .WithMany(c => c.Products)
                .HasForeignKey(e => e.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.CreatedByUser)
                .WithMany()
                .HasForeignKey(e => e.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.LastUpdatedByUser)
                .WithMany()
                .HasForeignKey(e => e.LastUpdatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ArchivedByUser)
                .WithMany()
                .HasForeignKey(e => e.ArchivedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<InventoryTransaction>(entity =>
        {
            entity.HasKey(e => e.TransactionId);
            entity.Property(e => e.TransactionId).UseIdentityColumn();
            entity.Property(e => e.TransactionCode).HasMaxLength(28).IsRequired();
            entity.Property(e => e.ProductCodeSnapshot).HasMaxLength(24).IsRequired();
            entity.Property(e => e.ProductNameSnapshot).HasMaxLength(150).IsRequired();
            entity.Property(e => e.CategoryNameSnapshot).HasMaxLength(80).IsRequired();
            entity.Property(e => e.UnitSnapshot).HasMaxLength(30).IsRequired();
            entity.Property(e => e.TransactionType).HasMaxLength(20).IsRequired();
            entity.Property(e => e.TransactionDate).HasColumnType("date").IsRequired();
            entity.Property(e => e.ReferenceNumber).HasMaxLength(64);
            entity.Property(e => e.RecipientOrDepartment).HasMaxLength(120);
            entity.Property(e => e.Reason).HasMaxLength(80);
            entity.Property(e => e.Remarks).HasMaxLength(1000);
            entity.Property(e => e.ProcessedByUserId).HasMaxLength(450).IsRequired();
            entity.Property(e => e.ProcessedByNameSnapshot).HasMaxLength(100).IsRequired();
            entity.Property(e => e.IdempotencyKey).HasMaxLength(64).IsRequired();
            entity.Property(e => e.RecordedAtUtc).HasColumnType("datetime2").IsRequired();

            entity.ToTable(t =>
            {
                t.HasTrigger("TR_InventoryTransactions_AppendOnly");
                t.HasCheckConstraint("CK_InventoryTransactions_Type", "[TransactionType] IN ('StockIn','StockOut')");
                t.HasCheckConstraint("CK_InventoryTransactions_Quantity", "[Quantity] > 0");
                t.HasCheckConstraint("CK_InventoryTransactions_QtyBefore", "[QuantityBefore] >= 0");
                t.HasCheckConstraint("CK_InventoryTransactions_QtyAfter", "[QuantityAfter] >= 0");
                t.HasCheckConstraint(
                    "CK_InventoryTransactions_StockMath",
                    "([TransactionType] = 'StockIn' AND [QuantityAfter] = [QuantityBefore] + [Quantity]) OR ([TransactionType] = 'StockOut' AND [QuantityAfter] = [QuantityBefore] - [Quantity])");
                t.HasCheckConstraint(
                    "CK_InventoryTransactions_Reversal",
                    "([IsReversal] = 0 AND [ReversedTransactionId] IS NULL) OR ([IsReversal] = 1 AND [ReversedTransactionId] IS NOT NULL)");
            });

            entity.HasIndex(e => e.TransactionCode).IsUnique();
            entity.HasIndex(e => e.IdempotencyKey).IsUnique();
            entity.HasIndex(e => e.ReversedTransactionId)
                .IsUnique()
                .HasFilter("[ReversedTransactionId] IS NOT NULL");
            entity.HasIndex(e => new { e.ProductId, e.RecordedAtUtc });
            entity.HasIndex(e => new { e.TransactionType, e.TransactionDate });
            entity.HasIndex(e => new { e.TransactionDate, e.RecordedAtUtc });
            entity.HasIndex(e => e.ProcessedByUserId);

            entity.HasOne(e => e.Product)
                .WithMany(p => p.Transactions)
                .HasForeignKey(e => e.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ProcessedByUser)
                .WithMany()
                .HasForeignKey(e => e.ProcessedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ReversedTransaction)
                .WithOne(t => t.ReversalTransaction)
                .HasForeignKey<InventoryTransaction>(e => e.ReversedTransactionId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
