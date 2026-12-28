import '@testing-library/jest-dom/vitest';
import { provideHttpClient } from '@angular/common/http';
import {
	HttpTestingController,
	provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { render, screen } from '@testing-library/angular';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { API_BASE_URLS } from '../../../core/constants/domain.constants';
import type {
	Institution,
	PaymentPlanTemplate,
} from '../../../core/models/domain.models';
import { LiveAnnouncerService } from '../../../core/services/live-announcer.service';
import {
	AdminPlansComponent,
	parseDollarsToCents,
} from './admin-plans.component';

function makeInstitution(overrides: Partial<Institution> = {}): Institution {
	return {
		id: 'INST-K12-LINCOLN',
		name: 'Lincoln Prep Academy',
		institutionType: 'K12',
		termLabel: '2026–2027',
		...overrides,
	};
}

function makePlan(
	overrides: Partial<PaymentPlanTemplate> = {}
): PaymentPlanTemplate {
	return {
		id: 'PLAN-K12-10MO',
		institutionId: 'INST-K12-LINCOLN',
		name: 'K-12 10-Month Plan',
		description: 'Ten equal monthly installments.',
		totalTuitionCents: 840_000,
		enrollmentFeeCents: 4_500,
		installmentCount: 10,
		currency: 'USD',
		allowAutopay: true,
		createdAtUtc: '2026-08-01T00:00:00Z',
		...overrides,
	};
}

describe('parseDollarsToCents', () => {
	it.each([
		['8400.00', 840_000],
		['19.99', 1_999],
		['45.5', 4_550],
		['0', 0],
		['$1,250.25', 125_025],
		['-10.00', null],
		['12.345', null],
		['abc', null],
		['', null],
	])('parses %s into exact integer cents %s', (input, expected) => {
		expect(parseDollarsToCents(input)).toBe(expected);
	});
});

describe('AdminPlansComponent', () => {
	let httpTesting: HttpTestingController;
	let announcer: LiveAnnouncerService;

	afterEach(() => {
		httpTesting?.verify();
	});

	async function renderAdminPlans() {
		const rendered = await render(AdminPlansComponent, {
			providers: [provideHttpClient(), provideHttpClientTesting()],
		});
		httpTesting = TestBed.inject(HttpTestingController);
		announcer = TestBed.inject(LiveAnnouncerService);
		return rendered;
	}

	function flushInitialLoads(
		institutions: readonly Institution[] = [
			makeInstitution(),
			makeInstitution({
				id: 'INST-HED-HEARTLAND',
				name: 'Heartland State University',
				institutionType: 'HigherEd',
				termLabel: 'Fall 2026',
			}),
		],
		plans: readonly PaymentPlanTemplate[] = [
			makePlan(),
			makePlan({
				id: 'PLAN-HED-4MO',
				institutionId: 'INST-HED-HEARTLAND',
				name: 'Higher-Ed Semester 4-Pay',
				totalTuitionCents: 625_000,
				enrollmentFeeCents: 3_500,
				installmentCount: 4,
				allowAutopay: false,
			}),
		]
	): void {
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.BILLING}/api/institutions`,
			})
			.flush(institutions);
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.BILLING}/api/plans`,
			})
			.flush(plans);
	}

	it('loads institutions and plan templates and filters cleanly by K-12 and Higher-Ed', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderAdminPlans();

		flushInitialLoads();
		fixture.detectChanges();

		expect(
			await screen.findByText('K-12 10-Month Plan')
		).toBeInTheDocument();
		expect(
			screen.getByText('Higher-Ed Semester 4-Pay')
		).toBeInTheDocument();

		await user.click(screen.getByRole('button', { name: 'K-12' }));
		expect(screen.getByText('K-12 10-Month Plan')).toBeInTheDocument();
		expect(
			screen.queryByText('Higher-Ed Semester 4-Pay')
		).not.toBeInTheDocument();

		await user.click(screen.getByRole('button', { name: 'Higher-Ed' }));
		fixture.detectChanges();
		expect(
			screen.getByText('Higher-Ed Semester 4-Pay')
		).toBeInTheDocument();
		expect(
			screen.queryByText('K-12 10-Month Plan')
		).not.toBeInTheDocument();
		await vi.waitFor(() => {
			expect(announcer.politeMessage()).toBe(
				'Showing 1 payment plan template for Higher-Ed.'
			);
		});

		await user.click(
			screen.getByRole('button', { name: 'All Institutions' })
		);
		fixture.detectChanges();
		expect(screen.getByText('K-12 10-Month Plan')).toBeInTheDocument();
		expect(
			screen.getByText('Higher-Ed Semester 4-Pay')
		).toBeInTheDocument();
		await vi.waitFor(() => {
			expect(announcer.politeMessage()).toBe(
				'Showing 2 payment plan templates for all institutions.'
			);
		});
	});

	it('creates a plan template with exact integer cents and toggles allowAutopay', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderAdminPlans();

		flushInitialLoads();
		fixture.detectChanges();

		await user.selectOptions(
			screen.getByRole('combobox', { name: /^institution$/i }),
			'INST-HED-HEARTLAND'
		);
		await user.type(
			screen.getByLabelText(/plan name/i),
			'Spring 2027 6-Pay'
		);
		await user.type(
			screen.getByLabelText(/description/i),
			'Six monthly payments'
		);

		const tuitionInput = screen.getByLabelText(/total tuition/i);
		await user.clear(tuitionInput);
		await user.type(tuitionInput, '6000.99');

		const feeInput = screen.getByLabelText(/enrollment fee/i);
		await user.clear(feeInput);
		await user.type(feeInput, '25.50');

		const installmentsInput = screen.getByLabelText(/installment count/i);
		await user.clear(installmentsInput);
		await user.type(installmentsInput, '6');

		const autopaySwitch = screen.getByRole('switch', {
			name: /allow autopay enrollment/i,
		});
		await user.click(autopaySwitch);
		expect(autopaySwitch).toHaveAttribute('aria-checked', 'false');

		await user.click(
			screen.getByRole('button', { name: /create plan template/i })
		);

		const createReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/plans`,
		});
		expect(createReq.request.body).toEqual({
			institutionId: 'INST-HED-HEARTLAND',
			name: 'Spring 2027 6-Pay',
			description: 'Six monthly payments',
			totalTuitionCents: 600_099,
			enrollmentFeeCents: 2_550,
			installmentCount: 6,
			allowAutopay: false,
		});

		createReq.flush(
			makePlan({
				id: 'PLAN-SPRING-6',
				institutionId: 'INST-HED-HEARTLAND',
				name: 'Spring 2027 6-Pay',
				description: 'Six monthly payments',
				totalTuitionCents: 600_099,
				enrollmentFeeCents: 2_550,
				installmentCount: 6,
				allowAutopay: false,
			})
		);
		fixture.detectChanges();

		expect(
			await screen.findByText('Spring 2027 6-Pay')
		).toBeInTheDocument();
		expect(announcer.politeMessage()).toMatch(
			/created plan spring 2027 6-pay/i
		);
	});

	it('shows submit-triggered inline field validation errors without duplicate role="alert"', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderAdminPlans();

		flushInitialLoads();
		fixture.detectChanges();

		const tuitionInput = screen.getByLabelText(/total tuition/i);
		await user.clear(tuitionInput);
		await user.type(tuitionInput, '0');

		const installmentsInput = screen.getByLabelText(/installment count/i);
		await user.clear(installmentsInput);
		await user.type(installmentsInput, '30');

		await user.click(
			screen.getByRole('button', { name: /create plan template/i })
		);
		fixture.detectChanges();

		const nameInput = screen.getByLabelText(/plan name/i);
		expect(nameInput).toHaveAttribute('aria-invalid', 'true');
		expect(nameInput).toHaveAccessibleDescription('Plan name is required.');
		expect(tuitionInput).toHaveAttribute('aria-invalid', 'true');
		expect(installmentsInput).toHaveAttribute('aria-invalid', 'true');

		const errorBanner = await screen.findByTestId(
			'create-plan-error-banner'
		);
		expect(errorBanner).not.toHaveAttribute('role');
		expect(errorBanner).toHaveTextContent(/fix highlighted fields/i);
		expect(announcer.assertiveMessage()).toMatch(/fix highlighted fields/i);
	});

	it('triggers Autopay batch sweep, displays queued/skipped counts, and reports API errors inline', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderAdminPlans();

		flushInitialLoads();
		fixture.detectChanges();

		const sweepBtn = screen.getByRole('button', {
			name: /run autopay batch sweep/i,
		});
		await user.click(sweepBtn);

		const sweepReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.BILLING}/api/autopay/run`,
		});
		sweepReq.flush({
			queuedCount: 2,
			skippedCount: 1,
			paymentIds: ['PAY-AUTO-1', 'PAY-AUTO-2'],
		});
		fixture.detectChanges();

		const panel = await screen.findByTestId('autopay-result-panel');
		expect(panel).toHaveTextContent(/PAY-AUTO-1, PAY-AUTO-2/);
		expect(announcer.politeMessage()).toMatch(
			/autopay sweep completed: 2 payments queued, 1 skipped/i
		);

		await user.click(sweepBtn);
		httpTesting
			.expectOne({
				method: 'POST',
				url: `${API_BASE_URLS.BILLING}/api/autopay/run`,
			})
			.flush(
				{ error: 'Billing outbox unavailable' },
				{ status: 503, statusText: 'Service Unavailable' }
			);
		fixture.detectChanges();

		const errBanner = await screen.findByTestId('autopay-error-banner');
		expect(errBanner).not.toHaveAttribute('role');
		expect(errBanner).toHaveTextContent(/billing outbox unavailable/i);
		expect(announcer.assertiveMessage()).toMatch(
			/billing outbox unavailable/i
		);
	});
});
