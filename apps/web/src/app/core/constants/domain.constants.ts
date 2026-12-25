import type { StatusBadgeTone } from '../../primitives';
import type {
	ChaosSettings,
	InstallmentStatus,
	PaymentStatus,
	ReconciliationExceptionSeverity,
	ReconciliationExceptionStatus,
	ReconciliationExceptionType,
} from '../models/domain.models';

export const API_BASE_URLS = {
	BILLING: 'http://localhost:5001',
	RECONCILIATION: 'http://localhost:5002',
	SIGNALR_HUB: 'http://localhost:5001/hubs/payments',
	ASPIRE_DASHBOARD: 'http://localhost:18888',
} as const;

export const IDEMPOTENCY_HEADER = 'Idempotency-Key' as const;
export const IDEMPOTENT_REPLAY_HEADER = 'X-Idempotent-Replay' as const;
export const DEFAULT_CURRENCY = 'USD' as const;
export const DEFAULT_LOCALE = 'en-US' as const;
export const CENTS_PER_DOLLAR = 100 as const;
export const EMPTY_MONEY_PLACEHOLDER = '—' as const;

export const CHAOS_BOUNDS = {
	MIN_FAILURE_RATE_PERCENT: 0,
	MAX_FAILURE_RATE_PERCENT: 100,
	MIN_LATENCY_MS: 0,
	MAX_LATENCY_MS: 15_000,
	MAX_ABS_AMOUNT_DRIFT_CENTS: 100_000,
} as const;

export const DEFAULT_CHAOS_CONFIG: Readonly<ChaosSettings> = {
	gatewayFailureRatePercent: 0,
	gatewayLatencyMs: 0,
	injectDuplicateWebhook: false,
	dropSettlementWebhook: false,
	amountDriftCents: 0,
} as const;

export interface StatusBadgeConfig {
	readonly label: string;
	readonly icon: string;
	readonly tone: StatusBadgeTone;
}

export interface ExceptionBadgeConfig extends StatusBadgeConfig {
	readonly shortDescription: string;
}

export const PAYMENT_STATUS_BADGE_CONFIG: Readonly<
	Record<PaymentStatus, StatusBadgeConfig>
> = {
	Pending: {
		label: 'Pending',
		icon: '○',
		tone: 'neutral',
	},
	Processing: {
		label: 'Processing',
		icon: '◔',
		tone: 'warning',
	},
	Settled: {
		label: 'Settled',
		icon: '✓',
		tone: 'success',
	},
	Failed: {
		label: 'Failed',
		icon: '✕',
		tone: 'danger',
	},
} as const;

export const INSTALLMENT_STATUS_BADGE_CONFIG: Readonly<
	Record<InstallmentStatus, StatusBadgeConfig>
> = {
	Upcoming: {
		label: 'Upcoming',
		icon: '◇',
		tone: 'neutral',
	},
	Due: {
		label: 'Due',
		icon: '●',
		tone: 'info',
	},
	Processing: {
		label: 'Processing',
		icon: '◔',
		tone: 'warning',
	},
	Paid: {
		label: 'Paid',
		icon: '✓',
		tone: 'success',
	},
	Failed: {
		label: 'Failed',
		icon: '✕',
		tone: 'danger',
	},
} as const;

export const EXCEPTION_BADGE_CONFIG: Readonly<
	Record<ReconciliationExceptionType, ExceptionBadgeConfig>
> = {
	MISSING_SETTLEMENT: {
		label: 'Missing Settlement',
		icon: '◷',
		tone: 'warning',
		shortDescription:
			'Internal ledger succeeded, but no gateway settlement arrived.',
	},
	DUPLICATE_CHARGE: {
		label: 'Duplicate Charge',
		icon: '⧉',
		tone: 'danger',
		shortDescription:
			'Multiple distinct gateway settlements recorded for one payment.',
	},
	AMOUNT_MISMATCH: {
		label: 'Amount Mismatch',
		icon: '≠',
		tone: 'warning',
		shortDescription:
			'Gateway settled amount or currency differs from internal ledger.',
	},
	ORPHAN_SETTLEMENT: {
		label: 'Orphan Settlement',
		icon: '?',
		tone: 'accent',
		shortDescription:
			'Gateway settlement has no matching internal payment record.',
	},
	DLQ_FAILURE: {
		label: 'DLQ Failure',
		icon: '⚠',
		tone: 'danger',
		shortDescription:
			'Payment exhausted retries and routed to the RabbitMQ dead-letter queue.',
	},
} as const;

export const EXCEPTION_SEVERITY_BADGE_CONFIG: Readonly<
	Record<ReconciliationExceptionSeverity, StatusBadgeConfig>
> = {
	Critical: {
		label: 'Critical',
		icon: '▲',
		tone: 'danger',
	},
	High: {
		label: 'High',
		icon: '◆',
		tone: 'warning',
	},
	Medium: {
		label: 'Medium',
		icon: '■',
		tone: 'info',
	},
} as const;

export const EXCEPTION_STATUS_BADGE_CONFIG: Readonly<
	Record<ReconciliationExceptionStatus, StatusBadgeConfig>
> = {
	Open: {
		label: 'Open',
		icon: '●',
		tone: 'danger',
	},
	Replayed: {
		label: 'Replayed',
		icon: '↻',
		tone: 'accent',
	},
	Resolved: {
		label: 'Resolved',
		icon: '✓',
		tone: 'success',
	},
	Dismissed: {
		label: 'Dismissed',
		icon: '−',
		tone: 'neutral',
	},
} as const;

export function getPaymentStatusBadge(
	status: PaymentStatus
): StatusBadgeConfig {
	return PAYMENT_STATUS_BADGE_CONFIG[status];
}

export function getInstallmentStatusBadge(
	status: InstallmentStatus
): StatusBadgeConfig {
	return INSTALLMENT_STATUS_BADGE_CONFIG[status];
}

export function getExceptionBadge(
	exceptionType: ReconciliationExceptionType
): ExceptionBadgeConfig {
	return EXCEPTION_BADGE_CONFIG[exceptionType];
}

export function getExceptionSeverityBadge(
	severity: ReconciliationExceptionSeverity
): StatusBadgeConfig {
	return EXCEPTION_SEVERITY_BADGE_CONFIG[severity];
}

export function getExceptionStatusBadge(
	status: ReconciliationExceptionStatus
): StatusBadgeConfig {
	return EXCEPTION_STATUS_BADGE_CONFIG[status];
}
