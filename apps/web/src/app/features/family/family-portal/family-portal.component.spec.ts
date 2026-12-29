import '@testing-library/jest-dom/vitest';
import { provideHttpClient } from '@angular/common/http';
import {
	HttpTestingController,
	provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { render, screen } from '@testing-library/angular';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
	API_BASE_URLS,
	IDEMPOTENCY_HEADER,
} from '../../../core/constants/domain.constants';
import type {
	Institution,
	PaymentRecord,
	PaymentStatusUpdate,
	StudentEnrollment,
	TokenizedPaymentMethod,
} from '../../../core/models/domain.models';
import { AUTH_SESSION_STORAGE_KEY } from '../../../core/services/auth.service';
import { LiveAnnouncerService } from '../../../core/services/live-announcer.service';
import {
	PAYMENT_STATUS_CHANGED_EVENT,
	type RealtimeHubConnection,
	SIGNALR_CONNECTION_FACTORY,
} from '../../../core/services/payment-realtime.service';
import { FamilyPortalComponent } from './family-portal.component';

function makeInstitution(overrides: Partial<Institution> = {}): Institution {
	return {
		id: 'INST-K12-LINCOLN',
		name: 'Lincoln Prep Academy',
		institutionType: 'K12',
		termLabel: '2026–2027 Academic Year',
		...overrides,
	};
}

function makeEnrollment(
	overrides: Partial<StudentEnrollment> = {}
): StudentEnrollment {
	return {
		id: 'ENR-001',
		institutionId: 'INST-K12-LINCOLN',
		planTemplateId: 'PLAN-K12-10MO',
		studentName: 'Maya Rivera',
		payerId: 'payer-demo-001',
		payerName: 'Jordan Rivera',
		payerEmail: 'jordan.rivera@example.com',
		totalAmountCents: 253_350,
		currency: 'USD',
		autopayEnabled: false,
		defaultPaymentMethodToken: 'tok_card_demo4242',
		enrolledAtUtc: '2026-08-01T00:00:00Z',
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
		...overrides,
	};
}

function makePaymentMethod(
	overrides: Partial<TokenizedPaymentMethod> = {}
): TokenizedPaymentMethod {
	return {
		id: 'PM-001',
		payerId: 'payer-demo-001',
		methodType: 'Card',
		brand: 'Visa',
		token: 'tok_card_demo4242',
		last4: '4242',
		isDefault: true,
		addedAtUtc: '2026-08-01T00:00:00Z',
		...overrides,
	};
}

function makePaymentRecord(
	overrides: Partial<PaymentRecord> = {}
): PaymentRecord {
	return {
		id: 'PAY-0002',
		enrollmentId: 'ENR-001',
		installmentNumber: 2,
		institutionId: 'INST-K12-LINCOLN',
		payerId: 'payer-demo-001',
		amountCents: 84_450,
		currency: 'USD',
		paymentMethodToken: 'tok_card_demo4242',
		paymentMethodLast4: '4242',
		idempotencyKey: 'pay-ui-key-1',
		status: 'Pending',
		traceId: 'trace-abc-123',
		createdAtUtc: '2026-10-01T15:00:00Z',
		updatedAtUtc: '2026-10-01T15:00:00Z',
		...overrides,
	};
}

