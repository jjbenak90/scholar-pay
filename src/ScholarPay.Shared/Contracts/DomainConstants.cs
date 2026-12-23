namespace ScholarPay.Shared.Contracts;

public static class CurrencyCodes
{
	public const string Usd = "USD";
}

public static class HeaderNames
{
	public const string IdempotencyKey = "Idempotency-Key";
	public const string WebhookSignature = "X-ScholarPay-Signature";
}

public static class IdPrefixes
{
	public const string Institution = "INST-";
	public const string Plan = "PLAN-";
	public const string Enrollment = "ENR-";
	public const string Payment = "PAY-";
	public const string Exception = "EXC-";
	public const string GatewayTransaction = "GW-";
	public const string Webhook = "WHK-";
	public const string Audit = "AUD-";
}

public static class PaymentStatuses
{
	public const string Pending = "Pending";
	public const string Processing = "Processing";
	public const string Settled = "Settled";
	public const string Failed = "Failed";
}

public static class ExceptionTypes
{
	public const string MissingSettlement = "MISSING_SETTLEMENT";
	public const string DuplicateCharge = "DUPLICATE_CHARGE";
	public const string AmountMismatch = "AMOUNT_MISMATCH";
	public const string OrphanSettlement = "ORPHAN_SETTLEMENT";
	public const string DlqFailure = "DLQ_FAILURE";
}
