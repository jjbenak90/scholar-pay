import { ESLint } from 'eslint';
import { describe, expect, it } from 'vitest';

const linter = new ESLint({
	cwd: import.meta.dirname,
});

interface LintFixtureCase {
	readonly name: string;
	readonly filePath: string;
	readonly code: string;
	readonly expectedRuleIds: readonly string[];
}

const LINT_FIXTURE_CASES: readonly LintFixtureCase[] = [
	{
		name: 'flags opting out of OnPush with ChangeDetectionStrategy.Default',
		filePath: 'src/app/sample-default-cd.component.ts',
		code: `import { ChangeDetectionStrategy, Component } from '@angular/core';

@Component({
	selector: 'app-sample',
	template: '<p>Hello</p>',
	changeDetection: ChangeDetectionStrategy.Default,
})
export class SampleComponent {}
`,
		expectedRuleIds: [
			'@angular-eslint/prefer-on-push-component-change-detection',
		],
	},
	{
		name: 'flags value import used only as a TypeScript type',
		filePath: 'src/app/sample-type-import.ts',
		code: `import { OnInit } from '@angular/core';

export type HookRef = OnInit;
`,
		expectedRuleIds: ['@typescript-eslint/consistent-type-imports'],
	},
	{
		name: 'flags nested ternary expression',
		filePath: 'src/app/sample-nested-ternary.ts',
		code: `export function classify(cents: number): string {
	return cents > 0 ? (cents > 100 ? 'high' : 'low') : 'zero';
}
`,
		expectedRuleIds: ['no-nested-ternary'],
	},
	{
		name: 'flags explicit any annotation',
		filePath: 'src/app/sample-explicit-any.ts',
		code: `export function unwrap(value: any): unknown {
	return value;
}
`,
		expectedRuleIds: ['@typescript-eslint/no-explicit-any'],
	},
	{
		name: 'flags image missing alt text in Angular template',
		filePath: 'src/app/sample-missing-alt.component.html',
		code: `<img src="/logo.svg" />
`,
		expectedRuleIds: ['@angular-eslint/template/alt-text'],
	},
	{
		name: 'flags clickable div missing keyboard handler in Angular template',
		filePath: 'src/app/sample-clickable-div.component.html',
		code: `<div (click)="submit()">Pay now</div>
`,
		expectedRuleIds: [
			'@angular-eslint/template/click-events-have-key-events',
			'@angular-eslint/template/interactive-supports-focus',
		],
	},
	{
		name: 'flags UI primitive importing ScholarPay domain code from core/',
		filePath: 'src/app/primitives/sample-leaky.component.ts',
		code: `import type { PaymentStatus } from '../core/models/domain.models';

export type LeakyStatus = PaymentStatus;
`,
		expectedRuleIds: ['no-restricted-imports'],
	},
	{
		name: 'accepts compliant OnPush standalone component using import type',
		filePath: 'src/app/sample-valid.component.ts',
		code: `import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import type { Signal } from '@angular/core';

@Component({
	selector: 'app-valid-sample',
	template: '<button type="button">{{ label() }}</button>',
	changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ValidSampleComponent {
	protected readonly label: Signal<string> = signal('Pay tuition');
}
`,
		expectedRuleIds: [],
	},
	{
		name: 'accepts compliant accessible HTML template',
		filePath: 'src/app/sample-valid.component.html',
		code: `<main id="main-content">
	<h1>ScholarPay</h1>
	<img src="/logo.svg" alt="ScholarPay crest" />
	<button type="button" (click)="submit()">Pay tuition</button>
</main>
`,
		expectedRuleIds: [],
	},
];

describe('ESLint flat config enforcement', () => {
	it.each(LINT_FIXTURE_CASES)(
		'$name',
		async ({ filePath, code, expectedRuleIds }) => {
			const [result] = await linter.lintText(code, { filePath });
			const reportedRuleIds = result.messages
				.map((message) => message.ruleId)
				.filter((ruleId): ruleId is string => ruleId !== null);

			if (expectedRuleIds.length === 0) {
				expect(result.errorCount).toBe(0);
				expect(reportedRuleIds).toEqual([]);
			} else {
				expect(result.errorCount).toBeGreaterThan(0);
				for (const expectedRuleId of expectedRuleIds) {
					expect(reportedRuleIds).toContain(expectedRuleId);
				}
			}
		}
	);
});
