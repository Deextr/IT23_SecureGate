namespace SecureGate1.Models;

public class MfaResetRequest
{
    public long MfaResetRequestId { get; set; }
    public string TargetUserId { get; set; } = "";
    public string RequesterUserId { get; set; } = "";
    public string RequestType { get; set; } = AssistanceRequestTypes.OfficerRecovery;
    public string VerificationMethod { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Status { get; set; } = ResetRequestStatuses.Pending;
    public string? ReviewerUserId { get; set; }
    public string? DecisionNotes { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public ApplicationUser TargetUser { get; set; } = null!;
    public ApplicationUser RequesterUser { get; set; } = null!;
}

public static class AssistanceRequestTypes
{
    public const string OfficerRecovery = "OfficerRecovery";
    public const string MfaProblem = "MfaProblem";
    public const string LostAuthenticator = "LostAuthenticator";
    public const string AccountRecovery = "AccountRecovery";
    public const string PasswordReset = "PasswordReset";

    public static readonly IReadOnlyList<string> EmployeeOptions =
    [
        MfaProblem,
        LostAuthenticator,
        AccountRecovery,
        PasswordReset
    ];

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        OfficerRecovery, MfaProblem, LostAuthenticator, AccountRecovery, PasswordReset
    };

    public static string Label(string requestType) => requestType switch
    {
        MfaProblem => "MFA authentication problem",
        LostAuthenticator => "Lost or replaced authenticator device",
        AccountRecovery => "Account recovery assistance",
        PasswordReset => "Password reset assistance",
        OfficerRecovery => "Administrator / officer recovery",
        _ => requestType
    };
}
