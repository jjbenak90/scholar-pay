import { describe, expect, it } from 'vitest';
import type {
	InstallmentStatus,
	PaymentStatus,
	ReconciliationExceptionSeverity,
	ReconciliationExceptionStatus,
	ReconciliationExceptionType,
} from '../models/domain.models';
import {
	API_BASE_URLS,
	CENTS_PER_DOLLAR,
	CHAOS_BOUNDS,
	DEFAULT_CHAOS_CONFIG,
	DEFAULT_CURRENCY,
	EXCEPTION_BADGE_CONFIG,
	EXCEPTION_SEVERITY_BADGE_CONFIG,
	EXCEPTION_STATUS_BADGE_CONFIG,
	IDEMPOTENCY_HEADER,
	IDEMPOTENT_REPLAY_HEADER,
	INSTALLMENT_STATUS_BADGE_CONFIG,
	PAYMENT_STATUS_BADGE_CONFIG,
	getExceptionBadge,
	getExceptionSeverityBadge,
	getExceptionStatusBadge,
	getInstallmentStatusBadge,
	getPaymentStatusBadge,
} from './domain.constants';

describe('domain.constants', () => {
	it('exposes canonical protocol headers, URLs, currency, and safe Chaos defaults', () => {
		expect(IDEMPOTENCY_HEADER).toBe('Idempotency-Key');
		expect(IDEMPOTENT_REPLAY_HEADER).toBe('X-Idempotent-Replay');
		expect(DEFAULT_CURRENCY).toBe('USD');
		expect(CENTS_PER_DOLLAR).toBe(100);
		expect(API_BASE_URLS.BILLING).toBe('http://localhost:5001');
		expect(API_BASE_URLS.RECONCILIATION).toBe('http://localhost:5002');
		expect(API_BASE_URLS.SIGNALR_HUB).toContain('/hubs/payments');
		expect(API_BASE_URLS.ASPIRE_DASHBOARD).toBe('http://localhost:18888');

		expect(DEFAULT_CHAOS_CONFIG).toEqual({
			gatewayFailureRatePercent: 0,
			gatewayLatencyMs: 0,
			injectDuplicateWebhook: false,
			dropSettlementWebhook: false,
			amountDriftCents: 0,
		});
		expect(CHAOS_BOUNDS.MAX_FAILURE_RATE_PERCENT).toBe(100);
		expect(CHAOS_BOUNDS.MAX_LATENCY_MS).toBe(15_000);
		expect(CHAOS_BOUNDS.MAX_ABS_AMOUNT_DRIFT_CENTS).toBe(100_000);
	});

	it.each<PaymentStatus>(['Pending', 'Processing', 'Settled', 'Failed'])(
		'maps payment status %s to a non-color WCAG 1.4.1 badge with label, icon, and semantic tone',
		(status) => {
			const badge = getPaymentStatusBadge(status);
			expect(badge).toBe(PAYMENT_STATUS_BADGE_CONFIG[status]);
			expect(badge.label.trim().length).toBeGreaterThan(0);
			expect(badge.icon.trim().length).toBeGreaterThan(0);
			expect(badge.tone.trim().length).toBeGreaterThan(0);
		}
	);

	it.each<InstallmentStatus>([
		'Upcoming',
		'Due',
		'Processing',
		'Paid',
		'Failed',
	])(
		'maps installment status %s to an accessible badge configuration',
		(status) => {
			const badge = getInstallmentStatusBadge(status);
			expect(badge).toBe(INSTALLMENT_STATUS_BADGE_CONFIG[status]);
			expect(badge.label.trim().length).toBeGreaterThan(0);
			expect(badge.icon.trim().length).toBeGreaterThan(0);
			expect(badge.tone.trim().length).toBeGreaterThan(0);
		}
	);

	it.each<ReconciliationExceptionType>([
		'MISSING_SETTLEMENT',
		'DUPLICATE_CHARGE',
		'AMOUNT_MISMATCH',
		'ORPHAN_SETTLEMENT',
		'DLQ_FAILURE',
	])(
		'maps exception type %s to label, icon, tone, and short description',
		(exceptionType) => {
			const badge = getExceptionBadge(exceptionType);
			expect(badge).toBe(EXCEPTION_BADGE_CONFIG[exceptionType]);
			expect(badge.label.trim().length).toBeGreaterThan(0);
			expect(badge.icon.trim().length).toBeGreaterThan(0);
			expect(badge.tone.trim().length).toBeGreaterThan(0);
			expect(badge.shortDescription.trim().length).toBeGreaterThan(10);
		}
	);

	it.each<ReconciliationExceptionSeverity>(['Critical', 'High', 'Medium'])(
		'maps exception severity %s to a distinct non-color badge',
		(severity) => {
			const badge = getExceptionSeverityBadge(severity);
			expect(badge).toBe(EXCEPTION_SEVERITY_BADGE_CONFIG[severity]);
			expect(badge.label).toBe(severity);
			expect(badge.icon.trim().length).toBeGreaterThan(0);
		}
	);

	it.each<ReconciliationExceptionStatus>([
		'Open',
		'Replayed',
		'Resolved',
		'Dismissed',
	])(
		'maps exception lifecycle status %s to a distinct non-color badge',
		(status) => {
			const badge = getExceptionStatusBadge(status);
			expect(badge).toBe(EXCEPTION_STATUS_BADGE_CONFIG[status]);
			expect(badge.label).toBe(status);
			expect(badge.icon.trim().length).toBeGreaterThan(0);
		}
	);

	it('assigns unique icons across payment states and exception types so color is never the sole cue', () => {
		const paymentIcons = Object.values(PAYMENT_STATUS_BADGE_CONFIG).map(
			(b) => b.icon
		);
		expect(new Set(paymentIcons).size).toBe(paymentIcons.length);

		const exceptionIcons = Object.values(EXCEPTION_BADGE_CONFIG).map(
			(b) => b.icon
		);
		expect(new Set(exceptionIcons).size).toBe(exceptionIcons.length);
	});
});
