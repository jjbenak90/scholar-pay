namespace ScholarPay.Billing.Api.Domain;

public static class InstallmentScheduleCalculator
{
	public const int MinInstallmentCount = 1;
	public const int MaxInstallmentCount = 24;
	private const int FirstInstallmentNumber = 1;

	public static IReadOnlyList<Installment> GenerateSchedule(
		long totalAmountCents,
		int installmentCount,
		DateTimeOffset firstDueDateUtc,
		DateTimeOffset asOfUtc)
	{
		if (totalAmountCents <= 0)
		{
			throw new ArgumentOutOfRangeException(
				nameof(totalAmountCents),
				totalAmountCents,
				"Total amount in cents must be greater than zero.");
		}

		if (installmentCount < MinInstallmentCount || installmentCount > MaxInstallmentCount)
		{
			throw new ArgumentOutOfRangeException(
				nameof(installmentCount),
				installmentCount,
				$"Installment count must be between {MinInstallmentCount} and {MaxInstallmentCount}.");
		}

		if (totalAmountCents < installmentCount)
		{
			throw new ArgumentOutOfRangeException(
				nameof(totalAmountCents),
				totalAmountCents,
				"Total amount in cents must be at least the installment count so every installment is at least 1 cent.");
		}

		var baseAmountCents = totalAmountCents / installmentCount;
		var remainderCents = totalAmountCents % installmentCount;
		var installments = new List<Installment>(installmentCount);

		for (var index = 0; index < installmentCount; index++)
		{
			var installmentNumber = index + FirstInstallmentNumber;
			var amountCents = index < remainderCents
				? baseAmountCents + 1
				: baseAmountCents;
			var dueDateUtc = firstDueDateUtc.AddMonths(index);
			var status = ResolveInitialStatus(dueDateUtc, asOfUtc);

			installments.Add(new Installment(
				InstallmentNumber: installmentNumber,
				DueDateUtc: dueDateUtc,
				AmountCents: amountCents,
				Status: status));
		}

		return installments;
	}

	private static string ResolveInitialStatus(DateTimeOffset dueDateUtc, DateTimeOffset asOfUtc)
	{
		if (dueDateUtc <= asOfUtc)
		{
			return InstallmentStatuses.Due;
		}

		return InstallmentStatuses.Upcoming;
	}
}
