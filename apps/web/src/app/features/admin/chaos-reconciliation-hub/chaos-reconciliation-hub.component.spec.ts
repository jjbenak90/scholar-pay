import '@testing-library/jest-dom/vitest';
import { provideHttpClient } from '@angular/common/http';
import {
	HttpTestingController,
	provideHttpClientTesting,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { render, screen } from '@testing-library/angular';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';
import { API_BASE_URLS } from '../../../core/constants/domain.constants';
import type {
	ChaosSettings,
	ReconciliationSummary,
} from '../../../core/models/domain.models';
import { LiveAnnouncerService } from '../../../core/services/live-announcer.service';
import {
	ChaosReconciliationHubComponent,
	formatDriftValueText,
	formatFailureRateValueText,
	formatLatencyValueText,
	isChaosActive,
} from './chaos-reconciliation-hub.component';

function makeChaosSettings(
	overrides: Partial<ChaosSettings> = {}
): ChaosSettings {
	return {
		gatewayFailureRatePercent: 0,
		gatewayLatencyMs: 0,
		injectDuplicateWebhook: false,
		dropSettlementWebhook: false,
		amountDriftCents: 0,
		...overrides,
	};
}

function makeSummary(
	overrides: Partial<ReconciliationSummary> = {}
): ReconciliationSummary {
	return {
		totalLedgerEntries: 12,
		totalGatewaySettlements: 11,
		matchedCount: 10,
		openExceptionCount: 2,
		resolvedExceptionCount: 3,
		totalExpectedCents: 1_200_000,
		totalSettledCents: 1_195_000,
		netDriftCents: -5_000,
		openByType: {
			MISSING_SETTLEMENT: 1,
			DUPLICATE_CHARGE: 0,
			AMOUNT_MISMATCH: 1,
			ORPHAN_SETTLEMENT: 0,
			DLQ_FAILURE: 0,
		},
		...overrides,
	};
}

describe('Chaos simulator formatting helpers', () => {
	it.each([
		[0, '0 percent failure rate, healthy'],
		[35, '35 percent HTTP 503 failure rate'],
		[100, '100 percent HTTP 503 failure rate'],
	])('formats failure rate %i as %s', (value, expected) => {
		expect(formatFailureRateValueText(value)).toBe(expected);
	});

	it.each([
		[0, 'No artificial delay'],
		[1_500, '1,500 milliseconds artificial delay'],
	])('formats latency %i as %s', (value, expected) => {
		expect(formatLatencyValueText(value)).toBe(expected);
	});

	it.each([
		[0, 'No amount drift'],
		[500, '+$5.00 settlement drift'],
		[-250, '-$2.50 settlement drift'],
	])('formats drift %i as %s', (value, expected) => {
		expect(formatDriftValueText(value)).toBe(expected);
	});

	it('detects active vs healthy chaos settings accurately', () => {
		expect(isChaosActive(makeChaosSettings())).toBe(false);
		expect(
			isChaosActive(makeChaosSettings({ gatewayFailureRatePercent: 10 }))
		).toBe(true);
		expect(
			isChaosActive(makeChaosSettings({ dropSettlementWebhook: true }))
		).toBe(true);
		expect(
			isChaosActive(makeChaosSettings({ amountDriftCents: -100 }))
		).toBe(true);
	});
});

describe('ChaosReconciliationHubComponent', () => {
	let httpTesting: HttpTestingController;
	let announcer: LiveAnnouncerService;

	afterEach(() => {
		httpTesting?.verify();
	});

	async function renderHub() {
		const rendered = await render(ChaosReconciliationHubComponent, {
			providers: [provideHttpClient(), provideHttpClientTesting()],
		});
		httpTesting = TestBed.inject(HttpTestingController);
		announcer = TestBed.inject(LiveAnnouncerService);
		return rendered;
	}

	function flushInitialLoads(
		chaos: ChaosSettings = makeChaosSettings(),
		summary: ReconciliationSummary = makeSummary()
	): void {
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/admin/chaos`,
			})
			.flush(chaos);
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/summary`,
			})
			.flush(summary);
	}

	it('loads telemetry, renders static-label sliders with aria-valuetext, and links Aspire Dashboard', async () => {
		const { fixture } = await renderHub();
		flushInitialLoads();
		fixture.detectChanges();

		expect(
			await screen.findByRole('heading', {
				level: 1,
				name: /chaos simulator & reconciliation hub/i,
			})
		).toBeInTheDocument();

		const aspireLink = screen.getByRole('link', {
			name: /open aspire dashboard/i,
		});
		expect(aspireLink).toHaveAttribute(
			'href',
			API_BASE_URLS.ASPIRE_DASHBOARD
		);

		const failureSlider = screen.getByRole('slider', {
			name: /gateway 503 failure rate/i,
		});
		expect(failureSlider).toHaveAttribute(
			'aria-valuetext',
			'0 percent failure rate, healthy'
		);

		const latencySlider = screen.getByRole('slider', {
			name: /artificial gateway latency/i,
		});
		expect(latencySlider).toHaveAttribute(
			'aria-valuetext',
			'No artificial delay'
		);

		const driftSlider = screen.getByRole('slider', {
			name: /settlement amount drift/i,
		});
		expect(driftSlider).toHaveAttribute(
			'aria-valuetext',
			'No amount drift'
		);

		expect(announcer.politeMessage()).toBe(
			'Loaded reconciliation telemetry: 2 open exceptions.'
		);
	});

	it('updates toggles and sliders, applies chaos settings via PUT, and resets to healthy via POST', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderHub();
		flushInitialLoads();
		fixture.detectChanges();

		const failureSlider = screen.getByRole('slider', {
			name: /gateway 503 failure rate/i,
		}) as HTMLInputElement;
		failureSlider.value = '40';
		failureSlider.dispatchEvent(new Event('input'));

		const latencySlider = screen.getByRole('slider', {
			name: /artificial gateway latency/i,
		}) as HTMLInputElement;
		latencySlider.value = '1500';
		latencySlider.dispatchEvent(new Event('input'));

		const driftSlider = screen.getByRole('slider', {
			name: /settlement amount drift/i,
		}) as HTMLInputElement;
		driftSlider.value = '500';
		driftSlider.dispatchEvent(new Event('input'));

		const dupSwitch = screen.getByRole('switch', {
			name: /inject duplicate settlement webhooks/i,
		});
		await user.click(dupSwitch);
		fixture.detectChanges();

		expect(failureSlider).toHaveAttribute(
			'aria-valuetext',
			'40 percent HTTP 503 failure rate'
		);
		expect(latencySlider).toHaveAttribute(
			'aria-valuetext',
			'1,500 milliseconds artificial delay'
		);
		expect(driftSlider).toHaveAttribute(
			'aria-valuetext',
			'+$5.00 settlement drift'
		);
		expect(screen.getByText('Unsaved Changes')).toBeInTheDocument();

		await user.click(
			screen.getByRole('button', { name: /apply chaos settings/i })
		);

		const putReq = httpTesting.expectOne({
			method: 'PUT',
			url: `${API_BASE_URLS.RECONCILIATION}/api/admin/chaos`,
		});
		expect(putReq.request.body).toEqual({
			gatewayFailureRatePercent: 40,
			gatewayLatencyMs: 1500,
			injectDuplicateWebhook: true,
			dropSettlementWebhook: false,
			amountDriftCents: 500,
		});
		putReq.flush(putReq.request.body as ChaosSettings);
		fixture.detectChanges();

		expect(screen.getByText('Chaos Active')).toBeInTheDocument();
		expect(announcer.politeMessage()).toBe(
			'Chaos fault injection updated.'
		);

		await user.click(
			screen.getByRole('button', { name: /reset to healthy/i })
		);
		const resetReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.RECONCILIATION}/api/admin/chaos/reset`,
		});
		resetReq.flush(makeChaosSettings());
		fixture.detectChanges();

		expect(screen.getByText('Healthy Baseline')).toBeInTheDocument();
		expect(announcer.politeMessage()).toBe(
			'Chaos simulator reset to healthy baseline.'
		);
	});

	it('applies a quick fault preset and runs a reconciliation sweep with telemetry update', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderHub();
		flushInitialLoads();
		fixture.detectChanges();

		await user.click(
			screen.getByRole('button', { name: /drop settlement webhooks/i })
		);
		const presetPut = httpTesting.expectOne({
			method: 'PUT',
			url: `${API_BASE_URLS.RECONCILIATION}/api/admin/chaos`,
		});
		expect(presetPut.request.body).toMatchObject({
			dropSettlementWebhook: true,
		});
		presetPut.flush(presetPut.request.body as ChaosSettings);
		fixture.detectChanges();

		expect(announcer.politeMessage()).toBe(
			'Applied preset Drop Settlement Webhooks.'
		);

		await user.click(
			screen.getByRole('button', { name: /run reconciliation sweep/i })
		);
		const sweepReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/sweep`,
		});
		sweepReq.flush({
			newlyRaisedCount: 1,
			autoResolvedCount: 0,
			summary: makeSummary({ openExceptionCount: 3 }),
		});
		fixture.detectChanges();

		expect(
			await screen.findByTestId('sweep-result-banner')
		).toHaveTextContent(/1 new exception raised/i);
		expect(announcer.politeMessage()).toBe(
			'Reconciliation sweep completed: 1 new exception raised, 0 auto-resolved.'
		);
	});

	it('surfaces chaos and sweep API errors inline without duplicate role="alert"', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderHub();
		flushInitialLoads();
		fixture.detectChanges();

		await user.click(
			screen.getByRole('button', { name: /apply chaos settings/i })
		);
		httpTesting
			.expectOne({
				method: 'PUT',
				url: `${API_BASE_URLS.RECONCILIATION}/api/admin/chaos`,
			})
			.flush(
				{ detail: 'Gateway.Mock unreachable' },
				{ status: 502, statusText: 'Bad Gateway' }
			);
		fixture.detectChanges();

		const chaosErr = await screen.findByTestId('chaos-error-banner');
		expect(chaosErr).not.toHaveAttribute('role');
		expect(chaosErr).toHaveTextContent(/gateway\.mock unreachable/i);
		expect(announcer.assertiveMessage()).toMatch(
			/gateway\.mock unreachable/i
		);

		await user.click(
			screen.getByRole('button', { name: /run reconciliation sweep/i })
		);
		httpTesting
			.expectOne({
				method: 'POST',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/sweep`,
			})
			.flush(
				{ title: 'Sweep failed' },
				{ status: 500, statusText: 'Internal Server Error' }
			);
		fixture.detectChanges();

		const sweepErr = await screen.findByTestId('sweep-error-banner');
		expect(sweepErr).not.toHaveAttribute('role');
		expect(sweepErr).toHaveTextContent(/sweep failed/i);
		expect(announcer.assertiveMessage()).toMatch(/sweep failed/i);
	});

	it('handles initial load failure, refresh recovery, drop-webhook toggle, and reset failure', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderHub();

		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/admin/chaos`,
			})
			.flush(
				{ error: 'Reconciliation service offline' },
				{ status: 503, statusText: 'Service Unavailable' }
			);
		for (const req of httpTesting.match({
			method: 'GET',
			url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/summary`,
		})) {
			if (!req.cancelled) {
				req.flush(makeSummary());
			}
		}
		fixture.detectChanges();

		const loadErr = await screen.findByTestId('hub-load-error');
		expect(loadErr).not.toHaveAttribute('role');
		expect(loadErr).toHaveTextContent(/reconciliation service offline/i);

		await user.click(
			screen.getByRole('button', { name: /refresh telemetry/i })
		);
		flushInitialLoads(
			makeChaosSettings(),
			makeSummary({ openExceptionCount: 1, netDriftCents: 0 })
		);
		fixture.detectChanges();

		expect(screen.queryByTestId('hub-load-error')).not.toBeInTheDocument();
		expect(announcer.politeMessage()).toBe(
			'Loaded reconciliation telemetry: 1 open exception.'
		);

		await user.click(
			screen.getByRole('switch', {
				name: /drop outbound settlement webhooks/i,
			})
		);
		fixture.detectChanges();
		expect(screen.getByText('Unsaved Changes')).toBeInTheDocument();

		await user.click(
			screen.getByRole('button', { name: /reset to healthy/i })
		);
		httpTesting
			.expectOne({
				method: 'POST',
				url: `${API_BASE_URLS.RECONCILIATION}/api/admin/chaos/reset`,
			})
			.flush(
				{ detail: 'Reset rejected' },
				{ status: 500, statusText: 'Internal Server Error' }
			);
		fixture.detectChanges();

		expect(
			await screen.findByTestId('chaos-error-banner')
		).toHaveTextContent(/reset rejected/i);
	});
});
