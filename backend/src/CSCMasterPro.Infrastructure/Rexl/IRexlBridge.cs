using CSCMasterPro.Domain.Common;

namespace CSCMasterPro.Infrastructure.Rexl;

/// The only way CSCMasterPro talks to ReXL. Called by the outbox worker, never
/// directly by a service (docs/rexl-bridge.md). The real implementation waits for
/// the contract agreed with the ReXL side; development uses <see cref="FakeRexlBridge"/>.
public interface IRexlBridge
{
    Task<OperationResult<string>> UpsertPartyAsync(RexlParty party, CancellationToken ct);
    Task<OperationResult<string>> PostSalesInvoiceAsync(RexlSalesInvoice invoice, CancellationToken ct);
    Task<OperationResult<string>> PostGovtFeeExpenseAsync(RexlExpense expense, CancellationToken ct);
}

public record RexlParty(string IdempotencyKey, string Name, string Mobile, string? Address);

public record RexlInvoiceLine(string ItemCode, string Description, decimal Amount);

public record RexlSalesInvoice(
    string IdempotencyKey, string PartyId, DateOnly Date, string Reference, IReadOnlyList<RexlInvoiceLine> Lines);

public record RexlExpense(
    string IdempotencyKey, string VendorName, DateOnly Date, decimal Amount, string Reference, string Note);

public class FakeRexlBridge : IRexlBridge
{
    public Task<OperationResult<string>> UpsertPartyAsync(RexlParty party, CancellationToken ct) =>
        Task.FromResult(OperationResult<string>.Success($"fake-party-{party.IdempotencyKey}"));

    public Task<OperationResult<string>> PostSalesInvoiceAsync(RexlSalesInvoice invoice, CancellationToken ct) =>
        Task.FromResult(OperationResult<string>.Success($"fake-inv-{invoice.IdempotencyKey}"));

    public Task<OperationResult<string>> PostGovtFeeExpenseAsync(RexlExpense expense, CancellationToken ct) =>
        Task.FromResult(OperationResult<string>.Success($"fake-exp-{expense.IdempotencyKey}"));
}
