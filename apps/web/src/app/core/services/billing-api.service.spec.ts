import { provideHttpClient } from '@angular/common/http';
import {
	HttpTestingController,
	provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import {
	API_BASE_URLS,
	IDEMPOTENCY_HEADER,
} from '../constants/domain.constants';
import { BillingApiService } from './billing-api.service';

describe('BillingApiService', () => {
	let service: BillingApiService;
	let httpTesting: HttpTestingController;

	beforeEach(() => {
		TestBed.configureTestingModule({
			providers: [provideHttpClient(), provideHttpClientTesting()],
		});
		service = TestBed.inject(BillingApiService);
		httpTesting = TestBed.inject(HttpTestingController);
	});

	afterEach(() => {
		httpTesting.verify();
	});

	it('fetches institutions and enrollments', () => {
		service.getInstitutions().subscribe();
		service.getEnrollments().subscribe();

		const instReq = httpTesting.expectOne(
			`${API_BASE_URLS.BILLING}/api/institutions`
		);
		expect(instReq.request.method).toBe('GET');
		instReq.flush([]);

		const enrReq = httpTesting.expectOne(
			`${API_BASE_URLS.BILLING}/api/enrollments`
		);
		expect(enrReq.request.method).toBe('GET');
		enrReq.flush([]);
	});

	it.each<{ label: string; institutionId?: string; expectedUrl: string }>([
		{
			label: 'unfiltered',
			institutionId: undefined,
			expectedUrl: `${API_BASE_URLS.BILLING}/api/plans`,
		},
		{
			label: 'blank filter ignored',
			institutionId: '   ',
			expectedUrl: `${API_BASE_URLS.BILLING}/api/plans`,
		},
		{
			label: 'filtered by institution',
			institutionId: ' INST-K12-LINCOLN ',
			expectedUrl: `${API_BASE_URLS.BILLING}/api/plans?institutionId=INST-K12-LINCOLN`,
		},
	])('fetches plans ($label)', ({ institutionId, expectedUrl }) => {
		service.getPlans(institutionId).subscribe();

		const req = httpTesting.expectOne(expectedUrl);
		expect(req.request.method).toBe('GET');
		req.flush([]);
	});

	it('creates a plan template via POST /api/plans', () => {
		const payload = {
			institutionId: 'INST-K12-LINCOLN',
			name: 'Spring 2027 Plan',
			description: '4 monthly installments',
			totalTuitionCents: 400_000,
			enrollmentFeeCents: 5_000,
			installmentCount: 4,
			allowAutopay: true,
		};

		service.createPlan(payload).subscribe();

		const req = httpTesting.expectOne(`${API_BASE_URLS.BILLING}/api/plans`);
		expect(req.request.method).toBe('POST');
		expect(req.request.body).toEqual(payload);
		req.flush({});
	});

	it('updates enrollment Autopay settings via PATCH', () => {
		const payload = {
			autopayEnabled: true,
			defaultPaymentMethodToken: 'tok_card_demo4242',
		};

		service.updateAutopay('ENR-001', payload).subscribe();

		const req = httpTesting.expectOne(
			`${API_BASE_URLS.BILLING}/api/enrollments/ENR-001/autopay`
		);
		expect(req.request.method).toBe('PATCH');
		expect(req.request.body).toEqual(payload);
		req.flush({});
	});

	it('lists and creates tokenized payment methods', () => {
		const payload = {
			methodType: 'ACH' as const,
			brand: 'Checking',
			token: 'tok_ach_demo9901',
			last4: '9901',
			isDefault: true,
		};

		service.getPaymentMethods().subscribe();
		service.createPaymentMethod(payload).subscribe();

		const getReq = httpTesting.expectOne({
			method: 'GET',
			url: `${API_BASE_URLS.BILLING}/api/payment-methods`,
		});
		getReq.flush([]);

		const postReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/payment-methods`,
		});
		expect(postReq.request.body).toEqual(payload);
		postReq.flush({});
	});

	it.each<{ label: string; enrollmentId?: string; expectedUrl: string }>([
		{
			label: 'all payments',
			enrollmentId: undefined,
			expectedUrl: `${API_BASE_URLS.BILLING}/api/payments`,
		},
		{
			label: 'filtered by enrollmentId',
			enrollmentId: 'ENR-002',
			expectedUrl: `${API_BASE_URLS.BILLING}/api/payments?enrollmentId=ENR-002`,
		},
	])('lists payments ($label)', ({ enrollmentId, expectedUrl }) => {
		service.getPayments(enrollmentId).subscribe();

		const req = httpTesting.expectOne(expectedUrl);
		expect(req.request.method).toBe('GET');
		req.flush([]);
	});

	it('fetches a single payment by ID and triggers Autopay batch', () => {
		service.getPaymentById('PAY-ABC123').subscribe();
		service.runAutopayBatch().subscribe();

		const getReq = httpTesting.expectOne(
			`${API_BASE_URLS.BILLING}/api/payments/PAY-ABC123`
		);
		expect(getReq.request.method).toBe('GET');
		getReq.flush({});

		const batchReq = httpTesting.expectOne(
			`${API_BASE_URLS.BILLING}/api/autopay/run`
		);
		expect(batchReq.request.method).toBe('POST');
		batchReq.flush({
			queuedCount: 1,
			skippedCount: 0,
			paymentIds: ['PAY-1'],
		});
	});

	it('submits payments with optional explicit Idempotency-Key header', () => {
		const payload = {
			enrollmentId: 'ENR-001',
			installmentNumber: 1,
			paymentMethodToken: 'tok_card_demo4242',
		};

		service.submitPayment(payload).subscribe();
		service.submitPayment(payload, ' dup-key-001 ').subscribe();

		const requests = httpTesting.match(
			`${API_BASE_URLS.BILLING}/api/payments`
		);
		expect(requests).toHaveLength(2);
		expect(requests[0].request.headers.has(IDEMPOTENCY_HEADER)).toBe(false);
		expect(requests[1].request.headers.get(IDEMPOTENCY_HEADER)).toBe(
			'dup-key-001'
		);

		requests[0].flush({});
		requests[1].flush({});
	});
});
