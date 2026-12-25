import { provideHttpClient } from '@angular/common/http';
import {
	HttpTestingController,
	provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import {
	type ActivatedRouteSnapshot,
	Router,
	type RouterStateSnapshot,
	UrlTree,
	provideRouter,
} from '@angular/router';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { API_BASE_URLS } from '../constants/domain.constants';
import type { UserRole } from '../models/domain.models';
import { AuthService } from '../services/auth.service';
import { DEFAULT_FAMILY_ROUTE, adminGuard } from './admin.guard';

describe('adminGuard', () => {
	let authService: AuthService;
	let httpTesting: HttpTestingController;
	let router: Router;

	const dummyRoute = {} as ActivatedRouteSnapshot;
	const dummyState = { url: '/admin/reconciliation' } as RouterStateSnapshot;

	beforeEach(() => {
		sessionStorage.clear();
		TestBed.configureTestingModule({
			providers: [
				provideRouter([]),
				provideHttpClient(),
				provideHttpClientTesting(),
			],
		});
		authService = TestBed.inject(AuthService);
		httpTesting = TestBed.inject(HttpTestingController);
		router = TestBed.inject(Router);
	});

	afterEach(() => {
		httpTesting.verify();
		sessionStorage.clear();
	});

	function setRole(role: UserRole): void {
		authService.switchPersona(role).subscribe();
		httpTesting
			.expectOne(`${API_BASE_URLS.BILLING}/api/auth/demo-token`)
			.flush({
				token: `jwt-${role.toLowerCase()}`,
				role,
				userId: role === 'Admin' ? 'adm-001' : 'fam-001',
				displayName: role,
				email: `${role.toLowerCase()}@example.com`,
			});
	}

	it('allows navigation when the active persona is Admin', () => {
		setRole('Admin');

		const decision = TestBed.runInInjectionContext(() =>
			adminGuard(dummyRoute, dummyState)
		);

		expect(decision).toBe(true);
	});

	it.each<{ label: string; role: UserRole | null }>([
		{ label: 'unauthenticated caller', role: null },
		{ label: 'Family persona', role: 'Family' },
	])('redirects $label to /family via UrlTree', ({ role }) => {
		if (role !== null) {
			setRole(role);
		}

		const decision = TestBed.runInInjectionContext(() =>
			adminGuard(dummyRoute, dummyState)
		);

		expect(decision).toBeInstanceOf(UrlTree);
		expect(router.serializeUrl(decision as UrlTree)).toBe(
			DEFAULT_FAMILY_ROUTE
		);
	});
});
