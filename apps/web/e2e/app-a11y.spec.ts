import AxeBuilder from '@axe-core/playwright';
import { expect, test } from '@playwright/test';

const WCAG_22_AA_TAGS = [
	'wcag2a',
	'wcag2aa',
	'wcag21a',
	'wcag21aa',
	'wcag22aa',
];

const HTTP_ERROR_STATUS_THRESHOLD = 400;

interface ViewportAuditCase {
	readonly label: string;
	readonly width: number;
	readonly height: number;
}

const VIEWPORT_AUDIT_CASES: readonly ViewportAuditCase[] = [
	{ label: 'desktop 1280x800', width: 1280, height: 800 },
	{ label: 'tablet 768x1024', width: 768, height: 1024 },
	{ label: 'mobile 390x844', width: 390, height: 844 },
	{ label: 'WCAG 1.4.10 reflow 320x568', width: 320, height: 568 },
];

const EXPECTED_SHELL_ARIA_SNAPSHOT = `
- link "Skip to main content":
  - /url: "#main-content"
- status: Select Family or Admin to sign in with a demo persona.
- alert
- banner:
  - text: "ScholarPay Session: Signed Out"
  - navigation "Primary":
    - link "Family Portal":
      - /url: /family
  - group "Demo persona switcher":
    - button "Family"
    - button "Admin"
- main:
  - paragraph: Select Family or Admin to sign in with a demo persona.
  - region "Family Tuition Portal":
    - heading "Family Tuition Portal" [level=1]
    - paragraph: View K-12 and Higher-Ed tuition enrollments, submit idempotent installment payments, manage Autopay, and save tokenized payment methods.
    - paragraph: Sign in with the Family demo persona to view seeded tuition plans, submit payments, and test duplicate-click idempotency.
    - button "Sign in as Family Persona"
`;

