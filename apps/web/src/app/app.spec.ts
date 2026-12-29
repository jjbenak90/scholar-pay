import '@testing-library/jest-dom/vitest';
import { provideHttpClient } from '@angular/common/http';
import {
	HttpTestingController,
	provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { render, screen } from '@testing-library/angular';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { App } from './app';
import { routes } from './app.routes';
import { API_BASE_URLS } from './core/constants/domain.constants';
import {
	type RealtimeHubConnection,
	SIGNALR_CONNECTION_FACTORY,
} from './core/services/payment-realtime.service';

function makeStubHubConnection(): RealtimeHubConnection {
	return {
		start: vi.fn<() => Promise<void>>().mockResolvedValue(undefined),
		stop: vi.fn<() => Promise<void>>().mockResolvedValue(undefined),
		on: vi.fn(),
		onreconnecting: vi.fn(),
		onreconnected: vi.fn(),
		onclose: vi.fn(),
	};
}

describe('App shell', () => {
	let httpTesting: HttpTestingController;

	beforeEach(() => {
		sessionStorage.clear();
	});

	afterEach(() => {
		httpTesting?.verify();
		sessionStorage.clear();
	});

	async function renderShell() {
		const rendered = await render(App, {
			providers: [
				provideRouter(routes),
				provideHttpClient(),
				provideHttpClientTesting(),
				{
					provide: SIGNALR_CONNECTION_FACTORY,
					useValue: () => makeStubHubConnection(),
				},
			],
		});
		httpTesting = TestBed.inject(HttpTestingController);
		return rendered;
	}

	it('renders accessible landmarks, inline skip link, unconditionally mounted live regions, and persona switcher', async () => {
		await renderShell();

		const skipLink = await screen.findByRole('link', {
			name: /skip to main content/i,
		});
		expect(skipLink).toHaveAttribute('href', '#main-content');
		expect(skipLink).toHaveAttribute('tabindex', '0');

		expect(screen.getByRole('banner')).toBeInTheDocument();
		expect(
			screen.getByRole('navigation', { name: /primary/i })
		).toBeInTheDocument();
		expect(screen.getByRole('main')).toHaveAttribute('id', 'main-content');
		expect(screen.getByRole('main')).toHaveAttribute('tabindex', '-1');

		const politeRegion = screen.getByRole('status');
		const assertiveRegion = screen.getByRole('alert');
		expect(politeRegion).toHaveAttribute('aria-atomic', 'true');
		expect(politeRegion).not.toHaveAttribute('aria-live');
		expect(politeRegion).toHaveTextContent(
			/select family or admin to sign in/i
		);
		expect(assertiveRegion).toHaveAttribute('aria-atomic', 'true');
		expect(assertiveRegion).not.toHaveAttribute('aria-live');
		expect(assertiveRegion).toHaveTextContent('');

		expect(
			screen.getByRole('group', { name: /demo persona switcher/i })
		).toBeInTheDocument();
		expect(
			screen.queryByRole('link', { name: /reconciliation/i })
		).not.toBeInTheDocument();
	});

	it('focuses the inline skip link on Tab and moves focus to #main-content on Enter', async () => {
		const user = userEvent.setup();
		await renderShell();

		await user.tab();
		const skipLink = await screen.findByRole('link', {
			name: /skip to main content/i,
		});
		expect(skipLink).toHaveFocus();

		await user.keyboard('{Enter}');
		expect(screen.getByRole('main')).toHaveFocus();
	});

	function flushOptionalRouteLoads(): void {
		const arrayUrls = [
			`${API_BASE_URLS.BILLING}/api/institutions`,
			`${API_BASE_URLS.BILLING}/api/enrollments`,
			`${API_BASE_URLS.BILLING}/api/payment-methods`,
			`${API_BASE_URLS.BILLING}/api/payments`,
			`${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions`,
			`${API_BASE_URLS.RECONCILIATION}/api/audit?limit=25`,
		];
		for (const url of arrayUrls) {
			for (const req of httpTesting.match({ method: 'GET', url })) {
				if (!req.cancelled) {
					req.flush([]);
				}
			}
		}
		for (const req of httpTesting.match({
			method: 'GET',
			url: `${API_BASE_URLS.RECONCILIATION}/api/admin/chaos`,
		})) {
			if (!req.cancelled) {
				req.flush({
					gatewayFailureRatePercent: 0,
					gatewayLatencyMs: 0,
					injectDuplicateWebhook: false,
					dropSettlementWebhook: false,
					amountDriftCents: 0,
				});
			}
		}
		for (const req of httpTesting.match({
			method: 'GET',
			url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/summary`,
		})) {
			if (!req.cancelled) {
				req.flush({
					totalLedgerEntries: 0,
					totalGatewaySettlements: 0,
					matchedCount: 0,
					openExceptionCount: 0,
					resolvedExceptionCount: 0,
					totalExpectedCents: 0,
					totalSettledCents: 0,
					netDriftCents: 0,
					openByType: {
						MISSING_SETTLEMENT: 0,
						DUPLICATE_CHARGE: 0,
						AMOUNT_MISMATCH: 0,
						ORPHAN_SETTLEMENT: 0,
						DLQ_FAILURE: 0,
					},
				});
			}
		}
	}

	it('switches persona to Admin, shows admin links, connects realtime, and signs back out cleanly', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderShell();

		const adminButton = screen.getByRole('button', { name: 'Admin' });
		await user.click(adminButton);

		const req = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/auth/demo-token`,
		});
		expect(req.request.body).toEqual({ role: 'Admin' });
		req.flush({
			token: 'eyJhbGciOiJIUzI1NiJ9.admin.sig',
			role: 'Admin',
			userId: 'USER-ADMIN-01',
			displayName: 'Morgan Taylor (Ops Admin)',
			email: 'morgan.taylor@scholarpay.edu',
			expiresAtUtc: '2026-12-26T00:00:00Z',
		});
		fixture.detectChanges();
		flushOptionalRouteLoads();

		expect(
			await screen.findByRole('link', { name: /plans & autopay/i })
		).toBeInTheDocument();
		expect(
			screen.getByRole('link', { name: /reconciliation/i })
		).toBeInTheDocument();
		await vi.waitFor(() => {
			fixture.detectChanges();
			expect(screen.getByRole('status')).toHaveTextContent(
				/signed in as morgan taylor/i
			);
		});
		expect(adminButton).toHaveAttribute('aria-current', 'true');

		const signOutButton = screen.getByRole('button', { name: /sign out/i });
		await user.click(signOutButton);
		fixture.detectChanges();
		flushOptionalRouteLoads();

		expect(
			screen.queryByRole('link', { name: /reconciliation/i })
		).not.toBeInTheDocument();
		expect(screen.getByRole('status')).toHaveTextContent(/signed out/i);
	});

	it('switches persona to Family and navigates to Family Portal without admin links', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderShell();

		await user.click(screen.getByRole('button', { name: 'Family' }));

		const req = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/auth/demo-token`,
		});
		expect(req.request.body).toEqual({ role: 'Family' });
		req.flush({
			token: 'eyJhbGciOiJIUzI1NiJ9.family.sig',
			role: 'Family',
			userId: 'USER-FAM-01',
			displayName: 'Alex Rivera (Parent)',
			email: 'alex.rivera@example.com',
			expiresAtUtc: '2026-12-26T00:00:00Z',
		});
		fixture.detectChanges();
		flushOptionalRouteLoads();
		fixture.detectChanges();

		expect(
			await screen.findByRole('heading', {
				level: 1,
				name: /family tuition portal/i,
			})
		).toBeInTheDocument();
		expect(
			screen.queryByRole('link', { name: /reconciliation/i })
		).not.toBeInTheDocument();
		await vi.waitFor(() => {
			fixture.detectChanges();
			expect(screen.getByRole('status')).toHaveTextContent(
				/signed in as alex rivera|loaded 0 tuition enrollments/i
			);
		});
	});

	it('announces persona-switch errors once via the assertive live region without duplicate role="alert" on the visual banner', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderShell();

		await user.click(screen.getByRole('button', { name: 'Admin' }));

		const req = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/auth/demo-token`,
		});
		req.flush(
			{ title: 'Service Unavailable' },
			{ status: 503, statusText: 'Service Unavailable' }
		);
		fixture.detectChanges();

		const alerts = screen.getAllByRole('alert');
		expect(alerts).toHaveLength(1);
		expect(alerts[0]).toHaveTextContent(
			/unable to switch to admin persona/i
		);

		const banner = screen.getByTestId('shell-error-banner');
		expect(banner).not.toHaveAttribute('role');
		expect(banner).toHaveTextContent(/unable to switch to admin persona/i);
	});
});
