# ReXL bridge

CSCMasterPro does the CSC work; ReXL keeps the accounts. The bridge posts three kinds
of records to ReXL. All three go through one interface:

```csharp
public interface IRexlBridge
{
    Task<OperationResult<string>> UpsertPartyAsync(RexlParty party, CancellationToken ct);
    Task<OperationResult<string>> PostSalesInvoiceAsync(RexlSalesInvoice invoice, CancellationToken ct);
    Task<OperationResult<string>> PostGovtFeeExpenseAsync(RexlExpense expense, CancellationToken ct);
}
```

## When each one is sent

| Event in CSCMasterPro | Sent to ReXL |
|---|---|
| Customer saved (new or mobile/name changed) | Party upsert, matched by mobile number |
| Job reaches **Submitted** with fees set | Sales invoice: line 1 service charge, line 2 govt fee (pass-through) |
| Govt fee paid on the portal (operator enters amount + reference) | Expense/purchase against the portal vendor (e.g. "NSDL", "TNeGA") |

## Outbox

Every send is first written to a `RexlOutbox` row (type, payload JSON, status,
attempts, last error, ReXL id once sent). A background worker sends pending rows and
retries with back-off. So a job can be finished while the ReXL server is down, and
nothing is posted twice (each row carries a stable idempotency key: the job id or
customer id).

The job screen shows the ReXL status: Pending / Sent (ReXL invoice no.) / Failed (error).

## ReXL side - to agree with the ReXL session

ReXL is offline-first: writes go through `POST /api/sync/push` from an activated
device (`/api/devices/activate`), and there are generic `/api/entities/{table}`
endpoints. Open points:

1. Does CSCMasterPro register as a ReXL **device** and push sync rows, or does ReXL add
   a small **integration API** (`/api/integrations/csc/...`) that takes the three
   records above and creates them with ReXL's own rules? The integration API is
   preferred: ReXL keeps its document numbering, tax and validation in one place.
2. Which ReXL branch / cash counter the CSC shop maps to.
3. Item codes in ReXL for each CSC service type (service charge item, govt fee item).
4. Whether the govt fee is an income pass-through line or kept out of the invoice.

Until these are settled, `RexlBridge` is an adapter with a fake implementation for
development (`Rexl:Mode = Fake` in settings).
