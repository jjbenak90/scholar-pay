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
	AuditEntry,
	ChaosSettings,
	ReconciliationExceptionRecord,
	ReconciliationSummary,
} from '../../../core/models/domain.models';
import { LiveAnnouncerService } from '../../../core/services/live-announcer.service';
import {
	AUDIT_LOG_DEFAULT_LIMIT,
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

function makeException(
	overrides: Partial<ReconciliationExceptionRecord> = {}
): ReconciliationExceptionRecord {
	return {
		id: 'EXC-1001',
		deduplicationKey: 'AMOUNT_MISMATCH:PAY-1001',
		exceptionType: 'AMOUNT_MISMATCH',
		severity: 'High',
		status: 'Open',
		paymentId: 'PAY-1001',
		institutionId: 'INST-K12-LINCOLN',
		expectedAmountCents: 84_450,
		settledAmountCents: 84_950,
		driftAmountCents: 500,
		currency: 'USD',
		gatewayTransactionId: 'GW-TX-1001',
		webhookIds: ['WH-1001'],
		summary:
			'Gateway settled $849.50 against expected $844.50 (+$5.00 drift).',
		internalSnapshotJson: '{"paymentId":"PAY-1001","amountCents":84450}',
		gatewaySnapshotJson:
			'{"gatewayTransactionId":"GW-TX-1001","settledAmountCents":84950}',
		traceId: 'trace-exc-1001',
		raisedAtUtc: '2026-12-28T16:00:00Z',
		resolvedAtUtc: null,
		resolvedBy: null,
		resolutionReasonCode: null,
		resolutionNotes: null,
		...overrides,
	};
}

function makeAuditEntry(overrides: Partial<AuditEntry> = {}): AuditEntry {
	return {
		id: 'AUD-1001',
		actor: 'admin-demo-01',
		action: 'EXCEPTION_RAISED',
		targetId: 'EXC-1001',
		paymentId: 'PAY-1001',
		reasonCode: 'RECONCILIATION_SWEEP',
		notes: 'Detected +$5.00 drift on settlement webhook.',
		traceId: 'trace-aud-1001',
		occurredAtUtc: '2026-12-28T16:00:01Z',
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
		summary: ReconciliationSummary = makeSummary(),
		exceptions: readonly ReconciliationExceptionRecord[] = [
			makeException(),
		],
		auditEntries: readonly AuditEntry[] = [makeAuditEntry()]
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
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions`,
			})
			.flush(exceptions);
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/audit?limit=${AUDIT_LOG_DEFAULT_LIMIT}`,
			})
			.flush(auditEntries);
	}

	function flushAuditRefresh(
		entries: readonly AuditEntry[] = [makeAuditEntry()]
	): void {
		for (const req of httpTesting.match({
			method: 'GET',
			url: `${API_BASE_URLS.RECONCILIATION}/api/audit?limit=${AUDIT_LOG_DEFAULT_LIMIT}`,
		})) {
			if (!req.cancelled) {
				req.flush(entries);
			}
		}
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

		expect(screen.getAllByText('EXC-1001')).toHaveLength(2);
		expect(screen.getAllByText('PAY-1001')).toHaveLength(2);
		expect(screen.getByText('RECONCILIATION_SWEEP')).toBeInTheDocument();
		expect(screen.getByText('trace-aud-1001')).toBeInTheDocument();
		expect(screen.getByText('$844.50')).toBeInTheDocument();
		expect(screen.getByText('$849.50')).toBeInTheDocument();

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
		flushAuditRefresh([
			makeAuditEntry({
				id: 'AUD-1002',
				action: 'CHAOS_CONFIG_UPDATED',
				targetId: 'CHAOS_CONFIG',
				paymentId: null,
				reasonCode: 'CHAOS_UPDATED',
			}),
			makeAuditEntry(),
		]);
		fixture.detectChanges();

		expect(screen.getByText('Chaos Active')).toBeInTheDocument();
		expect(screen.getByText('CHAOS_UPDATED')).toBeInTheDocument();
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
		flushAuditRefresh();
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
		flushAuditRefresh();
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
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions`,
			})
			.flush([
				makeException(),
				makeException({
					id: 'EXC-1002',
					paymentId: 'PAY-1002',
					exceptionType: 'MISSING_SETTLEMENT',
				}),
			]);
		flushAuditRefresh([
			makeAuditEntry({
				id: 'AUD-1003',
				action: 'RECONCILIATION_SWEEP_RUN',
				targetId: 'SWEEP',
				paymentId: null,
				reasonCode: 'MANUAL_SWEEP',
			}),
			makeAuditEntry(),
		]);
		fixture.detectChanges();

		expect(
			await screen.findByTestId('sweep-result-banner')
		).toHaveTextContent(/1 new exception raised/i);
		expect(screen.getByText('EXC-1002')).toBeInTheDocument();
		expect(screen.getByText('MANUAL_SWEEP')).toBeInTheDocument();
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
		for (const req of httpTesting.match({
			method: 'GET',
			url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions`,
		})) {
			if (!req.cancelled) {
				req.flush([]);
			}
		}
		flushAuditRefresh([]);
		fixture.detectChanges();

		const loadErr = await screen.findByTestId('hub-load-error');
		expect(loadErr).not.toHaveAttribute('role');
		expect(loadErr).toHaveTextContent(/reconciliation service offline/i);

		await user.click(
			screen.getByRole('button', { name: /refresh telemetry/i })
		);
		flushInitialLoads(
			makeChaosSettings(),
			makeSummary({ openExceptionCount: 1, netDriftCents: 0 }),
			[],
			[]
		);
		fixture.detectChanges();

		expect(
			screen.getByText(/no reconciliation exceptions recorded yet/i)
		).toBeInTheDocument();
		expect(
			screen.getByText(/no audit entries recorded yet/i)
		).toBeInTheDocument();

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

	it('filters the exception queue by status, type, and payment ID, clears filters, and surfaces filter errors inline', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderHub();
		flushInitialLoads();
		fixture.detectChanges();

		await user.click(screen.getByRole('button', { name: 'Open' }));
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions?status=Open`,
			})
			.flush([makeException()]);
		fixture.detectChanges();
		expect(announcer.politeMessage()).toBe(
			'Showing 1 reconciliation exception.'
		);

		await user.selectOptions(
			screen.getByLabelText(/exception type/i),
			'MISSING_SETTLEMENT'
		);
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions?status=Open&exceptionType=MISSING_SETTLEMENT`,
			})
			.flush([]);
		fixture.detectChanges();
		expect(
			screen.getByText(
				/no reconciliation exceptions match the active filters/i
			)
		).toBeInTheDocument();
		expect(announcer.politeMessage()).toBe(
			'Showing 0 reconciliation exceptions.'
		);

		await user.type(screen.getByLabelText(/payment id/i), 'PAY-9999');
		await user.click(screen.getByRole('button', { name: /filter queue/i }));
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions?status=Open&exceptionType=MISSING_SETTLEMENT&paymentId=PAY-9999`,
			})
			.flush(
				{ detail: 'Exception filter query timed out' },
				{ status: 504, statusText: 'Gateway Timeout' }
			);
		fixture.detectChanges();

		const filterErr = await screen.findByTestId('exceptions-error-banner');
		expect(filterErr).not.toHaveAttribute('role');
		expect(filterErr).toHaveTextContent(/filter query timed out/i);
		expect(announcer.assertiveMessage()).toMatch(/filter query timed out/i);

		await user.click(
			screen.getByRole('button', { name: /clear filters/i })
		);
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions`,
			})
			.flush([makeException()]);
		fixture.detectChanges();

		expect(
			screen.queryByTestId('exceptions-error-banner')
		).not.toBeInTheDocument();
		expect(screen.getAllByText('EXC-1001')).toHaveLength(2);
	});

	it('opens the Reconciliation Diff Drawer, renders side-by-side snapshots, copies traceId, shows terminal resolution record, and restores focus on Escape', async () => {
		const user = userEvent.setup();
		const writeTextMock = vi
			.fn<(text: string) => Promise<void>>()
			.mockResolvedValue(undefined);
		Object.defineProperty(navigator, 'clipboard', {
			value: { writeText: writeTextMock },
			configurable: true,
		});

		const { fixture } = await renderHub();
		flushInitialLoads(makeChaosSettings(), makeSummary(), [
			makeException(),
			makeException({
				id: 'EXC-2002',
				paymentId: 'PAY-2002',
				status: 'Resolved',
				internalSnapshotJson: null,
				gatewaySnapshotJson: null,
				resolvedBy: 'admin-demo-01',
				resolutionReasonCode: 'MANUAL_BANK_VERIFICATION',
				resolutionNotes: 'Confirmed with settlement bank.',
			}),
		]);
		fixture.detectChanges();

		const inspectBtn = screen.getByRole('button', {
			name: /inspect diff for exc-1001/i,
		});
		await user.click(inspectBtn);
		fixture.detectChanges();
		await Promise.resolve();

		const drawer = await screen.findByRole('dialog', {
			name: /exception exc-1001 — pay-1001/i,
		});
		expect(drawer).toBeInTheDocument();
		expect(
			screen.getByTestId('drawer-internal-snapshot')
		).toHaveTextContent('"amountCents": 84450');
		expect(screen.getByTestId('drawer-gateway-snapshot')).toHaveTextContent(
			'"settledAmountCents": 84950'
		);

		await user.click(
			screen.getByRole('button', { name: /copy trace id/i })
		);
		expect(writeTextMock).toHaveBeenCalledWith('trace-exc-1001');
		expect(announcer.politeMessage()).toBe(
			'Copied trace ID trace-exc-1001 to clipboard.'
		);

		writeTextMock.mockRejectedValueOnce(new Error('Clipboard blocked'));
		await user.click(
			screen.getByRole('button', { name: /copy trace id/i })
		);
		fixture.detectChanges();
		expect(
			await screen.findByTestId('drawer-error-banner')
		).toHaveTextContent(/unable to copy trace id/i);

		await user.keyboard('{Escape}');
		fixture.detectChanges();
		expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
		expect(inspectBtn).toHaveFocus();

		await user.click(
			screen.getByRole('button', { name: /inspect diff for exc-2002/i })
		);
		fixture.detectChanges();
		await Promise.resolve();

		expect(
			screen.getByTestId('drawer-internal-snapshot')
		).toHaveTextContent(/no internal ledger record exists/i);
		expect(screen.getByTestId('drawer-gateway-snapshot')).toHaveTextContent(
			/no gateway settlement webhook has been received/i
		);
		expect(
			screen.getByTestId('drawer-resolution-record')
		).toHaveTextContent(/manual_bank_verification/i);
	});

	it('validates mandatory reason code and executes Replay, Resolve, Dismiss, and 409 conflict handling inside the Diff Drawer', async () => {
		const user = userEvent.setup();
		const { fixture } = await renderHub();
		flushInitialLoads(makeChaosSettings(), makeSummary(), [
			makeException(),
			makeException({
				id: 'EXC-2002',
				paymentId: 'PAY-2002',
				exceptionType: 'DUPLICATE_CHARGE',
				severity: 'Critical',
			}),
		]);
		fixture.detectChanges();

		await user.click(
			screen.getByRole('button', { name: /inspect diff for exc-1001/i })
		);
		fixture.detectChanges();

		// Submit without mandatory reason code -> inline validation
		await user.click(
			screen.getByRole('button', { name: /replay payment/i })
		);
		fixture.detectChanges();

		const reasonSelect = screen.getByLabelText(/mandatory reason code/i);
		expect(reasonSelect).toHaveAttribute('aria-invalid', 'true');
		expect(reasonSelect).toHaveAccessibleDescription(
			/select a compliance reason code/i
		);
		const validationBanner = screen.getByTestId('triage-error-banner');
		expect(validationBanner).not.toHaveAttribute('role');
		expect(announcer.assertiveMessage()).toMatch(/mandatory audit reason/i);

		// Replay Open -> Replayed
		await user.selectOptions(reasonSelect, 'GATEWAY_OUTAGE_REPLAY');
		await user.type(
			screen.getByLabelText(/audit notes/i),
			'Gateway recovered; triggering replay.'
		);
		await user.click(
			screen.getByRole('button', { name: /replay payment/i })
		);

		const replayReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions/EXC-1001/replay`,
		});
		expect(replayReq.request.body).toEqual({
			reasonCode: 'GATEWAY_OUTAGE_REPLAY',
			notes: 'Gateway recovered; triggering replay.',
		});
		replayReq.flush(
			makeException({
				status: 'Replayed',
				resolutionReasonCode: 'GATEWAY_OUTAGE_REPLAY',
			})
		);
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/summary`,
			})
			.flush(makeSummary());
		flushAuditRefresh();
		fixture.detectChanges();

		expect(announcer.politeMessage()).toBe(
			'Payment replay queued for exception EXC-1001 (PAY-1001).'
		);
		expect(
			screen.queryByRole('button', { name: /replay payment/i })
		).not.toBeInTheDocument();

		// Resolve Replayed -> Resolved
		await user.selectOptions(
			screen.getByLabelText(/mandatory reason code/i),
			'PROCESSOR_FEE_ADJUSTMENT'
		);
		await user.click(
			screen.getByRole('button', { name: /resolve exception/i })
		);
		const resolveReq = httpTesting.expectOne({
			method: 'POST',
			url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions/EXC-1001/resolve`,
		});
		expect(resolveReq.request.body).toEqual({
			reasonCode: 'PROCESSOR_FEE_ADJUSTMENT',
			notes: null,
		});
		resolveReq.flush(
			makeException({
				status: 'Resolved',
				resolvedBy: 'admin-demo-01',
				resolutionReasonCode: 'PROCESSOR_FEE_ADJUSTMENT',
			})
		);
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/summary`,
			})
			.flush(makeSummary({ openExceptionCount: 1 }));
		flushAuditRefresh();
		fixture.detectChanges();

		expect(
			await screen.findByTestId('drawer-resolution-record')
		).toHaveTextContent(/processor_fee_adjustment/i);
		expect(announcer.politeMessage()).toBe(
			'Exception EXC-1001 marked as Resolved.'
		);

		await user.keyboard('{Escape}');
		fixture.detectChanges();

		// Dismiss EXC-2002 (first simulate 409 Conflict, then succeed)
		await user.click(
			screen.getByRole('button', { name: /inspect diff for exc-2002/i })
		);
		fixture.detectChanges();

		await user.selectOptions(
			screen.getByLabelText(/mandatory reason code/i),
			'FALSE_POSITIVE_TEST_DATA'
		);
		await user.click(
			screen.getByRole('button', { name: /dismiss exception/i })
		);
		httpTesting
			.expectOne({
				method: 'POST',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions/EXC-2002/dismiss`,
			})
			.flush(
				{ detail: 'Exception modified concurrently.' },
				{ status: 409, statusText: 'Conflict' }
			);
		fixture.detectChanges();

		expect(
			await screen.findByTestId('triage-error-banner')
		).toHaveTextContent(/modified concurrently/i);

		await user.click(
			screen.getByRole('button', { name: /dismiss exception/i })
		);
		httpTesting
			.expectOne({
				method: 'POST',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/exceptions/EXC-2002/dismiss`,
			})
			.flush(
				makeException({
					id: 'EXC-2002',
					paymentId: 'PAY-2002',
					status: 'Dismissed',
					resolutionReasonCode: 'FALSE_POSITIVE_TEST_DATA',
				})
			);
		httpTesting
			.expectOne({
				method: 'GET',
				url: `${API_BASE_URLS.RECONCILIATION}/api/reconciliation/summary`,
			})
			.flush(makeSummary({ openExceptionCount: 0 }));
		flushAuditRefresh();
		fixture.detectChanges();

		expect(announcer.politeMessage()).toBe('Exception EXC-2002 dismissed.');
	});
});
