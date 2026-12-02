namespace SkyBattle3D.Api.Models;

public sealed record PaymentPack(string Id, string Name, int AmountVnd, int Diamonds, int BonusDiamonds, bool Enabled = true);
public sealed record PaymentPayee(string BankBin, string BankName, string AccountNumber, string AccountName);
public sealed record PaymentConfiguration(bool Enabled, int Revision, PaymentPayee Payee, PaymentPack[] Packs);
public sealed record PaymentCatalog(bool Available, PaymentPayee? Payee, PaymentPack[] Packs);
public sealed record CreatePaymentRequest(string PackId, string IdempotencyKey);
public sealed record PaymentMessageRequest(string Text, string IdempotencyKey);
public sealed record PaymentReviewRequest(string Decision, int AmountVnd, string BankReference, string Reason,
    string Password, string? TotpCode);
public sealed record PaymentSnapshot(string OrderId, string PlayerId, string Callsign, PaymentPack Pack,
    PaymentPayee Payee, string TransferCode, string CreatedAtUtc, string ExpiresAtUtc, string? EmailCiphertext);
public sealed record PaymentMessage(string Id, string Role, string Text, string CreatedAtUtc);
public sealed record PaymentOrder(PaymentSnapshot Details, string Status, string? ReportedAtUtc,
    string? ApprovedAtUtc, string? ReceiptId, string? LedgerTransactionId, string? BankReference,
    string? ReviewedBy, string? ReviewReason, int UnreadMessages, string EmailStatus, int EmailAttempts,
    string? EmailSentAtUtc, bool SupportSuggested, string? SupportAvailableAtUtc);
public sealed record PaymentThread(PaymentOrder Order, IReadOnlyList<PaymentMessage> Messages);
public sealed record PaymentConfigurationRequest(PaymentConfiguration Configuration, string Password, string? TotpCode);
public sealed record PaymentMailWork(string OrderId, string Lease, PaymentOrder Order, string Recipient);
public sealed record PaymentMfaRequest(string Password, string? Code);
public sealed record PaymentSecurityStatus(bool MfaEnabled, bool MfaRequired, bool EmailConfigured);
public sealed class PaymentFailure(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
