import {
	HttpClient,
	HttpHeaders,
	provideHttpClient,
	withInterceptors,
} from '@angular/common/http';
import {
	HttpTestingController,
	provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
	API_BASE_URLS,
	IDEMPOTENCY_HEADER,
} from '../constants/domain.constants';
import {
	generateIdempotencyKey,
	idempotencyInterceptor,
	requiresIdempotencyKey,
} from './idempotency.interceptor';

describe('idempotencyInterceptor', () => {
	let http: HttpClient;
	let httpTesting: HttpTestingController;

	beforeEach(() => {
		TestBed.configureTestingModule({
			providers: [
				provideHttpClient(withInterceptors([idempotencyInterceptor])),
				provideHttpClientTesting(),
			],
		});
		http = TestBed.inject(HttpClient);
		httpTesting = TestBed.inject(HttpTestingController);
	});

	afterEach(() => {
		httpTesting.verify();
		vi.restoreAllMocks();
	});

	it.each<{ method: string; url: string; expected: boolean }>([
		{
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/payments`,
			expected: true,
		},
		{ method: 'POST', url: '/api/payments', expected: true },
		{ method: 'post', url: '/api/payments?source=family', expected: true },
		{
			method: 'GET',
			url: `${API_BASE_URLS.BILLING}/api/payments`,
			expected: false,
		},
		{
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/payment-methods`,
			expected: false,
		},
		{
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/payments/PAY-123/refund`,
			expected: false,
		},
		{
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/plans`,
			expected: false,
		},
	])(
		'classifies $method $url requiresIdempotencyKey = $expected',
		({ method, url, expected }) => {
			expect(requiresIdempotencyKey(method, url)).toBe(expected);
		}
	);

	it('auto-attaches a unique pay-* Idempotency-Key header on POST /api/payments', () => {
		const url = `${API_BASE_URLS.BILLING}/api/payments`;
		http.post(url, { enrollmentId: 'ENR-001' }).subscribe();
		http.post(url, { enrollmentId: 'ENR-001' }).subscribe();

		const requests = httpTesting.match(url);
		expect(requests).toHaveLength(2);

		const firstKey = requests[0].request.headers.get(IDEMPOTENCY_HEADER);
		const secondKey = requests[1].request.headers.get(IDEMPOTENCY_HEADER);

		expect(firstKey).toMatch(/^pay-/);
		expect(secondKey).toMatch(/^pay-/);
		expect(firstKey).not.toBe(secondKey);
		expect(firstKey!.length).toBeLessThanOrEqual(128);

		requests[0].flush({});
		requests[1].flush({});
	});

	it('preserves caller-provided Idempotency-Key header for duplicate-click replay testing', () => {
		const url = `${API_BASE_URLS.BILLING}/api/payments`;
		const fixedKey = 'dup-click-test-key-001';

		http.post(
			url,
			{ enrollmentId: 'ENR-001' },
			{ headers: new HttpHeaders({ [IDEMPOTENCY_HEADER]: fixedKey }) }
		).subscribe();

		const req = httpTesting.expectOne(url);
		expect(req.request.headers.get(IDEMPOTENCY_HEADER)).toBe(fixedKey);
		req.flush({});
	});

	it('does not attach Idempotency-Key to GET /api/payments or non-payment POSTs', () => {
		const getUrl = `${API_BASE_URLS.BILLING}/api/payments`;
		const planUrl = `${API_BASE_URLS.BILLING}/api/plans`;

		http.get(getUrl).subscribe();
		http.post(planUrl, { name: 'Fall Plan' }).subscribe();

		const getReq = httpTesting.expectOne(getUrl);
		const planReq = httpTesting.expectOne(planUrl);

		expect(getReq.request.headers.has(IDEMPOTENCY_HEADER)).toBe(false);
		expect(planReq.request.headers.has(IDEMPOTENCY_HEADER)).toBe(false);

		getReq.flush([]);
		planReq.flush({});
	});

	it('falls back cleanly when crypto.randomUUID is unavailable', () => {
		const originalCrypto = globalThis.crypto;
		vi.stubGlobal('crypto', undefined);

		const key = generateIdempotencyKey();
		expect(key).toMatch(/^pay-\d+-[a-z0-9]+$/);
		expect(key.length).toBeLessThanOrEqual(128);

		vi.stubGlobal('crypto', originalCrypto);
	});
});
