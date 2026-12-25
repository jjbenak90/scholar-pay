import { provideHttpClient } from '@angular/common/http';
import {
	HttpTestingController,
	provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { API_BASE_URLS } from '../constants/domain.constants';
import type { DemoTokenResponse, UserRole } from '../models/domain.models';
import { AUTH_SESSION_STORAGE_KEY, AuthService } from './auth.service';

function makeDemoTokenResponse(
	overrides: Partial<DemoTokenResponse> = {}
): DemoTokenResponse {
	return {
		token: 'jwt-family-demo-token',
		role: 'Family',
		userId: 'fam-001',
		displayName: 'Jordan Rivera',
		email: 'jordan.rivera@example.com',
		...overrides,
	};
}

describe('AuthService', () => {
	let service: AuthService;
	let httpTesting: HttpTestingController;

	beforeEach(() => {
		sessionStorage.clear();
		TestBed.configureTestingModule({
			providers: [provideHttpClient(), provideHttpClientTesting()],
		});
		service = TestBed.inject(AuthService);
		httpTesting = TestBed.inject(HttpTestingController);
	});

	afterEach(() => {
		httpTesting.verify();
		sessionStorage.clear();
	});

	it('starts unauthenticated when sessionStorage is empty', () => {
		expect(service.session()).toBeNull();
		expect(service.isAuthenticated()).toBe(false);
		expect(service.role()).toBeNull();
		expect(service.isAdmin()).toBe(false);
		expect(service.isFamily()).toBe(false);
		expect(service.token()).toBeNull();
		expect(service.isLoading()).toBe(false);
		expect(service.errorMessage()).toBeNull();
	});

	it.each<{
		role: UserRole;
		userId: string;
		expectAdmin: boolean;
		expectFamily: boolean;
	}>([
		{
			role: 'Family',
			userId: 'fam-001',
			expectAdmin: false,
			expectFamily: true,
		},
		{
			role: 'Admin',
			userId: 'adm-001',
			expectAdmin: true,
			expectFamily: false,
		},
	])(
		'switches persona to $role, updates Signals, and persists session',
		({ role, userId, expectAdmin, expectFamily }) => {
			const response = makeDemoTokenResponse({
				role,
				userId,
				token: `jwt-${role.toLowerCase()}`,
			});
			let received: DemoTokenResponse | undefined;

			service.switchPersona(role).subscribe((res) => {
				received = res;
			});

			expect(service.isLoading()).toBe(true);
			const req = httpTesting.expectOne(
				`${API_BASE_URLS.BILLING}/api/auth/demo-token`
			);
			expect(req.request.method).toBe('POST');
			expect(req.request.body).toEqual({ role });
			req.flush(response);

			expect(received).toEqual(response);
			expect(service.isLoading()).toBe(false);
			expect(service.isAuthenticated()).toBe(true);
			expect(service.role()).toBe(role);
			expect(service.isAdmin()).toBe(expectAdmin);
			expect(service.isFamily()).toBe(expectFamily);
			expect(service.token()).toBe(`jwt-${role.toLowerCase()}`);
			expect(service.errorMessage()).toBeNull();
			expect(sessionStorage.getItem(AUTH_SESSION_STORAGE_KEY)).toBe(
				JSON.stringify(response)
			);
		}
	);

	it('preserves existing session and surfaces an error message when persona switch fails', () => {
		const existing = makeDemoTokenResponse();
		service.switchPersona('Family').subscribe();
		httpTesting
			.expectOne(`${API_BASE_URLS.BILLING}/api/auth/demo-token`)
			.flush(existing);

		let errored = false;
		service.switchPersona('Admin').subscribe({
			error: () => {
				errored = true;
			},
		});

		httpTesting
			.expectOne(`${API_BASE_URLS.BILLING}/api/auth/demo-token`)
			.flush('Service Unavailable', {
				status: 503,
				statusText: 'Service Unavailable',
			});

		expect(errored).toBe(true);
		expect(service.isLoading()).toBe(false);
		expect(service.session()).toEqual(existing);
		expect(service.errorMessage()).toContain('Unable to switch to Admin');
	});

	it('returns cached session from ensureAuthenticated without calling the API', () => {
		const cached = makeDemoTokenResponse({
			role: 'Admin',
			userId: 'adm-001',
		});
		service.switchPersona('Admin').subscribe();
		httpTesting
			.expectOne(`${API_BASE_URLS.BILLING}/api/auth/demo-token`)
			.flush(cached);

		let result: DemoTokenResponse | undefined;
		service.ensureAuthenticated('Family').subscribe((res) => {
			result = res;
		});

		httpTesting.expectNone(`${API_BASE_URLS.BILLING}/api/auth/demo-token`);
		expect(result).toEqual(cached);
	});

	it('bootstraps default role from ensureAuthenticated when unauthenticated', () => {
		const bootstrapped = makeDemoTokenResponse();
		let result: DemoTokenResponse | undefined;

		service.ensureAuthenticated().subscribe((res) => {
			result = res;
		});

		const req = httpTesting.expectOne(
			`${API_BASE_URLS.BILLING}/api/auth/demo-token`
		);
		expect(req.request.body).toEqual({ role: 'Family' });
		req.flush(bootstrapped);

		expect(result).toEqual(bootstrapped);
		expect(service.isFamily()).toBe(true);
	});

	it('clears session state and sessionStorage via clearSession', () => {
		service.switchPersona('Family').subscribe();
		httpTesting
			.expectOne(`${API_BASE_URLS.BILLING}/api/auth/demo-token`)
			.flush(makeDemoTokenResponse());

		service.clearSession();

		expect(service.session()).toBeNull();
		expect(service.isAuthenticated()).toBe(false);
		expect(sessionStorage.getItem(AUTH_SESSION_STORAGE_KEY)).toBeNull();
	});

	it('hydrates a valid session from sessionStorage on startup', () => {
		const stored = makeDemoTokenResponse({
			role: 'Admin',
			userId: 'adm-001',
		});
		sessionStorage.setItem(
			AUTH_SESSION_STORAGE_KEY,
			JSON.stringify(stored)
		);

		TestBed.resetTestingModule();
		TestBed.configureTestingModule({
			providers: [provideHttpClient(), provideHttpClientTesting()],
		});
		const hydrated = TestBed.inject(AuthService);
		httpTesting = TestBed.inject(HttpTestingController);

		expect(hydrated.session()).toEqual(stored);
		expect(hydrated.isAdmin()).toBe(true);
	});

	it.each<{ label: string; raw: string }>([
		{ label: 'malformed JSON', raw: '{not-valid-json' },
		{
			label: 'invalid role value',
			raw: JSON.stringify({
				token: 'abc',
				role: 'SuperUser',
				userId: 'u1',
				displayName: 'Bad',
				email: 'bad@example.com',
			}),
		},
		{
			label: 'empty token',
			raw: JSON.stringify({
				token: '   ',
				role: 'Family',
				userId: 'fam-001',
				displayName: 'Jordan',
				email: 'jordan@example.com',
			}),
		},
		{ label: 'null JSON literal', raw: 'null' },
	])('ignores and cleans corrupt stored session ($label)', ({ raw }) => {
		sessionStorage.setItem(AUTH_SESSION_STORAGE_KEY, raw);

		TestBed.resetTestingModule();
		TestBed.configureTestingModule({
			providers: [provideHttpClient(), provideHttpClientTesting()],
		});
		const fresh = TestBed.inject(AuthService);
		httpTesting = TestBed.inject(HttpTestingController);

		expect(fresh.session()).toBeNull();
		expect(fresh.isAuthenticated()).toBe(false);
	});
});
