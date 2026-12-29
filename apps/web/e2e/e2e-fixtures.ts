import AxeBuilder from '@axe-core/playwright';
import { expect, type Page } from '@playwright/test';

export const WCAG_22_AA_TAGS = [
	'wcag2a',
	'wcag2aa',
	'wcag21a',
	'wcag21aa',
	'wcag22aa',
];

export const HTTP_STATUS_OK = 200 as const;
export const HTTP_STATUS_CREATED = 201 as const;
export const HTTP_STATUS_ACCEPTED = 202 as const;

export const FAMILY_DEMO_SESSION = {
	token: 'e2e-family-jwt',
	role: 'Family',
	userId: 'payer-demo-001',
	displayName: 'Jordan Rivera',
	email: 'jordan.rivera@example.com',
} as const;

export const ADMIN_DEMO_SESSION = {
	token: 'e2e-admin-jwt',
	role: 'Admin',
	userId: 'admin-demo-01',
	displayName: 'Alex Chen (Ops Admin)',
	email: 'alex.chen@scholarpay.demo',
} as const;

export const SEEDED_INSTITUTIONS = [
	{
		id: 'INST-K12-001',
		name: 'Lincoln Prep Academy',
		institutionType: 'K12',
		termLabel: '2026–2027 Academic Year',
	},
	{
		id: 'INST-HE-001',
		name: 'Midwest State University',
		institutionType: 'HigherEd',
		termLabel: '2026–2027 Academic Year',
	},
] as const;

export const SEEDED_PLAN_TEMPLATES = [
	{
		id: 'PLAN-K12-10M',
		institutionId: 'INST-K12-001',
		name: '10-Month K-12 Tuition Plan',
		description: 'Zero-interest monthly installments',
		totalTuitionCents: 840_000,
		enrollmentFeeCents: 4_500,
		installmentCount: 10,
		currency: 'USD',
		allowAutopay: true,
		createdAtUtc: '2026-08-01T00:00:00Z',
	},
	{
		id: 'PLAN-HE-4M',
		institutionId: 'INST-HE-001',
		name: 'Fall Semester 4-Installment Plan',
		description: 'Four equal semester payments',
		totalTuitionCents: 600_000,
		enrollmentFeeCents: 3_500,
		installmentCount: 4,
		currency: 'USD',
		allowAutopay: true,
		createdAtUtc: '2026-08-01T00:00:00Z',
	},
] as const;

export interface E2eInstallment {
	installmentNumber: number;
	dueDateUtc: string;
	amountCents: number;
	status: string;
	paymentId: string | null;
	paidAtUtc: string | null;
}

export interface E2eEnrollment {
	id: string;
	institutionId: string;
	planTemplateId: string;
	studentName: string;
	payerId: string;
	payerName: string;
	payerEmail: string;
	totalAmountCents: number;
	currency: string;
	autopayEnabled: boolean;
	defaultPaymentMethodToken: string | null;
	enrolledAtUtc: string;
	installments: E2eInstallment[];
}

export function makeSeededEnrollments(): E2eEnrollment[] {
	return [
		{
			id: 'ENR-001',
			institutionId: 'INST-K12-001',
			planTemplateId: 'PLAN-K12-10M',
			studentName: 'Maya Rivera',
			payerId: 'payer-demo-001',
			payerName: 'Jordan Rivera',
			payerEmail: 'jordan.rivera@example.com',
			totalAmountCents: 253_350,
			currency: 'USD',
			autopayEnabled: false,
			defaultPaymentMethodToken: 'tok_card_demo4242',
			enrolledAtUtc: '2026-08-15T00:00:00Z',
			installments: [
				{
					installmentNumber: 1,
					dueDateUtc: '2026-09-01T00:00:00Z',
					amountCents: 84_450,
					status: 'Paid',
					paymentId: 'PAY-0001',
					paidAtUtc: '2026-09-01T12:00:00Z',
				},
				{
					installmentNumber: 2,
					dueDateUtc: '2026-10-01T00:00:00Z',
					amountCents: 84_450,
					status: 'Due',
					paymentId: null,
					paidAtUtc: null,
				},
				{
					installmentNumber: 3,
					dueDateUtc: '2026-11-01T00:00:00Z',
					amountCents: 84_450,
					status: 'Upcoming',
					paymentId: null,
					paidAtUtc: null,
				},
			],
		},
	];
}

export function makeSeededPaymentMethods() {
	return [
		{
			id: 'PM-001',
			payerId: 'payer-demo-001',
			methodType: 'Card',
			brand: 'Visa',
			token: 'tok_card_demo4242',
			last4: '4242',
			isDefault: true,
			addedAtUtc: '2026-08-15T00:00:00Z',
		},
	];
}

export function makeDefaultChaos() {
	return {
		gatewayFailureRatePercent: 0,
		gatewayLatencyMs: 0,
		injectDuplicateWebhook: false,
		dropSettlementWebhook: false,
		amountDriftCents: 0,
		updatedBy: 'system',
		updatedAtUtc: '2026-12-29T18:00:00Z',
	};
}

export function makeHealthySummary() {
	return {
		totalLedgerEntries: 4,
		totalGatewaySettlements: 4,
		matchedCount: 4,
		openExceptionCount: 0,
		resolvedExceptionCount: 1,
		totalExpectedCents: 337_800,
		totalSettledCents: 337_800,
		netDriftCents: 0,
		openByType: {
			MISSING_SETTLEMENT: 0,
			DUPLICATE_CHARGE: 0,
			AMOUNT_MISMATCH: 0,
			ORPHAN_SETTLEMENT: 0,
			DLQ_FAILURE: 0,
		},
	};
}

export async function expectNoWcagViolations(page: Page): Promise<void> {
	const results = await new AxeBuilder({ page })
		.withTags(WCAG_22_AA_TAGS)
		.analyze();
	expect(results.violations).toEqual([]);
}
