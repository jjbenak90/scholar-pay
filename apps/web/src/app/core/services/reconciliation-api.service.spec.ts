import { provideHttpClient } from '@angular/common/http';
import {
	HttpTestingController,
	provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { API_BASE_URLS } from '../constants/domain.constants';
import {
	type ReconciliationExceptionFilters,
	ReconciliationApiService,
} from './reconciliation-api.service';

describe('ReconciliationApiService', () => {
	let service: ReconciliationApiService;
	let httpTesting: HttpTestingController;

	beforeEach(() => {
		TestBed.configureTestingModule({
			providers: [provideHttpClient(), provideHttpClientTesting()],
		});
		service = TestBed.inject(ReconciliationApiService);
		httpTesting = TestBed.inject(HttpTestingController);
	});

	afterEach(() => {
		httpTesting.verify();
	});

	it('fetches reconciliation summary and exception by ID', () => {
		service.getSummary().subscribe();
		service.getExceptionById('EXC-001').subscribe();

		const summaryReq = httpTesting.expectOne(
			`${API_BASE_URLS.RECONCILIATION}/api/reconciliation/summary`
		);
		expect(summaryReq.request.method).toBe('GET');
		summaryReq.flush({});

		const detailReq = httpTesting.expectOne(
			`${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions/EXC-001`
		);
		expect(detailReq.request.method).toBe('GET');
		detailReq.flush({});
	});

	it.each<{
		label: string;
		filters?: ReconciliationExceptionFilters;
		expectedUrl: string;
	}>([
		{
			label: 'no filters',
			filters: undefined,
			expectedUrl: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions`,
		},
		{
			label: 'empty filters ignored',
			filters: { status: '', exceptionType: '', paymentId: '   ' },
			expectedUrl: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions`,
		},
		{
			label: 'combined status, exceptionType, and paymentId',
			filters: {
				status: 'Open',
				exceptionType: 'AMOUNT_MISMATCH',
				paymentId: ' PAY-99 ',
			},
			expectedUrl: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions?status=Open&exceptionType=AMOUNT_MISMATCH&paymentId=PAY-99`,
		},
	])('lists exceptions ($label)', ({ filters, expectedUrl }) => {
		service.getExceptions(filters).subscribe();

		const req = httpTesting.expectOne(expectedUrl);
		expect(req.request.method).toBe('GET');
		req.flush([]);
	});

	it('runs reconciliation sweeps with default or explicit grace period', () => {
		service.runSweep().subscribe();
		service.runSweep({ gracePeriodSeconds: 0 }).subscribe();

		const requests = httpTesting.match(
			`${API_BASE_URLS.RECONCILIATION}/api/reconciliation/sweep`
		);
		expect(requests).toHaveLength(2);
		expect(requests[0].request.body).toEqual({});
		expect(requests[1].request.body).toEqual({ gracePeriodSeconds: 0 });
		requests[0].flush({});
		requests[1].flush({});
	});

	it('executes resolve, dismiss, and replay triage actions with reason codes', () => {
		const triageBody = {
			reasonCode: 'OPS_VERIFIED',
			notes: 'Checked bank settlement report',
		};

		service.resolveException('EXC-10', triageBody).subscribe();
		service.dismissException('EXC-11', triageBody).subscribe();
		service.replayException('EXC-12', triageBody).subscribe();

		const resolveReq = httpTesting.expectOne(
			`${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions/EXC-10/resolve`
		);
		expect(resolveReq.request.method).toBe('POST');
		expect(resolveReq.request.body).toEqual(triageBody);
		resolveReq.flush({});

		const dismissReq = httpTesting.expectOne(
			`${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions/EXC-11/dismiss`
		);
		expect(dismissReq.request.method).toBe('POST');
		expect(dismissReq.request.body).toEqual(triageBody);
		dismissReq.flush({});

		const replayReq = httpTesting.expectOne(
			`${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions/EXC-12/replay`
		);
		expect(replayReq.request.method).toBe('POST');
		expect(replayReq.request.body).toEqual(triageBody);
		replayReq.flush({});
	});

	it.each<{
		label: string;
		paymentId?: string;
		limit?: number;
		expectedUrl: string;
	}>([
		{
			label: 'default audit feed',
			expectedUrl: `${API_BASE_URLS.RECONCILIATION}/api/audit`,
		},
		{
			label: 'filtered by paymentId and limit',
			paymentId: 'PAY-42',
			limit: 50,
			expectedUrl: `${API_BASE_URLS.RECONCILIATION}/api/audit?paymentId=PAY-42&limit=50`,
		},
	])(
		'fetches immutable audit log ($label)',
		({ paymentId, limit, expectedUrl }) => {
			service.getAuditEntries(paymentId, limit).subscribe();

			const req = httpTesting.expectOne(expectedUrl);
			expect(req.request.method).toBe('GET');
			req.flush([]);
		}
	);

	it('gets, updates, and resets Chaos Simulator settings through Admin proxy', () => {
		const updatedChaos = {
			gatewayFailureRatePercent: 50,
			gatewayLatencyMs: 400,
			injectDuplicateWebhook: true,
			dropSettlementWebhook: false,
			amountDriftCents: -250,
		};

		service.getChaosSettings().subscribe();
		service.updateChaosSettings(updatedChaos).subscribe();
		service.resetChaosSettings().subscribe();

		const getReq = httpTesting.expectOne({
			method: 'GET',
			url: `${API_BASE_URLS.RECONCILIATION}/api/admin/chaos`,
		});
		getReq.flush(updatedChaos);

		const putReq = httpTesting.expectOne({
			method: 'PUT',
			url: `${API_BASE_URLS.RECONCILIATION}/api/admin/chaos`,
		});
		expect(putReq.request.body).toEqual(updatedChaos);
		putReq.flush(updatedChaos);

		const resetReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.RECONCILIATION}/api/admin/chaos/reset`,
		});
		resetReq.flush({});
	});
});
