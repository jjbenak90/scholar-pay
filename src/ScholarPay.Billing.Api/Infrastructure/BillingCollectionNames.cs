namespace ScholarPay.Billing.Api.Infrastructure;

public static class BillingCollectionNames
{
	public const string Institutions = "institutions";
	public const string PaymentPlans = "payment_plans";
	public const string Enrollments = "enrollments";
	public const string PaymentMethods = "payment_methods";
	public const string Payments = "payments";
	public const string IdempotencyRecords = "idempotency_records";
	public const string OutboxMessages = "outbox_messages";
}