test.describe('ScholarPay app shell accessibility, navigation, and responsiveness', () => {
	test('matches expected Narrator/NVDA ARIA tree snapshot with zero console, page, or HTTP errors', async ({
		page,
	}) => {
		const consoleErrors: string[] = [];
		const pageErrors: string[] = [];
		const failedHttpResponses: string[] = [];

		page.on('console', (message) => {
			if (message.type() === 'error') {
				consoleErrors.push(message.text());
			}
		});
		page.on('pageerror', (error) => {
			pageErrors.push(error.message);
		});
		page.on('response', (response) => {
			if (response.status() >= HTTP_ERROR_STATUS_THRESHOLD) {
				failedHttpResponses.push(
					`${response.status()} ${response.url()}`
				);
			}
		});

		await page.goto('/');
		await expect(
			page.getByRole('heading', {
				level: 1,
				name: /family tuition portal/i,
			})
		).toBeVisible();

		await expect(page.locator('body')).toMatchAriaSnapshot(
			EXPECTED_SHELL_ARIA_SNAPSHOT
		);

		const accessibilityResults = await new AxeBuilder({ page })
			.withTags(WCAG_22_AA_TAGS)
			.analyze();

		expect(accessibilityResults.violations).toEqual([]);
		expect(consoleErrors).toEqual([]);
		expect(pageErrors).toEqual([]);
		expect(failedHttpResponses).toEqual([]);
	});

	for (const viewport of VIEWPORT_AUDIT_CASES) {
		test(`passes WCAG 2.2 AA with zero horizontal overflow at ${viewport.label}`, async ({
			page,
		}) => {
			await page.setViewportSize({
				width: viewport.width,
				height: viewport.height,
			});
			await page.goto('/');
			await expect(
				page.getByRole('heading', {
					level: 1,
					name: /family tuition portal/i,
				})
			).toBeVisible();

			const hasHorizontalOverflow = await page.evaluate(
				() =>
					document.documentElement.scrollWidth >
					document.documentElement.clientWidth
			);
			expect(hasHorizontalOverflow).toBe(false);

			const accessibilityResults = await new AxeBuilder({ page })
				.withTags(WCAG_22_AA_TAGS)
				.analyze();
			expect(accessibilityResults.violations).toEqual([]);
		});
	}

	test('passes WCAG 2.2 AA under reduced motion and forced colors preferences', async ({
		page,
	}) => {
		await page.emulateMedia({
			reducedMotion: 'reduce',
			forcedColors: 'active',
		});
		await page.goto('/');

		await expect(
			page.getByRole('heading', {
				level: 1,
				name: /family tuition portal/i,
			})
		).toBeVisible();

		await page.keyboard.press('Tab');
		const skipLink = page.getByRole('link', {
			name: /skip to main content/i,
		});
		await expect(skipLink).toBeFocused();
		const skipLinkOutlineStyle = await skipLink.evaluate(
			(element) => getComputedStyle(element).outlineStyle
		);
		expect(skipLinkOutlineStyle).not.toBe('none');

		const accessibilityResults = await new AxeBuilder({ page })
			.withTags(WCAG_22_AA_TAGS)
			.analyze();
		expect(accessibilityResults.violations).toEqual([]);
	});

	test('supports keyboard skip link navigation with visible focus styling', async ({
		page,
	}) => {
		await page.goto('/');
		await expect(
			page.getByRole('heading', {
				level: 1,
				name: /family tuition portal/i,
			})
		).toBeVisible();

		await page.keyboard.press('Tab');

		const skipLink = page.getByRole('link', {
			name: /skip to main content/i,
		});
		await expect(skipLink).toBeFocused();
		await expect(skipLink).toBeVisible();

		const focusRingShadow = await skipLink.evaluate(
			(element) => getComputedStyle(element).boxShadow
		);
		expect(focusRingShadow).not.toBe('none');

		await page.keyboard.press('Enter');

		await expect(page.getByRole('main')).toBeFocused();
	});

	test('switches persona to Admin via mocked demo-token, navigates to Reconciliation, and passes WCAG 2.2 AA', async ({
		page,
	}) => {
		await page.route('**/api/auth/demo-token', async (route) => {
			await route.fulfill({
				status: 200,
				contentType: 'application/json',
				body: JSON.stringify({
					token: 'eyJhbGciOiJIUzI1NiJ9.admin-e2e.sig',
					role: 'Admin',
					userId: 'USER-ADMIN-E2E',
					displayName: 'Morgan Taylor (Ops Admin)',
					email: 'morgan.taylor@scholarpay.edu',
					expiresAtUtc: '2026-12-26T00:00:00Z',
				}),
			});
		});

		await page.route('**/hubs/payments**', async (route) => {
			await route.abort();
		});

		await page.route('**/api/admin/chaos', async (route) => {
			await route.fulfill({
				status: 200,
				contentType: 'application/json',
				body: JSON.stringify({
					gatewayFailureRatePercent: 0,
					gatewayLatencyMs: 0,
					injectDuplicateWebhook: false,
					dropSettlementWebhook: false,
					amountDriftCents: 0,
				}),
			});
		});

		await page.route('**/api/reconciliation/summary', async (route) => {
			await route.fulfill({
				status: 200,
				contentType: 'application/json',
				body: JSON.stringify({
					totalLedgerEntries: 4,
					totalGatewaySettlements: 4,
					matchedCount: 3,
					openExceptionCount: 1,
					resolvedExceptionCount: 1,
					totalExpectedCents: 337_800,
					totalSettledCents: 338_300,
					netDriftCents: 500,
					openByType: {
						MISSING_SETTLEMENT: 0,
						DUPLICATE_CHARGE: 0,
						AMOUNT_MISMATCH: 1,
						ORPHAN_SETTLEMENT: 0,
						DLQ_FAILURE: 0,
					},
				}),
			});
		});

		await page.route(
			'**/api/reconciliation/exceptions**',
			async (route) => {
				await route.fulfill({
					status: 200,
					contentType: 'application/json',
					body: JSON.stringify([
						{
							id: 'EXC-E2E-1',
							deduplicationKey: 'AMOUNT_MISMATCH:PAY-E2E-1',
							exceptionType: 'AMOUNT_MISMATCH',
							severity: 'High',
							status: 'Open',
							paymentId: 'PAY-E2E-1',
							institutionId: 'INST-K12-LINCOLN',
							expectedAmountCents: 84_450,
							settledAmountCents: 84_950,
							driftAmountCents: 500,
							currency: 'USD',
							gatewayTransactionId: 'GW-E2E-1',
							webhookIds: ['WH-E2E-1'],
							summary:
								'Gateway settled $849.50 against expected $844.50 (+$5.00 drift).',
							internalSnapshotJson:
								'{"paymentId":"PAY-E2E-1","amountCents":84450}',
							gatewaySnapshotJson:
								'{"gatewayTransactionId":"GW-E2E-1","settledAmountCents":84950}',
							traceId: 'trace-e2e-1001',
							raisedAtUtc: '2026-12-28T16:00:00Z',
							resolvedAtUtc: null,
							resolvedBy: null,
							resolutionReasonCode: null,
							resolutionNotes: null,
						},
					]),
				});
			}
		);

		await page.route('**/api/audit**', async (route) => {
			await route.fulfill({
				status: 200,
				contentType: 'application/json',
				body: JSON.stringify([
					{
						id: 'AUD-E2E-1',
						actor: 'admin-demo-01',
						action: 'EXCEPTION_RAISED',
						targetId: 'EXC-E2E-1',
						paymentId: 'PAY-E2E-1',
						reasonCode: 'RECONCILIATION_SWEEP',
						notes: 'Detected +$5.00 drift.',
						traceId: 'trace-e2e-1001',
						occurredAtUtc: '2026-12-28T16:00:01Z',
					},
				]),
			});
		});

		await page.goto('/');
		await expect(
			page.getByRole('heading', {
				level: 1,
				name: /family tuition portal/i,
			})
		).toBeVisible();

		await page.getByRole('button', { name: 'Admin' }).click();

		await expect(
			page.getByRole('heading', {
				level: 1,
				name: /chaos simulator & reconciliation hub/i,
			})
		).toBeVisible();
		await expect(
			page.getByRole('link', { name: /plans & autopay/i })
		).toBeVisible();
		await expect(
			page.getByRole('link', { name: /reconciliation/i })
		).toBeVisible();

		const accessibilityResults = await new AxeBuilder({ page })
			.withTags(WCAG_22_AA_TAGS)
			.analyze();
		expect(accessibilityResults.violations).toEqual([]);

		const inspectButton = page.getByRole('button', {
			name: /inspect diff for exc-e2e-1/i,
		});
		await inspectButton.click();

		const diffDrawer = page.getByRole('dialog', {
			name: /exception exc-e2e-1 — pay-e2e-1/i,
		});
		await expect(diffDrawer).toBeVisible();
		await expect(diffDrawer).toBeFocused();

		const drawerA11y = await new AxeBuilder({ page })
			.withTags(WCAG_22_AA_TAGS)
			.analyze();
		expect(drawerA11y.violations).toEqual([]);

		await page.keyboard.press('Escape');
		await expect(diffDrawer).toBeHidden();
		await expect(inspectButton).toBeFocused();
	});
});