describe('FamilyPortalComponent', () => {
	let httpTesting: HttpTestingController;
	let announcer: LiveAnnouncerService;
	let realtimeHandler: ((update: PaymentStatusUpdate) => void) | null;

	beforeEach(() => {
		sessionStorage.clear();
		realtimeHandler = null;
	});

	afterEach(() => {
		httpTesting?.verify();
		sessionStorage.clear();
	});

	function seedFamilySession(): void {
		sessionStorage.setItem(
			AUTH_SESSION_STORAGE_KEY,
			JSON.stringify({
				token: 'eyJhbGciOiJIUzI1NiJ9.family.sig',
				role: 'Family',
				userId: 'payer-demo-001',
				displayName: 'Jordan Rivera',
				email: 'jordan.rivera@example.com',
			})
		);
	}

	async function renderPortal() {
		const hubStub: RealtimeHubConnection = {
			start: vi.fn<() => Promise<void>>().mockResolvedValue(undefined),
			stop: vi.fn<() => Promise<void>>().mockResolvedValue(undefined),
			on: vi.fn((eventName, handler) => {
				if (eventName === PAYMENT_STATUS_CHANGED_EVENT) {
					realtimeHandler = handler;
				}
			}),
			onreconnecting: vi.fn(),
			onreconnected: vi.fn(),
			onclose: vi.fn(),
		};

		const rendered = await render(FamilyPortalComponent, {
			providers: [
				provideHttpClient(),
				provideHttpClientTesting(),
				{
					provide: SIGNALR_CONNECTION_FACTORY,
					useValue: () => hubStub,
				},
			],
		});

		httpTesting = TestBed.inject(HttpTestingController);
		announcer = TestBed.inject(LiveAnnouncerService);
		return rendered;
	}

	function flushInitialPortalLoads(
		enrollments: readonly StudentEnrollment[] = [makeEnrollment()],
		methods: readonly TokenizedPaymentMethod[] = [makePaymentMethod()],
		payments: readonly PaymentRecord[] = []
	): void {
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.BILLING}/api/institutions`,
			})
			.flush([makeInstitution()]);
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.BILLING}/api/enrollments`,
			})
			.flush(enrollments);
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.BILLING}/api/payment-methods`,
			})
			.flush(methods);
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.BILLING}/api/payments`,
			})
			.flush(payments);
	}

	it('renders sign-in prompt with zero backend HTTP requests when signed out, and signs in on button click', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderPortal();

		expect(
			await screen.findByRole('heading', {
				level: 1,
				name: /family tuition portal/i,
			})
		).toBeInTheDocument();

		const signInBtn = screen.getByRole('button', {
			name: /sign in as family persona/i,
		});
		await user.click(signInBtn);

		const authReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/auth/demo-token`,
		});
		authReq.flush({
			token: 'eyJhbGciOiJIUzI1NiJ9.family.sig',
			role: 'Family',
			userId: 'payer-demo-001',
			displayName: 'Jordan Rivera',
			email: 'jordan.rivera@example.com',
		});
		fixture.detectChanges();

		flushInitialPortalLoads();
		fixture.detectChanges();

		expect(
			await screen.findByRole('heading', {
				level: 3,
				name: /maya rivera/i,
			})
		).toBeInTheDocument();
		expect(announcer.politeMessage()).toMatch(
			/loaded 1 tuition enrollment and 1 saved payment method/i
		);
	});

	it('submits an installment payment and updates payment history and live SignalR transition', async () => {
		seedFamilySession();
		const user = userEvent.setup();
		const { fixture } = await renderPortal();

		flushInitialPortalLoads();
		fixture.detectChanges();

		const selectBtn = await screen.findByRole('button', {
			name: /select to pay/i,
		});
		await user.click(selectBtn);

		const submitBtn = screen.getByRole('button', {
			name: /submit payment/i,
		});
		await user.click(submitBtn);
		fixture.detectChanges();

		expect(submitBtn).toBeEnabled();
		expect(submitBtn).toHaveAttribute('aria-busy', 'true');

		const paymentReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/payments`,
		});
		expect(paymentReq.request.headers.get(IDEMPOTENCY_HEADER)).toMatch(
			/^pay-ui-/
		);
		expect(paymentReq.request.body).toEqual({
			enrollmentId: 'ENR-001',
			installmentNumber: 2,
			paymentMethodToken: 'tok_card_demo4242',
		});

		paymentReq.flush({
			payment: makePaymentRecord({ status: 'Pending' }),
			replayed: false,
		});
		fixture.detectChanges();

		expect(await screen.findAllByText('PAY-0002')).toHaveLength(2);
		expect(announcer.politeMessage()).toMatch(
			/payment pay-0002 submitted/i
		);

		const realtimeService = TestBed.inject(
			(await import('../../../core/services/payment-realtime.service'))
				.PaymentRealtimeService
		);
		await realtimeService.connect();
		expect(realtimeHandler).not.toBeNull();

		realtimeHandler?.({
			paymentId: 'PAY-0002',
			enrollmentId: 'ENR-001',
			installmentNumber: 2,
			status: 'Settled',
			updatedAtUtc: '2026-10-01T15:01:00Z',
			gatewayTransactionId: 'GW-9001',
		});
		fixture.detectChanges();

		expect(screen.getByText('Settled')).toBeInTheDocument();
		expect(announcer.politeMessage()).toMatch(
			/payment pay-0002 updated to settled/i
		);
	});

	it('executes Test Duplicate Click with one shared Idempotency-Key and displays 202 vs 200 Replay proof', async () => {
		seedFamilySession();
		const user = userEvent.setup();
		const { fixture } = await renderPortal();

		flushInitialPortalLoads();
		fixture.detectChanges();

		const dupBtn = await screen.findByRole('button', {
			name: /test duplicate click/i,
		});
		await user.click(dupBtn);

		const firstReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/payments`,
		});
		const sharedKey = firstReq.request.headers.get(IDEMPOTENCY_HEADER);
		expect(sharedKey).toMatch(/^pay-dup-/);

		firstReq.flush({
			payment: makePaymentRecord({
				id: 'PAY-DUP-1',
				idempotencyKey: sharedKey ?? '',
			}),
			replayed: false,
		});

		const secondReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/payments`,
		});
		expect(secondReq.request.headers.get(IDEMPOTENCY_HEADER)).toBe(
			sharedKey
		);

		secondReq.flush({
			payment: makePaymentRecord({
				id: 'PAY-DUP-1',
				idempotencyKey: sharedKey ?? '',
			}),
			replayed: true,
		});
		fixture.detectChanges();

		const proof = await screen.findByTestId('duplicate-click-result');
		expect(proof).toHaveTextContent(/idempotency proof verified/i);
		expect(proof).toHaveTextContent(/202 created/i);
		expect(proof).toHaveTextContent(/200 replayed/i);
		expect(proof).toHaveTextContent('PAY-DUP-1');
	});

	it('toggles Autopay via ToggleSwitch and saves a PCI-safe tokenized payment method', async () => {
		seedFamilySession();
		const user = userEvent.setup();
		const { fixture } = await renderPortal();

		flushInitialPortalLoads();
		fixture.detectChanges();

		const autopaySwitch = await screen.findByRole('switch', {
			name: /autopay for maya rivera/i,
		});
		expect(autopaySwitch).toHaveAttribute('aria-checked', 'false');

		await user.click(autopaySwitch);

		const patchReq = httpTesting.expectOne({
			method: 'PATCH',
			url: `${API_BASE_URLS.BILLING}/api/enrollments/ENR-001/autopay`,
		});
		expect(patchReq.request.body).toEqual({
			autopayEnabled: true,
			defaultPaymentMethodToken: 'tok_card_demo4242',
		});
		patchReq.flush(makeEnrollment({ autopayEnabled: true }));
		fixture.detectChanges();

		expect(autopaySwitch).toHaveAttribute('aria-checked', 'true');
		expect(announcer.politeMessage()).toMatch(
			/autopay enabled for maya rivera/i
		);

		await user.selectOptions(screen.getByLabelText(/^type$/i), 'ACH');
		const brandInput = screen.getByLabelText(/brand \/ bank/i);
		await user.clear(brandInput);
		await user.type(brandInput, 'Nelnet Checking');
		await user.type(screen.getByLabelText(/last 4 digits only/i), '6789');
		await user.click(
			screen.getByRole('checkbox', {
				name: /set as default payment method/i,
			})
		);
		await user.click(
			screen.getByRole('button', { name: /save tokenized method/i })
		);

		const createMethodReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/payment-methods`,
		});
		expect(createMethodReq.request.body).toMatchObject({
			methodType: 'ACH',
			brand: 'Nelnet Checking',
			last4: '6789',
			isDefault: true,
		});
		expect(
			(createMethodReq.request.body as { token: string }).token
		).toMatch(/^tok_ach_[a-zA-Z0-9]{6,32}$/);

		createMethodReq.flush(
			makePaymentMethod({
				id: 'PM-002',
				methodType: 'ACH',
				brand: 'Nelnet Checking',
				token: 'tok_ach_demo12346789',
				last4: '6789',
				isDefault: true,
			})
		);
		fixture.detectChanges();

		expect(
			await screen.findAllByText(/nelnet checking •••• 6789/i)
		).toHaveLength(2);
		expect(announcer.politeMessage()).toMatch(
			/saved tokenized nelnet checking ending in 6789/i
		);
	});

	it('announces validation and API errors via LiveAnnouncerService without duplicate role="alert"', async () => {
		seedFamilySession();
		const user = userEvent.setup();
		const { fixture } = await renderPortal();

		flushInitialPortalLoads([makeEnrollment()], [], []);
		fixture.detectChanges();

		const last4Input = screen.getByLabelText(/last 4 digits only/i);
		await user.type(last4Input, '12');
		await user.click(
			screen.getByRole('button', { name: /save tokenized method/i })
		);
		fixture.detectChanges();

		expect(last4Input).toHaveAttribute('aria-invalid', 'true');
		expect(last4Input).toHaveAccessibleDescription(
			'Enter exactly 4 numeric digits.'
		);
		const methodBanner = await screen.findByTestId('method-error-banner');
		expect(methodBanner).not.toHaveAttribute('role');
		expect(methodBanner).toHaveTextContent(/exactly 4 digits/i);
		expect(
			screen.queryByTestId('family-error-banner')
		).not.toBeInTheDocument();
		expect(announcer.assertiveMessage()).toMatch(/exactly 4 digits/i);

		const refreshBtn = screen.getByRole('button', {
			name: /refresh portal/i,
		});
		await user.click(refreshBtn);

		const instReq = httpTesting.expectOne({
			method: 'GET',
			url: `${API_BASE_URLS.BILLING}/api/institutions`,
		});
		const enrollReq = httpTesting.expectOne({
			method: 'GET',
			url: `${API_BASE_URLS.BILLING}/api/enrollments`,
		});
		const methodsReq = httpTesting.expectOne({
			method: 'GET',
			url: `${API_BASE_URLS.BILLING}/api/payment-methods`,
		});
		const paymentsReq = httpTesting.expectOne({
			method: 'GET',
			url: `${API_BASE_URLS.BILLING}/api/payments`,
		});

		instReq.flush(
			{ detail: 'Billing database unavailable' },
			{ status: 503, statusText: 'Service Unavailable' }
		);
		expect(enrollReq.cancelled).toBe(true);
		expect(methodsReq.cancelled).toBe(true);
		expect(paymentsReq.cancelled).toBe(true);
		fixture.detectChanges();

		expect(screen.getByTestId('family-error-banner')).toHaveTextContent(
			/billing database unavailable/i
		);
		expect(announcer.assertiveMessage()).toMatch(
			/billing database unavailable/i
		);
	});
});
