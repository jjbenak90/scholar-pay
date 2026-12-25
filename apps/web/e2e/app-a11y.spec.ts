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
- banner:
  - text: ScholarPay
  - navigation "Primary": Tuition Payment & Reconciliation Portal
- main:
  - region "ScholarPay":
    - heading "ScholarPay" [level=1]
    - paragraph: Education tuition payment plan orchestration and financial reconciliation workspace.
    - status: Application shell ready for Family and Admin portals.
`;

test.describe('ScholarPay starter shell accessibility and responsiveness', () => {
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
			page.getByRole('heading', { level: 1, name: /scholarpay/i })
		).toBeVisible();

		const accessibilityResults = await new AxeBuilder({ page })
			.withTags(WCAG_22_AA_TAGS)
			.analyze();
		expect(accessibilityResults.violations).toEqual([]);
	});

	test('supports keyboard skip link navigation with visible focus styling', async ({
		page,
	}) => {
		await page.goto('/');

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
});
