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
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { API_BASE_URLS } from '../constants/domain.constants';
import { AuthService } from '../services/auth.service';
import { authInterceptor } from './auth.interceptor';

describe('authInterceptor', () => {
	let http: HttpClient;
	let httpTesting: HttpTestingController;
	let authService: AuthService;

	beforeEach(() => {
		sessionStorage.clear();
		TestBed.configureTestingModule({
			providers: [
				provideHttpClient(withInterceptors([authInterceptor])),
				provideHttpClientTesting(),
			],
		});
		http = TestBed.inject(HttpClient);
		httpTesting = TestBed.inject(HttpTestingController);
		authService = TestBed.inject(AuthService);
	});

	afterEach(() => {
		httpTesting.verify();
		sessionStorage.clear();
	});

	function authenticate(token = 'jwt-test-token'): void {
		authService.switchPersona('Admin').subscribe();
		httpTesting
			.expectOne(`${API_BASE_URLS.BILLING}/api/auth/demo-token`)
			.flush({
				token,
				role: 'Admin',
				userId: 'adm-001',
				displayName: 'Alex Chen',
				email: 'alex.chen@scholarpay.edu',
			});
	}

	it.each<{ label: string; url: string }>([
		{
			label: 'Billing API absolute URL',
			url: `${API_BASE_URLS.BILLING}/api/enrollments`,
		},
		{
			label: 'Reconciliation API absolute URL',
			url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/summary`,
		},
		{ label: 'relative /api/ URL', url: '/api/payments' },
	])('attaches Bearer JWT to $label when authenticated', ({ url }) => {
		authenticate('jwt-verified-123');

		http.get(url).subscribe();

		const req = httpTesting.expectOne(url);
		expect(req.request.headers.get('Authorization')).toBe(
			'Bearer jwt-verified-123'
		);
		req.flush([]);
	});

	it('omits Authorization header when unauthenticated', () => {
		const url = `${API_BASE_URLS.BILLING}/api/enrollments`;
		http.get(url).subscribe();

		const req = httpTesting.expectOne(url);
		expect(req.request.headers.has('Authorization')).toBe(false);
		req.flush([]);
	});

	it('never leaks Bearer JWT to untrusted external origins', () => {
		authenticate();
		const externalUrl = 'https://third-party.example.com/telemetry';

		http.get(externalUrl).subscribe();

		const req = httpTesting.expectOne(externalUrl);
		expect(req.request.headers.has('Authorization')).toBe(false);
		req.flush({});
	});

	it('skips demo-token bootstrap endpoint even when already authenticated', () => {
		authenticate();
		const url = `${API_BASE_URLS.BILLING}/api/auth/demo-token`;

		http.post(url, { role: 'Family' }).subscribe();

		const req = httpTesting.expectOne(url);
		expect(req.request.headers.has('Authorization')).toBe(false);
		req.flush({});
	});

	it('preserves an explicit caller-provided Authorization header', () => {
		authenticate('jwt-session-token');
		const url = `${API_BASE_URLS.BILLING}/api/enrollments`;

		http.get(url, {
			headers: new HttpHeaders({
				Authorization: 'Bearer custom-override',
			}),
		}).subscribe();

		const req = httpTesting.expectOne(url);
		expect(req.request.headers.get('Authorization')).toBe(
			'Bearer custom-override'
		);
		req.flush([]);
	});
});
