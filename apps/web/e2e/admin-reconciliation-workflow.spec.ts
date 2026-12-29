import { expect, test } from '@playwright/test';
import {
	ADMIN_DEMO_SESSION,
	HTTP_STATUS_ACCEPTED,
	HTTP_STATUS_CREATED,
	HTTP_STATUS_OK,
	SEEDED_INSTITUTIONS,
	SEEDED_PLAN_TEMPLATES,
	expectNoWcagViolations,
	makeDefaultChaos,
	makeHealthySummary,
} from './e2e-fixtures';

test.describe('Admin Plans, Chaos Injection, and Reconciliation Triage E2E + WCAG 2.2 AA', () => {
	test('manages K-12 & Higher-Ed plan templates with integer cents, runs Autopay sweep, and passes WCAG 2.2 AA', async ({
		page,
	}) => {
		const plans = [...SEEDED_PLAN_TEMPLATES];
		let createdPlanBody: Record<string, unknown> | null = null;

		await page.route('**/api/auth/demo-token', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(ADMIN_DEMO_SESSION),
			});
		});

		await page.route('**/api/institutions', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(SEEDED_INSTITUTIONS),
			});
		});

		await page.route('**/api/plans', async (route) => {
			if (route.request().method() === 'GET') {
				await route.fulfill({
					status: HTTP_STATUS_OK,
					contentType: 'application/json',
					body: JSON.stringify(plans),
				});
				return;
			}

			const body = route.request().postDataJSON() as {
				institutionId: string;
				name: string;
				description: string;
				totalTuitionCents: number;
				enrollmentFeeCents: number;
				installmentCount: number;
				allowAutopay: boolean;
			};
			createdPlanBody = body;
			const created = {
				id: 'PLAN-E2E-CUSTOM',
				...body,
				createdAtUtc: '2026-12-29T18:10:00Z',
			};
			plans.unshift(created as (typeof plans)[number]);
			await route.fulfill({
				status: HTTP_STATUS_CREATED,
				contentType: 'application/json',
				body: JSON.stringify(created),
			});
		});

		await page.route('**/api/autopay/run', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_ACCEPTED,
				contentType: 'application/json',
				body: JSON.stringify({
					queuedCount: 2,
					skippedCount: 1,
					paymentIds: ['PAY-AUTO-1', 'PAY-AUTO-2'],
				}),
			});
		});

		await page.route('**/api/admin/chaos', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(makeDefaultChaos()),
			});
		});

		await page.route('**/api/reconciliation/summary', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(makeHealthySummary()),
			});
		});

		await page.route(
			'**/api/reconciliation/exceptions**',
			async (route) => {
				await route.fulfill({
					status: HTTP_STATUS_OK,
					contentType: 'application/json',
					body: JSON.stringify([]),
				});
			}
		);

		await page.route('**/api/audit**', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify([]),
			});
		});

		await page.goto('/');
		await page.getByRole('button', { name: 'Admin' }).click();
		await page.getByRole('link', { name: /plans & autopay/i }).click();

		await expect(
			page.getByRole('heading', {
				level: 1,
				name: /admin plans & autopay operations/i,
			})
		).toBeVisible();

		const k12FilterBtn = page.getByRole('button', { name: 'K-12' });
		await k12FilterBtn.click();
		await expect(k12FilterBtn).toHaveAttribute('aria-current', 'true');
		await expect(
			page.getByText('10-Month K-12 Tuition Plan')
		).toBeVisible();
		await expect(
			page.getByText('Fall Semester 4-Installment Plan')
		).toBeHidden();

		await page.getByRole('button', { name: 'All Institutions' }).click();

		await page.getByLabel(/plan name/i).fill('Spring 6-Month Custom Plan');
		await page.getByLabel(/total tuition \(usd\)/i).fill('4250.50');
		await page.getByLabel(/enrollment fee \(usd\)/i).fill('35.00');
		await page.getByLabel(/installment count/i).fill('6');
		await page
			.getByRole('button', { name: /create plan template/i })
			.click();

		await expect(
			page.getByText('Spring 6-Month Custom Plan', { exact: true })
		).toBeVisible();
		expect(createdPlanBody).toMatchObject({
			totalTuitionCents: 425_050,
			enrollmentFeeCents: 3_500,
			installmentCount: 6,
		});

		await page
			.getByRole('button', { name: /run autopay batch sweep/i })
			.click();
		await expect(page.getByTestId('autopay-result-panel')).toContainText(
			'PAY-AUTO-1, PAY-AUTO-2'
		);

		await expectNoWcagViolations(page);
	});

	test('injects chaos, runs sweep, traps focus in Diff Drawer, executes Replay & Resolve triage, restores focus on Escape, and updates Audit Trail with zero WCAG 2.2 AA violations', async ({
		page,
	}) => {
		let chaosState = makeDefaultChaos();
		let summaryState = makeHealthySummary();
		let exceptionsState: Array<Record<string, unknown>> = [];
		let auditState: Array<Record<string, unknown>> = [];

		await page.route('**/api/auth/demo-token', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(ADMIN_DEMO_SESSION),
			});
		});

		await page.route('**/api/admin/chaos', async (route) => {
			if (route.request().method() === 'GET') {
				await route.fulfill({
					status: HTTP_STATUS_OK,
					contentType: 'application/json',
					body: JSON.stringify(chaosState),
				});
				return;
			}

			const body = route.request().postDataJSON() as Record<
				string,
				unknown
			>;
			chaosState = {
				...chaosState,
				...body,
				updatedBy: 'admin-demo-01',
				updatedAtUtc: '2026-12-29T18:15:00Z',
			};
			auditState = [
				{
					id: 'AUD-CHAOS-1',
					actor: 'admin-demo-01',
					action: 'CHAOS_CONFIG_UPDATED',
					targetId: 'GATEWAY_CHAOS',
					paymentId: null,
					reasonCode: 'CHAOS_PRESET_APPLIED',
					notes: 'Applied Duplicate Webhook + $5 Drift preset.',
					traceId: 'trace-e2e-chaos-1',
					occurredAtUtc: '2026-12-29T18:15:00Z',
				},
				...auditState,
			];
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(chaosState),
			});
		});

		await page.route('**/api/reconciliation/summary', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(summaryState),
			});
		});

		await page.route('**/api/reconciliation/sweep', async (route) => {
			exceptionsState = [
				{
					id: 'EXC-E2E-900',
					deduplicationKey: 'AMOUNT_MISMATCH:PAY-E2E-900',
					exceptionType: 'AMOUNT_MISMATCH',
					severity: 'High',
					status: 'Open',
					paymentId: 'PAY-E2E-900',
					institutionId: 'INST-K12-001',
					gatewayTransactionId: 'GTX-E2E-900',
					webhookIds: ['WH-E2E-900'],
					expectedAmountCents: 84_450,
					settledAmountCents: 84_950,
					driftAmountCents: 500,
					currency: 'USD',
					summary: 'Gateway settled $5.00 above ledger amount.',
					internalSnapshotJson:
						'{"paymentId":"PAY-E2E-900","amountCents":84450}',
					gatewaySnapshotJson:
						'{"gatewayTransactionId":"GTX-E2E-900","settledAmountCents":84950}',
					traceId: 'trace-e2e-exc-900',
					raisedAtUtc: '2026-12-29T18:16:00Z',
					resolvedAtUtc: null,
					resolvedBy: null,
					resolutionReasonCode: null,
					resolutionNotes: null,
				},
			];
			summaryState = {
				...summaryState,
				openExceptionCount: 1,
				netDriftCents: 500,
				openByType: {
					...summaryState.openByType,
					AMOUNT_MISMATCH: 1,
				},
			};
			auditState = [
				{
					id: 'AUD-SWEEP-1',
					actor: 'admin-demo-01',
					action: 'RECONCILIATION_SWEEP_RUN',
					targetId: 'SWEEP',
					paymentId: null,
					reasonCode: 'MANUAL_SWEEP',
					notes: '1 new exception raised.',
					traceId: 'trace-e2e-sweep-1',
					occurredAtUtc: '2026-12-29T18:16:01Z',
				},
				...auditState,
			];
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify({
					newlyRaisedCount: 1,
					autoResolvedCount: 0,
					summary: summaryState,
				}),
			});
		});

		await page.route(
			'**/api/reconciliation/exceptions**',
			async (route) => {
				if (route.request().method() !== 'GET') {
					await route.fallback();
					return;
				}
				await route.fulfill({
					status: HTTP_STATUS_OK,
					contentType: 'application/json',
					body: JSON.stringify(exceptionsState),
				});
			}
		);

		await page.route(
			'**/api/reconciliation/exceptions/EXC-E2E-900/replay',
			async (route) => {
				const body = route.request().postDataJSON() as {
					reasonCode: string;
					notes: string | null;
				};
				const updated = {
					...exceptionsState[0],
					status: 'Replayed',
					resolutionReasonCode: body.reasonCode,
					resolutionNotes: body.notes,
				};
				exceptionsState = [updated];
				auditState = [
					{
						id: 'AUD-REPLAY-1',
						actor: 'admin-demo-01',
						action: 'EXCEPTION_REPLAYED',
						targetId: 'EXC-E2E-900',
						paymentId: 'PAY-E2E-900',
						reasonCode: body.reasonCode,
						notes: body.notes,
						traceId: 'trace-e2e-replay-1',
						occurredAtUtc: '2026-12-29T18:17:00Z',
					},
					...auditState,
				];
				await route.fulfill({
					status: HTTP_STATUS_ACCEPTED,
					contentType: 'application/json',
					body: JSON.stringify(updated),
				});
			}
		);

		await page.route(
			'**/api/reconciliation/exceptions/EXC-E2E-900/resolve',
			async (route) => {
				const body = route.request().postDataJSON() as {
					reasonCode: string;
					notes: string | null;
				};
				const updated = {
					...exceptionsState[0],
					status: 'Resolved',
					resolvedBy: 'admin-demo-01',
					resolutionReasonCode: body.reasonCode,
					resolutionNotes: body.notes,
				};
				exceptionsState = [updated];
				summaryState = {
					...summaryState,
					openExceptionCount: 0,
					resolvedExceptionCount: 2,
					openByType: {
						...summaryState.openByType,
						AMOUNT_MISMATCH: 0,
					},
				};
				auditState = [
					{
						id: 'AUD-RESOLVE-1',
						actor: 'admin-demo-01',
						action: 'EXCEPTION_RESOLVED',
						targetId: 'EXC-E2E-900',
						paymentId: 'PAY-E2E-900',
						reasonCode: body.reasonCode,
						notes: body.notes,
						traceId: 'trace-e2e-resolve-1',
						occurredAtUtc: '2026-12-29T18:18:00Z',
					},
					...auditState,
				];
				await route.fulfill({
					status: HTTP_STATUS_OK,
					contentType: 'application/json',
					body: JSON.stringify(updated),
				});
			}
		);

		await page.route('**/api/audit**', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(auditState),
			});
		});

		await page.goto('/');
		await page.getByRole('button', { name: 'Admin' }).click();

		await expect(
			page.getByRole('heading', {
				level: 1,
				name: /chaos simulator & reconciliation hub/i,
			})
		).toBeVisible();

		await page
			.getByRole('button', { name: /duplicate webhook \+ \$5 drift/i })
			.click();
		await expect(page.getByText('Chaos Active')).toBeVisible();
		await expect(
			page.getByRole('slider', { name: /settlement amount drift/i })
		).toHaveAttribute('aria-valuetext', '+$5.00 settlement drift');

		await page
			.getByRole('button', { name: /run reconciliation sweep/i })
			.click();
		await expect(page.getByTestId('sweep-result-banner')).toContainText(
			/1 new exception raised/i
		);

		await page.getByRole('button', { name: 'Open' }).click();
		await page
			.getByLabel(/exception type/i)
			.selectOption('AMOUNT_MISMATCH');

		const inspectBtn = page.getByRole('button', {
			name: /inspect diff for exc-e2e-900/i,
		});
		await inspectBtn.click();

		const drawer = page.getByRole('dialog', {
			name: /exception exc-e2e-900 — pay-e2e-900/i,
		});
		await expect(drawer).toBeVisible();
		await expect(drawer).toBeFocused();
		await expect(page.locator('header')).toHaveAttribute('inert');

		// Verify focus stays trapped inside the drawer across Tab / Shift+Tab
		await page.keyboard.press('Shift+Tab');
		await expect(
			drawer.getByRole('button', { name: /dismiss exception/i })
		).toBeFocused();
		await page.keyboard.press('Tab');
		await expect(
			drawer.getByRole('button', {
				name: /close reconciliation diff drawer/i,
			})
		).toBeFocused();

		// Missing mandatory reason code triggers inline validation
		await drawer.getByRole('button', { name: /replay payment/i }).click();
		await expect(
			drawer.getByLabel(/mandatory reason code/i)
		).toHaveAttribute('aria-invalid', 'true');
		await expect(
			drawer.getByTestId('triage-error-banner')
		).not.toHaveAttribute('role');

		// Replay Open -> Replayed
		await drawer
			.getByLabel(/mandatory reason code/i)
			.selectOption('GATEWAY_OUTAGE_REPLAY');
		await drawer
			.getByLabel(/audit notes/i)
			.fill('Replaying after gateway outage.');
		await drawer.getByRole('button', { name: /replay payment/i }).click();
		await expect(
			drawer.getByRole('button', { name: /replay payment/i })
		).toBeHidden();

		// Resolve Replayed -> Resolved
		await drawer
			.getByLabel(/mandatory reason code/i)
			.selectOption('PROCESSOR_FEE_ADJUSTMENT');
		await drawer
			.getByRole('button', { name: /resolve exception/i })
			.click();
		await expect(
			drawer.getByTestId('drawer-resolution-record')
		).toContainText(/processor_fee_adjustment/i);

		await expectNoWcagViolations(page);

		// Escape closes drawer and restores focus to triggering button
		await page.keyboard.press('Escape');
		await expect(drawer).toBeHidden();
		await expect(inspectBtn).toBeFocused();
		await expect(page.locator('header')).not.toHaveAttribute('inert');

		// Verify immutable audit log reflects the resolved decision
		await expect(page.getByText('PROCESSOR_FEE_ADJUSTMENT')).toBeVisible();
		await expectNoWcagViolations(page);
	});
});
