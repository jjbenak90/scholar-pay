namespace ScholarPay.Billing.Api.Hubs.Abstractions;

public interface IPaymentStatusClient
{
	Task PaymentStatusChanged(PaymentStatusUpdate update);
}
