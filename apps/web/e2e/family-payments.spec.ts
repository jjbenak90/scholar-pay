import { expect, test } from '@playwright/test';
import {
	FAMILY_DEMO_SESSION,
	HTTP_STATUS_ACCEPTED,
	HTTP_STATUS_CREATED,
	HTTP_STATUS_OK,
	SEEDED_INSTITUTIONS,
	expectNoWcagViolations,
	makeSeededEnrollments,
	makeSeededPaymentMethods,
} from './e2e-fixtures';

test.describe('Family Portal E2E flows and WCAG 2.2 AA', () => {
	test('signs in as Family, proves duplicate-click Idempotency-Key protection, and passes WCAG 2.2 AA', async ({
		page,
	}) => {
		const seenKeys = new Map<string, number>();
		const enrollments = makeSeededEnrollments();
		const paymentMethods = makeSeededPaymentMethods();
		const recentPayments: unknown[] = [];

		await page.route('**/api/auth/demo-token', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(FAMILY_DEMO_SESSION),
			});
		});

		await page.route('**/api/institutions', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(SEEDED_INSTITUTIONS),
			});
		});

		await page.route('**/api/enrollments', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(enrollments),
			});
		});

		await page.route('**/api/payment-methods', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(paymentMethods),
			});
		});

		await page.route('**/api/payments', async (route) => {
			if (route.request().method() === 'GET') {
				await route.fulfill({
					status: HTTP_STATUS_OK,
					contentType: 'application/json',
					body: JSON.stringify(recentPayments),
				});
				return;
			}

			const idempotencyKey =
				route.request().headers()['idempotency-key'] ?? '';
			const count = (seenKeys.get(idempotencyKey) ?? 0) + 1;
			seenKeys.set(idempotencyKey, count);

			const isReplayed = count > 1;
			const payment = {
				id: 'PAY-E2E-100',
				enrollmentId: 'ENR-001',
				installmentNumber: 2,
				institutionId: 'INST-K12-001',
				payerId: 'payer-demo-001',
				amountCents: 84_450,
				currency: 'USD',
				paymentMethodToken: 'tok_card_demo4242',
				paymentMethodLast4: '4242',
				status: 'Processing',
				idempotencyKey,
				traceId: 'trace-e2e-dup-1',
				gatewayTransactionId: null,
				errorCode: null,
				errorMessage: null,
				createdAtUtc: '2026-12-29T18:00:00Z',
				updatedAtUtc: '2026-12-29T18:00:01Z',
			};

			if (!isReplayed) {
				recentPayments.unshift(payment);
				enrollments[0].installments[1] = {
					...enrollments[0].installments[1],
					status: 'Processing',
					paymentId: 'PAY-E2E-100',
				};
			}

			await route.fulfill({
				status: isReplayed ? HTTP_STATUS_OK : HTTP_STATUS_ACCEPTED,
				headers: isReplayed ? { 'X-Idempotency-Replayed': 'true' } : {},
				contentType: 'application/json',
				body: JSON.stringify({
					payment,
					replayed: isReplayed,
				}),
			});
		});

		await page.goto('/family');
		await page
			.getByRole('button', { name: /sign in as family persona/i })
			.click();

		await expect(
			page.getByRole('heading', { level: 3, name: 'Maya Rivera' })
		).toBeVisible();

		await page
			.getByRole('button', { name: /test duplicate click/i })
			.click();

		const proof = page.getByTestId('duplicate-click-result');
		await expect(proof).toBeVisible();
		await expect(proof).toContainText(/single charge only/i);
		await expect(proof).toContainText(/202 created/i);
		await expect(proof).toContainText(/200 replayed/i);
		await expect(proof).toContainText('PAY-E2E-100');
		expect(seenKeys.size).toBe(1);
		expect([...seenKeys.values()][0]).toBe(2);

		await expectNoWcagViolations(page);
	});

	test('toggles Autopay, validates inline fields, saves a PCI-safe tokenized ACH method, and passes WCAG 2.2 AA', async ({
		page,
	}) => {
		const enrollments = makeSeededEnrollments();
		const paymentMethods = makeSeededPaymentMethods();
		let savedTokenPayload: Record<string, unknown> | null = null;

		await page.route('**/api/auth/demo-token', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(FAMILY_DEMO_SESSION),
			});
		});

		await page.route('**/api/institutions', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(SEEDED_INSTITUTIONS),
			});
		});

		await page.route('**/api/enrollments', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify(enrollments),
			});
		});

		await page.route(
			'**/api/enrollments/ENR-001/autopay',
			async (route) => {
				const body = route.request().postDataJSON() as {
					autopayEnabled: boolean;
				};
				enrollments[0] = {
					...enrollments[0],
					autopayEnabled: body.autopayEnabled,
				};
				await route.fulfill({
					status: HTTP_STATUS_OK,
					contentType: 'application/json',
					body: JSON.stringify(enrollments[0]),
				});
			}
		);

		await page.route('**/api/payment-methods', async (route) => {
			if (route.request().method() === 'GET') {
				await route.fulfill({
					status: HTTP_STATUS_OK,
					contentType: 'application/json',
					body: JSON.stringify(paymentMethods),
				});
				return;
			}

			const body = route.request().postDataJSON() as {
				methodType: 'Card' | 'ACH';
				brand: string;
				token: string;
				last4: string;
				isDefault: boolean;
			};
			savedTokenPayload = body;
			await route.fulfill({
				status: HTTP_STATUS_CREATED,
				contentType: 'application/json',
				body: JSON.stringify({
					id: 'PM-E2E-2',
					payerId: 'payer-demo-001',
					...body,
					addedAtUtc: '2026-12-29T18:05:00Z',
				}),
			});
		});

		await page.route('**/api/payments', async (route) => {
			await route.fulfill({
				status: HTTP_STATUS_OK,
				contentType: 'application/json',
				body: JSON.stringify([]),
			});
		});

		await page.goto('/family');
		await page
			.getByRole('button', { name: /sign in as family persona/i })
			.click();

		const autopaySwitch = page.getByRole('switch', {
			name: /autopay for maya rivera/i,
		});
		await expect(autopaySwitch).toHaveAttribute('aria-checked', 'false');
		await autopaySwitch.click();
		await expect(autopaySwitch).toHaveAttribute('aria-checked', 'true');

		const last4Input = page.getByLabel(/last 4 digits only/i);
		await last4Input.fill('12');
		await page
			.getByRole('button', { name: /save tokenized method/i })
			.click();

		await expect(last4Input).toHaveAttribute('aria-invalid', 'true');
		await expect(page.getByTestId('method-error-banner')).toBeVisible();
		await expect(
			page.getByTestId('method-error-banner')
		).not.toHaveAttribute('role');
		await expect(page.getByRole('alert')).toContainText(
			/exactly 4 digits/i
		);

		await page
			.getByRole('combobox', { name: /^type$/i })
			.selectOption('ACH');
		await page.getByLabel(/brand \/ bank/i).fill('Nelnet Checking');
		await last4Input.fill('6789');
		await page
			.getByRole('button', { name: /save tokenized method/i })
			.click();

		await expect(
			page
				.getByRole('region', {
					name: /saved tokenized payment methods/i,
				})
				.getByText(/nelnet checking •••• 6789/i)
		).toBeVisible();
		expect(savedTokenPayload).toMatchObject({
			methodType: 'ACH',
			brand: 'Nelnet Checking',
			last4: '6789',
		});
		expect(String(savedTokenPayload?.['token'])).toMatch(/^tok_ach_/);

		await expectNoWcagViolations(page);
	});
});
