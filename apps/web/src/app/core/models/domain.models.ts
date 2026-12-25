export type UserRole = 'Family' | 'Admin';

export type InstitutionType = 'K12' | 'HigherEd';

export type PaymentMethodType = 'Card' | 'ACH';

export type InstallmentStatus =
	'Upcoming' | 'Due' | 'Processing' | 'Paid' | 'Failed';

export type PaymentStatus = 'Pending' | 'Processing' | 'Settled' | 'Failed';

export type ReconciliationExceptionType =
	| 'MISSING_SETTLEMENT'
	| 'DUPLICATE_CHARGE'
	| 'AMOUNT_MISMATCH'
	| 'ORPHAN_SETTLEMENT'
	| 'DLQ_FAILURE';

export type ReconciliationExceptionSeverity = 'Critical' | 'High' | 'Medium';

export type ReconciliationExceptionStatus =
	'Open' | 'Replayed' | 'Resolved' | 'Dismissed';

export type AuditAction =
	| 'EXCEPTION_RAISED'
	| 'EXCEPTION_REPLAYED'
	| 'EXCEPTION_RESOLVED'
	| 'EXCEPTION_DISMISSED'
	| 'RECONCILIATION_SWEEP_RUN'
	| 'CHAOS_CONFIG_UPDATED';

export interface DemoTokenRequest {
	readonly role: UserRole;
}

export interface DemoTokenResponse {
	readonly token: string;
	readonly role: UserRole;
	readonly userId: string;
	readonly displayName: string;
	readonly email: string;
}

export interface Institution {
	readonly id: string;
	readonly name: string;
	readonly institutionType: InstitutionType;
	readonly termLabel: string;
}

export interface PaymentPlanTemplate {
	readonly id: string;
	readonly institutionId: string;
	readonly name: string;
	readonly description: string;
	readonly totalTuitionCents: number;
	readonly enrollmentFeeCents: number;
	readonly installmentCount: number;
	readonly currency: string;
	readonly allowAutopay: boolean;
	readonly createdAtUtc: string;
}

export interface CreatePlanTemplateRequest {
	readonly institutionId: string;
	readonly name: string;
	readonly description: string;
	readonly totalTuitionCents: number;
	readonly enrollmentFeeCents: number;
	readonly installmentCount: number;
	readonly allowAutopay: boolean;
}

export interface Installment {
	readonly installmentNumber: number;
	readonly dueDateUtc: string;
	readonly amountCents: number;
	readonly status: InstallmentStatus;
	readonly paymentId?: string | null;
	readonly paidAtUtc?: string | null;
}

export interface TokenizedPaymentMethod {
	readonly id: string;
	readonly payerId: string;
	readonly methodType: PaymentMethodType;
	readonly brand: string;
	readonly token: string;
	readonly last4: string;
	readonly isDefault: boolean;
	readonly addedAtUtc: string;
}

export interface CreatePaymentMethodRequest {
	readonly methodType: PaymentMethodType;
	readonly brand: string;
	readonly token: string;
	readonly last4: string;
	readonly isDefault: boolean;
}

export interface StudentEnrollment {
	readonly id: string;
	readonly institutionId: string;
	readonly planTemplateId: string;
	readonly studentName: string;
	readonly payerId: string;
	readonly payerName: string;
	readonly payerEmail: string;
	readonly totalAmountCents: number;
	readonly currency: string;
	readonly autopayEnabled: boolean;
	readonly defaultPaymentMethodToken?: string | null;
	readonly installments: readonly Installment[];
	readonly enrolledAtUtc: string;
}

export interface UpdateAutopayRequest {
	readonly autopayEnabled: boolean;
	readonly defaultPaymentMethodToken: string | null;
}

export interface PaymentRecord {
	readonly id: string;
	readonly enrollmentId: string;
	readonly installmentNumber: number;
	readonly institutionId: string;
	readonly payerId: string;
	readonly amountCents: number;
	readonly currency: string;
	readonly paymentMethodToken: string;
	readonly paymentMethodLast4: string;
	readonly idempotencyKey: string;
	readonly status: PaymentStatus;
	readonly traceId: string;
	readonly createdAtUtc: string;
	readonly updatedAtUtc: string;
	readonly gatewayTransactionId?: string | null;
	readonly errorCode?: string | null;
	readonly errorMessage?: string | null;
}

export interface SubmitPaymentRequest {
	readonly enrollmentId: string;
	readonly installmentNumber: number;
	readonly paymentMethodToken: string;
}

export interface SubmitPaymentResponse {
	readonly payment: PaymentRecord;
	readonly replayed: boolean;
}

export interface AutopayBatchResult {
	readonly queuedCount: number;
	readonly skippedCount: number;
	readonly paymentIds: readonly string[];
}

export interface PaymentStatusUpdate {
	readonly paymentId: string;
	readonly enrollmentId: string;
	readonly installmentNumber: number;
	readonly status: PaymentStatus;
	readonly updatedAtUtc: string;
	readonly gatewayTransactionId?: string | null;
	readonly errorMessage?: string | null;
}

export interface ChaosSettings {
	readonly gatewayFailureRatePercent: number;
	readonly gatewayLatencyMs: number;
	readonly injectDuplicateWebhook: boolean;
	readonly dropSettlementWebhook: boolean;
	readonly amountDriftCents: number;
	readonly updatedAtUtc?: string;
	readonly updatedBy?: string;
}

export interface ReconciliationExceptionRecord {
	readonly id: string;
	readonly deduplicationKey: string;
	readonly exceptionType: ReconciliationExceptionType;
	readonly severity: ReconciliationExceptionSeverity;
	readonly status: ReconciliationExceptionStatus;
	readonly paymentId: string;
	readonly institutionId: string;
	readonly expectedAmountCents?: number | null;
	readonly settledAmountCents?: number | null;
	readonly driftAmountCents?: number | null;
	readonly currency: string;
	readonly gatewayTransactionId?: string | null;
	readonly webhookIds: readonly string[];
	readonly summary: string;
	readonly internalSnapshotJson?: string | null;
	readonly gatewaySnapshotJson?: string | null;
	readonly traceId: string;
	readonly raisedAtUtc: string;
	readonly resolvedAtUtc?: string | null;
	readonly resolvedBy?: string | null;
	readonly resolutionReasonCode?: string | null;
	readonly resolutionNotes?: string | null;
}

export interface ReconciliationSummary {
	readonly totalLedgerEntries: number;
	readonly totalGatewaySettlements: number;
	readonly matchedCount: number;
	readonly openExceptionCount: number;
	readonly resolvedExceptionCount: number;
	readonly totalExpectedCents: number;
	readonly totalSettledCents: number;
	readonly netDriftCents: number;
	readonly openByType: Readonly<Record<ReconciliationExceptionType, number>>;
}

export interface ReconciliationSweepRequest {
	readonly gracePeriodSeconds?: number | null;
}

export interface ReconciliationSweepResponse {
	readonly newlyRaisedCount: number;
	readonly autoResolvedCount: number;
	readonly summary: ReconciliationSummary;
}

export interface TriageActionRequest {
	readonly reasonCode: string;
	readonly notes?: string | null;
}

export interface AuditEntry {
	readonly id: string;
	readonly actor: string;
	readonly action: AuditAction;
	readonly targetId: string;
	readonly paymentId?: string | null;
	readonly reasonCode: string;
	readonly notes?: string | null;
	readonly traceId: string;
	readonly occurredAtUtc: string;
}

export interface ApiProblemDetails {
	readonly title?: string;
	readonly detail?: string;
	readonly status?: number;
	readonly error?: string;
	readonly traceId?: string;
}
