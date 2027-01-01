namespace ScholarPay.Reconciliation.Api.Models;

public sealed record ReadinessResponse(string Status, string Service, string Dependencies);
