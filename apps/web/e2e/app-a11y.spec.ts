import AxeBuilder from '@axe-core/playwright';
import { expect, test } from '@playwright/test';

const WCAG_22_AA_TAGS = [
	'wcag2a',
	'wcag2aa',
	'wcag21a',
	'wcag21aa',
	'wcag22aa',
];

test.describe('ScholarPay starter shell', () => {
	test('renders accessible landmarks with zero WCAG 2.2 AA violations and no console errors', async ({
		page,
	}) => {
		const consoleErrors: string[] = [];
		const pageErrors: string[] = [];

		page.on('console', (message) => {
			if (message.type() === 'error') {
				consoleErrors.push(message.text());
			}
		});
		page.on('pageerror', (error) => {
			pageErrors.push(error.message);
		});

		await page.goto('/');

		await expect(page.getByRole('banner')).toBeVisible();
		await expect(
			page.getByRole('navigation', { name: /primary/i })
		).toBeVisible();
		await expect(page.getByRole('main')).toBeVisible();
		await expect(
			page.getByRole('heading', { level: 1, name: /scholarpay/i })
		).toBeVisible();
		await expect(page.getByRole('status')).toContainText(
			/application shell ready/i
		);

		const accessibilityResults = await new AxeBuilder({ page })
			.withTags(WCAG_22_AA_TAGS)
			.analyze();

		expect(accessibilityResults.violations).toEqual([]);
		expect(consoleErrors).toEqual([]);
		expect(pageErrors).toEqual([]);
	});

	test('supports keyboard skip link navigation to main content', async ({
		page,
	}) => {
		await page.goto('/');

		await page.keyboard.press('Tab');

		const skipLink = page.getByRole('link', {
			name: /skip to main content/i,
		});
		await expect(skipLink).toBeFocused();
		await expect(skipLink).toBeVisible();

		await page.keyboard.press('Enter');

		await expect(page.getByRole('main')).toBeFocused();
	});
});
